#if UNITY_EDITOR
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using IT.Segments;
using IT.Segments.EditorTools;

namespace IT.CameraSystem.EditorTools
{
    // Epic 6 (R1 §1): the camera fixture, GENERATED (the MP55 / SV1NoHarness pattern). The owner runs the
    // menu once after Cmd+R; the agent commits the output. One camera of size 5, no harness.
    //
    //   F  grey    Fixed (1)         16×9  centre (0, 0)     right: Seamless → D; bottom: Seamless → L
    //   D  blue    DeadzoneFollow(3) 30×16 centre (23, 0)    right: Seamless → W; marker 'd-arrive'
    //   W  green   AlwaysFollow (4)  30×16 centre (53, 0)    right: Slide → S1
    //   S1 brown   SegmentSlide (9)  16×9  centre (76, 0)    left: Slide → W; right: Slide → S2
    //   S2 orange  SegmentSlide (9)  16×9  centre (92, 0)    left: Slide → S1; bottom: Transport → D 'd-arrive';
    //                                                        right: Slide → H1 (Story 6.6)
    //   L  red     FixedLocked (2)   16×9  centre (0, -9)    top: Seamless → F; left: Slide, LOCKED (no source)
    //   Story 6.6 (Slide-hold, mode 11; owner 2026-12-26), right of S2:
    //   H1 violet  SlideHold (11)    18×10 centre (109, 0)   left: Slide → S2; right: Slide → H2; bottom: Slide → H3;
    //                                                        marker 'h-arrive' (109, 0)
    //   H2 pink    SlideHold (11)    18×10 centre (127, 3)   left: Slide → H1 (sits 3 higher: the screens do not line up)
    //   H3 teal    SlideHold (11)    18×20 centre (109, -15) top: Slide → H1; bottom: Transport → H1 'h-arrive' (larger than the view)
    //
    // D and W carry a dot grid so camera motion (and any shimmer, 6.4) is visible; so do H1-H3.
    // Players block (owner 2026-12-26): a TestVehicle at (34, 5) and a push block at (34, -5), in blue.
    // The camera carries the Editor-only DeadzoneOutline (Game view Gizmos on).
    public static class CAM6FixtureGenerator
    {
        const string ScenePath = "Assets/Scenes/CAM6Test.unity";
        const string PlayerPath = "Assets/Prefabs/Player/Player.prefab";
        const string HudPath = "Assets/Prefabs/HUD/HUD.prefab";
        const string VehiclePath = "Assets/Prefabs/Vehicles/TestVehicle.prefab";
        const string PushBlockPath = "Assets/Prefabs/Interactable/Interactable/Moveable.prefab";

        [MenuItem("Tools/Epic 6: Generate camera fixture scene (CAM6Test)")]
        static void Generate()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var player = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPath);
            var hud = AssetDatabase.LoadAssetAtPath<GameObject>(HudPath);
            var vehicle = AssetDatabase.LoadAssetAtPath<GameObject>(VehiclePath);
            var pushBlock = AssetDatabase.LoadAssetAtPath<GameObject>(PushBlockPath);
            if (player == null || hud == null || vehicle == null || pushBlock == null)
            {
                Debug.LogError($"[CAM6Generator] missing prefab(s): Player={player != null} HUD={hud != null} " +
                               $"TestVehicle={vehicle != null} Moveable={pushBlock != null} — nothing generated.");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 5f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.12f, 0.14f);
            camGo.transform.position = new Vector3(0f, 0f, -10f);
            camGo.AddComponent<DeadzoneOutline>();   // Editor-only outline (owner-authorized 2026-12-25)

            var p1 = (GameObject)PrefabUtility.InstantiatePrefab(player);
            p1.transform.position = new Vector3(-4f, -1f, 0f);
            PrefabUtility.InstantiatePrefab(hud);

            var f  = Seg("F",  new Vector2(0f, 0f),  new Vector2(16f, 9f),  new Color(0.7f, 0.7f, 0.7f), CameraMode.Fixed,          "grey — Fixed");
            var d  = Seg("D",  new Vector2(23f, 0f), new Vector2(30f, 16f), new Color(0.3f, 0.6f, 1f),   CameraMode.DeadzoneFollow, "blue — Deadzone");
            var w  = Seg("W",  new Vector2(53f, 0f), new Vector2(30f, 16f), new Color(0.3f, 1f, 0.5f),   CameraMode.AlwaysFollow,   "green — Always follow");
            var s1 = Seg("S1", new Vector2(76f, 0f), new Vector2(16f, 9f),  new Color(0.6f, 0.4f, 0.2f), CameraMode.SegmentSlide,   "brown — Slide");
            var s2 = Seg("S2", new Vector2(92f, 0f), new Vector2(16f, 9f),  new Color(1f, 0.6f, 0.2f),   CameraMode.SegmentSlide,   "orange — Slide");
            var l  = Seg("L",  new Vector2(0f, -9f), new Vector2(16f, 9f),  new Color(1f, 0.35f, 0.35f), CameraMode.FixedLocked,    "red — Fixed-locked");
            var h1 = Seg("H1", new Vector2(109f, 0f),   new Vector2(18f, 10f), new Color(0.6f, 0.4f, 1f),  CameraMode.SlideHold, "violet — Slide-hold");
            var h2 = Seg("H2", new Vector2(127f, 3f),   new Vector2(18f, 10f), new Color(1f, 0.45f, 0.8f), CameraMode.SlideHold, "pink — Slide-hold, 3 higher");
            var h3 = Seg("H3", new Vector2(109f, -15f), new Vector2(18f, 20f), new Color(0.2f, 0.8f, 0.8f), CameraMode.SlideHold, "teal — Slide-hold, taller than the view");

