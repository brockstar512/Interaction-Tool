using System;
using UnityEngine;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>Story 6.2 (mode 3) settings: the box the followed point may move in without moving the camera.</summary>
    [Serializable]
    public sealed class DeadzoneSettings : CameraModeSettings
    {
        [Tooltip("Width and height of the dead zone around the camera centre, in world units (OQ-19: 2 × 1.5).")]
        public Vector2 deadzoneSize = DeadzoneFollowCamera.DefaultSize;
    }

    /// <summary>
    /// Story 6.2, mode 3 (Deadzone follow), and mode 0 (Follow: today's default value on every segment,
    /// OQ-2 ruled = deadzone with default settings). The camera moves only when the followed point
    /// leaves a box around the camera centre, by just enough to bring it back to the box's edge; then the
    /// view is kept inside the segment.
    /// </summary>
    [CameraBehavior(CameraMode.DeadzoneFollow, typeof(DeadzoneSettings))]
    [CameraBehavior(CameraMode.Follow, typeof(DeadzoneSettings))]
    public sealed class DeadzoneFollowCamera : ICameraBehavior, IReportsFollowBox
    {
        public static readonly Vector2 DefaultSize = new Vector2(2f, 1.5f);

        /// <summary>The dead zone, centred on the camera's own (unsnapped) centre, for the Editor-only outline.</summary>
        public Rect FollowBox(in CameraContext ctx, Vector2 target)
        {
            var size = ctx.Settings is DeadzoneSettings s ? s.deadzoneSize : DefaultSize;
            size = new Vector2(Mathf.Max(0f, size.x), Mathf.Max(0f, size.y));
            return new Rect(target - size * 0.5f, size);
        }

        public void Enter(in CameraContext ctx) { }

        public Vector2 Target(in CameraContext ctx)
        {
            var size = ctx.Settings is DeadzoneSettings s ? s.deadzoneSize : DefaultSize;
            var half = new Vector2(Mathf.Max(0f, size.x) * 0.5f, Mathf.Max(0f, size.y) * 0.5f);
            Vector2 c = ctx.Current, p = ctx.Follow;

            if (p.x > c.x + half.x) c.x = p.x - half.x;
            else if (p.x < c.x - half.x) c.x = p.x + half.x;
            if (p.y > c.y + half.y) c.y = p.y - half.y;
            else if (p.y < c.y - half.y) c.y = p.y + half.y;

            return ctx.Clamp(c);
        }
    }
}
