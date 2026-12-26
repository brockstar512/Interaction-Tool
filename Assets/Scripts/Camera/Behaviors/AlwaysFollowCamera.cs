using UnityEngine;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>
    /// Story 6.2, mode 4 (Always follow): the camera centre is the followed point, kept inside the
    /// segment (so near the segment's edges the view stops and the player moves off-centre).
    /// </summary>
    [CameraBehavior(CameraMode.AlwaysFollow)]
    public sealed class AlwaysFollowCamera : ICameraBehavior, IReportsFollowBox
    {
        /// <summary>A centre point for the Editor-only outline: the view follows the point exactly.</summary>
        public Rect FollowBox(in CameraContext ctx, Vector2 target) => new Rect(target, Vector2.zero);

        public void Enter(in CameraContext ctx) { }

        public Vector2 Target(in CameraContext ctx) => ctx.Clamp(ctx.Follow);
    }
}
