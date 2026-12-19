using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using IT.Items;
using IT.Segments;
using IT.Segments.EditorTools;

namespace IT.Boot.EditorTools
{
    // SV-1 (owner-ruled 2026-12-19, R1 A-8): the content assets are GENERATED, not hand-written YAML.
    // The owner runs the menu once after the compile; the agent commits the output (the 5.5 bc05823
    // pattern). Re-running rebuilds the same assets from the same literals.
    //
    //   Assets/Resources/GameContent.prefab             — the production source: Player.prefab + all
    //                                                     eight item keys (ItemStateRegistry.KnownKeys)
    //   Assets/Resources/GameContent-SV1-Missing.prefab — TEST ONLY (pre-ship removal list): same table
    //                                                     with the sword and whip prefabs EMPTY, selected
    //                                                     via game-settings.json "contentPrefab" by the
    //                                                     SV1-3/-5/-7 rows
    //   Assets/Scenes/SV1NoHarness.unity                — Part C (OQ-4): the fixture WITHOUT the harness
    //                                                     (added to Build Settings). One segment 'S';
    //                                                     its bottom edge is a Scene edge to MP55EdgeB
    //                                                     'b-arrive'; default marker + 1 child point;
    //                                                     candle and bell pickups (rows SV1-4/-5/-6).
    public static class SV1ContentGenerator
    {
        const string PlayerPath = "Assets/Prefabs/Player/Player.prefab";
        const string ItemsDir = "Assets/Prefabs/Interactable/Items/";
        const string ResourcesDir = "Assets/Resources";

        // Durable key → item prefab file. Keys are the registry's constants (values never change).
        static readonly (string key, string file)[] ItemTable =
        {
            (ItemStateRegistry.KeyCandle,    "CandleItem.prefab"),
            (ItemStateRegistry.KeyKey,       "KeyItem.prefab"),
            (ItemStateRegistry.KeyMasterKey, "MasterKeyItem.prefab"),
            (ItemStateRegistry.KeyBell,      "BellItem.prefab"),
            (ItemStateRegistry.KeyPlank,     "PlankItem.prefab"),
            (ItemStateRegistry.KeyGrappling, "GrapplingHookItem.prefab"),
            (ItemStateRegistry.KeySword,     "SwordItem.prefab"),
            (ItemStateRegistry.KeyWhip,      "WhipItem.prefab"),
        };

        [MenuItem("Tools/SV-1: Generate content prefabs + fixture scene")]
        static void Generate()
        {
            if (!GenerateContentPrefabs()) return;
            GenerateFixtureScene();
            AssetDatabase.SaveAssets();
            Debug.Log("[SV1Generator] done — commit Assets/Resources/GameContent*.prefab (+ metas)" + FixtureNote);
        }

