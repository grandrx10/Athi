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
                SetupMainCharacter(false);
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
            if (!CreatePlayerPrefab()) return;
            SetupMainCharacter(true); // the fellas placeholder -> the main character
            PingPlayerPrefab();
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

        // ------------------------------------------------------------------ main character model

        const string MainModelPath = "Assets/Athi/Resources/Prefabs/baddiePrefab.prefab";
        const string MainModelName = "MainCharacter";
        const float MainModelScale = 0.3f;
        /// <summary>Bump to redo the automatic setup of the player prefab once (stored in HumanBody.modelSetupVersion).</summary>
        const int MainSetupVersion = 5;
        const float FeetBelowHips = 0.945f; // the player's root is at the hips (see HumanPlayer.ConfigureController)

        [MenuItem("Athi/Rebuild Main Character Model")]
        static void RebuildMainCharacterMenu()
        {
            if (SetupMainCharacter(true)) PingPlayerPrefab();
        }

        /// <summary>
        /// Puts the main character (baddiePrefab, with its own materials and hidden parts) under the player prefab's
        /// "PlayerModel" at 0.3 scale, standing on the bottom of the capsule and facing +Z. The model's own Animator is
        /// removed: HumanBody poses the bones procedurally. Runs once by itself; the menu item redoes it.
        /// </summary>
        static bool SetupMainCharacter(bool force)
        {
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(MainModelPath);
            if (source == null || !File.Exists(PlayerPrefabPath))
            {
                Debug.LogWarning($"[Athi] Main character setup skipped: model {(source != null ? "ok" : "missing")}, " +
                                 $"prefab {(File.Exists(PlayerPrefabPath) ? "ok" : "missing")}.");
                return false;
            }
            if (!force)
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return false;
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
                if (asset == null) return false;
                var hb = asset.GetComponent<HumanBody>();
                if (hb == null || hb.modelSetupVersion >= MainSetupVersion) return false; // done already
            }

            var root = PrefabUtility.LoadPrefabContents(PlayerPrefabPath);
            try
            {
                var modelRoot = root.transform.Find("PlayerModel");
                // the first person body cuts the head out of the meshes, which needs them readable (in the FBX they come from)
                var meshFiles = new HashSet<string>();
                foreach (var smr in source.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (smr.sharedMesh != null) meshFiles.Add(AssetDatabase.GetAssetPath(smr.sharedMesh));
                foreach (var mf in source.GetComponentsInChildren<MeshFilter>(true))
                    if (mf.sharedMesh != null) meshFiles.Add(AssetDatabase.GetAssetPath(mf.sharedMesh));
                bool reimported = false;
                foreach (var path in meshFiles)
                    if (AssetImporter.GetAtPath(path) is ModelImporter importer && !importer.isReadable)
                    {
                        importer.isReadable = true;
                        importer.SaveAndReimport();
                        reimported = true;
                    }
                if (reimported) source = AssetDatabase.LoadAssetAtPath<GameObject>(MainModelPath);

                if (modelRoot == null)
                {
                    modelRoot = new GameObject("PlayerModel").transform;
                    modelRoot.SetParent(root.transform, false);
                }
                for (int i = modelRoot.childCount - 1; i >= 0; i--) Object.DestroyImmediate(modelRoot.GetChild(i).gameObject);
                modelRoot.localPosition = Vector3.zero;
                modelRoot.localRotation = Quaternion.identity;
                modelRoot.localScale = Vector3.one;

                var inst = (GameObject)PrefabUtility.InstantiatePrefab(source, modelRoot);
                PrefabUtility.UnpackPrefabInstance(inst, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                inst.name = MainModelName;
                var t = inst.transform;
                t.localPosition = Vector3.zero;
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one * MainModelScale;

                // its own animator / animation clips are not used
                foreach (var a in inst.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(a);
                foreach (var a in inst.GetComponentsInChildren<Animation>(true)) Object.DestroyImmediate(a);
                // the FBX's default pose isn't the T-pose the mesh was skinned in: HumanBody's rest pose should be
                RestoreBindPose(inst, false);

                var bones = new Dictionary<string, Transform>();
                foreach (var b in inst.GetComponentsInChildren<Transform>(true))
                    if (!bones.ContainsKey(b.name)) bones[b.name] = b;
                Vector3 L(string n) => bones.TryGetValue(n, out var b) ? modelRoot.InverseTransformPoint(b.position) : Vector3.zero;

                // stand up straight (head above the pelvis), then face +Z (where the toes point)
                if (bones.ContainsKey("pelvis") && bones.ContainsKey("head"))
                {
                    Vector3 up = L("head") - L("pelvis");
                    if (up.sqrMagnitude > 1e-6f) t.localRotation = Quaternion.FromToRotation(up.normalized, Vector3.up) * t.localRotation;
                }
                if (bones.ContainsKey("left_ball") && bones.ContainsKey("right_ball"))
                {
                    Vector3 toes = (L("left_ball") - L("left_ankle")) + (L("right_ball") - L("right_ankle"));
                    toes.y = 0;
                    if (toes.sqrMagnitude > 1e-6f)
                        t.localRotation = Quaternion.AngleAxis(-Mathf.Atan2(toes.x, toes.z) * Mathf.Rad2Deg, Vector3.up) * t.localRotation;
                }

                // soles on the bottom of the capsule, pelvis over the root
                float sole = float.MaxValue, top = float.MinValue;
                // skin the rest pose by hand (BakeMesh gets the scale of this FBX's 100x mesh nodes wrong)
                var toModel = modelRoot.worldToLocalMatrix;
                foreach (var smr in inst.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var mesh = smr.sharedMesh;
                    if (mesh == null || !mesh.isReadable || smr.sharedMaterials.Length == 0) continue;
                    var verts = mesh.vertices;
                    var weights = mesh.boneWeights;
                    var bind = mesh.bindposes;
                    var sb = smr.bones;
                    var skin = new Matrix4x4[sb.Length];
                    for (int i = 0; i < sb.Length; i++)
                        skin[i] = sb[i] != null && i < bind.Length ? toModel * sb[i].localToWorldMatrix * bind[i] : toModel * smr.transform.localToWorldMatrix;
                    bool skinned = weights.Length == verts.Length && skin.Length > 0;
                    var rigid = toModel * smr.transform.localToWorldMatrix;
                    for (int v = 0; v < verts.Length; v++)
                    {
                        Vector3 p;
                        if (skinned)
                        {
                            var w = weights[v];
                            p = skin[w.boneIndex0].MultiplyPoint3x4(verts[v]) * w.weight0 + skin[w.boneIndex1].MultiplyPoint3x4(verts[v]) * w.weight1 +
                                skin[w.boneIndex2].MultiplyPoint3x4(verts[v]) * w.weight2 + skin[w.boneIndex3].MultiplyPoint3x4(verts[v]) * w.weight3;
                        }
                        else p = rigid.MultiplyPoint3x4(verts[v]);
                        sole = Mathf.Min(sole, p.y);
                        top = Mathf.Max(top, p.y);
                    }
                }
                if (sole == float.MaxValue) sole = Mathf.Min(L("left_ball").y, L("right_ball").y);
                Vector3 pelvis = L("pelvis");
                t.localPosition += new Vector3(-pelvis.x, -FeetBelowHips - sole, -pelvis.z);

                // the leg IK puts the ankles at HumanBody.groundY
                float ankle = (L("left_ankle").y + L("right_ankle").y) * 0.5f;
                var body = root.GetComponent<HumanBody>();
                if (body != null)
                {
                    body.model = modelRoot;
                    body.groundY = ankle;
                    body.modelSetupVersion = MainSetupVersion;
                }

                Layers.SetRecursive(inst, Layers.Player);
                PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
                AssetDatabase.SaveAssets();
                float height = top - sole;
                Debug.Log($"[Athi] Main character set up in {PlayerPrefabPath}: scale {MainModelScale}, height {height:F2} m " +
                          $"(capsule {1.95f:F2} m), hips {L("pelvis").y + FeetBelowHips:F2} m, ankles at {ankle:F3}, " +
                          $"shoulders L{L("left_shoulder")} R{L("right_shoulder")}, wrists L{L("left_wrist")} R{L("right_wrist")}, toes L{L("left_ball_end")}.");
                return true;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        /// <summary>
        /// Puts every bone back where it was when the mesh was skinned (the T-pose), from the meshes' bind poses.
        /// Returns how many bones moved.
        /// </summary>
        static int RestoreBindPose(GameObject go, bool undo)
        {
            var world = new Dictionary<Transform, Matrix4x4>();
            foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = smr.sharedMesh;
                if (mesh == null) continue;
                var bind = mesh.bindposes;
                var bones = smr.bones;
                for (int i = 0; i < bones.Length && i < bind.Length; i++)
                    if (bones[i] != null && !world.ContainsKey(bones[i]))
                        world[bones[i]] = smr.transform.localToWorldMatrix * bind[i].inverse;
            }
            // the bind poses are relative to the mesh nodes, which this FBX imports at an odd angle, so the T-pose comes
            // out lying down: stand it back up around the pelvis (head up, toes along the object's forward)
            Transform Named(string n) { foreach (var k in world.Keys) if (k.name == n) return k; return null; }
            var pelvis = Named("pelvis");
            var head = Named("head");
            if (pelvis != null && head != null)
            {
                Vector3 pel = world[pelvis].GetPosition();
                Vector3 up = go.transform.up;
                Quaternion r = Quaternion.FromToRotation(world[head].GetPosition() - pel, up);
                Transform la = Named("left_ankle"), lb = Named("left_ball"), ra = Named("right_ankle"), rb = Named("right_ball");
                if (la != null && lb != null && ra != null && rb != null)
                {
                    Vector3 toes = r * (world[lb].GetPosition() - world[la].GetPosition() + world[rb].GetPosition() - world[ra].GetPosition());
                    toes = Vector3.ProjectOnPlane(toes, up);
                    Vector3 fwd = Vector3.ProjectOnPlane(go.transform.forward, up);
                    if (toes.sqrMagnitude > 1e-8f && fwd.sqrMagnitude > 1e-8f)
                        r = Quaternion.AngleAxis(Vector3.SignedAngle(toes, fwd, up), up) * r;
                }
                var fix = Matrix4x4.Translate(pelvis.position) * Matrix4x4.Rotate(r) * Matrix4x4.Translate(-pel);
                foreach (var k in new List<Transform>(world.Keys)) world[k] = fix * world[k];
            }

            int Depth(Transform t) { int d = 0; for (; t != null; t = t.parent) d++; return d; }
            var order = new List<Transform>(world.Keys);
            order.Sort((a, b) => Depth(a).CompareTo(Depth(b))); // parents first
            foreach (var t in order)
            {
                if (undo) Undo.RecordObject(t, "Reset To T-Pose");
                var m = world[t];
                t.SetPositionAndRotation(m.GetPosition(), m.rotation);
            }
            return order.Count;
        }

        [MenuItem("Athi/Reset Selected To T-Pose")]
        static void ResetSelectedToBindPose()
        {
            int n = 0;
            foreach (var go in Selection.gameObjects) n += RestoreBindPose(go, true);
            Debug.Log($"[Athi] {n} bone(s) reset to the skinned (T) pose.");
        }

        [MenuItem("Athi/Reset Selected To T-Pose", true)]
        static bool ResetSelectedToBindPoseValid() => Selection.gameObjects.Length > 0;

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

        [MenuItem("Athi/Add Stone")]
        static void AddStone()
        {
            var go = new GameObject("Stone");
            Place(go.transform, 0.97f); // root at the hips, like the guard's
            var sv = SceneView.lastActiveSceneView;
            if (sv != null)
            {
                // face the scene camera
                Vector3 f = -(sv.rotation * Vector3.forward);
                f.y = 0;
                if (f.sqrMagnitude > 0.01f) go.transform.rotation = Quaternion.LookRotation(f.normalized);
            }
            go.AddComponent<Stone>();
            var lvl = Object.FindAnyObjectByType<AthiLevel>();
            if (lvl != null) go.transform.SetParent(lvl.transform, true);
            Undo.RegisterCreatedObjectUndo(go, "Add Stone");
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

        [MenuItem("Athi/Make Selected Door")]
        static void MakeDoor()
        {
            int n = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (go.GetComponent<Hackable>() != null) continue;
                Undo.AddComponent<Door>(go);
                n++;
            }
            Debug.Log($"[Athi] {n} door(s) set up. Panels: children with \"door\" in their name; light: a child with \"glow\" in its name.");
        }

        [MenuItem("Athi/Make Selected Door", true)]
        static bool MakeDoorValid() => Selection.gameObjects.Length > 0;

        [MenuItem("Athi/Make Selected Forklift")]
        static void MakeForklift()
        {
            int n = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (go.GetComponent<Hackable>() != null) continue;
                Undo.AddComponent<Forklift>(go);
                n++;
            }
            Debug.Log($"[Athi] {n} forklift(s) set up. Forks: children called \"LiftLegs\" or \"Fork...\" (or set 'fork'). Front = blue axis.");
        }

        [MenuItem("Athi/Make Selected Bridge Pad")]
        static void MakeBridgePad()
        {
            int n = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (go.GetComponent<Hackable>() != null) continue;
                Undo.AddComponent<BridgePad>(go);
                n++;
            }
            Debug.Log($"[Athi] {n} bridge pad(s) set up. Model it lying flat; a \"Hinge\" child marks the edge it swings about.");
        }

        [MenuItem("Athi/Make Selected Bridge Pad", true)]
        static bool MakeBridgePadValid() => Selection.gameObjects.Length > 0;

        [MenuItem("Athi/Make Selected Forklift", true)]
        static bool MakeForkliftValid() => Selection.gameObjects.Length > 0;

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
