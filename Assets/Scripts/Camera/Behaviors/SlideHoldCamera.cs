using System;
using System.Collections.Generic;
using UnityEngine;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>Story 6.6 (mode 11) settings: the pan into the segment (same defaults as Segment slide).</summary>
    [Serializable]
    public sealed class SlideHoldSettings : CameraModeSettings
    {
        [Tooltip("Seconds of game time the pan into this segment takes on a Slide edge (a Seamless crossing uses 0.3 s).")]
        public float panSeconds = SegmentSlideCamera.DefaultPanSeconds;
        [Tooltip("How the pan accelerates.")]
        public PanEase ease = PanEase.EaseInOut;
    }

    /// <summary>
    /// Story 6.6, mode 11 (Slide-hold; owner rulings SH-1..SH-12, 2026-12-26): "a slide that just stops where
    /// it lands, without the second adjusting move".
    /// - On a crossing into the segment, the landing on the crossing axis is the segment's NEAR edge (the
    ///   view's trailing edge on the boundary), or its centre on that axis when the segment is not larger
    ///   than the view (SH-3). The other axis is exactly where the view was, so the controller's two-phase
    ///   crossing never starts its settle. Then the view holds still until the camera picks another segment.
    /// - Space outside the segment on the held axis is allowed and logged (SH-2); a misaligned neighbour, a
    ///   Seamless edge into it, or a segment larger than the view warn when the camera binds.
    /// - Arriving by a relocate (Transport, Scene edge, door) or at the first bind: the group, kept inside
    ///   the segment, then hold (SH-7). A crossing that would leave the group (inside this segment) out of
    ///   the landed view, such as a respawn from another segment, uses that same framing instead (SH-8).
    /// - Leaving it follows the destination's rules; a Slide edge out uses this segment's pan (SH-12).
    /// </summary>
    [CameraBehavior(CameraMode.SlideHold, typeof(SlideHoldSettings))]
    public sealed class SlideHoldCamera : ICameraBehavior, IPansOnSlide, ICheckSegments
    {
        const float LargerThanViewTolerance = 0.5f;   // world units: an 18-wide screen in a 17.8 view does not warn
        const float LineUpTolerance = 0.05f;
        const float ShowsTolerance = 0.01f;

        Vector2 _hold;

        public void GetPan(CameraModeSettings settings, out float seconds, out PanEase ease)
        {
            var s = settings as SlideHoldSettings;
            seconds = s != null ? Mathf.Max(0f, s.panSeconds) : SegmentSlideCamera.DefaultPanSeconds;
            ease = s != null ? s.ease : PanEase.EaseInOut;
        }

        public void Enter(in CameraContext ctx)
        {
            string id = ctx.Segment != null ? ctx.Segment.SegmentId : "?";
            Bounds b = ctx.SegmentWorld;
            Vector2 half = ctx.HalfView;

            if (!ctx.HasPrevious)
            {
                _hold = ctx.Clamp(ctx.Follow);
                Debug.Log($"[Camera] slide-hold '{id}': arrived — framed on the group ({_hold.x:0.0#}, {_hold.y:0.0#})");
                return;
            }

            Bounds a = ctx.PreviousSegmentWorld;
            bool alongX = Crossing.AlongX(a, b);
            float dir = alongX ? Mathf.Sign(b.center.x - a.center.x) : Mathf.Sign(b.center.y - a.center.y);
            if (dir == 0f) dir = alongX ? Mathf.Sign(b.center.x - ctx.Shown.x) : Mathf.Sign(b.center.y - ctx.Shown.y);

            float main = alongX ? Land(b.min.x, b.max.x, half.x, dir) : Land(b.min.y, b.max.y, half.y, dir);
            Vector2 land = alongX ? new Vector2(main, ctx.Shown.y) : new Vector2(ctx.Shown.x, main);

            // SH-8: the group is in this segment but would not be in the landed view (a respawn from another
            // segment, a placement far from the crossed edge): frame the group instead. A Slide crossing whose
            // laggard is still behind the edge has its group point outside this segment, so it lands normally.
            if (Inside(b, ctx.Follow) && !InView(land, half, ctx.Follow))
            {
                _hold = ctx.Clamp(ctx.Follow);
                Debug.Log($"[Camera] slide-hold '{id}': the group would be out of the landed view — framed on the group " +
                          $"({_hold.x:0.0#}, {_hold.y:0.0#}) instead");
                return;
            }

            _hold = land;
            Debug.Log($"[Camera] slide-hold '{id}': landed along {(alongX ? "x" : "y")} at ({land.x:0.0#}, {land.y:0.0#}); " +
                      $"{(alongX ? "y" : "x")} held{Shows(alongX, land, half, b)}");
        }

        public Vector2 Target(in CameraContext ctx) => _hold;

        // The near edge going `dir` (+1 right/up, -1 left/down); the centre when the view is not smaller.
        static float Land(float min, float max, float half, float dir)
        {
            if (max - min <= 2f * half) return (min + max) * 0.5f;
            return dir >= 0f ? min + half : max - half;
        }

        static bool Inside(Bounds b, Vector2 p)
            => p.x >= b.min.x && p.x <= b.max.x && p.y >= b.min.y && p.y <= b.max.y;

        static bool InView(Vector2 centre, Vector2 half, Vector2 p)
            => Mathf.Abs(p.x - centre.x) <= half.x && Mathf.Abs(p.y - centre.y) <= half.y;

        // " — shows 3.0 below the segment" when the held axis shows space past the segment, else "".
        static string Shows(bool alongX, Vector2 land, Vector2 half, Bounds b)
        {
            float c = alongX ? land.y : land.x, h = alongX ? half.y : half.x;
            float lo = alongX ? b.min.y : b.min.x, hi = alongX ? b.max.y : b.max.x;
            var parts = new List<string>(2);
            if (lo - (c - h) > ShowsTolerance) parts.Add($"{lo - (c - h):0.0#} {(alongX ? "below" : "left of")}");
            if ((c + h) - hi > ShowsTolerance) parts.Add($"{(c + h) - hi:0.0#} {(alongX ? "above" : "right of")}");
            return parts.Count == 0 ? "" : $" — shows {string.Join(" and ", parts)} the segment";
        }

        // ── authoring checks, once per bind (SH-2, SH-5, SH-6) ──────────────────────────────────────

        public void CheckSegment(SegmentBounds segment, IReadOnlyList<SegmentBounds> all, Vector2 halfView)
        {
            if (segment == null) return;
            Bounds a = segment.WorldBounds;
            string id = segment.SegmentId;

            if (a.size.x > 2f * halfView.x + LargerThanViewTolerance || a.size.y > 2f * halfView.y + LargerThanViewTolerance)
                Debug.LogWarning($"[Camera] slide-hold '{id}' is larger than the view ({a.size.x:0.#} × {a.size.y:0.#} against " +
                                 $"{2f * halfView.x:0.#} × {2f * halfView.y:0.#}) — the view holds, so a player can walk out of view", segment);

            var cfg = segment.GetComponent<SegmentConfig>();
            if (cfg == null || all == null) return;
            foreach (SegmentEdge edge in new[] { SegmentEdge.Left, SegmentEdge.Right, SegmentEdge.Top, SegmentEdge.Bottom })
            {
                var ec = cfg.GetEdgeConfig(edge);
                var behavior = ec.HasValue ? ec.Value.behavior : EdgeBehavior.Seamless;
                if (behavior != EdgeBehavior.Slide && behavior != EdgeBehavior.Seamless) continue;
                bool vertical = edge == SegmentEdge.Left || edge == SegmentEdge.Right;
                for (int i = 0; i < all.Count; i++)
                {
                    var other = all[i];
                    if (other == null || other == segment || !Beyond(a, other.WorldBounds, edge)) continue;
                    Bounds o = other.WorldBounds;
                    if (behavior == EdgeBehavior.Seamless)
                    {
                        Debug.LogWarning($"[Camera] slide-hold '{id}' {edge} is a Seamless edge to '{other.SegmentId}' — use Slide: two " +
                                         "players straddling a Seamless edge can leave one off-screen (SH-6)", segment);
                        continue;
                    }
                    float aLo = vertical ? a.min.y : a.min.x, aHi = vertical ? a.max.y : a.max.x;
                    float oLo = vertical ? o.min.y : o.min.x, oHi = vertical ? o.max.y : o.max.x;
                    if (Mathf.Abs(aLo - oLo) > LineUpTolerance || Mathf.Abs(aHi - oHi) > LineUpTolerance)
                        Debug.LogWarning($"[Camera] slide-hold '{id}' {edge} → '{other.SegmentId}': the screens do not line up " +
                                         $"({(vertical ? "y" : "x")} {aLo:0.#}..{aHi:0.#} against {oLo:0.#}..{oHi:0.#}) — a held view " +
                                         "will show space outside one of them (SH-2)", segment);
                }
            }
        }

        // `o` lies directly beyond `edge` of `a` (touching or overlapping that edge, sharing some length).
        static bool Beyond(Bounds a, Bounds o, SegmentEdge edge)
        {
            const float eps = 0.01f;
            bool across = edge switch
            {
                SegmentEdge.Right => o.min.x <= a.max.x + eps && o.max.x > a.max.x + eps,
                SegmentEdge.Left  => o.max.x >= a.min.x - eps && o.min.x < a.min.x - eps,
                SegmentEdge.Top   => o.min.y <= a.max.y + eps && o.max.y > a.max.y + eps,
                _                 => o.max.y >= a.min.y - eps && o.min.y < a.min.y - eps,
            };
            if (!across) return false;
            bool vertical = edge == SegmentEdge.Left || edge == SegmentEdge.Right;
            float s0 = Mathf.Max(vertical ? a.min.y : a.min.x, vertical ? o.min.y : o.min.x);
            float s1 = Mathf.Min(vertical ? a.max.y : a.max.x, vertical ? o.max.y : o.max.x);
            return s1 - s0 > eps;
        }
    }
}
