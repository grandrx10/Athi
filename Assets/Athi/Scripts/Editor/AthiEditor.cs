using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Athi.EditorTools
{
    /// <summary>
    /// Editor setup for Athi.
    ///  • Automatically installs two full-screen passes on every URP renderer in the project:
    ///    "Athi Outline" (cartoon ink lines) and "Athi Screen FX" (security-camera + hacking effects).
    ///  • Athi menu: bake the test level into the scene, add hackable cameras / spawn points, make blocks pushable.
    /// </summary>
    [InitializeOnLoad]
    public static class AthiEditor
    {
        const string MatDir = "Assets/Athi/Materials";
        const string LevelMatDir = "Assets/Athi/Materials/Level";
        const string OutlineMatPath = MatDir + "/Outline.mat";
        const string FxMatPath = MatDir + "/ScreenFx.mat";

        static AthiEditor()
        {
            Guard.GizmoSightAll = EditorPrefs.GetBool(SightPref, true);
            Guard.GizmoHearingAll = EditorPrefs.GetBool(HearingPref, true);
            EditorApplication.delayCall += () =>
            {
                Menu.SetChecked(SightMenu, Guard.GizmoSightAll);
                Menu.SetChecked(HearingMenu, Guard.GizmoHearingAll);
                InstallRendererFeatures(false);
                if (!File.Exists(PlayerPrefabPath)) CreatePlayerPrefab();
                else UpgradePlayerPrefab();
            };
        }

        // ------------------------------------------------------------------ renderer features

        [MenuItem("Athi/Reinstall Screen Effects")]
        static void ReinstallMenu() => InstallRendererFeatures(true);

        static void InstallRendererFeatures(bool log)
        {
            var outlineShader = Shader.Find("Athi/ScreenOutline");
            var fxShader = Shader.Find("Athi/ScreenFx");
            if (outlineShader == null || fxShader == null) return; // still importing; runs again after the next reload

            Directory.CreateDirectory(MatDir);
            var outline = LoadOrCreateMat(OutlineMatPath, outlineShader, m =>
            {
                m.SetColor("_OutlineColor", new Color(0.13f, 0.12f, 0.2f, 1f));
                m.SetFloat("_Thickness", 1.4f);
            });
            var fx = LoadOrCreateMat(FxMatPath, fxShader, null);

            int added = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets" }))
            {
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(AssetDatabase.GUIDToAssetPath(guid));
                if (data == null) continue;
                added += Ensure(data, "Athi Outline", outline, FullScreenPassRendererFeature.InjectionPoint.BeforeRenderingTransparents,
                    ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
                added += Ensure(data, "Athi Screen FX", fx, FullScreenPassRendererFeature.InjectionPoint.AfterRenderingPostProcessing,
                    ScriptableRenderPassInput.None);
            }
            if (added > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[Athi] Installed {added} full-screen pass(es) on the URP renderer(s).");
            }
            else if (log) Debug.Log("[Athi] Screen effects already installed.");
        }

        static Material LoadOrCreateMat(string path, Shader shader, System.Action<Material> init)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m != null) return m;
            m = new Material(shader) { name = Path.GetFileNameWithoutExtension(path) };
            init?.Invoke(m);
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static int Ensure(UniversalRendererData data, string name, Material mat, FullScreenPassRendererFeature.InjectionPoint point, ScriptableRenderPassInput req)
        {
            foreach (var f in data.rendererFeatures)
                if (f is FullScreenPassRendererFeature fs && fs.passMaterial == mat) return 0;

            var feature = ScriptableObject.CreateInstance<FullScreenPassRendererFeature>();
            feature.name = name;
            feature.injectionPoint = point;
            feature.fetchColorBuffer = true;
            feature.requirements = req;
            feature.passMaterial = mat;
            feature.passIndex = 0;
            AssetDatabase.AddObjectToAsset(feature, data);

            var so = new SerializedObject(data);
            var list = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = feature;
            if (map != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId))
            {
                map.arraySize++;
                map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            }
            so.ApplyModifiedProperties();
            EditorUtility.SetDirty(data);
            return 1;
        }

        [MenuItem("Athi/Toggle Outlines")]
        static void ToggleOutlines()
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(OutlineMatPath);
            bool? state = null;
            foreach (var guid in AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets" }))
            {
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(AssetDatabase.GUIDToAssetPath(guid));
                if (data == null) continue;
                foreach (var f in data.rendererFeatures)
                    if (f is FullScreenPassRendererFeature fs && fs.passMaterial == mat)
                    {
                        state ??= !f.isActive;
                        f.SetActive(state.Value);
                        EditorUtility.SetDirty(data);
                    }
            }
            AssetDatabase.SaveAssets();
        }

        // ------------------------------------------------------------------ level tools

        [MenuItem("Athi/Create Test Level In Scene")]
        static void CreateTestLevel()
        {
            if (Object.FindAnyObjectByType<AthiLevel>() != null &&
                !EditorUtility.DisplayDialog("Athi", "The scene already has a level (AthiLevel). Add another test level anyway?", "Add", "Cancel"))
                return;
            var root = TestLevel.Build();
            PersistMaterials(root);
            Undo.RegisterCreatedObjectUndo(root, "Create Test Level");
            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(root.scene);
        }

        // ------------------------------------------------------------------ player prefab

        const string PlayerPrefabPath = "Assets/Athi/Resources/Prefabs/Human.prefab";
        const string PlayerMatPath = MatDir + "/Player.mat";
        const string PlayerModelPath = "Assets/Athi/Resources/Models/fellas.fbx";

        [MenuItem("Athi/Create Player Prefab")]
        static void CreatePlayerPrefabMenu()
        {
            if (File.Exists(PlayerPrefabPath) &&
                !EditorUtility.DisplayDialog("Athi", $"{PlayerPrefabPath} already exists. Rebuild it (your edits to it will be lost)?", "Rebuild", "Cancel"))
            {
                PingPlayerPrefab();
                return;
            }
            if (CreatePlayerPrefab()) PingPlayerPrefab();
        }

        /// <summary>Moves values saved in the prefab from older defaults to the current ones (leaves your own tweaks alone).</summary>
        static void UpgradePlayerPrefab()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            var m = prefab != null ? prefab.GetComponent<HumanMotor>() : null;
            if (m == null) return;
            bool changed = false;
            if (Mathf.Approximately(m.jumpSpeed, 5.8f)) { m.jumpSpeed = 8.2f; changed = true; }
            if (Mathf.Approximately(m.launchSpeed, 10.5f)) { m.launchSpeed = 12f; changed = true; }
            if (!changed) return;
            EditorUtility.SetDirty(prefab);
            AssetDatabase.SaveAssets();
            Debug.Log("[Athi] Player prefab updated to the new jump / launch defaults.");
        }

        static void PingPlayerPrefab()
        {
            var p = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            Selection.activeObject = p;
            EditorGUIUtility.PingObject(p);
        }

        /// <summary>Builds Human.prefab: the Gunbound fellas model (linked to the FBX) plus the player components.</summary>
        static bool CreatePlayerPrefab()
        {
            var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerModelPath);
            var toon = Shader.Find("Athi/Toon");
            if (fbx == null || toon == null)
            {
                Debug.LogWarning("[Athi] Can't build the player prefab yet (model or toon shader not imported).");
                return false;
            }
            Directory.CreateDirectory(MatDir);
            var mat = LoadOrCreateMat(PlayerMatPath, toon, m => m.SetColor("_BaseColor", HumanPlayer.DefaultColor));
            var model = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
            var root = HumanPlayer.BuildRig(model, mat);
            Directory.CreateDirectory(Path.GetDirectoryName(PlayerPrefabPath));
            PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
            Object.DestroyImmediate(root);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Athi] Player prefab created at {PlayerPrefabPath}.");
            return true;
        }

        const string SampleScenePath = "Assets/Athi/Scenes/AthiTestScene.unity";

        /// <summary>
        /// Builds a brand-new scene file with camera, sun and the full test level (ledges, crates, hackable
        /// cameras, spawn point), saves it, opens it and makes it the first scene in Build Settings.
        /// </summary>
        [MenuItem("Athi/Build Sample Test Scene", false, 0)]
        static void BuildSampleScene()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (File.Exists(SampleScenePath) &&
                !EditorUtility.DisplayDialog("Athi", $"{SampleScenePath} already exists. Rebuild it from scratch?", "Rebuild", "Cancel"))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(SampleScenePath));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            var cam = Camera.main;
            if (cam != null)
            {
                cam.transform.SetPositionAndRotation(new Vector3(0, 10, -18), Quaternion.Euler(25, 0, 0));
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Look.Sky;
                cam.nearClipPlane = 0.03f;
            }
            foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (l.type == LightType.Directional)
                {
                    l.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
                    l.color = new Color(1f, 0.95f, 0.86f);
                    l.intensity = 1.25f;
                    l.shadows = LightShadows.Soft;
                }

            var level = TestLevel.Build();
            PersistMaterials(level);

            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene, SampleScenePath))
            {
                EditorUtility.DisplayDialog("Athi", "Couldn't save " + SampleScenePath, "OK");
                return;
            }

            // first in Build Settings so builds (and a second player) start here
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.RemoveAll(s => s.path == SampleScenePath);
            list.Insert(0, new EditorBuildSettingsScene(SampleScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();

            InstallRendererFeatures(false);
            Selection.activeGameObject = level;
            Debug.Log($"[Athi] Built and opened {SampleScenePath}. Press Play.");
        }

        [MenuItem("Athi/New Empty Level")]
        static void NewEmptyLevel()
        {
            var root = new GameObject("Level");
            root.AddComponent<AthiLevel>();
            var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ground.name = "Ground";
            ground.transform.SetParent(root.transform, false);
            ground.transform.localPosition = new Vector3(0, -0.5f, 0);
            ground.transform.localScale = new Vector3(40, 1, 40);
            ground.GetComponent<Renderer>().sharedMaterial =
                Palette.Checker(new Color(0.58f, 0.84f, 0.64f), new Color(0.52f, 0.78f, 0.59f), new Vector2(20, 20));
            var sp = new GameObject("SpawnPoint");
            sp.transform.SetParent(root.transform, false);
            sp.transform.localPosition = new Vector3(0, 1f, 0);
            sp.AddComponent<SpawnPoint>();
            PersistMaterials(root);
            Undo.RegisterCreatedObjectUndo(root, "New Empty Level");
            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(root.scene);
        }

        [MenuItem("Athi/Add Block")]
        static void AddBlock()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Block";
            go.transform.localScale = new Vector3(4f, 2.5f, 1.2f);
            Place(go.transform, 1.25f);
            go.GetComponent<Renderer>().sharedMaterial = Palette.Toon(new Color(0.96f, 0.9f, 0.78f));
            var parent = Object.FindAnyObjectByType<AthiLevel>();
            if (parent != null) go.transform.SetParent(parent.transform, true);
            PersistMaterials(go);
            Undo.RegisterCreatedObjectUndo(go, "Add Block");
            Selection.activeGameObject = go;
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        [MenuItem("Athi/Add Hackable Camera")]
        static void AddCamera()
        {
            var go = new GameObject("Hackable Camera");
            Place(go.transform, 2.5f);
            go.transform.localScale = Vector3.one * 1.6f;
            var parent = Object.FindAnyObjectByType<AthiLevel>();
            if (parent != null) go.transform.SetParent(parent.transform, true);
            var cam = go.AddComponent<HackableCamera>();
            cam.EnsureModel();
            PersistMaterials(go);
            Undo.RegisterCreatedObjectUndo(go, "Add Hackable Camera");
            Selection.activeGameObject = go;
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        // ------------------------------------------------------------------ guards & vending machines

        [MenuItem("Athi/Add Guard")]
        static void AddGuard()
        {
            var go = new GameObject("Guard");
            Place(go.transform, 0.97f); // the guard's root is at the hips, like the player's
            var sv = SceneView.lastActiveSceneView;
            if (sv != null)
            {
                // face away from the scene camera
                Vector3 f = sv.rotation * Vector3.forward;
                f.y = 0;
                if (f.sqrMagnitude > 0.01f) go.transform.rotation = Quaternion.LookRotation(f.normalized);
            }
            go.AddComponent<Guard>();
            var lvl = Object.FindAnyObjectByType<AthiLevel>();
            if (lvl != null) go.transform.SetParent(lvl.transform, true);
            Undo.RegisterCreatedObjectUndo(go, "Add Guard");
            Selection.activeGameObject = go;
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        const string SightMenu = "Athi/Guards/Show Sight Range";
        const string HearingMenu = "Athi/Guards/Show Hearing Range";
        const string SightPref = "Athi.GuardSightGizmo";
        const string HearingPref = "Athi.GuardHearingGizmo";

        [MenuItem(SightMenu)]
        static void ToggleSightGizmo()
        {
            Guard.GizmoSightAll = !Guard.GizmoSightAll;
            EditorPrefs.SetBool(SightPref, Guard.GizmoSightAll);
            Menu.SetChecked(SightMenu, Guard.GizmoSightAll);
            SceneView.RepaintAll();
        }

        [MenuItem(HearingMenu)]
        static void ToggleHearingGizmo()
        {
            Guard.GizmoHearingAll = !Guard.GizmoHearingAll;
            EditorPrefs.SetBool(HearingPref, Guard.GizmoHearingAll);
            Menu.SetChecked(HearingMenu, Guard.GizmoHearingAll);
            SceneView.RepaintAll();
        }

        [MenuItem("Athi/Make Selected Vending Machine")]
        static void MakeVending()
        {
            var cola = GameObject.Find("Cola");
            int n = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (go.GetComponent<VendingMachine>() != null) continue;
                var vm = Undo.AddComponent<VendingMachine>(go);
                if (cola != null && !cola.transform.IsChildOf(go.transform)) vm.colaModel = cola;
                // the AI hovers it through its colliders: make sure every part has one
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                    if (mf.GetComponent<Collider>() == null) Undo.AddComponent<MeshCollider>(mf.gameObject);
                n++;
            }
            Debug.Log($"[Athi] {n} vending machine(s) set up." + (cola != null ? " Cans use the scene's \"Cola\" model." : ""));
        }

        [MenuItem("Athi/Make Selected Vending Machine", true)]
        static bool MakeVendingValid() => Selection.gameObjects.Length > 0;

        [MenuItem("Athi/Add Spawn Point")]
        static void AddSpawn()
        {
            var go = new GameObject("SpawnPoint");
            Place(go.transform, 0f);
            go.transform.position += Vector3.up * 0.97f; // the player's root is at the hips
            go.AddComponent<SpawnPoint>();
            var lvl = Object.FindAnyObjectByType<AthiLevel>();
            if (lvl != null) go.transform.SetParent(lvl.transform, true);
            Undo.RegisterCreatedObjectUndo(go, "Add Spawn Point");
            Selection.activeGameObject = go;
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        [MenuItem("Athi/Add Pushable Crate")]
        static void AddCrate()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "Crate";
            go.transform.localScale = Vector3.one * 1.4f;
            Place(go.transform, 0.7f);
            go.GetComponent<Renderer>().sharedMaterial = Palette.Toon(new Color(1f, 0.82f, 0.28f));
            go.AddComponent<Pushable>();
            var parent = Object.FindAnyObjectByType<AthiLevel>();
            if (parent != null) go.transform.SetParent(parent.transform, true);
            PersistMaterials(go);
            Undo.RegisterCreatedObjectUndo(go, "Add Pushable Crate");
            Selection.activeGameObject = go;
            EditorSceneManager.MarkSceneDirty(go.scene);
        }

        [MenuItem("Athi/Make Selected Pushable")]
        static void MakePushable()
        {
            int n = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (go.GetComponent<Pushable>() != null) continue;
                if (go.GetComponent<BoxCollider>() == null)
                {
                    foreach (var c in go.GetComponents<Collider>()) Undo.DestroyObjectImmediate(c);
                    Undo.AddComponent<BoxCollider>(go);
                }
                Undo.AddComponent<Pushable>(go);
                n++;
            }
            Debug.Log($"[Athi] {n} object(s) made pushable.");
        }

        [MenuItem("Athi/Make Selected Pushable", true)]
        static bool MakePushableValid() => Selection.gameObjects.Length > 0;

        [MenuItem("Athi/Make Selected Not Pushable")]
        static void MakeNotPushable()
        {
            foreach (var go in Selection.gameObjects)
            {
                var p = go.GetComponent<Pushable>();
                if (p == null) continue;
                Undo.DestroyObjectImmediate(p);
                var rb = go.GetComponent<Rigidbody>();
                if (rb != null && rb.isKinematic) Undo.DestroyObjectImmediate(rb);
            }
        }

        /// <summary>Puts a new object where the Scene view is looking, on the ground.</summary>
        static void Place(Transform t, float height)
        {
            Vector3 pos = Vector3.zero;
            var sv = SceneView.lastActiveSceneView;
            if (sv != null) pos = sv.pivot;
            if (Physics.Raycast(pos + Vector3.up * 50f, Vector3.down, out var hit, 200f)) pos = hit.point;
            t.position = pos + Vector3.up * height;
        }

        /// <summary>Saves runtime-made materials (and their textures) as assets so the scene keeps them.</summary>
        static void PersistMaterials(GameObject root)
        {
            Directory.CreateDirectory(LevelMatDir);
            var saved = new Dictionary<Material, Material>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || AssetDatabase.Contains(m)) continue;
                    if (!saved.TryGetValue(m, out var asset))
                    {
                        string path = AssetDatabase.GenerateUniqueAssetPath($"{LevelMatDir}/{Sanitize(m.name)}.mat");
                        AssetDatabase.CreateAsset(m, path);
                        var tex = m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : null;
                        if (tex != null && !AssetDatabase.Contains(tex)) AssetDatabase.AddObjectToAsset(tex, m);
                        saved[m] = asset = m;
                    }
                    mats[i] = asset;
                    changed = true;
                }
                if (changed) r.sharedMaterials = mats;
            }
            AssetDatabase.SaveAssets();
        }

        static string Sanitize(string s) => string.Join("_", s.Split(Path.GetInvalidFileNameChars()));
    }
}
