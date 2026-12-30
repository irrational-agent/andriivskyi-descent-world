using System.Collections.Generic;
using System.Linq;
using UdonSharpEditor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Puts /DepthFirst into the scene: the mesh, the materials and the script for the shader Descent/DepthFirst and its two later steps.
    public static class DescentDepthFirstBuild
    {
        public const string ObjectName = "DepthFirst"; const int PLAYERS = 64;
        const string Dir = "Assets/Descent/Materials/Frame/", MeshPath = Dir + "DepthFirst.asset"; static readonly string[] Steps = { "DepthFirst", "DepthShut", "DepthLoose" };

        public static string Build()
        {
            string program = DescentVisibilityBake.EnsureProgram(nameof(DescentDepthFirst)); if (program.StartsWith("ERROR")) return program;
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath); if (mesh == null) { mesh = new Mesh(); AssetDatabase.CreateAsset(mesh, MeshPath); } Fill(mesh); EditorUtility.SetDirty(mesh);
            var mats = Steps.Select(s => { string path = Dir + "M_Frame_" + s + ".mat"; var m = AssetDatabase.LoadAssetAtPath<Material>(path); if (m == null) { m = new Material(Shader.Find("Descent/" + s)); AssetDatabase.CreateAsset(m, path); } return m; }).ToArray();
            var go = GameObject.Find("/" + ObjectName); if (go == null) go = new GameObject(ObjectName, typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = mesh; var r = go.GetComponent<MeshRenderer>(); r.sharedMaterials = mats; r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off; r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion; r.allowOcclusionWhenDynamic = false;
            var u = go.GetComponent<DescentDepthFirst>(); if (u == null) u = UdonSharpComponentExtensions.AddUdonSharpComponent<DescentDepthFirst>(go); UdonSharpEditorUtility.CopyProxyToUdon(u); EditorUtility.SetDirty(u); var ub = UdonSharpEditorUtility.GetBackingUdonBehaviour(u); if (ub != null) EditorUtility.SetDirty(ub);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(go.scene); AssetDatabase.SaveAssetIfDirty(mesh); foreach (var m in mats) AssetDatabase.SaveAssetIfDirty(m); return "depth laid first: " + mesh.vertexCount + " corners, " + program;
        }

        static void Fill(Mesh m)
        {
            var v = new List<Vector3> { new Vector3(-1, -1), new Vector3(1, -1), new Vector3(1, 1), new Vector3(-1, 1) }; var uv = Enumerable.Repeat(new Vector2(-1, 0), 4).ToList(); var t = new List<int> { 0, 1, 2, 0, 2, 3 };
            int[] cube = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };
            for (int i = 0; i < PLAYERS; i++) { int b = v.Count; for (int k = 0; k < 8; k++) { v.Add(new Vector3((k & 1) * 2 - 1, (k & 2) - 1, (k & 4) / 2 - 1)); uv.Add(new Vector2(i, 0)); } t.AddRange(cube.Select(c => b + c)); }
            m.Clear(); m.name = "DepthFirst"; m.SetVertices(v); m.SetUVs(0, uv); m.subMeshCount = Steps.Length; m.SetTriangles(t, 0, false); for (int s = 1; s < Steps.Length; s++) m.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, s, false); m.bounds = new Bounds(Vector3.zero, Vector3.one * 4000);
        }
    }
}
