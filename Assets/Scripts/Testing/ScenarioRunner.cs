#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using IT.Boot;
using IT.Core.Save;
using IT.Player.Control;
using IT.Player.Persistence;

namespace IT.Testing
{
    // TS.1 R3 (DD2/DD3/DD5 + OQ-2/4/7, owner-ruled 2026-12-14): the JSON scenario loader.
    // SETUP ONLY: it puts the game into a declared state, checks fixtures, and records the
    // sitting (DD10). PASS/FAIL stays the owner's call. Rows are text only (OQ-8(a)); TS.2
    // shows them on screen and records the owner's per-row result (GuidedRows).
    //
    // GATES: this file compiles only in the Editor / development builds (DD2), and the pointer
    // file is read only in the Editor (OQ-2(b)). An empty/missing TestScenarios/active.txt =
    // INERT: no file written, no static set, no callback subscribed (R1 S-3, condition 1).
    //
    // HARD CONSTRAINT (owner, 4.6.2 open): READS PlayerRoster / never changes PauseMenu,
    // PlayerRoster or LocationTransporter. Never sets the DD10 threading statics (H-1).
    //
    // FAIL-LOUD (OQ-R1-2 ruled): a failed assertion = Debug.LogError + outcome-log entry + the
    // screen prompt, AND the scenario STOPS (no further declared state is applied).
    public static class ScenarioRunner
    {
        public static bool Active { get; private set; }

        static ScenarioFile _s;
        static bool _stopped;
        static bool _startSceneReached;
        static bool _sawBoot;
        static ScenarioHost _host;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init()
        {
#if UNITY_EDITOR
            var root = ScenarioPaths.ScenariosDir;
            var pointer = Path.Combine(root, "active.txt");
            if (!File.Exists(pointer)) return;                      // INERT
            // TS.2 (OQ-1 (b) ruled): line 1 = scenario file; optional line 2 = "row=<id>" (start row).
            var lines = File.ReadAllLines(pointer);
            var name = lines.Length > 0 ? lines[0].Trim() : "";
            if (string.IsNullOrEmpty(name)) return;                 // INERT
            string startRow = null;
            if (lines.Length > 1 && lines[1].Trim().StartsWith("row="))
                startRow = lines[1].Trim().Substring(4).Trim();
            Begin(root, name, startRow);
#endif
        }

        static GuidedRows _rows;

