using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace IT.Segments
{
    /// <summary>
    /// Per-segment authoring for Story 5.2 routing: what each of the four edges does (an
    /// <see cref="EdgeBehavior"/> + its destination) and which <see cref="CameraMode"/> the segment
    /// requests on entry. An OPTIONAL component that sits alongside <see cref="SegmentBounds"/> on the
    /// same GameObject (DD1). A segment with only <see cref="SegmentBounds"/> and no SegmentConfig is a
    /// valid minimum-viable segment whose edges are all <see cref="EdgeBehavior.Seamless"/> (spec DD1);
    /// the SegmentRouter (Rung 5) reads this via <c>GetComponent</c> and treats an absent component as
    /// all-Seamless.
    ///
    /// Plain serialized component data — no ScriptableObjects, no colliders, no Physics2D (C-B / C-E).
    /// <see cref="SegmentBounds"/> is NOT modified by this component (Story 5.1 seal preserved).
    /// </summary>
    [RequireComponent(typeof(SegmentBounds))]
    public class SegmentConfig : MonoBehaviour
    {
        [SerializeField] CameraMode _cameraMode = CameraMode.Follow;

        // Epic 6 (OQ-5 ruled 2026-12-24): the settings for the chosen camera mode, one slot that holds
        // the mode's settings class (the SegmentBounds shape precedent). Empty = the mode's defaults.
        // OnValidate (editor) swaps in the right class when the mode changes. Not a ScriptableObject (C-B).
        [Tooltip("Settings for the chosen camera mode. Filled automatically when the mode has settings.")]
        [SerializeReference] IT.CameraSystem.CameraModeSettings _cameraSettings;

        // Four NAMED edge configs — one per cardinal SegmentEdge. Named fields (not an array/dict) are
        // the serialized source of truth: each renders as a labelled foldout in the Inspector, always
        // present, never missing or duplicated, and safely mutable by OnValidate (a List<struct> would
        // hand back copies).
        [SerializeField] SegmentEdgeConfig _leftEdge;
        [SerializeField] SegmentEdgeConfig _rightEdge;
        [SerializeField] SegmentEdgeConfig _topEdge;
        [SerializeField] SegmentEdgeConfig _bottomEdge;

        // Runtime read-cache keyed by edge, built once at Awake for O(1) router lookup (Rung 5). Not
        // serialized (Unity ignores a plain Dictionary field); the named fields above remain canonical.
        Dictionary<SegmentEdge, SegmentEdgeConfig> _byEdge;

        /// <summary>The camera mode this segment requests on entry (Q5). 5.2 requests; Epic 6 executes.</summary>
        public CameraMode CameraMode => _cameraMode;

        /// <summary>Epic 6: this segment's settings for its camera mode; null = the mode's defaults.</summary>
        public IT.CameraSystem.CameraModeSettings CameraSettings => _cameraSettings;

        void Awake() => BuildLookup();

        void BuildLookup()
        {
            _byEdge = new Dictionary<SegmentEdge, SegmentEdgeConfig>(4)
            {
                { SegmentEdge.Left,   _leftEdge   },
                { SegmentEdge.Right,  _rightEdge  },
                { SegmentEdge.Top,    _topEdge    },
                { SegmentEdge.Bottom, _bottomEdge },
            };
        }

        /// <summary>
        /// The config for one edge, for the SegmentRouter to dispatch on (Rung 5). Returns
        /// <c>null</c> for <see cref="SegmentEdge.None"/> (not a real edge) — a real edge always yields
        /// a value (<see cref="EdgeBehavior.Seamless"/> by default). The genuine "no config at all" case
        /// is this whole component being absent, which the router handles by treating a missing
        /// SegmentConfig as all-Seamless (DD1); a caller may likewise read <c>null</c> here as Seamless.
        /// </summary>
        public SegmentEdgeConfig? GetEdgeConfig(SegmentEdge edge)
        {
            if (_byEdge == null) BuildLookup();   // defensive: edit-mode / pre-Awake queries
            return _byEdge.TryGetValue(edge, out var cfg) ? cfg : (SegmentEdgeConfig?)null;
        }

        // Owner ruling 2026-12-25 (camera sitting finding 4): warn, once per Play, when a Slide edge is only
        // partly covered by neighbouring segments: a crossing on the uncovered part goes nowhere (the router
        // then dispatches nothing). Start runs after every segment's OnEnable has registered it.
        void Start() => WarnPartlyCoveredSlideEdges();

        const float EdgeEpsilon = 0.01f;

        void WarnPartlyCoveredSlideEdges()
        {
            var self = GetComponent<SegmentBounds>();
            var mgr = SegmentManager.TryGetInstance();
            if (self == null || mgr == null) return;
            foreach (SegmentEdge edge in new[] { SegmentEdge.Left, SegmentEdge.Right, SegmentEdge.Top, SegmentEdge.Bottom })
            {
                var cfg = GetEdgeConfig(edge);
                if (cfg == null || cfg.Value.behavior != EdgeBehavior.Slide) continue;
                float covered = CoveredLength(self, edge, mgr.Segments, out float length, out string beyond);
                if (covered >= length - EdgeEpsilon) continue;
                Debug.LogWarning($"[SegmentConfig] '{self.SegmentId}' {edge} is a Slide edge, but only {covered:0.#} of its " +
                                 $"{length:0.#} units have a segment beyond ({(beyond.Length > 0 ? beyond : "none")}) — a crossing " +
                                 "on the rest goes nowhere and dispatches nothing.", this);
            }
        }

        // Length of `edge` of `self` with some other segment directly beyond it (touching or overlapping).
        static float CoveredLength(SegmentBounds self, SegmentEdge edge, IReadOnlyList<SegmentBounds> all,
                                   out float length, out string beyond)
        {
            Bounds a = self.WorldBounds;
            bool vertical = edge == SegmentEdge.Left || edge == SegmentEdge.Right;
            float lo = vertical ? a.min.y : a.min.x, hi = vertical ? a.max.y : a.max.x;
            length = hi - lo;
            var spans = new List<Vector2>();
            var names = new List<string>();
            for (int i = 0; i < all.Count; i++)
            {
                var other = all[i];
                if (other == null || other == self) continue;
                Bounds b = other.WorldBounds;
                bool across = edge switch
                {
                    SegmentEdge.Right  => b.min.x <= a.max.x + EdgeEpsilon && b.max.x > a.max.x + EdgeEpsilon,
                    SegmentEdge.Left   => b.max.x >= a.min.x - EdgeEpsilon && b.min.x < a.min.x - EdgeEpsilon,
                    SegmentEdge.Top    => b.min.y <= a.max.y + EdgeEpsilon && b.max.y > a.max.y + EdgeEpsilon,
                    _                  => b.max.y >= a.min.y - EdgeEpsilon && b.min.y < a.min.y - EdgeEpsilon,
                };
                if (!across) continue;
                float s0 = Mathf.Max(lo, vertical ? b.min.y : b.min.x), s1 = Mathf.Min(hi, vertical ? b.max.y : b.max.x);
                if (s1 - s0 <= EdgeEpsilon) continue;
                spans.Add(new Vector2(s0, s1));
                names.Add($"'{other.SegmentId}' {(vertical ? "y" : "x")} {s0:0.#}..{s1:0.#}");
            }
            spans.Sort((p, q) => p.x.CompareTo(q.x));
            float covered = 0f, end = lo;
            foreach (var sp in spans)
            {
                float s0 = Mathf.Max(sp.x, end);
                if (sp.y > s0) { covered += sp.y - s0; end = sp.y; }
            }
            beyond = string.Join(", ", names);
            return covered;
        }

#if UNITY_EDITOR
        // Author-time only (editor): keep each edge's runtime targetScenePath in sync with its
        // editor-only SceneAsset, and surface misconfigurations early — cheaper than at runtime. The
        // authoritative runtime guard still lives in the router (DD4.1); this is LAYERED defence, not a
        // replacement, and intentionally goes beyond the spec letter (documented for the Rung 8 as-built).
        void OnValidate()
        {
            SyncAndWarn(ref _leftEdge,   SegmentEdge.Left);
            SyncAndWarn(ref _rightEdge,  SegmentEdge.Right);
            SyncAndWarn(ref _topEdge,    SegmentEdge.Top);
            SyncAndWarn(ref _bottomEdge, SegmentEdge.Bottom);
            SyncCameraSettings();
        }

        // Epic 6 (OQ-5): keep the settings slot's class in step with the camera mode.
        void SyncCameraSettings()
        {
            var wanted = IT.CameraSystem.CameraBehaviorRegistry.SettingsTypeFor(_cameraMode);
            if (wanted == null)
            {
                _cameraSettings = null;
                return;
            }
            if (_cameraSettings == null || _cameraSettings.GetType() != wanted)
                _cameraSettings = (IT.CameraSystem.CameraModeSettings)System.Activator.CreateInstance(wanted);
        }

        void SyncAndWarn(ref SegmentEdgeConfig cfg, SegmentEdge edge)
        {
            // SceneAsset (editor drag-drop) → runtime path string (the build-safe value Story 5.4 reads).
            cfg.targetScenePath = cfg.targetSceneAsset != null
                ? AssetDatabase.GetAssetPath(cfg.targetSceneAsset)
                : string.Empty;

            switch (cfg.behavior)
            {
                case EdgeBehavior.Transport when cfg.targetSegment == null:
                    Debug.LogWarning($"[SegmentConfig] '{name}' {edge} edge is Transport but has no targetSegment.", this);
                    break;
                case EdgeBehavior.Transport when cfg.targetSegment.gameObject.scene != gameObject.scene:
                    Debug.LogWarning($"[SegmentConfig] '{name}' {edge} edge Transport targetSegment is in a DIFFERENT scene — Transport must be same-scene (Ruling 1). Use a Scene edge for cross-scene destinations.", this);
                    break;
                case EdgeBehavior.Scene when string.IsNullOrEmpty(cfg.targetScenePath):
                    Debug.LogWarning($"[SegmentConfig] '{name}' {edge} edge is Scene but has no targetSceneAsset assigned.", this);
                    break;
            }
        }
#endif
    }
}
