namespace IT.Segments
{
    /// <summary>
    /// Per-segment camera behaviour selector (Story 5.2), authored on <c>SegmentConfig</c> and
    /// REQUESTED via the router's <c>CameraModeChangeRequested</c> (Q5) — 5.2 only asks; Epic 6 executes.
    ///
    /// v1 PLACEHOLDER set (Q4). Epic 6 owns the real modes (FixedLocked, DeadzoneFollow, AlwaysFollow,
    /// SegmentSlide, …) and will EXTEND this enum.
    ///
    /// BACKWARD-COMPAT INVARIANT (DD6): Epic 6 may ADD values, but MUST NOT rename, remove, or reassign
    /// the underlying int of an existing value — so v1-authored data (<c>cameraMode = Follow</c>) stays
    /// valid across the extension. Explicit int values are pinned here to make that contract enforceable.
    /// </summary>
    public enum CameraMode
    {
        /// <summary>Camera follows the player (deadzone / framing specifics are Epic 6's).</summary>
        Follow = 0,

        /// <summary>Camera holds a fixed framing for the segment.</summary>
        Fixed = 1,

        // Epic 6 (OQ-3 ruled 2026-12-24): the PRD's mode numbers. Follow (0) behaves as
        // DeadzoneFollow with default settings (OQ-2). Modes 5-8 stay behind the seam (OQ-20).
        /// <summary>Mode 2: Fixed, with the segment's exits gated by its SegmentLock (5.3).</summary>
        FixedLocked = 2,
        /// <summary>Mode 3: follows once the followed point leaves a box around the camera centre.</summary>
        DeadzoneFollow = 3,
        /// <summary>Mode 4: the camera centre is the followed point.</summary>
        AlwaysFollow = 4,
        /// <summary>Mode 9 (LttP): fixed inside the segment; pans to the neighbour on a Slide edge.</summary>
        SegmentSlide = 9,
        // 10 is proposed for auto-scroll (Story 7.6); not built.
        /// <summary>Mode 11 (Story 6.6, owner 2026-12-26): slides along the crossing to the segment's near edge,
        /// keeps the other axis where the view was (no second adjusting move), then holds still.</summary>
        SlideHold = 11,
    }
}