        static void Begin(string root, string fileName, string startRow)
        {
            Active = true;
            _stopped = false;
            _startSceneReached = false;
            _sawBoot = false;
            _host = new GameObject("[ScenarioRunner]").AddComponent<ScenarioHost>();
            UnityEngine.Object.DontDestroyOnLoad(_host.gameObject);

            // Parse first; the log is named for the scenario id (or the file name if unparsed).
            string parseError = null;
            try
            {
                _s = JsonUtility.FromJson<ScenarioFile>(File.ReadAllText(Path.Combine(root, fileName)));
                if (_s == null) parseError = "empty or non-object JSON";
            }
            catch (Exception e) { parseError = $"{e.GetType().Name}: {e.Message}"; }
            if (_s == null) _s = new ScenarioFile();
            if (string.IsNullOrEmpty(_s.meta.id)) _s.meta.id = Path.GetFileNameWithoutExtension(fileName);

            OutcomeLog.Open(Path.Combine(root, "Logs"), _s.meta.id);

            // TS.2: the on-screen rows (overlay on the DDOL host; rows start at setup complete).
            _rows = _host.gameObject.AddComponent<GuidedRows>();
            _rows.Init(_s, startRow);

            // OQ-4(b): redirect ALL save IO into the sandbox FIRST, so even a stopped scenario can
            // never write a real save. Wiped per start unless meta.keepSandbox (OQ-R1-4).
            var sandbox = Path.Combine(root, "Sandbox", OutcomeSafe(_s.meta.id));
            try
            {
                if (!_s.meta.keepSandbox && Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
                Directory.CreateDirectory(sandbox);
                SaveFile.SetScenarioRoot(sandbox);
            }
            catch (Exception e)
            {
                OutcomeLog.Header(_s, ScenarioPaths.ProjectRoot, "(sandbox failed)");
                Fail("sandbox", $"could not prepare '{sandbox}' — {e.GetType().Name}: {e.Message}");
                return;
            }
            OutcomeLog.Header(_s, ScenarioPaths.ProjectRoot, sandbox);
            Debug.Log($"[Scenario] loaded '{_s.meta.id}' ({_s.meta.bootPath}) from '{fileName}' — outcome log → {OutcomeLog.FilePath}");

            if (parseError != null) { Fail("parse", $"'{fileName}': {parseError}"); return; }
            if (_s.meta.bootPath != "direct" && _s.meta.bootPath != "bootstrap")
            { Fail("bootPath", $"'{_s.meta.bootPath}' — must be \"direct\" or \"bootstrap\""); return; }
            if (!Check("startScene loadable", FixtureAssertions.SceneLoadable(_s.meta.startScene, out var d0), d0)) return;

            // DD11 BEFORE the device preference is applied (a stale pad would be Gamepad.current).
            bool padsOk = FixtureAssertions.GamepadIdentity(_s.meta.allowSameModelPads, _s.assert.maxGamepads, out var d1, out var warn);
            if (warn != null) { Debug.LogWarning($"[Scenario] {warn}"); OutcomeLog.Event(warn); }
            if (!Check("gamepad identity (DD11)", padsOk, d1)) return;

            // ActiveSlot clamps against SystemsRoot config (else FallbackSaveSlotLimit = 1), so the
            // systems must exist first. EnsureSystems is idempotent — safe in either order vs BootGuard.
            BootInit.EnsureSystems();

            foreach (var slot in _s.state.saveSlots)
            {
                if (slot == null || slot.save == null) { Fail("saveSlots", "an entry has no save object"); return; }
                if (slot.save.dtoVersion == 0) slot.save.dtoVersion = SaveGameDTO.CurrentVersion;
                if (!SaveFile.WriteAtomic(slot.slot, PlayerStateBuilder.SerializeSaveGame(slot.save), out var reason))
                { Fail("saveSlots", $"slot {slot.slot} write failed — {reason}"); return; }
                Debug.Log($"[Scenario] sandbox slot {slot.slot} written → {SaveFile.PathToFile(slot.slot)}");
            }

            if (_s.state.activeSlot > 0)
            {
                SessionInfo.ActiveSlot = _s.state.activeSlot;
                if (!Check("activeSlot", SessionInfo.ActiveSlot == _s.state.activeSlot,
                    $"requested {_s.state.activeSlot}, got {SessionInfo.ActiveSlot} (saveSlotLimit clamp?)")) return;
            }

            if (!string.IsNullOrEmpty(_s.state.preferredPrimaryDevice))
            {
                var pref = _s.state.preferredPrimaryDevice;
                if (pref != "keyboard" && pref != "gamepad") { Fail("preferredPrimaryDevice", $"'{pref}' — must be \"keyboard\" or \"gamepad\""); return; }
                SessionInfo.PreferredPrimaryDevice = pref;
                Debug.Log($"[Scenario] P1 device preference set → '{pref}'");
            }

            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (_stopped || _startSceneReached) { SceneManager.sceneLoaded -= OnSceneLoaded; return; }
            bool isBoot = scene.buildIndex == 0;
            if (isBoot)
            {
                if (_s.meta.bootPath != "bootstrap")
                    Fail("bootPath", $"scenario is \"direct\" but Play entered through Boot — use Scenarios ▸ Play active scenario");
                _sawBoot = true;
                return;   // bootstrap: wait for Boot to load the gameplay scene
            }
            if (_s.meta.bootPath == "bootstrap" && !_sawBoot)
            {
                Fail("bootPath", $"scenario is \"bootstrap\" but Play entered '{scene.name}' directly (no save read) — use Scenarios ▸ Play active scenario");
                return;
            }
            if (scene.name != _s.meta.startScene)
            {
                Fail("startScene", $"landed in '{scene.name}', scenario declares '{_s.meta.startScene}'" +
                    (_s.meta.bootPath == "bootstrap" ? " (Boot loads the save's scene — check the slot's currentSceneId)" : " — use Scenarios ▸ Play active scenario"));
                return;
            }
            _startSceneReached = true;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            OutcomeLog.Event($"start scene reached: '{scene.name}' (frame {Time.frameCount})");
            _host.StartCoroutine(InScene());
        }

        static IEnumerator InScene()
        {
            yield return null;   // SpawnMarker registers in Start
            yield return null;
            if (_s.assert.levelConfigPresent && !Check("levelConfigPresent", FixtureAssertions.LevelConfigPresent(out var d2), d2)) yield break;
            if (_s.assert.markers.Count > 0 && !Check("markers", FixtureAssertions.Markers(_s.assert.markers, out var d3), d3)) yield break;

            if (_s.state.hasP1)
            {
                // DD5 + a design catch at build: Restore(Load) normalizes to ACTIVE, so applying it to
                // a device-less P1 (waiting for first input) would leave a deaf Active P1 that the
                // first-input seat can no longer find. Wait until P1 is SEATED, then one frame.
                PlayerWrapper p1 = null;
                bool announced = false;
                float waitStart = Time.unscaledTime;
                while (true)
                {
                    if (_stopped) yield break;
                    p1 = FindP1();
                    if (p1 != null && p1.PairedDevice != null && p1.State == WrapperState.Active) break;
                    if (!announced)
                    {
                        Debug.Log("[Scenario] waiting for P1 to be seated (press a button on P1's device) before applying the declared P1 state");
                        announced = true;
                    }
                    if (Time.unscaledTime - waitStart > 300f) { Fail("p1", "P1 not seated within 300 s — declared state NOT applied"); yield break; }
                    yield return null;
                }
                yield return null;   // DD4 contract: after the wrapper's Start
                var dto = _s.state.p1;
                PlayerStateBuilder.Restore(in dto, p1, RestoreMode.Load, PlayerRoster.TryGetInstance()?.RestoreProvider);
                var msg = $"P1 declared state applied (Restore Load, policy-free) — hp {dto.currentHealth}, lives {dto.lives}, " +
                          $"items {(dto.items != null ? dto.items.Count : 0)}, statuses {(dto.activeStatuses != null ? dto.activeStatuses.Count : 0)}";
                Debug.Log($"[Scenario] {msg}");
                OutcomeLog.Event(msg);
            }

            Debug.Log($"[Scenario] setup complete — {_s.rows.Count} row(s) in the outcome log header; the owner observes.");
            OutcomeLog.Event("setup complete");
            if (_rows != null) _rows.BeginRows();   // TS.2: rows on screen from here
        }

        static PlayerWrapper FindP1()
        {
            var roster = PlayerRoster.TryGetInstance();
            if (roster == null) return null;
            foreach (var w in roster.Wrappers)
                if (w != null && w.PlayerId == "P1") return w;
            return null;
        }

        static bool Check(string name, bool pass, string detail)
        {
            if (!pass) { Fail(name, detail); return false; }
            Debug.Log($"[Scenario] assert PASS '{name}': {detail}");
            OutcomeLog.Assert(name, true, detail);
            return true;
        }

        // OQ-R1-2 ruled: LogError + outcome-log entry + screen prompt, and STOP.
        static void Fail(string name, string detail)
        {
            if (_stopped) return;
            _stopped = true;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Debug.LogError($"[Scenario] FIXTURE FAIL '{name}': {detail} — scenario STOPPED (no further declared state applied).");
            OutcomeLog.Assert(name, false, detail);
            OutcomeLog.Event("scenario stopped");
            if (_rows != null) _rows.ShowStopped(name);
            if (_host != null) _host.StartCoroutine(ShowFailPrompt(name, detail));
        }

        // The prompt surface registers with a scene's PresentationRoot, so it may not exist yet
        // (BeforeSceneLoad). Poll unscaled for up to ~30 s; the LogError + log entry stand regardless.
        static IEnumerator ShowFailPrompt(string name, string detail)
        {
            float start = Time.unscaledTime;
            while (Time.unscaledTime - start < 30f)
            {
                var screen = SystemsRoot.Instance?.Presentation?.Screen;
                if (screen != null)
                {
                    screen.Enqueue(new IT.Presentation.PromptRequest
                    {
                        Title = "SCENARIO FIXTURE FAILED",
                        Body = $"{name}: {detail}\n\nThe scenario stopped. See the outcome log.",
                        // TS.2 (ADDED ruling): a fixture failure EXITS Play instead of carrying on in
                        // whatever scene the Editor had open. The prompt stays until read.
                        Options = new (string, Action)[] { ("OK — exit Play", ExitPlay) },
                    });
                    yield break;
                }
                yield return null;
            }
            ExitPlay();   // no prompt surface appeared: the LogError + outcome log stand; leave Play
        }

        static void ExitPlay()
        {
            Debug.Log("[Scenario] exiting Play mode after the fixture failure");
#if UNITY_EDITOR
            UnityEditor.EditorApplication.ExitPlaymode();
#endif
        }

        static string OutcomeSafe(string id)
        {
            var chars = id.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '-' && chars[i] != '_') chars[i] = '-';
            return new string(chars);
        }
    }

    // Coroutine host only (DDOL, created only when a scenario is active).
    sealed class ScenarioHost : MonoBehaviour { }

    public static class ScenarioPaths
    {
        // <Unity project root>/TestScenarios — outside Assets/, never imported, never shipped.
        public static string ProjectRoot => Directory.GetParent(Application.dataPath).FullName;
        public static string ScenariosDir => Path.Combine(ProjectRoot, "TestScenarios");
    }
}
#endif
