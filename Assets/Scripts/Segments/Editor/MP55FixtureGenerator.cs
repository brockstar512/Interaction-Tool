#if UNITY_EDITOR
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using IT.Interactables;
using IT.Player.Control;
using IT.Player.Persistence;

namespace IT.Segments.EditorTools
{
    // Story 5.5 R5 (OQ-R1-1 ruled 2026-12-16): one click builds the two sweep fixture scenes, the
    // 4.6.1 Title-generator pattern. The owner checks the result in row MP-R-0. Re-running OVERWRITES
    // both scenes (they are fixtures, not content). Geometry stays scene data (C-B); the scenario JSON
    // only names the scene.
    //
    // MP55EdgeA (10 x 8 segments):   D (locked Slide in from A's top)
    //                                A ── Slide ──► B ── Transport 'c-arrive' ──► C ── Scene ▼ MP55EdgeB 'b-arrive'
    //   A: default marker + 2 child points; doors "Door to C" (→ c-arrive) and "Door: single point" (→ a-single)
    //   B: Left = Slide (back to A); Top = Transport → A with the UNKNOWN id 'nope' (OQ-5(a) fallback)
    //   B: also marker 'a-single' with no children (moved from C at the 5.5 sweep so the two doors land visibly apart)
    //   C: marker 'c-arrive' + 3 child points (4 points)
    // MP55EdgeB: segment E (Top = Scene → MP55EdgeA 'c-arrive'); default marker + 1 child; 'b-arrive' + 3.
    // Both: a scene-placed P1 (5.4 R2 fixture rule), the HUD prefab, the PlayerStateDebugHarness with
    // its Player Prefab (direct play has no other source: without it P2 is not carried and nobody
    // respawns), and an orthographic camera framing every segment.
    static class MP55FixtureGenerator
    {
        const string PathA = "Assets/Scenes/MP55EdgeA.unity";
        const string PathB = "Assets/Scenes/MP55EdgeB.unity";
        const string PlayerPrefabPath = "Assets/Prefabs/Player/Player.prefab";
        const string HudPrefabPath = "Assets/Prefabs/HUD/HUD.prefab";
        static readonly Vector2 SegSize = new Vector2(10f, 8f);

        [MenuItem("Tools/5.5: Generate edge fixture scenes (MP55EdgeA + MP55EdgeB)")]
        static void Generate()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            var hud = AssetDatabase.LoadAssetAtPath<GameObject>(HudPrefabPath);
            if (player == null || hud == null)
            {
                Debug.LogError($"[MP55] missing prefab(s): Player={(player != null)} HUD={(hud != null)} — nothing generated.");
                return;
            }

            // Pass 1: both scenes exist as assets, so each can reference the other's SceneAsset.
            foreach (var p in new[] { PathA, PathB })
            {
                var s = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                EditorSceneManager.SaveScene(s, p);
            }
            var assetA = AssetDatabase.LoadAssetAtPath<SceneAsset>(PathA);
            var assetB = AssetDatabase.LoadAssetAtPath<SceneAsset>(PathB);

            BuildA(player, hud, assetB);
            BuildB(player, hud, assetA);

            foreach (var p in new[] { PathA, PathB })
                if (!EditorBuildSettings.scenes.Any(s => s.path == p))
                    EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(p, true)).ToArray();

