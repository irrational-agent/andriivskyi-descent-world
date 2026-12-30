using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// A dark sheet under the whole world. The ground is made of many pieces, and where two of them do not quite meet (a paving
    /// beside a lawn, a manhole in its hole, the sill of a door) the sky under the world shone through as a bright blue line. Now
    /// such a slit is dark, like any joint. The sheet lies under the lowest surface of every place: the world is looked at from
    /// below, so nothing can stick out under it and it can stick out of nothing. One draw, no shadows, never culled.
    public static class DescentUnderlay
    {
        public const string ObjectName = "GroundUnderlay";
        const string Dir = "Assets/Descent/Settings/Underlay";
        const float Cell = 6f, Under = .4f, Border = 60f;

        [MenuItem("Descent/Build Ground Underlay")]
        public static void Menu() => Debug.Log(Build());

        public static string Build()
        {
            var ci = CultureInfo.InvariantCulture; var world = GameObject.Find("/" + DescentSceneBuilder.RootName); if (world == null) return "[Descent] ERROR underlay: no world";
            var P = File.ReadAllLines("_Descent/review/audit/walk_floors.txt").Select(l => l.Split(' ')).Where(s => s.Length > 2).Select(s => new Vector2(float.Parse(s[0], ci), float.Parse(s[1], ci))).ToArray();
            if (P.Length == 0) return "[Descent] ERROR underlay: no floors, choose Descent > Bake > 2. Walkable Floors";
            float x0 = P.Min(p => p.x) - Border, z0 = P.Min(p => p.y) - Border; int nx = Mathf.CeilToInt((P.Max(p => p.x) + Border - x0) / Cell), nz = Mathf.CeilToInt((P.Max(p => p.y) + Border - z0) / Cell);
            const int K = 6;                                                                                  // points per side of a cell: one a metre
            var low = Lowest(world, x0, z0, nx * K, nz * K, Cell / K, out int seen); if (seen < 100) return "[Descent] ERROR underlay: nothing seen from below";
            var cell = new float[nx, nz];
            for (int i = 0; i < nx; i++) for (int j = 0; j < nz; j++) { float m = float.MaxValue; for (int a = 0; a < K; a++) for (int b = 0; b < K; b++) m = Mathf.Min(m, low[(j * K + b) * nx * K + i * K + a]); cell[i, j] = m; }
            var near = new bool[nx, nz]; int r = Mathf.CeilToInt(Border * .75f / Cell);
            foreach (var p in P.Select(p => new Vector2Int((int)((p.x - x0) / Cell), (int)((p.y - z0) / Cell))).Distinct()) for (int i = Mathf.Max(0, p.x - r); i <= Mathf.Min(nx - 1, p.x + r); i++) for (int j = Mathf.Max(0, p.y - r); j <= Mathf.Min(nz - 1, p.y + r); j++) near[i, j] = true;
            // a cell in which nothing lies takes the lowest neighbour; a corner takes the lowest of the cells round it, so the sheet stays under each of them
            for (int go = 0; go < nx + nz; go++) { bool open = false; var next = (float[,])cell.Clone(); for (int i = 0; i < nx; i++) for (int j = 0; j < nz; j++) if (cell[i, j] == float.MaxValue) { float m = Around(cell, i, j, 1, 1); if (m < float.MaxValue) next[i, j] = m; else open = true; } cell = next; if (!open) break; }
            var V = new List<Vector3>(); var T = new List<int>(); var id = new Dictionary<int, int>();
            int Corner(int i, int j) { int k = j * (nx + 1) + i; if (!id.TryGetValue(k, out int n)) { id[k] = n = V.Count; V.Add(new Vector3(x0 + i * Cell, Around(cell, i, j, 1, 0) - Under, z0 + j * Cell)); } return n; }
            for (int i = 0; i < nx; i++) for (int j = 0; j < nz; j++) if (near[i, j]) { int a = Corner(i, j), b = Corner(i, j + 1), c = Corner(i + 1, j + 1), d = Corner(i + 1, j); T.AddRange(new[] { a, b, c, a, c, d }); }
            if (!Directory.Exists(Dir)) { Directory.CreateDirectory(Dir); AssetDatabase.Refresh(); }
            string mp = Dir + "/Underlay.asset", tp = Dir + "/Underlay.mat"; var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(mp); bool fresh = mesh == null; if (fresh) mesh = new Mesh { name = "Underlay" };
            mesh.Clear(); mesh.indexFormat = V.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16; mesh.SetVertices(V); mesh.SetTriangles(T, 0); mesh.RecalculateBounds(); if (fresh) AssetDatabase.CreateAsset(mesh, mp); else EditorUtility.SetDirty(mesh);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(tp); if (mat == null) { mat = new Material(Shader.Find("Descent/Underlay")); AssetDatabase.CreateAsset(mat, tp); }
            mat.SetColor("_Color", new Color32(29, 26, 22, 255)); EditorUtility.SetDirty(mat);
            foreach (var g in EditorSceneManager.GetActiveScene().GetRootGameObjects()) if (g.name == ObjectName) Object.DestroyImmediate(g);
            var o = new GameObject(ObjectName); o.AddComponent<MeshFilter>().sharedMesh = mesh; var mr = o.AddComponent<MeshRenderer>(); mr.sharedMaterial = mat; mr.shadowCastingMode = ShadowCastingMode.Off; mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.Off; mr.motionVectorGenerationMode = MotionVectorGenerationMode.Camera; mr.allowOcclusionWhenDynamic = false; GameObjectUtility.SetStaticEditorFlags(o, 0);
            AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(o.scene); return $"[Descent] underlay: {T.Count / 3} triangles, {nx * Cell:F0} x {nz * Cell:F0} m, heights {V.Min(v => v.y):F1}..{V.Max(v => v.y):F1}";
        }

        static float Around(float[,] c, int i, int j, int before, int after)
        {
            float m = float.MaxValue; for (int a = i - before; a <= i + after; a++) for (int b = j - before; b <= j + after; b++) if (a >= 0 && b >= 0 && a < c.GetLength(0) && b < c.GetLength(1)) m = Mathf.Min(m, c[a, b]);
            return m;
        }

        const string HeightShader = @"Shader ""Hidden/Descent/HeightFromBelow"" { SubShader { Pass { Cull Off
CGPROGRAM
#pragma vertex vert
#pragma fragment frag
#include ""UnityCG.cginc""
struct f { float4 p : SV_POSITION; float y : TEXCOORD0; };
f vert(appdata_base i) { f o; o.p = UnityObjectToClipPos(i.vertex); o.y = mul(unity_ObjectToWorld, i.vertex).y; return o; }
float4 frag(f i) : SV_Target { return float4(i.y, 0, 0, 1); }
ENDCG } } }";

        /// height of the lowest surface of the world over each point of the grid, MaxValue where there is none
        static float[] Lowest(GameObject world, float x0, float z0, int w, int h, float step, out int seen)
        {
            const int S = 2;                                                                                  // half a metre, so that thin things are not missed
            var off = Object.FindObjectsOfType<Renderer>().Where(r => !r.forceRenderingOff && (!r.transform.IsChildOf(world.transform) || !(r is MeshRenderer))).ToArray(); foreach (var r in off) r.forceRenderingOff = true;
            var sh = ShaderUtil.CreateShaderAsset(HeightShader, false); var go = new GameObject("FromBelow") { hideFlags = HideFlags.HideAndDontSave }; var cam = go.AddComponent<Camera>(); var rt = new RenderTexture(w * S, h * S, 24, RenderTextureFormat.ARGBFloat); var tx = new Texture2D(w * S, h * S, TextureFormat.RGBAFloat, false); float lb = QualitySettings.lodBias; QualitySettings.lodBias = 10000;
            var o = new float[w * h]; for (int i = 0; i < o.Length; i++) o[i] = float.MaxValue; seen = 0;
            try
            {
                cam.enabled = false; cam.orthographic = true; cam.orthographicSize = h * step / 2; cam.aspect = (float)w / h; cam.nearClipPlane = 1; cam.farClipPlane = 1500; cam.useOcclusionCulling = false; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.clear; cam.allowHDR = false; cam.allowMSAA = false; cam.targetTexture = rt;
                go.transform.SetPositionAndRotation(new Vector3(x0 + w * step / 2, -700, z0 + h * step / 2), Quaternion.LookRotation(Vector3.up, Vector3.forward)); cam.RenderWithShader(sh, "");
                RenderTexture.active = rt; tx.ReadPixels(new Rect(0, 0, w * S, h * S), 0, 0); var d = tx.GetRawTextureData<Vector4>();
                Vector3 right = go.transform.right;                                                           // looking up turns the picture over: x runs the other way
                for (int j = 0; j < h * S; j++) for (int i = 0; i < w * S; i++) { var c = d[j * w * S + i]; if (c.w < .5f) continue; seen++; int a = right.x > 0 ? i / S : (w * S - 1 - i) / S; int k = j / S * w + a; if (c.x < o[k]) o[k] = c.x; }
            }
            finally { QualitySettings.lodBias = lb; foreach (var r in off) if (r) r.forceRenderingOff = false; RenderTexture.active = null; cam.targetTexture = null; Object.DestroyImmediate(rt); Object.DestroyImmediate(tx); Object.DestroyImmediate(go); Object.DestroyImmediate(sh); }
            return o;
        }
    }
}