            MP55FixtureGenerator.Edge(w,  "_rightEdge",  EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(s1, "_leftEdge",   EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(s1, "_rightEdge",  EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(s2, "_leftEdge",   EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(s2, "_bottomEdge", EdgeBehavior.Transport, target: d, spawnId: "d-arrive");
            MP55FixtureGenerator.Edge(l,  "_leftEdge",   EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(s2, "_rightEdge",  EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(h1, "_leftEdge",   EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(h1, "_rightEdge",  EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(h1, "_bottomEdge", EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(h2, "_leftEdge",   EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(h3, "_topEdge",    EdgeBehavior.Slide);
            MP55FixtureGenerator.Edge(h3, "_bottomEdge", EdgeBehavior.Transport, target: h1, spawnId: "h-arrive");
            var lockSo = new SerializedObject(l.gameObject.AddComponent<SegmentLock>());   // no source → fail-closed
            lockSo.FindProperty("_gatesLeft").boolValue = true;
            lockSo.ApplyModifiedPropertiesWithoutUndo();

            MP55FixtureGenerator.Marker("", new Vector2(-4f, 0f), new[] { new Vector2(-4f, 1.2f), new Vector2(-4f, -1.2f), new Vector2(-2.8f, 0f) });
            MP55FixtureGenerator.Marker("d-arrive", new Vector2(16f, 0f), new[] { new Vector2(17.2f, 0f), new Vector2(16f, 1.2f) });
            MP55FixtureGenerator.Marker("h-arrive", new Vector2(109f, 0f), new[] { new Vector2(110.2f, 0f), new Vector2(109f, 1.2f) });

            DotGrid(d.transform, new Vector2(30f, 16f));
            DotGrid(w.transform, new Vector2(30f, 16f));
            DotGrid(h1.transform, new Vector2(18f, 10f));
            DotGrid(h2.transform, new Vector2(18f, 10f));
            DotGrid(h3.transform, new Vector2(18f, 20f));

            // Players block (owner 2026-12-26): a vehicle and a push block in blue, off the walking line (y 0).
            var v = (GameObject)PrefabUtility.InstantiatePrefab(vehicle);
            v.transform.position = new Vector3(34f, 5f, 0f);
            var pb = (GameObject)PrefabUtility.InstantiatePrefab(pushBlock);
            pb.transform.position = new Vector3(34f, -5f, 0f);

            EditorSceneManager.SaveScene(scene, ScenePath);
            if (!EditorBuildSettings.scenes.Any(s => s.path == ScenePath))
                EditorBuildSettings.scenes = EditorBuildSettings.scenes.Append(new EditorBuildSettingsScene(ScenePath, true)).ToArray();
            AssetDatabase.SaveAssets();
            Debug.Log($"[CAM6Generator] wrote {ScenePath} (segments F, D, W, S1, S2, L, H1, H2, H3; vehicle and push block in D; " +
                      "deadzone outline on the camera; no harness) and added it to Build Settings — commit it (+ meta) and ProjectSettings/EditorBuildSettings.asset");
        }

        static SegmentBounds Seg(string id, Vector2 centre, Vector2 size, Color tint, CameraMode mode, string label)
        {
            var go = new GameObject($"Segment {id}");
            go.transform.position = centre;
            var seg = go.AddComponent<SegmentBounds>();
            var so = new SerializedObject(seg);
            so.FindProperty("_segmentId").stringValue = id;
            so.ApplyModifiedPropertiesWithoutUndo();
            if (seg.Shape is IT.Core.Shapes.RectShape rect) { rect.Center = Vector2.zero; rect.Size = size; }
            EditorUtility.SetDirty(seg);

            var cfg = go.AddComponent<SegmentConfig>();
            var cso = new SerializedObject(cfg);
            cso.FindProperty("_cameraMode").intValue = (int)mode;   // intValue: CameraMode is not contiguous (9, 11)
            var settingsType = CameraBehaviorRegistry.SettingsTypeFor(mode);
            cso.FindProperty("_cameraSettings").managedReferenceValue =
                settingsType != null ? Activator.CreateInstance(settingsType) : null;
            cso.ApplyModifiedPropertiesWithoutUndo();

            var bg = new GameObject("Panel");
            bg.transform.SetParent(go.transform, false);
            var sr = bg.AddComponent<SpriteRenderer>();
            sr.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            sr.drawMode = SpriteDrawMode.Sliced;
            sr.size = size - new Vector2(0.1f, 0.1f);
            sr.color = new Color(tint.r, tint.g, tint.b, 0.18f);
            sr.sortingOrder = -100;
            MP55FixtureGenerator.Label(go.transform, $"{id}: {label}", new Vector2(-size.x * 0.5f + 2.5f, size.y * 0.5f - 0.6f), 0.2f);
            return seg;
        }

        static void DotGrid(Transform parent, Vector2 size)
        {
            var sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var root = new GameObject("Dot grid");
            root.transform.SetParent(parent, false);
            for (float x = -size.x * 0.5f + 1f; x < size.x * 0.5f; x += 2f)
                for (float y = -size.y * 0.5f + 1f; y < size.y * 0.5f; y += 2f)
                {
                    var dot = new GameObject("Dot");
                    dot.transform.SetParent(root.transform, false);
                    dot.transform.localPosition = new Vector3(x, y, 0f);
                    var sr = dot.AddComponent<SpriteRenderer>();
                    sr.sprite = sprite;
                    sr.drawMode = SpriteDrawMode.Sliced;
                    sr.size = new Vector2(0.25f, 0.25f);
                    sr.color = new Color(1f, 1f, 1f, 0.35f);
                    sr.sortingOrder = -90;
                }
        }
    }
}
#endif
