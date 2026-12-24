using UnityEngine;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>
    /// Story 6.1, mode 1 (Fixed) and mode 2 (Fixed-locked, OQ-4 ruled: the same camera; the lock is
    /// the segment lock's job, Story 5.3). Centred on the segment; players are ignored.
    /// </summary>
    [CameraBehavior(CameraMode.Fixed)]
    [CameraBehavior(CameraMode.FixedLocked)]
    public sealed class FixedCamera : ICameraBehavior
    {
        public void Enter(in CameraContext ctx) { }

        public Vector2 Target(in CameraContext ctx) => ctx.SegmentCentre;
    }
}
