using System;
using UnityEngine;
using IT.Segments;

// Namespace is IT.CameraSystem, NOT IT.Camera: a namespace named Camera under IT would shadow
// UnityEngine.Camera for every file in an IT.* namespace.
namespace IT.CameraSystem
{
    /// <summary>
    /// Epic 6 Story 6.1 (FR-23): one camera mode. A behavior is a plain class (not a MonoBehaviour),
    /// found through <see cref="CameraBehaviorAttribute"/> by <see cref="CameraBehaviorRegistry"/>, so
    /// adding a mode is adding a file (plus its <see cref="CameraMode"/> value), never a switch in
    /// <see cref="CameraController"/>. Behaviors compute in world space and never snap (Story 6.4 snaps
    /// once, in the controller).
    ///
    /// SPLINE EXTENSION POINT (FR-27, deferred by owner directive; recorded, not implemented): spline
    /// modes 5 (spline follow + nudge) and 6 (spline follow, no nudge) will be added later as
    /// ICameraBehavior files backed by Unity's Splines package (a <c>SplineContainer</c> placed in the
    /// scene, not a ScriptableObject), each with its own <see cref="CameraModeSettings"/> subclass
    /// holding the container reference. PRD OQ-6 (accept the package dependency) stays open until then.
    /// See ARCHITECTURE.md §15.
    /// </summary>
    public interface ICameraBehavior
    {
        /// <summary>Called once when the camera starts using this behavior for a segment.</summary>
        void Enter(in CameraContext ctx);

        /// <summary>The camera centre this frame, in world space, before snapping.</summary>
        Vector2 Target(in CameraContext ctx);
    }

    /// <summary>What a behavior is given each frame.</summary>
    public readonly struct CameraContext
    {
        /// <summary>The segment the camera is framing.</summary>
        public readonly SegmentBounds Segment;
        /// <summary>The segment's world-space rectangle.</summary>
        public readonly Bounds SegmentWorld;
        /// <summary>The point the camera follows (shared priority: the group's midpoint).</summary>
        public readonly Vector2 Follow;
        /// <summary>The behavior's own camera centre from the previous frame (unsnapped, uneased).</summary>
        public readonly Vector2 Current;
        /// <summary>Half the camera's view, in world units (x: half width, y: half height).</summary>
        public readonly Vector2 HalfView;
        public readonly float DeltaTime;
        /// <summary>The segment's settings for this mode; null when the segment has none (use defaults).</summary>
        public readonly CameraModeSettings Settings;
        /// <summary>Where the view actually is (unsnapped, mid-ease included). Story 6.6.</summary>
        public readonly Vector2 Shown;
        /// <summary>True when the camera came here by a crossing from <see cref="PreviousSegmentWorld"/>;
        /// false after a relocate (Transport, Scene edge, door), at the first bind, or from a segment the
        /// camera was not framing. Story 6.6.</summary>
        public readonly bool HasPrevious;
        /// <summary>The segment the camera framed before this one (valid when <see cref="HasPrevious"/>).</summary>
        public readonly Bounds PreviousSegmentWorld;

        public CameraContext(SegmentBounds segment, Vector2 follow, Vector2 current, Vector2 halfView,
                             float deltaTime, CameraModeSettings settings,
                             Vector2 shown, bool hasPrevious, Bounds previousSegmentWorld)
        {
            Segment = segment;
            SegmentWorld = segment != null ? segment.WorldBounds : new Bounds(follow, Vector3.zero);
            Follow = follow;
            Current = current;
            HalfView = halfView;
            DeltaTime = deltaTime;
            Settings = settings;
            Shown = shown;
            HasPrevious = hasPrevious;
            PreviousSegmentWorld = previousSegmentWorld;
        }

        /// <summary>The segment's centre.</summary>
        public Vector2 SegmentCentre => SegmentWorld.center;

        /// <summary>
        /// Keep the view inside the segment (OQ-7 ruled): on an axis where the view is larger than the
        /// segment, centre on the segment on that axis.
        /// </summary>
        public Vector2 Clamp(Vector2 p)
            => new Vector2(ClampAxis(p.x, SegmentWorld.min.x, SegmentWorld.max.x, HalfView.x),
                           ClampAxis(p.y, SegmentWorld.min.y, SegmentWorld.max.y, HalfView.y));

        static float ClampAxis(float v, float min, float max, float half)
        {
            if (max - min <= 2f * half) return (min + max) * 0.5f;
            return Mathf.Clamp(v, min + half, max - half);
        }
    }

    /// <summary>
    /// The crossing direction between two segments (two-phase crossing, finding 2; shared with Story 6.6's
    /// Slide-hold since 2026-12-26). The axis on which the two rectangles touch, or are furthest from
    /// overlapping: F|D side by side = x; F over L = y. Corner-only ties to x.
    /// </summary>
    public static class Crossing
    {
        public static bool AlongX(Bounds from, Bounds to)
        {
            float gapX = Mathf.Max(to.min.x - from.max.x, from.min.x - to.max.x);   // ≥ 0 when side by side
            float gapY = Mathf.Max(to.min.y - from.max.y, from.min.y - to.max.y);   // ≥ 0 when one is above the other
            return gapX >= gapY;
        }

        /// <summary>With no previous segment: the larger move from where the view is to the new segment's centre.</summary>
        public static bool AlongX(Vector2 shown, Bounds to)
        {
            Vector2 d = (Vector2)to.center - shown;
            return Mathf.Abs(d.x) >= Mathf.Abs(d.y);
        }
    }

    /// <summary>
    /// Optional for a behavior (deadzone outline, owner-authorized 2026-12-25): the box the followed point
    /// may move in without moving the view, in world space, for the Editor-only <see cref="DeadzoneOutline"/>.
    /// A zero-size box is a centre point (Always follow). Behaviors that do not follow do not implement it.
    /// The controller asks the behavior, never the mode (S-2).
    /// </summary>
    public interface IReportsFollowBox
    {
        Rect FollowBox(in CameraContext ctx, Vector2 target);
    }

    /// <summary>
    /// Optional for a behavior (Story 6.6): checks the segments of its mode once when the camera binds to a
    /// scene's camera, and warns about authoring that will not look right. The controller asks every
    /// segment's behavior for it, never the mode (S-2).
    /// </summary>
    public interface ICheckSegments
    {
        void CheckSegment(SegmentBounds segment, System.Collections.Generic.IReadOnlyList<SegmentBounds> all, Vector2 halfView);
    }

    /// <summary>
    /// Per-segment settings for one camera mode (OQ-5 ruled): one <c>[SerializeReference]</c> slot on
    /// <see cref="SegmentConfig"/> that holds the subclass for the segment's mode (the
    /// <c>SegmentBounds</c> shape precedent). Plain serialized data, not a ScriptableObject (C-B).
    /// </summary>
    [Serializable]
    public abstract class CameraModeSettings { }

    /// <summary>Marks an <see cref="ICameraBehavior"/> as the behavior for a mode. May repeat.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class CameraBehaviorAttribute : Attribute
    {
        public CameraMode Mode { get; }
        /// <summary>The settings class a segment in this mode carries; null = the mode has none.</summary>
        public Type SettingsType { get; }

        public CameraBehaviorAttribute(CameraMode mode, Type settingsType = null)
        {
            Mode = mode;
            SettingsType = settingsType;
        }
    }
}
