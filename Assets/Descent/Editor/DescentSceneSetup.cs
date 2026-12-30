using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace Descent.EditorTools
{
    /// Creates and sets up the world scene Assets/Descent/Scenes/Descent.unity. Idempotent: safe to run again after
    /// changing look.json or scene.json.
    ///   - opens the scene (creates it the first time; the VRChat default scene is left alone);
    ///   - layers: the VRChat layers and collision matrix (UpdateLayers, the "Setup Layers" / "Set Collision Matrix"
    ///     buttons of the SDK panel: a fresh VCC project fails to build without them) and the user layer 22
    ///     "PostProcessing" for the post-processing volume;
    ///   - the VRChat scene descriptor (the SDK's VRCWorld prefab), spawns and respawn height from _Descent/scene.json;
    ///   - the reference camera (near / far clip from look.json "camera", default far 6000 m) with a PostProcessLayer,
    ///     and a global PostProcessVolume with the profile PP_Day (values: DescentLook.Apply);
    ///   - sky, sun and lighting settings (DescentSky), occlusion culling parameters (scene.json "occlusion").
    public static class DescentSceneSetup
    {
        public const string ScenePath = "Assets/Descent/Scenes/Descent.unity";
        const string Settings = "Assets/Descent/Settings/";
        const string VrcWorldPrefab = "Packages/com.vrchat.worlds/Samples/UdonExampleScene/Prefabs/VRCWorld.prefab";
        public const int PostProcessingLayer = 22;

        [MenuItem("Descent/Setup Scene (layers, VRChat, camera, post-processing, sky)")]
        public static void SetupMenu() => Debug.Log(Setup());

        /// Opens (or creates) the Descent scene and makes it the active scene. A modified other scene is NOT saved.
        public static string EnsureScene()
        {
            var active = EditorSceneManager.GetActiveScene();
            if (active.path == ScenePath) return "scene already open";
            if (File.Exists(ScenePath))
            {
                EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                return "opened " + ScenePath;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            EditorSceneManager.SaveScene(scene, ScenePath);
            return "created " + ScenePath;
        }

        /// Layer 22 "PostProcessing" (VRChat leaves the user layers from 22 up alone).
        public static string EnsureLayers()
        {
            var tm = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tm.FindProperty("layers");
            var p = layers.GetArrayElementAtIndex(PostProcessingLayer);
            string msg = "";
            if (p.stringValue != "PostProcessing")
            {
                if (!string.IsNullOrEmpty(p.stringValue)) msg = $"layer {PostProcessingLayer} was '{p.stringValue}', ";
                p.stringValue = "PostProcessing";
                tm.ApplyModifiedPropertiesWithoutUndo();
                msg += $"layer {PostProcessingLayer} named PostProcessing; ";
            }
            bool layersOk = UpdateLayers.AreLayersSetup(), matrixOk = UpdateLayers.IsCollisionLayerMatrixSetup();
            if (!layersOk) UpdateLayers.SetupEditorLayers();
            if (!matrixOk) UpdateLayers.SetupCollisionLayerMatrix();
            msg += $"VRChat layers {(layersOk ? "ok" : "set up")}, collision matrix {(matrixOk ? "ok" : "set up")}";
            return msg;
        }

        public static string Setup()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(EnsureScene()).Append("; ");
            sb.Append(EnsureLayers()).Append("; ");
            var look = LookConfig.Load();
            var sc = SceneConfig.Load();
            Directory.CreateDirectory(Settings);
            var profile = EnsureDayProfile();

            int ppLayer = LayerMask.NameToLayer("PostProcessing");
            var volGo = GameObject.Find("/PostProcessVolume_Global") ?? new GameObject("PostProcessVolume_Global");
            volGo.layer = ppLayer;
            var vol = DescentUtil.GetOrAdd<PostProcessVolume>(volGo);
            vol.isGlobal = true;
            vol.sharedProfile = profile;

            // the VRChat scene descriptor
            var desc = Object.FindObjectOfType<VRC.SDK3.Components.VRCSceneDescriptor>();
            if (desc == null)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(VrcWorldPrefab);
                if (prefab == null) return sb + "no VRCWorld prefab at " + VrcWorldPrefab;
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                go.name = "VRCWorld";
                desc = go.GetComponent<VRC.SDK3.Components.VRCSceneDescriptor>();
                sb.Append("VRCWorld added; ");
            }

            // the reference camera: the default "Main Camera" of the scene (tag MainCamera)
            var cam = Camera.main;
            if (cam == null)
            {
                var cgo = new GameObject("Main Camera") { tag = "MainCamera" };
                cam = cgo.AddComponent<Camera>();
            }
            cam.nearClipPlane = look.camera.near_clip;
            cam.farClipPlane = look.camera.far_clip;
            cam.allowHDR = true;
            cam.allowMSAA = true;
            var layer = DescentUtil.GetOrAdd<PostProcessLayer>(cam.gameObject);
            var res = AssetDatabase.FindAssets("t:PostProcessResources");
            if (res.Length > 0) layer.Init(AssetDatabase.LoadAssetAtPath<PostProcessResources>(AssetDatabase.GUIDToAssetPath(res[0])));
            layer.volumeLayer = 1 << ppLayer;
            layer.volumeTrigger = cam.transform;
            layer.antialiasingMode = PostProcessLayer.Antialiasing.None;

            // spawns
            var spawnDefs = sc.spawns != null && sc.spawns.Length > 0 ? sc.spawns : new[] { new SceneConfig.Spawn() };
            var spawnRoot = GameObject.Find("/Spawns") ?? new GameObject("Spawns");
            for (int i = spawnRoot.transform.childCount - 1; i >= 0; i--)
                if (spawnRoot.transform.GetChild(i).name.StartsWith("Spawn_") && i >= spawnDefs.Length)
                    Object.DestroyImmediate(spawnRoot.transform.GetChild(i).gameObject);
            var spawns = new Transform[spawnDefs.Length];
            for (int i = 0; i < spawnDefs.Length; i++)
            {
                var t = spawnRoot.transform.Find("Spawn_" + (i + 1));
                if (t == null) { t = new GameObject("Spawn_" + (i + 1)).transform; t.SetParent(spawnRoot.transform, false); }
                var pp = spawnDefs[i].pos != null && spawnDefs[i].pos.Length == 3 ? new Vector3(spawnDefs[i].pos[0], spawnDefs[i].pos[1], spawnDefs[i].pos[2]) : Vector3.zero;
                t.SetPositionAndRotation(pp, Quaternion.Euler(0, spawnDefs[i].yaw, 0));
                spawns[i] = t;
            }
            cam.transform.SetPositionAndRotation(spawns[0].position + Vector3.up * 1.6f, spawns[0].rotation);
            desc.spawns = spawns;
            desc.spawnOrder = VRC.SDKBase.VRC_SceneDescriptor.SpawnOrder.Random;
            desc.RespawnHeightY = sc.respawn_height;
            desc.ReferenceCamera = cam.gameObject;
            desc.transform.position = spawns[0].position;
            EditorUtility.SetDirty(desc);

            // shadow mode of the client (see LookConfig.Shadows): the SDK sample behaviour sets it when the world starts
            var qgo = GameObject.Find("/WorldQuality") ?? new GameObject("WorldQuality");
            var wq = qgo.GetComponent<VRC.Examples.WorldQualitySettings>();
            if (wq == null) wq = UdonSharpEditor.UdonSharpComponentExtensions.AddUdonSharpComponent<VRC.Examples.WorldQualitySettings>(qgo);
            wq.shadowmaskMode = look.shadows.distance_shadowmask ? ShadowmaskMode.DistanceShadowmask : ShadowmaskMode.Shadowmask;
            wq.overrideRealtimeReflectionProbes = false;
            wq.overrideShadowDistance = false;
            UdonSharpEditor.UdonSharpEditorUtility.CopyProxyToUdon(wq);
            EditorUtility.SetDirty(wq);
            sb.Append("shadow mode at start " + wq.shadowmaskMode + "; ");

            // walking speed and its smooth run-up (scene.json "player")
            sb.Append(DescentPlayer.Apply().Replace("[Descent] ", "")).Append("; ");
            sb.Append(DescentReports.Apply()).Append("; ");

            // sky, sun, lighting settings, occlusion parameters
            sb.Append(DescentSky.SetupSky()).Append("; ");
            sb.Append(DescentSky.ConfigureLighting()).Append("; ");
            StaticOcclusionCulling.smallestOccluder = sc.occlusion.smallest_occluder;
            StaticOcclusionCulling.smallestHole = sc.occlusion.smallest_hole;
            StaticOcclusionCulling.backfaceThreshold = sc.occlusion.backface_threshold;

            EditorSceneManager.MarkSceneDirty(desc.gameObject.scene);
            EditorSceneManager.SaveScene(desc.gameObject.scene);
            sb.Append($"PP profile {AssetDatabase.GetAssetPath(profile)} ({profile.settings.Count} effects), PP layer {ppLayer}, resources {res.Length}, " +
                      $"camera clip {cam.nearClipPlane}..{cam.farClipPlane} m, spawns {spawns.Length}, respawn y {sc.respawn_height}; saved {ScenePath}");
            return "[Descent] " + sb;
        }

        /// The day profile with its three effects; their values are set by DescentLook.Apply from look.json.
        static PostProcessProfile EnsureDayProfile()
        {
            var profile = AssetDatabase.LoadAssetAtPath<PostProcessProfile>(DescentLook.ProfilePath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<PostProcessProfile>();
                AssetDatabase.CreateAsset(profile, DescentLook.ProfilePath);
            }
            DescentLook.Get<ColorGrading>(profile);
            DescentLook.Get<Bloom>(profile);
            DescentLook.Get<AmbientOcclusion>(profile);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }
    }
}
