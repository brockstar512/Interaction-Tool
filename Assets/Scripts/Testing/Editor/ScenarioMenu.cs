using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using IT.Testing;

namespace IT.Testing.EditorTools
{
    // TS.1 R4 (OQ-7(b), owner-ruled 2026-12-14): Editor entry for a scenario's declared
    // bootPath. "Play active scenario" points playModeStartScene at Boot (bootstrap) or the
    // declared startScene (direct), then enters Play. The override is CLEARED on return to
    // Edit mode, so an ordinary Play afterwards starts from the open scene exactly as before
    // (condition 1: behaviour identical with no scenario).
    [InitializeOnLoad]
    static class ScenarioMenu
    {
        const string SetByUsKey = "IT.Testing.ScenarioMenu.setStartScene";

        static ScenarioMenu()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(SetByUsKey, false))
                {
                    EditorSceneManager.playModeStartScene = null;
                    SessionState.SetBool(SetByUsKey, false);
                }
            };
        }

        [MenuItem("Scenarios/Play active scenario")]
        static void PlayActive()
        {
            var dir = ScenarioPaths.ScenariosDir;
            var pointer = Path.Combine(dir, "active.txt");
            // TS.2 (OQ-1 (b)): line 1 is the scenario file; an optional line 2 "row=<id>" is the
            // runtime runner's start row (ScenarioRunner.Init) and is ignored here. Reading the
            // whole file broke Play as soon as line 2 was present (fix 2026-12-16).
            var lines = File.Exists(pointer) ? File.ReadAllLines(pointer) : new string[0];
            var name = lines.Length > 0 ? lines[0].Trim() : "";
            if (string.IsNullOrEmpty(name))
            {
                Debug.LogWarning($"[Scenario] no active scenario — write a file name into {pointer}");
                return;
            }
            var file = Path.Combine(dir, name);
            if (!File.Exists(file)) { Debug.LogError($"[Scenario] active scenario '{file}' not found"); return; }

            ScenarioFile s;
            try { s = JsonUtility.FromJson<ScenarioFile>(File.ReadAllText(file)); }
            catch (System.Exception e) { Debug.LogError($"[Scenario] '{name}' does not parse — {e.Message}"); return; }
            if (s == null) { Debug.LogError($"[Scenario] '{name}' is empty"); return; }

            string scenePath = null;
            var scenes = EditorBuildSettings.scenes;
            if (s.meta.bootPath == "bootstrap")
            {
                if (scenes.Length > 0) scenePath = scenes[0].path;   // build index 0 = Bootstrap
            }
            else
            {
                foreach (var sc in scenes)
                    if (Path.GetFileNameWithoutExtension(sc.path) == s.meta.startScene) { scenePath = sc.path; break; }
            }
            var asset = scenePath != null ? AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath) : null;
            if (asset == null)
            {
                Debug.LogError($"[Scenario] cannot resolve the start scene for bootPath '{s.meta.bootPath}' / startScene '{s.meta.startScene}' in Build Settings");
                return;
            }
            EditorSceneManager.playModeStartScene = asset;
            SessionState.SetBool(SetByUsKey, true);
            Debug.Log($"[Scenario] Play → '{scenePath}' for scenario '{name}' ({s.meta.bootPath})");
            EditorApplication.isPlaying = true;
        }

        [MenuItem("Scenarios/Reveal TestScenarios folder")]
        static void Reveal()
        {
            Directory.CreateDirectory(ScenarioPaths.ScenariosDir);
            EditorUtility.RevealInFinder(ScenarioPaths.ScenariosDir);
        }
    }
}