        static bool GenerateContentPrefabs()
        {
            var player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPath);
            if (player == null) { Debug.LogError($"[SV1Generator] missing {PlayerPath} — nothing generated."); return false; }
            var items = new List<(string key, GameObject prefab)>();
            foreach (var (key, file) in ItemTable)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ItemsDir + file);
                if (prefab == null) { Debug.LogError($"[SV1Generator] missing {ItemsDir}{file} (key '{key}') — nothing generated."); return false; }
                items.Add((key, prefab));
            }
            if (!AssetDatabase.IsValidFolder(ResourcesDir)) AssetDatabase.CreateFolder("Assets", "Resources");

            Build("GameContent", player, items, missing: null);
            Build("GameContent-SV1-Missing", player, items,
                  missing: new HashSet<string> { ItemStateRegistry.KeySword, ItemStateRegistry.KeyWhip });
            return true;
        }

        static void Build(string name, GameObject player, List<(string key, GameObject prefab)> items, HashSet<string> missing)
        {
            var go = new GameObject(name);
            try
            {
                var so = new SerializedObject(go.AddComponent<GameContent>());
                so.FindProperty("_playerPrefab").objectReferenceValue = player;
                var table = so.FindProperty("_itemPrefabs");
                table.arraySize = items.Count;
                for (int i = 0; i < items.Count; i++)
                {
                    var e = table.GetArrayElementAtIndex(i);
                    e.FindPropertyRelative("key").stringValue = items[i].key;
                    e.FindPropertyRelative("prefab").objectReferenceValue =
                        missing != null && missing.Contains(items[i].key) ? null : items[i].prefab;
                }
                so.ApplyModifiedPropertiesWithoutUndo();
                var path = $"{ResourcesDir}/{name}.prefab";
                PrefabUtility.SaveAsPrefabAsset(go, path);
                Debug.Log($"[SV1Generator] wrote {path} ({items.Count} keys{(missing != null ? $", empty: {string.Join(", ", missing)}" : "")})");
            }
            finally { Object.DestroyImmediate(go); }
        }

        // ── SV-1 Part C (OQ-4 ruled): the no-harness fixture ────────────────────────────────────
        const string FixturePath = "Assets/Scenes/SV1NoHarness.unity";
        const string MP55BPath = "Assets/Scenes/MP55EdgeB.unity";
        const string HudPath = "Assets/Prefabs/HUD/HUD.prefab";
        const string PickupDir = "Assets/Prefabs/Interactable/Item Holder/";
        const string FixtureNote = ", Assets/Scenes/SV1NoHarness.unity (+ meta) and ProjectSettings/EditorBuildSettings.asset";

        static void GenerateFixtureScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPath);
            var hud = AssetDatabase.LoadAssetAtPath<GameObject>(HudPath);
            var sceneB = AssetDatabase.LoadAssetAtPath<SceneAsset>(MP55BPath);
            var candle = AssetDatabase.LoadAssetAtPath<GameObject>(PickupDir + "Item PickUp candle.prefab");
            var bell = AssetDatabase.LoadAssetAtPath<GameObject>(PickupDir + "Item PickUp bell.prefab");
            if (player == null || hud == null || sceneB == null || candle == null || bell == null)
            {
                Debug.LogError($"[SV1Generator] fixture inputs missing: Player={player != null} HUD={hud != null} " +
                               $"MP55EdgeB={sceneB != null} candle pickup={candle != null} bell pickup={bell != null} — scene not generated.");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 6f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.12f, 0.14f);
            camGo.transform.position = new Vector3(0f, 0f, -10f);

            var p1 = (GameObject)PrefabUtility.InstantiatePrefab(player);   // scene-placed P1 (5.4 R2 fixture rule)
            p1.transform.position = new Vector3(-3f, -2f, 0f);
            PrefabUtility.InstantiatePrefab(hud);
            // DELIBERATELY NO PlayerStateDebugHarness (the point of this scene).

            var seg = MP55FixtureGenerator.Segment("S", Vector2.zero, new Color(1f, 0.45f, 0.45f));
            MP55FixtureGenerator.Edge(seg, "_bottomEdge", EdgeBehavior.Scene, scene: sceneB, spawnId: "b-arrive");
            MP55FixtureGenerator.Marker("", new Vector2(-2f, 0f), new[] { new Vector2(-2f, 1.2f) });
            MP55FixtureGenerator.Label(seg.transform, "No harness here (SV-1)", new Vector2(0f, 3.2f), 0.2f);

            var c = (GameObject)PrefabUtility.InstantiatePrefab(candle);
            c.transform.position = new Vector3(2f, 1.5f, 0f);
            var b = (GameObject)PrefabUtility.InstantiatePrefab(bell);
            b.transform.position = new Vector3(2f, -1.5f, 0f);

            EditorSceneManager.SaveScene(scene, FixturePath);
            if (!EditorBuildSettings.scenes.Any(s => s.path == FixturePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(FixturePath, true)).ToArray();
            Debug.Log($"[SV1Generator] wrote {FixturePath} (no harness; Scene edge ▼ MP55EdgeB 'b-arrive'; candle + bell pickups) and added it to Build Settings");
        }
    }
}
