using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// The things that move far away (shader Descent/FarLife): wheel, boats, sails, cars on the bridges. The mesh and the ways are
    /// made by _Descent/life/far.py; here they become assets under /Life. DescentLife.Build calls it.
    public static class DescentFarLife
    {
        [Serializable] public class Part { public string name; public int verts, tris, start; }
        [Serializable] public class Config { public int columns, rows, stride; public float[] wheel, axis; public float wheel_seconds = 170; public Part[] meshes = new Part[0]; }
        public const string ConfigPath = "_Descent/life_far.json", MeshPath = "_Descent/life/far_mesh.bin", WaysPath = "_Descent/life/far_paths.bin";

        [MenuItem("Descent/Life/Build Far Things")]
        public static void Menu() => Debug.Log(Build());

        public static string Build()
        {
            if (!File.Exists(ConfigPath) || !File.Exists(MeshPath) || !File.Exists(WaysPath)) return "far things: no files";
            var sh = Shader.Find("Descent/FarLife"); if (sh == null || ShaderUtil.ShaderHasError(sh)) return "ERROR far things: shader Descent/FarLife is missing or broken";
            var cfg = DescentUtil.LoadJson<Config>(ConfigPath); byte[] blob = File.ReadAllBytes(MeshPath), raw = File.ReadAllBytes(WaysPath);
            if (raw.Length != cfg.columns * cfg.rows * 16) return "ERROR far things: the ways do not fit " + ConfigPath;
            var life = GameObject.Find("/" + DescentLife.RootName); if (life == null) life = new GameObject(DescentLife.RootName);
            var old = life.transform.Find("Far"); if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
            var root = new GameObject("Far"); root.transform.SetParent(life.transform, false);

            string path = DescentLife.Dir + "/far_ways.asset"; var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex == null || tex.width != cfg.columns || tex.height != cfg.rows) { if (tex != null) AssetDatabase.DeleteAsset(path); tex = new Texture2D(cfg.columns, cfg.rows, TextureFormat.RGBAFloat, false, true); AssetDatabase.CreateAsset(tex, path); }
            tex.wrapMode = TextureWrapMode.Clamp; tex.filterMode = FilterMode.Bilinear; tex.LoadRawTextureData(raw); tex.Apply(false, false); EditorUtility.SetDirty(tex);
            var box = new Bounds(); var ways = new float[raw.Length / 4]; Buffer.BlockCopy(raw, 0, ways, 0, raw.Length);
            for (int i = 0; i < ways.Length; i += 4) { var p = new Vector3(ways[i], ways[i + 1], ways[i + 2]); if (i == 0) box = new Bounds(p, Vector3.zero); else box.Encapsulate(p); }
            box.Encapsulate(new Bounds(new Vector3(cfg.wheel[0], cfg.wheel[1], cfg.wheel[2]), Vector3.one * 50)); box.Expand(40);

            string msg = "far things:";
            foreach (var part in cfg.meshes)
            {
                int n = part.verts, s = cfg.stride; var f = new float[n * s]; Buffer.BlockCopy(blob, part.start, f, 0, n * s * 4); var idx = new int[part.tris * 3]; Buffer.BlockCopy(blob, part.start + n * s * 4, idx, 0, idx.Length * 4);
                var pos = new Vector3[n]; var nor = new Vector3[n]; var col = new Vector4[n]; var u0 = new Vector4[n]; var u1 = new Vector4[n]; Vector4 V(int k) => new Vector4(f[k], f[k + 1], f[k + 2], f[k + 3]);
                for (int i = 0; i < n; i++) { int k = i * s; pos[i] = new Vector3(f[k], f[k + 1], f[k + 2]); nor[i] = new Vector3(f[k + 3], f[k + 4], f[k + 5]); col[i] = V(k + 6); u0[i] = V(k + 10); u1[i] = V(k + 14); }
                var mesh = DescentLife.Asset("far_" + part.name); mesh.indexFormat = n > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16; mesh.SetVertices(pos); mesh.SetNormals(nor);
                mesh.SetColors(Array.ConvertAll(col, c => new Color(c.x, c.y, c.z, c.w))); mesh.SetUVs(0, u0); mesh.SetUVs(1, u1); mesh.SetTriangles(idx, 0, false); mesh.bounds = box;
                bool wake = part.name == "wake"; var m = DescentLife.Mat("Far_" + part.name, "Descent/FarLife");
                m.SetTexture("_Paths", tex); m.SetVector("_Size", new Vector4(cfg.columns, cfg.rows, 0, 0)); m.SetVector("_Hub", new Vector3(cfg.wheel[0], cfg.wheel[1], cfg.wheel[2])); m.SetVector("_Axis", new Vector3(cfg.axis[0], cfg.axis[1], cfg.axis[2])); m.SetFloat("_WheelSeconds", cfg.wheel_seconds);
                m.SetVector("_SunDir", -RenderSettings.sun.transform.forward); m.SetColor("_SunColor", RenderSettings.sun.color.linear * RenderSettings.sun.intensity);
                m.SetFloat("_Src", (float)(wake ? BlendMode.SrcAlpha : BlendMode.One)); m.SetFloat("_Dst", (float)(wake ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero)); m.SetFloat("_Z", wake ? 0 : 1);
                m.renderQueue = wake ? 2985 : -1; m.SetShaderPassEnabled("ShadowCaster", !wake);
                DescentLife.Put(root, part.name, mesh, m); msg += " " + part.name + " " + part.tris + " triangles";
            }
            return msg;
        }
    }
}
