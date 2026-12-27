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
        const float SettleSeconds = 0.2f;        // two-phase crossing, phase 2 (owner-ruled 2026-12-25)

        Camera _cam;
        SegmentBounds _segment;          // the segment being framed
        bool _hasPrevious;               // Story 6.6: the camera came to _segment by a crossing from _previousBounds
        Bounds _previousBounds;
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

        // Two-phase crossing (sitting 2026-12-25 finding 2, Option A ruled): phase 1 eases along the
        // crossing direction while the other axis holds; phase 2 settles the other axis over 0.2 s, only
        // if it needs to move. Applies to Seamless crossings and Slide pans alike.
        bool _crossIsX;                  // true = the crossing runs along x (left/right); the other axis is y
        bool _settling;                  // phase 2 running
        float _settleT;
        float _settleFrom;               // the other axis's value when phase 2 began

        // Story 6.3: a Slide crossing holds the camera on the destination until the edge policy reports
        // the group moved (SlideResolved), so a lagging player's midpoint cannot pull it back.
        SegmentBounds _forced;
        float _forcedUntil;
        bool _panPending;

        // Separation box refit (owner 2026-12-26): the box follows the view's size. It is refitted on the
        // frame the size changes; the log line waits until the size has held for ViewSettleSeconds, so a
        // window being dragged logs once, not every frame.
        const float ViewSettleSeconds = 0.25f;
        const float ViewChangeEpsilon = 0.001f;
        Vector2 _fittedView;
        bool _viewLogPending;
        float _viewChangedAt;
        float _pendingPanSeconds;
        PanEase _pendingPanEase;
        string _pendingPanLabel;
        SegmentRouter _router;
        MultiplayerEdgePolicy _policy;

        string _lastNote;                // de-duplicates the "camera as authored" log lines

        // Deadzone outline (owner-authorized 2026-12-25): the current mode's follow box, for DeadzoneOutline.
        Rect _followBox;
        bool _hasFollowBox;

        /// <summary>The current mode's follow box in world space (Deadzone: its box; Always follow: a point).
        /// False when the mode reports none (Fixed, Slide, Slide-hold) or nothing is framed. Editor outline only.</summary>
        public bool TryGetFollowBox(out Rect box)
        {
            box = _followBox;
            return _hasFollowBox && _behavior != null;
        }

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
            WatchViewSize();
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
            _settling = false;
            _panLabel = null;
            _forced = null;
            _panPending = false;
            _lastNote = null;
            var cfg = SystemsRoot.Instance != null ? SystemsRoot.Instance.Config : null;
            _ppu = cfg != null ? cfg.PixelsPerUnit : IT.Core.Config.GameConfig.FallbackPixelsPerUnit;
            Debug.Log($"[Camera] bound to '{_cam.gameObject.scene.name}' camera (size {_cam.orthographicSize:0.##}, snapping to {_ppu} px per unit)");

            // Separation box (owner rulings 2026-12-25 and 2026-12-26, replaces the 6.5 fit warning): size the
            // players' box to this camera's view less 1 unit each side (maxPlayerSeparation is only an
            // optional cap). The box always fits the view, so no fit warning is needed.
            FitSeparationBox();
            _viewLogPending = false;
            LogSeparationBox("");
            CheckSegments();
            return true;
        }

        void FitSeparationBox()
        {
            _fittedView = 2f * HalfView();
            SeparationBox.FitToView(_fittedView);
        }

        void LogSeparationBox(string suffix)
        {
            Debug.Log($"[Camera] separation box {SeparationBox.DescribeLimits()} (view {_fittedView.x:0.#} × {_fittedView.y:0.#} " +
                      $"less {SeparationBox.ViewMargin:0.#} each side, {SeparationBox.DescribeCap()}){suffix}");
        }

        // The view's size can change mid-scene (a window resize, an aspect change, the camera's size set by
        // code). Refit the box at once; log it, and re-check the segments against the new view, once the
        // size has settled.
        void WatchViewSize()
        {
            Vector2 view = 2f * HalfView();
            if (Mathf.Abs(view.x - _fittedView.x) > ViewChangeEpsilon || Mathf.Abs(view.y - _fittedView.y) > ViewChangeEpsilon)
            {
                FitSeparationBox();
                _viewLogPending = true;
                _viewChangedAt = Time.unscaledTime;
            }
            if (_viewLogPending && Time.unscaledTime - _viewChangedAt >= ViewSettleSeconds)
            {
                _viewLogPending = false;
                LogSeparationBox(" — the view changed size");
                CheckSegments();
            }
        }

        // Story 6.6: let each segment's behavior check its own authoring against this camera's view, at bind
        // and again after the view changes size (asks the behavior through ICheckSegments, never the mode).
        void CheckSegments()
        {
            var mgr = SegmentManager.TryGetInstance();
            if (mgr == null) return;
            var list = mgr.Segments;
            var half = HalfView();
            for (int i = 0; i < list.Count; i++)
            {
                var seg = list[i];
                var cfg = seg != null ? seg.GetComponent<SegmentConfig>() : null;
                if (cfg != null && CameraBehaviorRegistry.Create(cfg.CameraMode) is ICheckSegments check)
                    check.CheckSegment(seg, list, half);
            }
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
                var previous = _segment;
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
                // Story 6.6: a crossing from a framed segment carries where it came from; a relocate or
                // the first bind does not (previous is null there).
                _hasPrevious = hadFraming && !immediate && previous != null;
                _previousBounds = _hasPrevious ? previous.WorldBounds : default;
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
                    _settling = false;
                    _crossIsX = previous != null ? Crossing.AlongX(previous.WorldBounds, seg.WorldBounds)
                                                 : Crossing.AlongX(_shown, seg.WorldBounds);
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
                                        _config != null ? _config.CameraSettings : null,
                                        _shown, _hasPrevious, _previousBounds);
            if (!_entered)
            {
                _behavior.Enter(ctx);
                _entered = true;
            }

            var target = _behavior.Target(ctx);
            _logical = target;
            _hasFollowBox = _behavior is IReportsFollowBox reports;
            if (_hasFollowBox) _followBox = ((IReportsFollowBox)_behavior).FollowBox(ctx, target);

            Vector2 pos = target;
            if (_easeT >= 0f && !immediate)
            {
                pos = StepCrossing(target);
            }
            else if (immediate)
            {
                _easeT = -1f;
                _settling = false;
                _panLabel = null;
            }

            Apply(pos);
        }

        // ── two-phase crossing (finding 2, Option A) ────────────────────────────────────────────

        /// <summary>
        /// One frame of a crossing. Phase 1: the crossing axis eases from where the view was to the new
        /// mode's target (0.3 s, or the slide setting's length and curve for a Slide pan) while the other
        /// axis holds. Phase 2: if the other axis is more than half a pixel from the target, it eases there
        /// over 0.2 s (ease in-out) while the crossing axis follows the target directly. The target is
        /// recomputed every frame, so a moving player is followed throughout.
        /// </summary>
        Vector2 StepCrossing(Vector2 target)
        {
            float tMain = _crossIsX ? target.x : target.y;
            float tCross = _crossIsX ? target.y : target.x;
            float fromMain = _crossIsX ? _easeFrom.x : _easeFrom.y;
            float fromCross = _crossIsX ? _easeFrom.y : _easeFrom.x;
            float main, cross;

            if (!_settling)
            {
                _easeT += Time.deltaTime;
                float k = _easeSeconds > 0f ? Mathf.Clamp01(_easeT / _easeSeconds) : 1f;
                main = Mathf.LerpUnclamped(fromMain, tMain, SegmentSlideCamera.Evaluate(_easeCurve, k));
                cross = fromCross;
                if (k >= 1f)
                {
                    float halfPixel = _ppu > 0 ? 0.5f / _ppu : 0.001f;
                    if (Mathf.Abs(tCross - fromCross) > halfPixel)
                    {
                        _settling = true;
                        _settleT = 0f;
                        _settleFrom = fromCross;
                        Debug.Log($"[Camera] crossing along {(_crossIsX ? "x" : "y")} done; settling {(_crossIsX ? "y" : "x")} " +
                                  $"by {tCross - fromCross:0.##} over {SettleSeconds:0.##}s");
                    }
                    else
                    {
                        EndCrossing();
                    }
                }
            }
            else
            {
                _settleT += Time.deltaTime;
                float k = Mathf.Clamp01(_settleT / SettleSeconds);
                main = tMain;
                cross = Mathf.LerpUnclamped(_settleFrom, tCross, SegmentSlideCamera.Evaluate(PanEase.EaseInOut, k));
                if (k >= 1f) EndCrossing();
            }
            return _crossIsX ? new Vector2(main, cross) : new Vector2(cross, main);
        }

        void EndCrossing()
        {
            _easeT = -1f;
            _settling = false;
            if (_panLabel != null) Debug.Log($"[Camera] slide pan {_panLabel} done");
            _panLabel = null;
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
