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
                      $"maxPlayerSeparation {MaxPlayerSeparation}{(cfg == null ? " (no GameConfig — fallbacks)" : "")}");

            var roster = PlayerRoster.TryGetInstance();
            if (roster != null) roster.PlayerLeft += Forget;
        }

        void OnDestroy()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster != null) roster.PlayerLeft -= Forget;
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

        /// <summary>True when two players are further apart than <see cref="MaxPlayerSeparation"/>.</summary>
        public bool IsBeyondSeparation(PlayerWrapper a, PlayerWrapper b)
            => a != null && b != null && Vector2.Distance(a.EffectivePosition, b.EffectivePosition) > MaxPlayerSeparation;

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

        // ─── per-frame trackers ─────────────────────────────────────────────────────

        void LateUpdate()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return;
            var wrappers = roster.Wrappers;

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

            // Separation: RECORDED only (OQ-4(c)). One log per breach start; nothing is moved.
            for (int i = 0; i < wrappers.Count; i++)
            for (int j = i + 1; j < wrappers.Count; j++)
            {
                var a = wrappers[i];
                var b = wrappers[j];
                if (a == null || b == null) continue;
                string key = string.CompareOrdinal(a.PlayerId, b.PlayerId) < 0 ? a.PlayerId + "|" + b.PlayerId : b.PlayerId + "|" + a.PlayerId;
                float d = Vector2.Distance(a.EffectivePosition, b.EffectivePosition);
                if (d > MaxPlayerSeparation)
                {
                    if (_breaches.Add(key))
                        Debug.Log($"[EdgePolicy] separation {MaxPlayerSeparation} exceeded ({a.PlayerId}–{b.PlayerId} = {d:0.0}) — recorded, not enforced (Epic 6)");
                }
                else _breaches.Remove(key);
            }
        }
    }
}
