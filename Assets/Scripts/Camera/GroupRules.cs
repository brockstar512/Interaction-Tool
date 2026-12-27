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
    /// (<see cref="SeparationBox"/>: the view less 1 unit each side, with an optional <c>maxPlayerSeparation</c> cap,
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
    /// Players block each other, they do not push (owner ruling 2026-12-26, players-block-plan.md). Before a
    /// mover steps, its own box is cast along the step against every other registered player's moving body
    /// (its own body on foot, its vehicle while driving; Active or not, so a Suspended or Dead body is a
    /// wall), one axis at a time, and that axis is shortened to the hit less <see cref="Skin"/>: a player
    /// blocked across keeps its up/down step and slides along the other, as along a wall. A step out of an
    /// existing overlap (a cast that starts inside the other) is always allowed; a step further in is not.
    /// A query only (<c>Physics2D.BoxCast</c>, triggers ignored): no body type, mass, constraint or solver
    /// setting is touched (the 2026-12-16 roadmap line stands). Walls, blocks and everything that is not a
    /// player stay with the physics engine as before.
    /// </summary>
    public static class PlayerBlocking
    {
        /// <summary>The gap left between blocked players, in world units (PB-4: under one pixel at 64 px per unit).</summary>
        public const float Skin = 0.01f;

        /// <summary>Back this much further apart than when blocked = a new contact logs again.</summary>
        const float ReleaseGap = 0.25f;

        static readonly RaycastHit2D[] Hits = new RaycastHit2D[16];
        static readonly List<Rigidbody2D> Blockers = new List<Rigidbody2D>(4);
        static readonly List<PlayerWrapper> BlockerOwners = new List<PlayerWrapper>(4);
        static readonly Dictionary<string, float> Contacts = new Dictionary<string, float>();   // "P1|P2" → distance when blocked
        static ContactFilter2D _filter;
        static bool _filterReady;

        public static Vector2 Cut(PlayerWrapper mover, Vector2 step)
        {
            if (mover == null || step == Vector2.zero) return step;
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null || roster.Wrappers.Count < 2) return step;

            var body = mover.MovingBody;
            if (body == null || !body.TryGetComponent<BoxCollider2D>(out var box)) return step;

            Blockers.Clear();
            BlockerOwners.Clear();
            var all = roster.Wrappers;
            for (int i = 0; i < all.Count; i++)
            {
                var w = all[i];
                if (w == null || w == mover) continue;
                var b = w.MovingBody;
                if (b == null || b == body) continue;
                Blockers.Add(b);
                BlockerOwners.Add(w);
            }
            if (Blockers.Count == 0) { ReleaseContacts(mover, body); return step; }

            if (!_filterReady)
            {
                _filter = new ContactFilter2D { useTriggers = false };
                _filter.NoFilter();
                _filter.useTriggers = false;
                _filterReady = true;
            }

            // The box where the physics body is (not the interpolated transform). Rotation is frozen on
            // players and vehicles, so the world box is the collider's size and offset scaled.
            Vector3 scale = box.transform.lossyScale;
            Vector2 size = new Vector2(Mathf.Abs(box.size.x * scale.x), Mathf.Abs(box.size.y * scale.y));
            Vector2 centre = body.position
                             + (Vector2)(box.transform.position - body.transform.position)
                             + new Vector2(box.offset.x * scale.x, box.offset.y * scale.y);

            Vector2 s = step;
            if (s.x != 0f)
            {
                s.x = CutAxis(mover, centre, size, new Vector2(s.x, 0f), "across");
                centre.x += s.x;
            }
            if (s.y != 0f)
                s.y = CutAxis(mover, centre, size, new Vector2(0f, s.y), "up/down");

            ReleaseContacts(mover, body);
            return s;
        }

        // One axis: the signed step allowed on it.
        static float CutAxis(PlayerWrapper mover, Vector2 centre, Vector2 size, Vector2 axisStep, string axisName)
        {
            float want = axisStep.magnitude;
            Vector2 dir = axisStep / want;
            float allowed = want;
            int n = Physics2D.BoxCast(centre, size, 0f, dir, _filter, Hits, want + Skin);
            for (int i = 0; i < n; i++)
            {
                var rb = Hits[i].rigidbody;
                if (rb == null) continue;
                int k = Blockers.IndexOf(rb);
                if (k < 0) continue;                                     // not another player
                float here;
                if (Hits[i].distance <= 0f)
                {
                    // Already overlapping at the start: moving the centres apart is allowed, further in is not.
                    if (Vector2.Dot(dir, centre - rb.position) > 0f) continue;
                    here = 0f;
                }
                else
                {
                    here = Mathf.Max(0f, Hits[i].distance - Skin);
                }
                if (here < allowed)
                {
                    allowed = here;
                    Note(mover, BlockerOwners[k], rb, axisName);
                }
            }
            float signed = axisStep.x != 0f ? Mathf.Sign(axisStep.x) : Mathf.Sign(axisStep.y);
            return signed * allowed;
        }

        static void Note(PlayerWrapper mover, PlayerWrapper other, Rigidbody2D otherBody, string axisName)
        {
            string key = mover.PlayerId + "|" + other.PlayerId;
            if (Contacts.ContainsKey(key)) return;
            var mb = mover.MovingBody;
            Contacts[key] = mb != null ? Vector2.Distance(mb.position, otherBody.position) : 0f;
            Debug.Log($"[Block] {mover.PlayerId} blocked by {other.PlayerId} ({axisName})");
        }

        // Forget a contact once the pair is ReleaseGap further apart than when it was blocked.
        static void ReleaseContacts(PlayerWrapper mover, Rigidbody2D body)
        {
            if (Contacts.Count == 0) return;
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return;
            var all = roster.Wrappers;
            for (int i = 0; i < all.Count; i++)
            {
                var w = all[i];
                if (w == null || w == mover) continue;
                string key = mover.PlayerId + "|" + w.PlayerId;
                if (!Contacts.TryGetValue(key, out float d0)) continue;
                var b = w.MovingBody;
                if (b == null || Vector2.Distance(body.position, b.position) > d0 + ReleaseGap)
                    Contacts.Remove(key);
            }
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
            SeparationBox.SetCap(max);   // 0 = no cap; the camera fits the box to the view at bind and on every resize
            if (priority == MultiplayerPriority.Player1)
                Debug.LogWarning("[Camera] multiplayerPriority 'Player1' is not built yet (Story 7.5) — using Shared");
            // Epic 6 ships the shared implementations only (MP-14); Story 7.5 adds Player 1's here.
            Framing = new MidpointFraming();
            Constraint = new SeparationLimit();
            Debug.Log($"[Camera] multiplayerPriority {priority} — framing: group midpoint; keeping together: separation box " +
                      $"(the view less {SeparationBox.ViewMargin:0.#} each side, {SeparationBox.DescribeCap()})");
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

        /// <summary>
        /// The one call every movement site makes (OQ-13): on foot (<c>PlayerStateBase.Move</c>),
        /// <c>PlayerMover</c>, On-Fire, Pull and the driven vehicle. First the group constraint (the separation
        /// box; none configured = unchanged), then players block each other (<see cref="PlayerBlocking"/>,
        /// owner 2026-12-26). Both only shorten the step; neither writes a position.
        /// </summary>
        public static Vector2 AdjustStep(PlayerWrapper mover, Vector2 step)
        {
            if (mover == null) return step;
            if (Constraint != null) step = Constraint.AdjustStep(mover, step);
            return PlayerBlocking.Cut(mover, step);
        }

        /// <summary>Convenience for sites that hold a component on the player, not the wrapper.</summary>
        public static Vector2 AdjustStep(Component onPlayer, Vector2 step)
            => onPlayer != null && onPlayer.TryGetComponent<PlayerWrapper>(out var w) ? AdjustStep(w, step) : step;
    }
}