            EditorSceneManager.OpenScene(PathA, OpenSceneMode.Single);
            Debug.Log("[MP55] generated MP55EdgeA + MP55EdgeB and added both to Build Settings. Check them in row MP-R-0.");
        }

        static void BuildA(GameObject player, GameObject hud, SceneAsset sceneB)
        {
            var scene = EditorSceneManager.OpenScene(PathA, OpenSceneMode.Single);
            Common(player, hud, new Vector3(10f, 4f, -10f), 9f, new Vector3(-3f, -2f, 0f));

            var a = Segment("A", new Vector2(0f, 0f), new Color(0.3f, 0.6f, 1f));
            var b = Segment("B", new Vector2(10f, 0f), new Color(0.3f, 1f, 0.5f));
            var c = Segment("C", new Vector2(20f, 0f), new Color(1f, 0.8f, 0.3f));
            var d = Segment("D", new Vector2(0f, 8f), new Color(0.7f, 0.7f, 0.7f));

            Edge(a, "_rightEdge", EdgeBehavior.Slide);
            Edge(a, "_topEdge", EdgeBehavior.Slide);
            var lockSo = new SerializedObject(a.gameObject.AddComponent<SegmentLock>());   // no source → fail-closed (5.3 V11)
            lockSo.FindProperty("_gatesTop").boolValue = true;
            lockSo.ApplyModifiedPropertiesWithoutUndo();

            Edge(b, "_leftEdge", EdgeBehavior.Slide);
            Edge(b, "_rightEdge", EdgeBehavior.Transport, target: c, spawnId: "c-arrive");
            Edge(b, "_topEdge", EdgeBehavior.Transport, target: a, spawnId: "nope");

            Edge(c, "_bottomEdge", EdgeBehavior.Scene, scene: sceneB, spawnId: "b-arrive");
            d.gameObject.AddComponent<SegmentConfig>();   // all Seamless

            Marker("", new Vector2(-2f, 0f), new[] { new Vector2(-2f, 1.2f), new Vector2(-2f, -1.2f) });
            Marker("c-arrive", new Vector2(19f, 0f), new[] { new Vector2(20.2f, 0f), new Vector2(19f, 1.2f), new Vector2(20.2f, 1.2f) });
            Marker("a-single", new Vector2(10f, -2.5f), new Vector2[0]);   // Segment B: visibly apart from Door C's landing in C (MP-R-5, sweep 12-19)

            Door("Door C", "Door to C", new Vector2(2.5f, 2.5f), "", "c-arrive");
            Door("Door Single", "Door: single point", new Vector2(2.5f, -2.5f), "", "a-single");

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        static void BuildB(GameObject player, GameObject hud, SceneAsset sceneA)
        {
            var scene = EditorSceneManager.OpenScene(PathB, OpenSceneMode.Single);
            Common(player, hud, new Vector3(0f, 0f, -10f), 6f, new Vector3(-3f, -2f, 0f));
            var e = Segment("E", Vector2.zero, new Color(0.8f, 0.5f, 1f));
            Edge(e, "_topEdge", EdgeBehavior.Scene, scene: sceneA, spawnId: "c-arrive");
            Marker("", new Vector2(-2f, 0f), new[] { new Vector2(-2f, 1.2f) });
            Marker("b-arrive", new Vector2(1.5f, 0f), new[] { new Vector2(2.7f, 0f), new Vector2(1.5f, 1.2f), new Vector2(2.7f, 1.2f) });
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        // Camera, scene-placed P1, HUD, harness.
        static void Common(GameObject player, GameObject hud, Vector3 camPos, float camSize, Vector3 p1Pos)
        {
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = camSize;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.12f, 0.14f);
            camGo.transform.position = camPos;

            var p1 = (GameObject)PrefabUtility.InstantiatePrefab(player);
            p1.transform.position = p1Pos;
            PrefabUtility.InstantiatePrefab(hud);

            // SV-1: the harness no longer has a _playerPrefab slot (GameContent supplies the prefab).
            new GameObject("PlayerStateDebugHarness").AddComponent<PlayerStateDebugHarness>();
        }

        // SV-1 Part C reuses Segment / Edge / Marker / Label (internal, behaviour unchanged).
        internal static SegmentBounds Segment(string id, Vector2 center, Color tint)
        {
            var go = new GameObject($"Segment {id}");
            go.transform.position = center;
            var seg = go.AddComponent<SegmentBounds>();
            var so = new SerializedObject(seg);
            so.FindProperty("_segmentId").stringValue = id;
            so.ApplyModifiedPropertiesWithoutUndo();
            var rect = seg.Shape as IT.Core.Shapes.RectShape;
            if (rect != null) { rect.Center = Vector2.zero; rect.Size = SegSize; }
            EditorUtility.SetDirty(seg);

            // Visible in the Game view: a faint tinted panel + the id (the sweep person needs to see edges).
            var bg = new GameObject("Panel");
            bg.transform.SetParent(go.transform, false);
            var sr = bg.AddComponent<SpriteRenderer>();
            sr.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            sr.drawMode = SpriteDrawMode.Sliced;
            sr.size = SegSize - new Vector2(0.1f, 0.1f);
            sr.color = new Color(tint.r, tint.g, tint.b, 0.18f);
            sr.sortingOrder = -100;
            Label(go.transform, id, new Vector2(-SegSize.x * 0.5f + 0.6f, SegSize.y * 0.5f - 0.6f), 0.25f);
            return seg;
        }

        internal static void Edge(SegmentBounds seg, string field, EdgeBehavior behavior,
                         SegmentBounds target = null, SceneAsset scene = null, string spawnId = "")
        {
            var cfg = seg.GetComponent<SegmentConfig>() ?? seg.gameObject.AddComponent<SegmentConfig>();
            var so = new SerializedObject(cfg);
            var e = so.FindProperty(field);
            e.FindPropertyRelative("behavior").enumValueIndex = (int)behavior;
            e.FindPropertyRelative("targetSegment").objectReferenceValue = target;
            e.FindPropertyRelative("targetSceneAsset").objectReferenceValue = scene;
            e.FindPropertyRelative("targetScenePath").stringValue = scene != null ? AssetDatabase.GetAssetPath(scene) : "";
            e.FindPropertyRelative("spawnPointId").stringValue = spawnId;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        internal static void Marker(string id, Vector2 pos, Vector2[] children)
        {
            var go = new GameObject(string.IsNullOrEmpty(id) ? "SpawnMarker (default)" : $"SpawnMarker {id}");
            go.transform.position = pos;
            var so = new SerializedObject(go.AddComponent<SpawnMarker>());
            so.FindProperty("_id").stringValue = id;
            so.ApplyModifiedPropertiesWithoutUndo();
            for (int i = 0; i < children.Length; i++)
            {
                var c = new GameObject($"Point {i + 1}");
                c.transform.SetParent(go.transform, true);
                c.transform.position = children[i];
            }
        }

        static void Door(string name, string label, Vector2 pos, string targetScene, string spawnId)
        {
            var go = new GameObject(name);
            go.transform.position = pos;
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            sr.drawMode = SpriteDrawMode.Sliced;
            sr.size = new Vector2(1f, 1f);
            sr.color = new Color(0.6f, 0.35f, 0.15f);
            go.AddComponent<BoxCollider2D>().size = new Vector2(1f, 1f);
            var so = new SerializedObject(go.AddComponent<TransportDoor>());
            so.FindProperty("_targetScene").stringValue = targetScene;
            so.FindProperty("_spawnPointId").stringValue = spawnId;
            so.ApplyModifiedPropertiesWithoutUndo();
            Label(go.transform, label, new Vector2(0f, 0.9f), 0.2f);
        }

        internal static void Label(Transform parent, string text, Vector2 local, float size)
        {
            var go = new GameObject($"Label {text}");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = local;
            var tm = go.AddComponent<TextMesh>();
            tm.text = text;
            tm.characterSize = size;
            tm.fontSize = 32;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            go.GetComponent<MeshRenderer>().sharedMaterial = tm.font.material;
        }
    }
}
#endif
