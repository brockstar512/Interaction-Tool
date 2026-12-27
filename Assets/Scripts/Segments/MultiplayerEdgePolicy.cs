using System.Collections.Generic;
using UnityEngine;
using IT.Boot;
using IT.Core.Config;
using IT.Player.Control;

namespace IT.Segments
{
    /// <summary>
    /// Story 5.5: THE multi-player edge policy seam (FR-22, C-G: one seam, MP logic not scattered).
    /// True-global (C-C), hosted on SystemsRoot after <see cref="SegmentRouter"/> and before
    /// <see cref="LocationTransporter"/>. It owns every multi-player rule; the router translates
    /// crossings and the transporter executes transitions — both ASK this class.
    ///
    /// Owner rulings 2026-12-16 (R0 §11):
    ///   • TRIGGER: any ACTIVE player's crossing triggers an edge for everyone; a non-Active body
    ///     across an edge triggers nothing and is caught up (R5).
    ///   • LANDING: Scene / Transport / door → the arrival marker's SPAWN GROUP (R3);
    ///     Slide and catch-up → the LEADER'S TRAIL (R5).
    ///   • SEAMLESS: a maximum separation is RECORDED here and ENFORCED NOWHERE (OQ-4(c)); Epic 6's
    ///     camera reads <see cref="MaxPlayerSeparation"/> / <see cref="GroupMidpoint"/>.
    ///   • DEAD / SUSPENDED: playing characters until they drop from the game; carried (R3/R4).
    ///
    /// No Physics2D query (C-E). No new Rigidbody2D dependence (owner direction): the only body write
    /// is the existing <see cref="PlayerWrapper.Relocate"/>, through <see cref="Place"/>.
    /// Log tag: [EdgePolicy].
    /// </summary>
    public class MultiplayerEdgePolicy : MonoBehaviour
    {
        /// <summary>The swappable lagging-player rule (FR-22). v1 = <see cref="LeaderTrailRule"/>.</summary>
        public ILaggingPlayerRule Rule { get; set; }

        // --- tuning (GameConfig JSON, OQ-3; read once at boot like every GameConfig key) ---
        public float TrailSampleSpacing { get; private set; } = GameConfig.FallbackTrailSampleSpacing;
        public int   TrailLength { get; private set; } = GameConfig.FallbackTrailLength;
        public float CatchUpSpacing { get; private set; } = GameConfig.FallbackCatchUpSpacing;
        public float SlideCatchUpTimeoutSeconds { get; private set; } = GameConfig.FallbackSlideCatchUpTimeout;

        /// <summary>OQ-4(c): the recorded max separation (world units). Enforced by NOTHING in 5.5.</summary>
        public float MaxPlayerSeparation { get; private set; } = GameConfig.FallbackMaxPlayerSeparation;

        // Per-player trail: spots the player LEFT (oldest first, newest last), plus the anchor the next
        // sample is measured from. Kept for every Active player so any player can be a leader.
        readonly Dictionary<PlayerWrapper, List<Vector2>> _trails = new();
        readonly Dictionary<PlayerWrapper, Vector2> _anchors = new();

        // Separation breaches currently in progress (one log per breach START).
        readonly HashSet<string> _breaches = new();

        void Awake()
        {
            var cfg = SystemsRoot.Instance?.Config;
            if (cfg != null)
            {
                TrailSampleSpacing         = cfg.TrailSampleSpacing;
                TrailLength                = cfg.TrailLength;
                CatchUpSpacing             = cfg.CatchUpSpacing;
                SlideCatchUpTimeoutSeconds = cfg.SlideCatchUpTimeoutSeconds;
                MaxPlayerSeparation        = cfg.MaxPlayerSeparation;
            }
            Rule = new LeaderTrailRule(CatchUpSpacing);
            Debug.Log($"[EdgePolicy] config: trailSampleSpacing {TrailSampleSpacing}, trailLength {TrailLength}, " +
                      $"catchUpSpacing {CatchUpSpacing}, slideCatchUpTimeoutSeconds {SlideCatchUpTimeoutSeconds}, " +
                      $"maxPlayerSeparation {(MaxPlayerSeparation > 0f ? MaxPlayerSeparation.ToString() : "0 (no cap)")}{(cfg == null ? " (no GameConfig — fallbacks)" : "")}");

            var roster = PlayerRoster.TryGetInstance();
            if (roster != null) roster.PlayerLeft += Forget;

            // R5: Slide catch-up. SegmentRouter is added before this component (SystemsRoot.Create).
            _router = SegmentRouter.TryGetInstance();
            if (_router != null) _router.SlideRequested += OnSlideRequested;
        }

