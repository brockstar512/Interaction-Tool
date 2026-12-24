using UnityEngine;
using UnityEngine.SceneManagement;
using IT.Boot;
using IT.Player.Control;
using IT.Segments;

namespace IT.CameraSystem
{
    /// <summary>
    /// Epic 6 Story 6.1 (FR-23, owner rulings 2026-12-24, epic-6-r0-camera.md §3/§8): the ONE camera
    /// driver. A true-global (C-C) on SystemsRoot; it owns no camera. It binds to whatever main camera
    /// the current scene has, keeps that camera's authored size, and moves only its position (DD-1,
    /// OQ-1). No Cinemachine (C-F).
    ///
    /// Each LateUpdate (after SegmentManager and the edge policy, DefaultExecutionOrder): take the point
    /// the camera follows, find the segment under it (point-in-rect, C-E; keep the last one when it is in
    /// none, DD-5/OQ-6), ask that segment's mode for a behavior through the registry (no switch here),
    /// let the behavior compute a world-space centre, ease to it over 0.3 s when the segment changed
    /// (OQ-8), and apply it. A scene with no segments, or a segment without SegmentConfig, leaves the
    /// camera exactly as the scene authored it (OQ-17). Game time: it holds still while paused and under
    /// a transition cover (OQ-22); the relocate after a transition is the exception (DD-7/OQ-11).
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class CameraController : MonoBehaviour
    {
        const float SegmentEaseSeconds = 0.3f;   // OQ-8 ruled

        Camera _cam;
        SegmentBounds _segment;          // the segment being framed
        SegmentConfig _config;
        CameraMode _mode;
        ICameraBehavior _behavior;       // null = no behavior built for the mode → camera as authored
        bool _entered;

        Vector2 _logical;                // the behavior's own centre (unsnapped, uneased)
        bool _hasLogical;
        Vector2 _shown;                  // what was last applied (before snapping)

        float _easeT = -1f;              // < 0 = no ease running
        Vector2 _easeFrom;

        string _lastNote;                // de-duplicates the "camera as authored" log lines

        int _ppu;                        // Story 6.4: pixels per unit for the snap (GameConfig)

        LocationTransporter _transporter;

        void Awake()
        {
            // Story 6.5 (MP-1 / MP-14): choose both plug-in points once, from the setting.
            GroupRules.Configure(SystemsRoot.Instance != null ? SystemsRoot.Instance.Config : null);
        }

        void Start()
        {
            _transporter = SystemsRoot.Instance != null ? SystemsRoot.Instance.Transporter : null;
            if (_transporter != null) _transporter.CameraRelocateRequested += OnRelocateRequested;
        }

        void OnDestroy()
        {
            if (_transporter != null) _transporter.CameraRelocateRequested -= OnRelocateRequested;
        }

        void LateUpdate()
        {
            if (!Bind()) return;
            Step(immediate: false);
        }

        // ── binding (DD-1) ──────────────────────────────────────────────────────────────────────

        bool Bind()
        {
            if (_cam != null) return true;
            _cam = Camera.main;
            if (_cam == null) return false;
            _segment = null;
            _config = null;
            _behavior = null;
            _hasLogical = false;
            _easeT = -1f;
            _lastNote = null;
            var cfg = SystemsRoot.Instance != null ? SystemsRoot.Instance.Config : null;
            _ppu = cfg != null ? cfg.PixelsPerUnit : IT.Core.Config.GameConfig.FallbackPixelsPerUnit;
            Debug.Log($"[Camera] bound to '{_cam.gameObject.scene.name}' camera (size {_cam.orthographicSize:0.##}, snapping to {_ppu} px per unit)");

            // Story 6.5 (OQ-15 ruled): warn when the separation limit does not fit this camera's view
            // with a 1-unit margin (the limit is what keeps everyone in view; there is no zoom, OQ-12).
            float sep = cfg != null ? cfg.MaxPlayerSeparation : IT.Core.Config.GameConfig.FallbackMaxPlayerSeparation;
            float view = 2f * Mathf.Min(_cam.orthographicSize, _cam.orthographicSize * _cam.aspect);
            if (sep + 1f > view)
                Debug.LogWarning($"[Camera] maxPlayerSeparation {sep:0.#} does not fit '{_cam.gameObject.scene.name}' camera view ({view:0.#} units) with a 1-unit margin — players at the limit can be off-screen");
            return true;
        }

        // ── the frame ───────────────────────────────────────────────────────────────────────────

        void Step(bool immediate)
        {
            if (!TryFollowPoint(out var follow)) return;   // nobody registered (Title, game over): hold

            var seg = PickSegment(follow);
            if (seg == null)
            {
                Note("[Camera] no segment — camera as authored");
                return;
            }

            if (seg != _segment)
            {
                var cfg = seg.GetComponent<SegmentConfig>();
                bool hadFraming = _behavior != null && _hasLogical;
                _segment = seg;
                _config = cfg;
                if (cfg == null)
                {
                    _behavior = null;
                    Note($"[Camera] segment '{seg.SegmentId}' has no SegmentConfig — camera as authored");
                    return;
                }
                _mode = cfg.CameraMode;
                _behavior = CameraBehaviorRegistry.Create(_mode);
                _entered = false;
                if (_behavior == null)
                {
                    Note($"[Camera] no camera behavior for mode {_mode} (segment '{seg.SegmentId}') — camera as authored");
                    return;
                }
                _lastNote = null;
                Debug.Log($"[Camera] mode {_mode} for segment '{seg.SegmentId}'");
                if (hadFraming && !immediate)
                {
                    _easeFrom = _shown;
                    _easeT = 0f;
                }
            }
            else if (_config != null && _config.CameraMode != _mode)
            {
                _segment = null;   // the mode was edited at runtime: re-pick next frame
                return;
            }

            if (_behavior == null) return;

            if (!_hasLogical || immediate)
            {
                _logical = follow;
                _hasLogical = true;
            }

            var ctx = new CameraContext(_segment, follow, _logical, HalfView(), Time.deltaTime,
                                        _config != null ? _config.CameraSettings : null);
            if (!_entered)
            {
                _behavior.Enter(ctx);
                _entered = true;
            }

            var target = _behavior.Target(ctx);
            _logical = target;

            Vector2 pos = target;
            if (_easeT >= 0f && !immediate)
            {
                _easeT += Time.deltaTime;
                float k = Mathf.Clamp01(_easeT / SegmentEaseSeconds);
                pos = Vector2.Lerp(_easeFrom, target, k * k * (3f - 2f * k));   // smoothstep
                if (k >= 1f) _easeT = -1f;
            }
            else if (immediate)
            {
                _easeT = -1f;
            }

            Apply(pos);
        }

        // ── relocate after a Transport / Scene edge / door (DD-7, OQ-11) ─────────────────────────

        void OnRelocateRequested(Vector3 arrival, PlayerWrapper leader)
        {
            // For a Scene edge the old scene's camera is gone; bind the new scene's camera first.
            if (!Bind()) return;
            _segment = null;          // re-pick the arrival's segment
            _hasLogical = false;      // start from the players, not the old framing
            Step(immediate: true);
            Debug.Log($"[Camera] relocated → {(Vector2)_cam.transform.position}");
        }

        // ── helpers ─────────────────────────────────────────────────────────────────────────────

        /// <summary>The point the camera follows, from plug-in point 1 (Story 6.5; shared = the midpoint).</summary>
        bool TryFollowPoint(out Vector2 point)
        {
            point = default;
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null || roster.Wrappers.Count == 0) return false;
            return GroupRules.Framing != null && GroupRules.Framing.TryGetTarget(roster.Wrappers, out point);
        }

