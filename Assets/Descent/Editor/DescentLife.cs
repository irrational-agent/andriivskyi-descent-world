using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Small life of the world that needs no script: swifts (shader Descent/Swifts), what floats in the air
    /// (shader Descent/Motes) and what moves far away (DescentFarLife). Settings: _Descent/life.json. Run Build again after a change there; the motes take the map
    /// of the sun shafts, so run it after DescentSunShafts.Build as well.
    public static class DescentLife
    {
        [Serializable] public class Group { public string name; public float[] mid, size; public float rise, speed; public int birds; }
        [Serializable] public class Config { public Group[] swifts = new Group[0]; public int fluff, midges; public float motes_strength = 1f; }

        public const string ConfigPath = "_Descent/life.json", RootName = "Life", Dir = "Assets/Descent/Settings/Life";

        [MenuItem("Descent/Life/Build")]
        public static void Menu() => Debug.Log(Build());

        public static string Build()
        {
            if (EditorApplication.isPlaying || Lightmapping.isRunning || DescentVisibilityBake.Busy) return "[Descent] ERROR life: the editor is busy";
            var cfg = DescentUtil.LoadJson<Config>(ConfigPath);
            Directory.CreateDirectory(Dir);
            var root = GameObject.Find("/" + RootName);
            if (root != null) UnityEngine.Object.DestroyImmediate(root);
            root = new GameObject(RootName);
            string msg = "[Descent] life:";
            if (cfg.swifts.Length > 0)
            {
                var m = Mat("Swifts", "Descent/Swifts"); if (m == null) return "[Descent] ERROR life: shader Descent/Swifts is missing or broken";
                m.SetColor("_Color", new Color(0.29f, 0.265f, 0.245f)); m.SetVector("_SunDir", -RenderSettings.sun.transform.forward); m.SetColor("_SunColor", RenderSettings.sun.color.linear * RenderSettings.sun.intensity);
                Put(root, "Swifts", SwiftMesh(cfg.swifts, Asset("swifts")), m); int n = 0; foreach (var g in cfg.swifts) n += g.birds; msg += " swifts " + n;
            }
            if (cfg.fluff + cfg.midges > 0)
            {
                var m = Mat("Motes", "Descent/Motes"); if (m == null) return "[Descent] ERROR life: shader Descent/Motes is missing or broken";
                var sun = AssetDatabase.LoadAssetAtPath<Material>(DescentSunShafts.Dir + "/SunShafts.mat"); if (sun == null) return "[Descent] ERROR life: no sun shafts";
                foreach (string t in new[] { "_SunMap", "_Zone" }) m.SetTexture(t, sun.GetTexture(t));
                foreach (string v in new[] { "_ZoneRect", "_SunDir", "_MapCentre", "_MapRight", "_MapUp", "_MapRange" }) m.SetVector(v, sun.GetVector(v));
                m.SetColor("_SunColor", RenderSettings.sun.color.linear * RenderSettings.sun.intensity);
                m.SetFloat("_Strength", cfg.motes_strength);
                Put(root, "Motes", MoteMesh(cfg.fluff, cfg.midges, Asset("motes")), m); msg += ", fluff " + cfg.fluff + ", midges " + cfg.midges;
            }
            if (File.Exists(DescentFarLife.ConfigPath)) msg += ", " + DescentFarLife.Build();
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(root.scene);
            Debug.Log(msg);
            if (File.Exists(DescentAnimals.ConfigPath)) msg += "\n" + DescentAnimals.Build();   // they live under the same root
            return msg;
        }

        public static Material Mat(string name, string shader)
        {
            var sh = Shader.Find(shader); if (sh == null || ShaderUtil.ShaderHasError(sh)) return null;
            string path = Dir + "/" + name + ".mat"; var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); } else m.shader = sh;
            EditorUtility.SetDirty(m); return m;
        }

        /// The mesh asset, emptied. It is filled anew in place: after EditorUtility.CopySerialized the graphics card went on
        /// drawing the mesh from before.
        public static Mesh Asset(string name)
        {
            string path = Dir + "/" + name + ".asset"; var m = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (m == null) { m = new Mesh { name = name }; AssetDatabase.CreateAsset(m, path); }
            m.Clear(); EditorUtility.SetDirty(m); return m;
        }

        /// Puts the content of one mesh into a mesh asset that is in use, channel by channel (see Asset for the reason).
        public static void Refill(Mesh asset, Mesh from)
        {
            asset.Clear(); asset.indexFormat = from.indexFormat; asset.SetVertices(from.vertices);
            if (from.HasVertexAttribute(VertexAttribute.Normal)) asset.SetNormals(from.normals);
            if (from.HasVertexAttribute(VertexAttribute.Tangent)) asset.SetTangents(from.tangents);
            if (from.HasVertexAttribute(VertexAttribute.Color)) asset.SetColors(from.colors32);
            for (int ch = 0; ch < 8; ch++)
                if (from.HasVertexAttribute(VertexAttribute.TexCoord0 + ch)) { var uv = new List<Vector4>(); from.GetUVs(ch, uv); asset.SetUVs(ch, uv); }
            asset.SetTriangles(from.triangles, 0, false); asset.bounds = from.bounds; EditorUtility.SetDirty(asset);
        }

        public static void Put(GameObject root, string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name); go.transform.SetParent(root.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
        }

        // Half of a swift seen from above, metres: outline from the beak to the tail, wing as a narrow sickle. The other half is mirrored.
        static Mesh SwiftMesh(Group[] groups, Mesh m)
        {
            var P = new List<Vector3>(); var W = new List<float>(); var T = new List<int>();
            void Tri(Vector3 a, float wa, Vector3 b, float wb, Vector3 c, float wc) { foreach (var q in new[] { (a, wa), (b, wb), (c, wc) }) { T.Add(P.Count); P.Add(q.Item1); W.Add(q.Item2); } }
            // body: a spindle of four sides, 17 cm long
            float[] bz = { 0.085f, 0.062f, 0.02f, -0.03f, -0.065f }, br = { 0f, 0.016f, 0.021f, 0.013f, 0.006f };
            Vector3 Ring(int k, int i) { float a = (i + 0.5f) * Mathf.PI / 2f; return new Vector3(Mathf.Cos(a) * br[k], Mathf.Sin(a) * br[k] * 0.9f, bz[k]); }
            for (int k = 0; k + 1 < bz.Length; k++) for (int i = 0; i < 4; i++) { Tri(Ring(k, i), 0, Ring(k, i + 1), 0, Ring(k + 1, i), 0); Tri(Ring(k, i + 1), 0, Ring(k + 1, i + 1), 0, Ring(k + 1, i), 0); }
            // front and back edge of the wing: distance from the body, front z, back z
            float[] wx = { 0.012f, 0.05f, 0.095f, 0.145f, 0.185f, 0.212f }, wf = { 0.047f, 0.052f, 0.042f, 0.012f, -0.028f, -0.066f }, wb = { -0.006f, 0.002f, -0.002f, -0.022f, -0.05f, -0.068f };
            for (int s = -1; s <= 1; s += 2)
            {
                for (int k = 0; k + 1 < wx.Length; k++)
                {
                    float w0 = (wx[k] - wx[0]) / (wx[5] - wx[0]), w1 = (wx[k + 1] - wx[0]) / (wx[5] - wx[0]);
                    Vector3 a = new Vector3(s * wx[k], 0.006f, wf[k]), b = new Vector3(s * wx[k + 1], 0.006f, wf[k + 1]), c = new Vector3(s * wx[k], 0.004f, wb[k]), d = new Vector3(s * wx[k + 1], 0.004f, wb[k + 1]);
                    Tri(a, w0 + 0.001f, b, w1, c, w0 + 0.001f); Tri(b, w1, d, w1, c, w0 + 0.001f);
                }
                Tri(new Vector3(0, 0.002f, -0.05f), 0, new Vector3(s * 0.007f, 0.002f, -0.06f), 0, new Vector3(s * 0.017f, 0.002f, -0.108f), 0);   // forked tail
            }
            var pos = new List<Vector3>(); var nor = new List<Vector3>(); var col = new List<Color>(); var u0 = new List<Vector4>(); var u1 = new List<Vector4>(); var u2 = new List<Vector4>(); var idx = new List<int>();
            var rnd = new System.Random(7); var lo = Vector3.one * 1e9f; var hi = -lo;
            int gi = 0;
            foreach (var g in groups)
            {
                var mid = new Vector4(g.mid[0], g.mid[1], g.mid[2], 1.7f * gi++); var size = new Vector4(g.size[0], g.size[1], g.rise, g.speed);
                var e = new Vector3(size.x * 1.25f + 5, size.z + 5, size.y * 1.25f + 5); lo = Vector3.Min(lo, (Vector3)mid - e); hi = Vector3.Max(hi, (Vector3)mid + e);
                for (int b = 0; b < g.birds; b++)
                {
                    var bird = new Vector4((float)(rnd.NextDouble() * 1.1 + 0.12 * b), (float)rnd.NextDouble(), 0, 0); int at = pos.Count;
                    for (int i = 0; i < P.Count; i++)
                    {
                        int f = i / 3 * 3; pos.Add(P[i]); nor.Add(Vector3.Cross(P[f + 1] - P[f], P[f + 2] - P[f]).normalized);
                        col.Add(new Color(W[i], 0, 0, 1)); u0.Add(bird); u1.Add(mid); u2.Add(size); idx.Add(at + T[i]);
                    }
                }
            }
            m.indexFormat = pos.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m.SetVertices(pos); m.SetNormals(nor); m.SetColors(col); m.SetUVs(0, u0); m.SetUVs(1, u1); m.SetUVs(2, u2); m.SetTriangles(idx, 0, false);
            m.bounds = new Bounds((lo + hi) / 2, hi - lo);
            return m;
        }

        static Mesh MoteMesh(int fluff, int midges, Mesh m)
        {
            var rnd = new System.Random(11); float R() => (float)rnd.NextDouble();
            var pos = new List<Vector3>(); var u0 = new List<Vector4>(); var u1 = new List<Vector4>(); var idx = new List<int>();
            for (int i = 0; i < fluff + midges; i++)
            {
                var a = new Vector4(R(), R(), R(), i < fluff ? 0 : 1); var b = new Vector4(R(), R(), R(), R()); int at = pos.Count;
                pos.Add(new Vector3(-1, -1)); pos.Add(new Vector3(-1, 1)); pos.Add(new Vector3(1, 1)); pos.Add(new Vector3(1, -1));
                for (int k = 0; k < 4; k++) { u0.Add(a); u1.Add(b); }
                idx.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
            }
            m.SetVertices(pos); m.SetUVs(0, u0); m.SetUVs(1, u1); m.SetTriangles(idx, 0, false);
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 2000);
            return m;
        }
    }
}