        void OnDestroy()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null) roster.PlayerLeft -= Forget;
            if (_router != null) _router.SlideRequested -= OnSlideRequested;
        }

        void Forget(PlayerWrapper w)
        {
            _trails.Remove(w);
            _anchors.Remove(w);
            _arrivalGroup.Remove(w);
        }

        // ─── read surface (Epic 6, OQ-4(c)) ─────────────────────────────────────────

        /// <summary>Mean <see cref="PlayerWrapper.EffectivePosition"/> of every registered player
        /// (Suspended and Dead included: playing characters). Zero when the roster is empty.</summary>
        public Vector2 GroupMidpoint
        {
            get
            {
                var roster = PlayerRoster.TryGetInstance();
                if (roster == null) return Vector2.zero;
                Vector2 sum = Vector2.zero;
                int n = 0;
                foreach (var w in roster.Wrappers)
                {
                    if (w == null) continue;
                    sum += w.EffectivePosition;
                    n++;
                }
                return n == 0 ? Vector2.zero : sum / n;
            }
        }

        /// <summary>True when two players are outside the separation box (<see cref="SeparationBox"/>, the same
        /// shape the walking limit uses; owner ruling 2026-12-25), beyond its small tolerance.</summary>
        public bool IsBeyondSeparation(PlayerWrapper a, PlayerWrapper b)
            => a != null && b != null && SeparationBox.IsBeyond(a.EffectivePosition, b.EffectivePosition);

        /// <summary>The player's trail (oldest first). Empty when unknown.</summary>
        public IReadOnlyList<Vector2> TrailOf(PlayerWrapper w)
            => w != null && _trails.TryGetValue(w, out var t) ? t : (IReadOnlyList<Vector2>)System.Array.Empty<Vector2>();

        // ─── placement (the ONE body write: the existing Relocate) ─────────────────

        /// <summary>
        /// Teleport a player and keep every tracker honest: <see cref="PlayerWrapper.Relocate"/> (the
        /// existing 5.4 body write), edge-tracking reset (DD-6: no real edge reported for the jump), and
        /// the player's own trail cleared (a jump breaks the walked path).
        /// </summary>
        public void Place(PlayerWrapper w, Vector2 position)
        {
            if (w == null) return;
            w.Relocate(position);
            SegmentManager.TryGetInstance()?.NotifyRelocated(w);
            ClearTrail(w);
        }

        /// <summary>
        /// R4 (OQ-5): place a player; a Dead one with a pending respawn has it TAKEN and COMPLETED at
        /// <paramref name="position"/> instead (the fresh wrapper is returned). Any other player is
        /// <see cref="Place"/>d. Returns the wrapper now standing there (null if a respawn aborted).
        /// </summary>
        public PlayerWrapper PlaceOrRespawn(PlayerWrapper w, Vector2 position, string where)
        {
            if (w == null) return null;
            var spawn = SystemsRoot.Instance?.Spawn;
            if (w.State == WrapperState.Dead && spawn != null && spawn.TryTakePendingRespawn(w, out int lives, out var device))
            {
                string slot = w.PlayerId;
                Debug.Log($"[EdgePolicy] {slot} pending respawn taken — completes at {where} {position}");
                var fresh = spawn.CompleteRespawnAt(w, lives, device, position);
                if (fresh != null) SegmentManager.TryGetInstance()?.NotifyRelocated(fresh);
                return fresh;
            }
            Place(w, position);
            return w;
        }

        // ─── respawn safety check (ruling D 2026-12-25, pulled forward from Story 7.1 on 2026-12-26) ─

        /// <summary>
        /// Check a respawn spot the normal rule already chose. If it is outside the separation box
        /// (<see cref="SeparationBox"/>) from any LIVING registered player (registered, not Dead; the
        /// dying player itself excluded), the player goes beside the living player nearest to where it
        /// died instead: on that player's recorded trail (known walkable, the catch-up spacing rule),
        /// or, while that trail is empty, an unused point of its arrival group. True = use
        /// <paramref name="spot"/>; <paramref name="note"/> is the one log line naming both spots.
        /// False = keep the chosen spot: solo, inside the box for everyone, or (warned) no walkable
        /// spot recorded beside that player. Pure math on positions; nothing is moved here.
        /// </summary>
        public bool TryRespawnFallback(PlayerWrapper dying, Vector2 deathPos, Vector2 chosen, out Vector2 spot, out string note)
        {
            spot = chosen;
            note = null;
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return false;
            var wrappers = roster.Wrappers;

            PlayerWrapper beyond = null;
            PlayerWrapper nearest = null;
            float nearestD = float.MaxValue;
            for (int i = 0; i < wrappers.Count; i++)
            {
                var w = wrappers[i];
                if (w == null || w == dying || w.State == WrapperState.Dead) continue;
                Vector2 p = w.EffectivePosition;
                if (beyond == null && SeparationBox.IsBeyond(chosen, p)) beyond = w;
                float d = Vector2.Distance(p, deathPos);
                if (d < nearestD) { nearestD = d; nearest = w; }
            }
            if (beyond == null || nearest == null) return false;   // solo, or inside the box for every living player

            string slot = dying != null ? dying.PlayerId : "(player)";
            string why = $"{slot} respawn spot {chosen} is outside the separation box ({SeparationBox.DescribeLimits()}) " +
                         $"from {beyond.PlayerId} ({SeparationBox.Describe(chosen, beyond.EffectivePosition)})";

            var taken = new List<Vector2>();
            for (int i = 0; i < wrappers.Count; i++)
            {
                var w = wrappers[i];
                if (w == null || w == dying || w == nearest || w.State == WrapperState.Dead) continue;
                taken.Add(w.EffectivePosition);
            }
            var trail = TrailOf(nearest);
            string where;
            if (Rule.TryTrailSpot(trail, nearest.EffectivePosition, taken, null, out spot, out int idx))
                where = $"{nearest.PlayerId} trail[{idx}]";
            else if (trail.Count == 0 && TryUnusedGroupPoint(nearest, taken, null, out spot))
                where = $"{nearest.PlayerId}'s arrival group (trail empty)";
            else
            {
                spot = chosen;
                Debug.LogWarning($"[SpawnManager] {why} — but no walkable spot is recorded beside {nearest.PlayerId} " +
                                 "(no usable trail sample or arrival point); respawning at the chosen spot");
                return false;
            }
            note = $"[SpawnManager] {why} — placed beside {nearest.PlayerId} at {where} {spot} instead (ruling D)";
            return true;
        }

        /// <summary>Clear a player's trail and re-anchor it at the current position.</summary>
        public void ClearTrail(PlayerWrapper w)
        {
            if (w == null) return;
            if (_trails.TryGetValue(w, out var t)) t.Clear();
            _anchors[w] = w.EffectivePosition;
        }

        // ─── who is carried, who leads (R3) ────────────────────────────────────────

        /// <summary>
        /// The players an edge that carries players carries, in landing order: P1 first, then slot
        /// order. Every REGISTERED player — Suspended included (R-DEAD-SUSPENDED). A player who left or
        /// is out of lives is deregistered, i.e. "dropped from the game", and is not here.
        /// R4 (OQ-5): a Dead player mid-respawn-timer IS carried; its pending respawn completes at its
        /// arrival point (<see cref="PlaceGroup"/> / the transporter's Scene arrival).
        /// </summary>
        public List<PlayerWrapper> CarrySet(PlayerRoster roster)
        {
            var list = new List<PlayerWrapper>();
            if (roster == null) return list;
            foreach (var w in roster.Wrappers)
                if (w != null) list.Add(w);
            list.Sort((a, b) => string.CompareOrdinal(a.PlayerId, b.PlayerId));
            return list;
        }

        /// <summary>The leader named in a transition's camera request: P1 if present, else the lowest
        /// slot (5.4's behaviour, now named here). Null for an empty list.</summary>
        public static PlayerWrapper CameraLeader(IReadOnlyList<PlayerWrapper> carried)
            => carried != null && carried.Count > 0 ? carried[0] : null;

        // ─── spawn-group landing (R3, DD-2 / OQ-2) ──────────────────────────────────

        // The group each player last arrived on and the point index it took: the empty-trail fallback
        // (R5) uses the group's unused points while the leader has not moved since arriving.
        readonly Dictionary<PlayerWrapper, List<Vector3>> _arrivalGroup = new();

        /// <summary>The spawn group a player last arrived on (null if none recorded).</summary>
        public IReadOnlyList<Vector3> ArrivalGroupOf(PlayerWrapper w)
            => w != null && _arrivalGroup.TryGetValue(w, out var g) ? g : null;

        /// <summary>
        /// Land <paramref name="carried"/> (landing order) on the spawn group of the marker
        /// <paramref name="markerId"/> (already resolved by the caller: a registered named id, or ""
        /// for the default). Slot order, compacted; extras beside the last point, loud. Returns the
        /// first point (the camera target), or false when the marker is not registered.
        /// </summary>
        public bool PlaceGroup(string markerId, IReadOnlyList<PlayerWrapper> carried, out Vector3 firstPoint)
        {
            firstPoint = default;
            var spawn = SystemsRoot.Instance?.Spawn;
            if (spawn == null || !spawn.TryGetGroup(markerId, out var points)) return false;
            firstPoint = points[0];
            if (carried == null || carried.Count == 0) return true;

            var positions = new List<Vector2>(carried.Count);
            int extras = Rule.AssignGroup(points, carried.Count, positions);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < carried.Count; i++)
            {
                var w = PlaceOrRespawn(carried[i], positions[i], $"group point {i}");
                if (w == null) continue;
                _arrivalGroup[w] = points;
                sb.Append(i == 0 ? "" : " ").Append(w.PlayerId).Append("→").Append(i < points.Count ? i.ToString() : $"extra{i - points.Count + 1}");
            }
            Debug.Log($"[EdgePolicy] group '{markerId}' ({points.Count} point(s)): {sb}");
            if (extras > 0)
                Debug.LogWarning($"[EdgePolicy] group '{markerId}' has {points.Count} point(s) for {carried.Count} players — " +
                                 $"{extras} extra(s) at the last point + (1,0)·k (author more child points on the marker).");
            return true;
        }

        // ─── trigger rule + catch-up (R5) ──────────────────────────────────────────

        /// <summary>
        /// Fired when a Slide's catch-up has finished (every lagging player placed, or walked in):
        /// (from, to, edge, leader). Epic 6 Story 6.3 pans on this — the camera consumes the seam
        /// rather than re-implementing MP logic (C-G). No subscriber in v1 (logged).
        /// </summary>
        public event System.Action<SegmentBounds, SegmentBounds, SegmentEdge, PlayerWrapper> SlideResolved;

        SegmentRouter _router;

        // One pending catch-up: place `who` near `leader` (trail, then fallbacks). Slide jobs share a
        // slide id and are restricted to the destination segment until the timeout.
        class CatchUpJob
        {
            public PlayerWrapper who;
            public PlayerWrapper leader;     // null = resolve to the nearest Active player each try
            public SegmentBounds inside;     // Slide destination (null = no restriction)
            public float started;
            public int slideId;              // 0 = not a slide (non-Active catch-up)
            public string reason;
        }
        readonly List<CatchUpJob> _jobs = new();

        // The slide currently resolving (OQ-1). 0 = none.
        int _slideId;
        int _nextSlideId = 1;
        SegmentBounds _slideFrom, _slideTo;
        SegmentEdge _slideEdge;
        PlayerWrapper _slideLeader;

        /// <summary>
        /// R-TRIGGER (narrowed, owner-ruled 2026-12-16): may this crossing trigger a non-Seamless edge?
        /// Only an ACTIVE player's crossing does. A Suspended or Dead body across an edge (e.g. shoved)
        /// triggers nothing and is caught up to the group (a Dead one's pending respawn completes at
        /// the catch-up spot). Called by <see cref="SegmentRouter"/> before its lock gate.
        /// </summary>
        public bool Admit(SegmentCrossing c, EdgeBehavior behavior)
        {
            var w = c.Player;
            if (w == null || w.State == WrapperState.Active) return true;
            string segId = c.Segment != null ? c.Segment.SegmentId : "?";
            Debug.Log($"[EdgePolicy] {w.PlayerId} not Active ({w.State}) — {behavior} on '{segId}' {c.Edge} ignored; catching up to the group");
            Enqueue(new CatchUpJob { who = w, leader = null, inside = null, started = Time.time, slideId = 0, reason = "not Active" });
            return false;
        }

        // OQ-1 (ruled as proposed): the FIRST Active crosser triggers the slide for everyone not already
        // in the destination. A crossing by a player who is still a pending laggard of the slide into the
        // same destination is that player walking in — it resolves their job and starts nothing new.
        void OnSlideRequested(SegmentBounds from, SegmentBounds to, SegmentEdge edge, PlayerWrapper player)
        {
            if (player == null) return;
            if (_slideId != 0 && to == _slideTo)
            {
                bool wasLaggard = _jobs.RemoveAll(j => j.slideId == _slideId && j.who == player) > 0;
                if (wasLaggard || player == _slideLeader)
                {
                    Debug.Log($"[EdgePolicy] {player.PlayerId} crossed into '{Id(to)}' during the current slide — no new slide (OQ-1)");
                    TryFinishSlide();
                    return;
                }
            }
            if (_slideId != 0)
            {
                Debug.Log($"[EdgePolicy] a new slide supersedes the unresolved one into '{Id(_slideTo)}'");
                _jobs.RemoveAll(j => j.slideId == _slideId);
            }

            _slideId = _nextSlideId++;
            _slideFrom = from; _slideTo = to; _slideEdge = edge; _slideLeader = player;

            var roster = PlayerRoster.TryGetInstance();
            var laggards = new List<string>();
            if (roster != null)
                foreach (var w in roster.Wrappers)
                {
                    if (w == null || w == player) continue;
                    if (to != null && to.Contains(w.EffectivePosition)) continue;   // already there
                    Enqueue(new CatchUpJob { who = w, leader = player, inside = to, started = Time.time, slideId = _slideId, reason = "slide" });
                    laggards.Add(w.PlayerId);
                }
            Debug.Log($"[EdgePolicy] slide '{Id(from)}'→'{Id(to)}' {edge} by {player.PlayerId} — catch-up: " +
                      (laggards.Count == 0 ? "none" : string.Join(", ", laggards)));
            TryFinishSlide();
        }

        void Enqueue(CatchUpJob job)
        {
            _jobs.RemoveAll(j => j.who == job.who);   // one job per player; the newest wins
            _jobs.Add(job);
        }

        void TryFinishSlide()
        {
            if (_slideId == 0) return;
            foreach (var j in _jobs) if (j.slideId == _slideId) return;
            Debug.Log($"[EdgePolicy] slide '{Id(_slideFrom)}'→'{Id(_slideTo)}' resolved (Epic 6 pans on SlideResolved)");
            var from = _slideFrom; var to = _slideTo; var edge = _slideEdge; var leader = _slideLeader;
            _slideId = 0; _slideFrom = null; _slideTo = null; _slideLeader = null;
            SlideResolved?.Invoke(from, to, edge, leader);
        }

        static string Id(SegmentBounds s) => s != null ? s.SegmentId : "(none)";

        // Run every pending catch-up: trail spot → unused points of the leader's arrival group (while
        // its trail is empty) → defer; a Slide job past the timeout drops the destination restriction
        // (OQ-3: the leader's trail sample even if outside the destination, loud).
        void ProcessJobs(IReadOnlyList<PlayerWrapper> wrappers)
        {
            if (_jobs.Count == 0 || LocationTransporter.InFlight) return;
            // A frozen world (pause menu open: wrappers Paused) places nobody; the jobs wait. Reads
            // WrapperState only — no pause code is touched (hard limit).
            foreach (var w in wrappers) if (w != null && w.State == WrapperState.Paused) return;
            var taken = new List<Vector2>();
            for (int k = _jobs.Count - 1; k >= 0; k--)
            {
                var j = _jobs[k];
                if (j.who == null) { _jobs.RemoveAt(k); continue; }                       // destroyed (respawned by its timer, left)
                if (j.inside != null && j.who.State == WrapperState.Active && j.inside.Contains(j.who.EffectivePosition))
                { _jobs.RemoveAt(k); Debug.Log($"[EdgePolicy] {j.who.PlayerId} walked into '{Id(j.inside)}' — no catch-up needed"); continue; }

                var leader = j.leader != null && j.leader.State == WrapperState.Active ? j.leader : NearestActive(j.who, wrappers);
                if (leader == null) continue;                                             // nobody to catch up to yet

                taken.Clear();
                foreach (var w in wrappers) if (w != null && w != j.who && w != leader) taken.Add(w.EffectivePosition);

                bool timedOut = j.slideId != 0 && Time.time - j.started > SlideCatchUpTimeoutSeconds;
                var inside = timedOut ? null : j.inside;
                var trail = TrailOf(leader);
                Vector2 spot;
                string where;
                if (Rule.TryTrailSpot(trail, leader.EffectivePosition, taken, inside, out spot, out int idx))
                    where = $"{leader.PlayerId} trail[{idx}]{(timedOut && j.inside != null ? " (timeout: outside the destination)" : "")}";
                else if (trail.Count == 0 && TryUnusedGroupPoint(leader, taken, inside, out spot))
                    where = $"{leader.PlayerId}'s arrival group (trail empty)";
                else continue;                                                            // defer (OQ-3)

                if (timedOut && j.inside != null)
                    Debug.LogWarning($"[EdgePolicy] slide catch-up for {j.who.PlayerId} timed out ({SlideCatchUpTimeoutSeconds}s) — placing outside '{Id(j.inside)}'");
                string who = j.who.PlayerId;
                PlaceOrRespawn(j.who, spot, where);
                Debug.Log($"[EdgePolicy] catch-up ({j.reason}) {who} → {where} {spot}");
                _jobs.RemoveAt(k);
            }
            TryFinishSlide();
        }

        PlayerWrapper NearestActive(PlayerWrapper from, IReadOnlyList<PlayerWrapper> wrappers)
        {
            PlayerWrapper best = null;
            float bestD = float.MaxValue;
            foreach (var w in wrappers)
            {
                if (w == null || w == from || w.State != WrapperState.Active) continue;
                float d = Vector2.Distance(w.EffectivePosition, from.EffectivePosition);
                if (d < bestD) { bestD = d; best = w; }
            }
            return best;
        }

        bool TryUnusedGroupPoint(PlayerWrapper leader, List<Vector2> taken, SegmentBounds inside, out Vector2 spot)
        {
            spot = default;
            var group = ArrivalGroupOf(leader);
            if (group == null) return false;
            Vector2 lp = leader.EffectivePosition;
            foreach (var p3 in group)
            {
                Vector2 p = p3;
                if (Vector2.Distance(p, lp) < CatchUpSpacing) continue;
                if (inside != null && !inside.Contains(p)) continue;
                bool clash = false;
                foreach (var t in taken) if (Vector2.Distance(p, t) < CatchUpSpacing) { clash = true; break; }
                if (clash) continue;
                spot = p;
                return true;
            }
            return false;
        }

        // ─── per-frame trackers ─────────────────────────────────────────────────────

        void LateUpdate()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return;
            var wrappers = roster.Wrappers;

            ProcessJobs(wrappers);

            // Trails: Active players only (a Suspended/Dead body that gets shoved is not "walking").
            for (int i = 0; i < wrappers.Count; i++)
            {
                var w = wrappers[i];
                if (w == null || w.State != WrapperState.Active) continue;
                Vector2 cur = w.EffectivePosition;
                if (!_anchors.TryGetValue(w, out var anchor)) { _anchors[w] = cur; continue; }
                if (Vector2.Distance(cur, anchor) < TrailSampleSpacing) continue;
                if (!_trails.TryGetValue(w, out var trail)) { trail = new List<Vector2>(TrailLength + 1); _trails[w] = trail; }
                trail.Add(anchor);                              // the spot the player just LEFT
                if (trail.Count > TrailLength) trail.RemoveAt(0);
                _anchors[w] = cur;
            }

            // Separation: from Epic 6 Story 6.5 the walking limit is IT.CameraSystem.SeparationLimit (one
            // shared check at the movement sites). This only notes a gap opened by a PLACEMENT (join,
            // respawn, landing), which the step limit cannot prevent. One log per breach start; nothing moved.
            for (int i = 0; i < wrappers.Count; i++)
            for (int j = i + 1; j < wrappers.Count; j++)
            {
                var a = wrappers[i];
                var b = wrappers[j];
                if (a == null || b == null) continue;
                string key = string.CompareOrdinal(a.PlayerId, b.PlayerId) < 0 ? a.PlayerId + "|" + b.PlayerId : b.PlayerId + "|" + a.PlayerId;
                if (SeparationBox.IsBeyond(a.EffectivePosition, b.EffectivePosition))
                {
                    if (_breaches.Add(key))
                        Debug.Log($"[EdgePolicy] separation box {SeparationBox.DescribeLimits()} exceeded ({a.PlayerId}–{b.PlayerId}: " +
                                  $"{SeparationBox.Describe(a.EffectivePosition, b.EffectivePosition)}) by a placement — walking further apart is held by the separation limit");
                }
                else _breaches.Remove(key);
            }
        }
    }
}
