using System.Collections.Generic;
using UnityEngine;

namespace IT.Segments
{
    /// <summary>
    /// Story 5.5 v1 lagging-player rule (owner rulings R-LAND-GROUP / R-LAND-TRAIL, OQ-2/OQ-3).
    ///
    /// TRAIL: a spot the leader stood on moments ago is known walkable. Walk the trail newest → oldest
    /// and take the first sample at least <see cref="Spacing"/> from the leader and from every taken
    /// spot (players block each other, so never ON the leader), and inside the destination segment
    /// when one is given (point-in-rect, no collider).
    ///
    /// GROUP: arriving players take points 0, 1, 2… in the order given (slot order, compacted).
    /// Players past the last point land at the last point + <see cref="ExtraOffset"/>·k — the legacy
    /// 5.4 PairOffset, kept ONLY as this loud fallback (a single plain marker = exactly 5.4's landing).
    /// </summary>
    public class LeaderTrailRule : ILaggingPlayerRule
    {
        static readonly Vector2 ExtraOffset = new Vector2(1f, 0f);   // 5.4's PairOffset, fallback only

        public float Spacing { get; }

        public LeaderTrailRule(float spacing) { Spacing = spacing; }

        public bool TryTrailSpot(IReadOnlyList<Vector2> leaderTrail, Vector2 leaderPos, IReadOnlyList<Vector2> taken,
                                 SegmentBounds inside, out Vector2 spot, out int trailIndex)
        {
            spot = default;
            trailIndex = -1;
            if (leaderTrail == null) return false;
            for (int i = leaderTrail.Count - 1; i >= 0; i--)
            {
                Vector2 s = leaderTrail[i];
                if (Vector2.Distance(s, leaderPos) < Spacing) continue;
                if (inside != null && !inside.Contains(s)) continue;
                if (IsTaken(s, taken)) continue;
                spot = s;
                trailIndex = i;
                return true;
            }
            return false;
        }

        public int AssignGroup(IReadOnlyList<Vector3> points, int playerCount, List<Vector2> positions)
        {
            positions.Clear();
            if (points == null || points.Count == 0) return playerCount;
            int extras = 0;
            for (int i = 0; i < playerCount; i++)
            {
                if (i < points.Count) positions.Add(points[i]);
                else
                {
                    extras++;
                    positions.Add((Vector2)points[points.Count - 1] + ExtraOffset * extras);
                }
            }
            return extras;
        }

        bool IsTaken(Vector2 s, IReadOnlyList<Vector2> taken)
        {
            if (taken == null) return false;
            for (int i = 0; i < taken.Count; i++)
                if (Vector2.Distance(s, taken[i]) < Spacing) return true;
            return false;
        }
    }
}
