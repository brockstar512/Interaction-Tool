using UnityEngine;
using IT.Core.Config;

namespace IT.Segments
{
    /// <summary>
    /// The ONE shape of the players' separation rule (owner ruling 2026-12-25, camera sitting finding 2):
    /// a BOX, not a circle. Two players may be at most <see cref="Limits"/>.x apart across and
    /// <see cref="Limits"/>.y apart up/down, each axis on its own. Each limit = the camera's view on that
    /// axis less a 1-unit margin each side, capped by <c>maxPlayerSeparation</c>. Before a camera is
    /// bound (or with none), both limits are the cap.
    ///
    /// Used by both readers, so they can never disagree: the walking limit
    /// (<c>IT.CameraSystem.SeparationLimit</c>) and the edge policy's breach check
    /// (<see cref="MultiplayerEdgePolicy.IsBeyondSeparation"/>). Pure math on positions.
    /// </summary>
    public static class SeparationBox
    {
        /// <summary>Kept clear of the view's edge on each side, in world units (OQ-15's 1-unit margin).</summary>
        public const float ViewMargin = 1f;

        /// <summary>A player held exactly on the limit is not "beyond" it (finding 5: float rounding).</summary>
        public const float Tolerance = 0.05f;

        public static float Cap { get; private set; } = GameConfig.FallbackMaxPlayerSeparation;

        /// <summary>Largest allowed gap across (x) and up/down (y).</summary>
        public static Vector2 Limits { get; private set; } =
            new Vector2(GameConfig.FallbackMaxPlayerSeparation, GameConfig.FallbackMaxPlayerSeparation);

        /// <summary>Set the cap (<c>maxPlayerSeparation</c>) at boot; the box is the cap until a view is known.</summary>
        public static void SetCap(float cap)
        {
            Cap = cap > 0f ? cap : GameConfig.FallbackMaxPlayerSeparation;
            Limits = new Vector2(Cap, Cap);
        }

        /// <summary>Size the box to a camera's view (full width and height, world units). Called at bind.</summary>
        public static void FitToView(Vector2 viewSize)
        {
            Limits = new Vector2(Mathf.Min(Cap, Mathf.Max(0f, viewSize.x - 2f * ViewMargin)),
                                 Mathf.Min(Cap, Mathf.Max(0f, viewSize.y - 2f * ViewMargin)));
        }

        /// <summary>True when the two points are further apart than the box on either axis (beyond the tolerance).</summary>
        public static bool IsBeyond(Vector2 a, Vector2 b)
        {
            Vector2 d = a - b;
            return Mathf.Abs(d.x) > Limits.x + Tolerance || Mathf.Abs(d.y) > Limits.y + Tolerance;
        }

        /// <summary>The real gap, for log lines: "8.0 across, 3.2 up/down".</summary>
        public static string Describe(Vector2 a, Vector2 b)
        {
            Vector2 d = a - b;
            return $"{Mathf.Abs(d.x):0.0} across, {Mathf.Abs(d.y):0.0} up/down";
        }

        /// <summary>The box, for log lines: "8 × 8".</summary>
        public static string DescribeLimits() => $"{Limits.x:0.#} × {Limits.y:0.#}";
    }
}
