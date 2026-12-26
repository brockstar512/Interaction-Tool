using System;
using System.Collections.Generic;
using UnityEngine;
using IT.Boot;
using IT.Core.Config;
using IT.Player.Control;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>
    /// Epic 6 Story 6.5 (multiplayer rules MP-1 / MP-14 ruled 2026-12-24, R0 DD-13..DD-16): plug-in point 1,
    /// WHO THE CAMERA FOLLOWS. Shared priority ships <see cref="MidpointFraming"/>; Player 1 priority's
    /// leader framing is Story 7.5's.
    /// </summary>
    public interface IFramingTarget
    {
        /// <summary>False when there is nobody to frame (empty roster): the camera holds.
        /// <paramref name="positionOf"/> says which position of each player to use: the camera asks once
        /// with the physics position (<see cref="GroupRules.BodyPosition"/>, to pick the segment, so it
        /// agrees with segment membership and the edge policy) and once with the drawn position
        /// (<see cref="GroupRules.DrawnPosition"/>, to frame, so the view moves with what is on screen).</summary>
        bool TryGetTarget(IReadOnlyList<PlayerWrapper> players, Func<PlayerWrapper, Vector2> positionOf, out Vector2 point);
    }

    /// <summary>
    /// Plug-in point 2, HOW PLAYERS ARE KEPT TOGETHER: one shared check that every movement site calls
    /// with its intended step (OQ-13 ruled: one check, five call sites). Shared priority ships
    /// <see cref="SeparationLimit"/>. Story 7.5 adds Player 1 priority's dragged / tailing, and the extra
    /// per-player step for players who are not walking (they never reach a movement site); this
    /// interface may gain a second method then.
    /// </summary>
    public interface IGroupConstraint
    {
        /// <summary>The step the mover may take this physics step. Never writes a position.</summary>
        Vector2 AdjustStep(PlayerWrapper mover, Vector2 step);
    }

    /// <summary>Shared priority framing (DD-9): the mean position of every REGISTERED player.
    /// Suspended players and dead players with lives left are registered, so they count; a player out of
    /// lives is deregistered, so does not, even when its body is kept (OQ-14 ruled).</summary>
    public sealed class MidpointFraming : IFramingTarget
    {
        public bool TryGetTarget(IReadOnlyList<PlayerWrapper> players, Func<PlayerWrapper, Vector2> positionOf, out Vector2 point)
        {
            point = default;
            if (players == null || positionOf == null) return false;
            Vector2 sum = Vector2.zero;
            int n = 0;
            for (int i = 0; i < players.Count; i++)
            {
                var w = players[i];
                if (w == null) continue;
                sum += positionOf(w);
                n++;
            }
            if (n == 0) return false;
            point = sum / n;
            return true;
        }
    }

    /// <summary>
    /// Shared priority keeping-together (DD-10, OQ-13 / OQ-14 / OQ-15 ruled; shape re-ruled 2026-12-25): a
    /// step that would take the mover outside the separation BOX around any other registered player
    /// (<see cref="SeparationBox"/>: the view less 1 unit each side, capped by <c>maxPlayerSeparation</c>,
    /// each axis on its own) is cut back on that axis only, so the mover slides straight along the box's
    /// side and can always step back towards the group. Nothing is pushed or pulled: it only shortens the
    /// mover's own step (shared priority only). If a placement (a join, a respawn, a landing) already left
    /// two players further apart on an axis, steps that do not widen that axis are allowed. Pure math on
    /// positions: no Physics2D, no Rigidbody behaviour.
    /// </summary>
    public sealed class SeparationLimit : IGroupConstraint
    {
        const float ReleaseMargin = 0.25f;   // back this far inside the box on both axes = a new breach logs again
        readonly HashSet<string> _holding = new HashSet<string>();   // one log per breach

        public Vector2 AdjustStep(PlayerWrapper mover, Vector2 step)
        {
            if (mover == null || step == Vector2.zero) return step;
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return step;
            var others = roster.Wrappers;
            if (others.Count < 2) return step;

            Vector2 limits = SeparationBox.Limits;
            Vector2 pos = mover.EffectivePosition;
            Vector2 s = step;
            for (int pass = 0; pass < 2; pass++)            // two passes settle up to four players
            {
                for (int i = 0; i < others.Count; i++)
                {
                    var other = others[i];
                    if (other == null || other == mover) continue;
                    Vector2 o = other.EffectivePosition;
                    Vector2 now = pos - o;
                    bool cutX = CutAxis(now.x, ref s.x, limits.x);
                    bool cutY = CutAxis(now.y, ref s.y, limits.y);
                    string key = mover.PlayerId + "|" + other.PlayerId;
                    if (cutX || cutY)
                    {
                        if (_holding.Add(key))
                            Debug.Log($"[Camera] separation limit holds {mover.PlayerId} at " +
                                      $"{SeparationBox.Describe(pos + s, o)} from {other.PlayerId} (box {SeparationBox.DescribeLimits()})");
                    }
                    else
                    {
                        Vector2 next = pos + s - o;
                        if (Mathf.Abs(next.x) < limits.x - ReleaseMargin && Mathf.Abs(next.y) < limits.y - ReleaseMargin)
                            _holding.Remove(key);
                    }
                }
            }
            return s;
        }

        // One axis: the gap may not grow past max(limit, the gap now). Cuts the step on this axis only.
        static bool CutAxis(float gapNow, ref float step, float limit)
        {
            float allowed = Mathf.Max(limit, Mathf.Abs(gapNow));
            float next = gapNow + step;
            if (Mathf.Abs(next) <= allowed) return false;
            step = Mathf.Sign(next) * allowed - gapNow;     // back onto the side of the box
            return true;
        }
    }

    /// <summary>
    /// The two plug-in points, chosen ONCE at boot from <c>game-settings.json</c> <c>multiplayerPriority</c>
    /// (MP-1). The controller, the behaviors and the movement sites never read the setting (S-11).
    /// </summary>
    public static class GroupRules
    {
        public static IFramingTarget Framing { get; private set; } = new MidpointFraming();
        public static IGroupConstraint Constraint { get; private set; }

        /// <summary>Called by CameraController.Awake (SystemsRoot.Create, both boot paths).</summary>
        public static void Configure(GameConfig config)
        {
            var priority = config != null ? config.MultiplayerPriority : MultiplayerPriority.Shared;
            float max = config != null ? config.MaxPlayerSeparation : GameConfig.FallbackMaxPlayerSeparation;
            SeparationBox.SetCap(max);   // the box is the cap until the camera binds and fits it to the view
            if (priority == MultiplayerPriority.Player1)
                Debug.LogWarning("[Camera] multiplayerPriority 'Player1' is not built yet (Story 7.5) — using Shared");
            // Epic 6 ships the shared implementations only (MP-14); Story 7.5 adds Player 1's here.
            Framing = new MidpointFraming();
            Constraint = new SeparationLimit();
            Debug.Log($"[Camera] multiplayerPriority {priority} — framing: group midpoint; keeping together: separation box " +
                      $"(the view less {SeparationBox.ViewMargin:0.#} each side, capped at {max:0.#} on each axis)");
        }

        // ── the two positions of a player (camera jitter fix, owner-authorized 2026-12-25) ──────────

        /// <summary>
        /// The physics position (<see cref="PlayerWrapper.EffectivePosition"/>): what segment membership,
        /// the edge policy and the separation limit use. It changes only on physics steps (50 a second).
        /// </summary>
        public static Vector2 BodyPosition(PlayerWrapper w) => w.EffectivePosition;

        /// <summary>Further than this from the body, the drawn position is a teleport the transform has
        /// not caught up with yet (an eject sets only the body), so the body is used instead.</summary>
        public const float DrawnCatchUpLimit = 1f;

        /// <summary>
        /// Where the player is DRAWN this frame, for framing only. The player's Rigidbody2D interpolates,
        /// so its transform moves every rendered frame while the body moves only on physics steps; a
        /// camera following the body in LateUpdate steps at 50 Hz against a sprite drawn smoothly, which
        /// reads as the player jittering while the camera moves (sitting 2026-12-25, finding 1).
        /// While driving: the vehicle's body. TestVehicle does not interpolate, so its body is exactly
        /// where it is drawn (if a vehicle ever interpolates, this needs the vehicle's transform).
        /// Never used for membership, the edge policy or the separation limit.
        /// </summary>
        public static Vector2 DrawnPosition(PlayerWrapper w)
        {
            Vector2 body = w.EffectivePosition;
            if (w.IsPossessingVehicle) return body;
            Vector2 drawn = w.transform.position;
            return (drawn - body).sqrMagnitude <= DrawnCatchUpLimit * DrawnCatchUpLimit ? drawn : body;
        }

        /// <summary>The one call every movement site makes (OQ-13). No constraint configured = unchanged.</summary>
        public static Vector2 AdjustStep(PlayerWrapper mover, Vector2 step)
            => Constraint != null && mover != null ? Constraint.AdjustStep(mover, step) : step;

        /// <summary>Convenience for sites that hold a component on the player, not the wrapper.</summary>
        public static Vector2 AdjustStep(Component onPlayer, Vector2 step)
            => onPlayer != null && onPlayer.TryGetComponent<PlayerWrapper>(out var w) ? AdjustStep(w, step) : step;
    }
}
