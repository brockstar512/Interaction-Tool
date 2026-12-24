using System;
using UnityEngine;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>How a slide pan accelerates (Story 6.3 AC: configurable ease type).</summary>
    public enum PanEase { Linear, EaseIn, EaseOut, EaseInOut }

    /// <summary>
    /// Story 6.3: a behavior that pans when a Slide edge into or out of its segment is crossed. The
    /// controller asks the behavior (never the mode), so the controller stays free of mode checks (S-2).
    /// </summary>
    public interface IPansOnSlide
    {
        void GetPan(CameraModeSettings settings, out float seconds, out PanEase ease);
    }

    /// <summary>Story 6.3 (mode 9) settings: the pan to a neighbour (OQ-10 ruled: 0.5 s, ease in-out).</summary>
    [Serializable]
    public sealed class SlideSettings : CameraModeSettings
    {
        [Tooltip("Seconds of game time the pan to the neighbouring segment takes.")]
        public float panSeconds = SegmentSlideCamera.DefaultPanSeconds;
        [Tooltip("How the pan accelerates.")]
        public PanEase ease = PanEase.EaseInOut;
    }

    /// <summary>
    /// Story 6.3, mode 9 (Segment slide, LttP): fixed on the segment while inside it; when a Slide edge
    /// into or out of a Slide-mode segment is crossed, the controller pans to the neighbour over the
    /// segment's pan time with its ease (DD-6). The pan starts at the crossing and players keep control
    /// (OQ-9 ruled; the freeze-during-pan alternative is owed to the roadmap's "momentum stopped" time
    /// control). The other players come along through Story 5.5's edge policy, which the camera only
    /// reads (SlideResolved); it does not re-implement it.
    /// </summary>
    [CameraBehavior(CameraMode.SegmentSlide, typeof(SlideSettings))]
    public sealed class SegmentSlideCamera : ICameraBehavior, IPansOnSlide
    {
        public const float DefaultPanSeconds = 0.5f;

        public void GetPan(CameraModeSettings settings, out float seconds, out PanEase ease)
        {
            var s = settings as SlideSettings;
            seconds = s != null ? Mathf.Max(0f, s.panSeconds) : DefaultPanSeconds;
            ease = s != null ? s.ease : PanEase.EaseInOut;
        }

        public void Enter(in CameraContext ctx) { }

        public Vector2 Target(in CameraContext ctx) => ctx.SegmentCentre;

        /// <summary>The eased fraction for a pan at linear progress <paramref name="k"/> (0..1).</summary>
        public static float Evaluate(PanEase ease, float k)
        {
            k = Mathf.Clamp01(k);
            switch (ease)
            {
                case PanEase.EaseIn: return k * k;
                case PanEase.EaseOut: return 1f - (1f - k) * (1f - k);
                case PanEase.EaseInOut: return k * k * (3f - 2f * k);
                default: return k;
            }
        }
    }
}