        SegmentBounds PickSegment(Vector2 p)
        {
            // Stay on the current segment while it still contains the point (stable on overlaps).
            if (_segment != null && _segment.Contains(p)) return _segment;
            var mgr = SegmentManager.TryGetInstance();
            if (mgr != null)
            {
                var list = mgr.Segments;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null && list[i].Contains(p)) return list[i];
            }
            return _segment != null ? _segment : null;   // in no segment: keep the last one (OQ-6)
        }

        Vector2 HalfView()
        {
            float h = _cam.orthographicSize;
            return new Vector2(h * _cam.aspect, h);
        }

        /// <summary>
        /// Set the camera position. Story 6.4 (FR-25): the ONE place the camera is snapped to the pixel
        /// grid, after the behavior and any ease (behaviors never snap, S-6). The unsnapped value is kept
        /// (<c>_shown</c>, <c>_logical</c>) so snapping never feeds back into the motion.
        /// </summary>
        void Apply(Vector2 pos)
        {
            _shown = pos;
            var t = _cam.transform;
            t.position = new Vector3(Snap(pos.x), Snap(pos.y), t.position.z);
        }

        float Snap(float v) => _ppu > 0 ? Mathf.Round(v * _ppu) / _ppu : v;

        void Note(string line)
        {
            if (_lastNote == line) return;
            _lastNote = line;
            Debug.Log(line);
        }
    }
}
