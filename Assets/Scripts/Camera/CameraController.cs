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
        float _easeSeconds = SegmentEaseSeconds;
        PanEase _easeCurve = PanEase.EaseInOut;
        string _panLabel;                // non-null while the running ease is a slide pan (6.3)

        // Story 6.3: a Slide crossing holds the camera on the destination until the edge policy reports
        // the group moved (SlideResolved), so a lagging player's midpoint cannot pull it back.
        SegmentBounds _forced;
        float _forcedUntil;
        bool _panPending;
        float _pendingPanSeconds;
        PanEase _pendingPanEase;
        string _pendingPanLabel;
        SegmentRouter _router;
        MultiplayerEdgePolicy _policy;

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
            // Story 6.3: the crossing starts the pan; the edge policy's SlideResolved ends the hold.
            _router = SegmentRouter.TryGetInstance();
            if (_router != null) _router.SlideRequested += OnSlideRequested;
            _policy = SystemsRoot.Instance != null ? SystemsRoot.Instance.EdgePolicy : null;
            if (_policy != null) _policy.SlideResolved += OnSlideResolved;
        }

        void OnDestroy()
        {
            if (_transporter != null) _transporter.CameraRelocateRequested -= OnRelocateRequested;
            if (_router != null) _router.SlideRequested -= OnSlideRequested;
            if (_policy != null) _policy.SlideResolved -= OnSlideResolved;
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
            _panLabel = null;
            _forced = null;
            _panPending = false;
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
            // Two points (jitter fix 2026-12-25): the segment is picked from the players' physics
            // positions, so it agrees with SegmentManager and the edge policy; the view frames where the
            // players are DRAWN this frame, so it moves smoothly with the interpolated sprites.
            if (!TryFollowPoint(GroupRules.BodyPosition, out var body)) return;   // nobody registered (Title, game over): hold
            if (!TryFollowPoint(GroupRules.DrawnPosition, out var follow)) follow = body;

            var seg = PickSegment(body);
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
                    if (_panPending)
                    {
                        _easeSeconds = _pendingPanSeconds;
                        _easeCurve = _pendingPanEase;
                        _panLabel = _pendingPanLabel;
                        Debug.Log($"[Camera] slide pan {_panLabel} started ({_easeSeconds:0.##}s, {_easeCurve})");
                    }
                    else
                    {
                        _easeSeconds = SegmentEaseSeconds;
                        _easeCurve = PanEase.EaseInOut;
                        _panLabel = null;
                    }
                }
                _panPending = false;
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
                float k = _easeSeconds > 0f ? Mathf.Clamp01(_easeT / _easeSeconds) : 1f;
                pos = Vector2.Lerp(_easeFrom, target, SegmentSlideCamera.Evaluate(_easeCurve, k));
                if (k >= 1f)
                {
                    _easeT = -1f;
                    if (_panLabel != null) Debug.Log($"[Camera] slide pan {_panLabel} done");
                    _panLabel = null;
                }
            }
            else if (immediate)
            {
                _easeT = -1f;
                _panLabel = null;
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
            _forced = null;           // a transition ends any slide hold
            _panPending = false;
            Step(immediate: true);
            Debug.Log($"[Camera] relocated → {(Vector2)_cam.transform.position}");
        }

        // ── helpers ─────────────────────────────────────────────────────────────────────────────

        /// <summary>The point the camera follows, from plug-in point 1 (Story 6.5; shared = the midpoint),
        /// using the given position of each player.</summary>
        bool TryFollowPoint(System.Func<PlayerWrapper, Vector2> positionOf, out Vector2 point)
        {
            point = default;
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null || roster.Wrappers.Count == 0) return false;
            return GroupRules.Framing != null && GroupRules.Framing.TryGetTarget(roster.Wrappers, positionOf, out point);
        }

        // ── slide pan (Story 6.3, DD-6, OQ-9 / OQ-10) ──────────────────────────────────────────

        void OnSlideRequested(SegmentBounds from, SegmentBounds to, SegmentEdge edge, PlayerWrapper who)
        {
            if (to == null || to == _segment || to == _forced) return;   // a laggard's crossing, or already there
            bool slideMode = PanOf(to, out float seconds, out PanEase ease) || PanOf(from, out seconds, out ease);
            _forced = to;
            float catchUp = SystemsRoot.Instance != null && SystemsRoot.Instance.Config != null
                ? SystemsRoot.Instance.Config.SlideCatchUpTimeoutSeconds : 0.5f;
            if (slideMode)
            {
                _panPending = true;
                _pendingPanSeconds = seconds;
                _pendingPanEase = ease;
                _pendingPanLabel = $"'{(from != null ? from.SegmentId : "?")}'→'{to.SegmentId}'";
            }
            // Fallback release if SlideResolved never arrives (e.g. a transition interrupts the slide).
            _forcedUntil = Time.time + (slideMode ? _pendingPanSeconds : SegmentEaseSeconds) + catchUp + 0.5f;
        }

        void OnSlideResolved(SegmentBounds from, SegmentBounds to, SegmentEdge edge, PlayerWrapper leader)
        {
            if (to != null && to == _forced)
            {
                _forced = null;
                Debug.Log($"[Camera] slide to '{to.SegmentId}' resolved — the group is across; the camera follows the midpoint again");
            }
        }

        // True when the segment's mode behavior pans on a Slide crossing (asks the behavior, not the mode).
        static bool PanOf(SegmentBounds seg, out float seconds, out PanEase ease)
        {
            seconds = 0f;
            ease = PanEase.EaseInOut;
            var cfg = seg != null ? seg.GetComponent<SegmentConfig>() : null;
            if (cfg == null || !(CameraBehaviorRegistry.Create(cfg.CameraMode) is IPansOnSlide pans)) return false;
            pans.GetPan(cfg.CameraSettings, out seconds, out ease);
            return true;
        }

        SegmentBounds PickSegment(Vector2 p)
        {
            if (_forced != null)
            {
                if (Time.time <= _forcedUntil) return _forced;   // hold on the slide's destination
                _forced = null;
            }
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
