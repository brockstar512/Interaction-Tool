using UnityEngine;
using UnityEngine.SceneManagement;

namespace IT.Presentation
{
    // 4.6.1 (DD2, DQ-2(c) ruled): the scene-local presentation host — dies with its
    // scene, re-created on load. ENSURED PER SCENE BY CODE: the OQ-G(3) consequence
    // of the scene-placed ruling (substance preserved — direct-play retains
    // presentation + scene-local lifetime — with ZERO owner authoring; the ensure
    // hook is armed once by Presentation.Awake). R2 ships the Canvas skeleton;
    // the Surface-2 window module arrives at R3 and registers through here.
    // Visual reskin of all code-built UI = NAMED DEBT (owner-ruled, post-v1/polish).
    public class PresentationRoot : MonoBehaviour
    {
        public Canvas ScreenCanvas { get; private set; }

        static bool _ensureArmed;
        internal static void ArmEnsurePerScene()
        {
            if (_ensureArmed) return;   // domain reload resets — armed once per session
            _ensureArmed = true;
            SceneManager.sceneLoaded += (scene, mode) => Ensure();
            Ensure();   // the scene we are already in (direct-play retention, live)
        }

        static void Ensure()
        {
            // 4.6.1 R6.1 (Session A defect, lifetime half): NEVER ensure in the Boot
            // scene (build index 0 by documented layout — GameBootstrap header; the
            // Continue path's LoadScene(0) relies on the same fact). A root there
            // lives only until the boot LoadScene — long enough for its module to
            // CONSUME a boot notice and die with it (the observed loss). The
            // sceneLoaded hook creates the gameplay root; direct-play scenes have
            // buildIndex != 0 (or -1 unbuilt) and keep the immediate ensure.
            if (SceneManager.GetActiveScene().buildIndex == 0) return;
            if (FindFirstObjectByType<PresentationRoot>() != null) return;
            new GameObject("PresentationRoot").AddComponent<PresentationRoot>();
        }

        void Awake()
        {
            var canvasGo = new GameObject("ScreenCanvas");
            canvasGo.transform.SetParent(transform, false);
            ScreenCanvas = canvasGo.AddComponent<Canvas>();
            ScreenCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Quality audit #38 (owner-authorized fix 2026-12-16): the default CanvasScaler is
            // Constant Pixel Size, so 18-28 px prompt text stayed tiny on a large Game view.
            // Scale with the screen against a 1280x720 reference (fonts are authored for that):
            // 1080p draws 1.5x, 1440p 2x, 720p 1x. Match 0.5 = width and height count equally.
            var scaler = canvasGo.AddComponent<UnityEngine.UI.CanvasScaler>();
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, 720f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<UnityEngine.UI.GraphicRaycaster>();
        }

        ScreenPromptModule _screenModule;
        WorldPromptModule _worldModule;    // 4.6.4 W-R2: Surface 1
        ScreenFxModule _fxModule;          // 4.6.4 W-R2: Surface 4

        void OnEnable()
        {
            // R3: build + register the Surface-2 module (constraint 1: the coordinator
            // gets a handle, never internals). 4.6.4 adds Surfaces 1+4 the same way.
            if (_screenModule == null)
                _screenModule = gameObject.AddComponent<ScreenPromptModule>();
            if (_worldModule == null)
                _worldModule = gameObject.AddComponent<WorldPromptModule>();
            if (_fxModule == null)
                _fxModule = gameObject.AddComponent<ScreenFxModule>();
            // 4.6.2 R2 (OQ-A ruled IN): the pause menu rides the same scene-local
            // root — inert wherever no paired players exist (Title, boot).
            if (GetComponent<PauseMenu>() == null)
                gameObject.AddComponent<PauseMenu>();
            // Debug-menu R2: window consumer #4 — the opener is dev-gated inside.
            if (GetComponent<DebugMenu>() == null)
                gameObject.AddComponent<DebugMenu>();
            var coordinator = IT.Boot.SystemsRoot.Instance != null
                ? IT.Boot.SystemsRoot.Instance.Presentation : null;
            coordinator?.Register((IScreenPromptModule)_screenModule);
            coordinator?.Register((IWorldPromptModule)_worldModule);
            coordinator?.Register((IScreenFxModule)_fxModule);
            Debug.Log($"[Presentation] PresentationRoot ready in '{gameObject.scene.name}' — Screen module {(coordinator != null ? "registered" : "built (no coordinator — direct-play pre-boot?)")}.");
        }

        void OnDisable()
        {
            var coordinator = IT.Boot.SystemsRoot.Instance != null
                ? IT.Boot.SystemsRoot.Instance.Presentation : null;
            if (_screenModule != null) coordinator?.Deregister((IScreenPromptModule)_screenModule);
            if (_worldModule != null) coordinator?.Deregister((IWorldPromptModule)_worldModule);
            if (_fxModule != null) coordinator?.Deregister((IScreenFxModule)_fxModule);
        }
    }
}
