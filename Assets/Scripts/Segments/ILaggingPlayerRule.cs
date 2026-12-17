using System.Collections.Generic;
using UnityEngine;
using IT.Player.Control;

namespace IT.Segments
{
    /// <summary>
    /// Story 5.5 (FR-22, PRD OQ-2): THE lagging-player rule. Swapping how lagging players are handled
    /// means swapping this one object on <see cref="MultiplayerEdgePolicy"/>; no call site changes.
    /// v1 implementation: <see cref="LeaderTrailRule"/>. Pure math on positions: no Physics2D, no
    /// collider query (C-E, owner ruling R-LAND-TRAIL), no Rigidbody2D behaviour (owner direction).
    /// </summary>
    public interface ILaggingPlayerRule
    {
        /// <summary>
        /// Pick a landing spot for one lagging player near <paramref name="leader"/>, from the leader's
        /// trail (oldest-first list, newest last). <paramref name="taken"/> holds spots already used in
        /// this placement call (and live player positions to keep clear of). <paramref name="inside"/>,
        /// when non-null, restricts the spot to that segment (Slide). False = no qualifying spot yet.
        /// </summary>
        bool TryTrailSpot(IReadOnlyList<Vector2> leaderTrail, Vector2 leaderPos, IReadOnlyList<Vector2> taken,
                          SegmentBounds inside, out Vector2 spot, out int trailIndex);

        /// <summary>
        /// Assign arriving players (already in landing order) to spawn-group points. Writes one position
        /// per player into <paramref name="positions"/>; returns the number of players that fell past
        /// the last point (the loud fallback).
        /// </summary>
        int AssignGroup(IReadOnlyList<Vector3> points, int playerCount, List<Vector2> positions);
    }
}
