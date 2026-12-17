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

        /// <summary>Clear a player's trail and re-anchor it at the current position.</summary>
        public void ClearTrail(PlayerWrapper w)
        {
            if (w == null) return;
            if (_trails.TryGetValue(w, out var t)) t.Clear();
            _anchors[w] = w.EffectivePosition;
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
