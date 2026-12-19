using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using IT.Items;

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

        // SV-1 Part C adds the no-harness fixture scene here.
        static void GenerateFixtureScene() { }
        const string FixtureNote = "";
    }
}
