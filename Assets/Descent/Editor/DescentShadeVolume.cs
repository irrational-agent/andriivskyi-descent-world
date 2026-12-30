using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// The light in the shade of the wood for leaves, bark and grass (DescentShadeVolume.cginc): hands the scene to
    /// _Descent/tools/shade_volume/shade_volume.py and its result to the materials. Run by _Descent/tools/shade_volume.sh.
    public static class DescentShadeVolume
    {
        const string Dir = "Assets/Descent/Settings/TreeLight", TexPath = Dir + "/shade_volume.png", Work = "_Descent/tools/shade_volume/work/";
        const string GroundMap = "Assets/Descent/Settings/SunShafts/zone.exr", ShaftMat = "Assets/Descent/Settings/SunShafts/SunShafts.mat";
        static readonly Vector3 Min = new Vector3(-300, -46, -230), Size = new Vector3(460, 80, 400);   // the same box in the script
        const int NX = 368, NZ = 320;
        const float Sky = 0.873f;      // brightness of the open sky from above (look.json: ambient)

        public static string Export()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "[Descent] shade volume: not in play mode";
            Directory.CreateDirectory(Work);
            var inv = CultureInfo.InvariantCulture;
            var ids = new Dictionary<string, int>();
            var pts = new List<float>();
            StringBuilder meshes = new StringBuilder(), plants = new StringBuilder();
            int n = 0;
            foreach (var lg in Object.FindObjectsOfType<LODGroup>(true))
            {
                if (lg.hideFlags != HideFlags.None || (lg.transform.parent != null && lg.transform.parent.name.StartsWith("VegVista"))) continue;
                var lods = lg.GetLODs();
                if (lods.Length == 0) continue;
                var parts = new List<MeshFilter>();
                string key = "";
                foreach (var r in lods[0].renderers)
                {
                    var mf = r != null ? r.GetComponent<MeshFilter>() : null;
                    if (mf == null || mf.sharedMesh == null || !System.Array.Exists(r.sharedMaterials, IsLeaf)) continue;
                    parts.Add(mf); key += mf.sharedMesh.GetInstanceID() + ",";
                }
                if (parts.Count == 0) continue;
                if (!ids.TryGetValue(key, out int id))
                {
                    ids[key] = id = ids.Count;
                    int start = pts.Count / 4;
                    foreach (var mf in parts) AddLeaves(mf, lg.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix, pts);
                    meshes.Append(id + " " + start + " " + (pts.Count / 4 - start) + " " + lg.name.Replace(' ', '_') + "\n");
                }
                plants.Append(id);
                for (int i = 0; i < 12; i++) plants.Append(" " + lg.transform.localToWorldMatrix[i / 4, i % 4].ToString("R", inv));
                plants.Append(" " + lg.name.Replace(' ', '_') + "\n");
                n++;
            }
            Write("points.raw", pts.ToArray());
            File.WriteAllText(Work + "meshes.txt", meshes.ToString());
            File.WriteAllText(Work + "plants.txt", plants.ToString());
            Write("ground.raw", Ground());
            Write("solid.raw", Solid());
            return $"[Descent] shade volume: {n} plants, {ids.Count} kinds, {pts.Count / 4} points of leaves";
        }

        static bool IsLeaf(Material m) => m != null && m.shader != null && m.shader.name == "Descent/Tree";

        /// Points on the leaf cards, each with the area it stands for (at most 0.25 m2).
        static void AddLeaves(MeshFilter mf, Matrix4x4 toRoot, List<float> pts)
        {
            var mats = mf.GetComponent<Renderer>().sharedMaterials;
            using (var data = MeshUtility.AcquireReadOnlyMeshData(mf.sharedMesh))
            {
                var d = data[0];
                using (var v = new NativeArray<Vector3>(d.vertexCount, Allocator.Temp))
                {
                    d.GetVertices(v);
                    for (int s = 0; s < d.subMeshCount && s < mats.Length; s++)
                    {
                        if (!IsLeaf(mats[s])) continue;
                        using (var t = new NativeArray<int>(d.GetSubMesh(s).indexCount, Allocator.Temp))
                        {
                            d.GetIndices(t, s);
                            for (int i = 0; i + 2 < t.Length; i += 3)
                            {
                                Vector3 a = toRoot.MultiplyPoint3x4(v[t[i]]), b = toRoot.MultiplyPoint3x4(v[t[i + 1]]), c = toRoot.MultiplyPoint3x4(v[t[i + 2]]);
                                float area = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                                int k = Mathf.Clamp(Mathf.CeilToInt(area / 0.25f), 1, 60);
                                for (int q = 0; q < k; q++)
                                {
                                    float e = (0.5f + q * 0.7548777f) % 1f, f = (0.5f + q * 0.5698403f) % 1f;
                                    if (e + f > 1f) { e = 1f - e; f = 1f - f; }
                                    var p = a + (b - a) * e + (c - a) * f;
                                    pts.Add(p.x); pts.Add(p.y); pts.Add(p.z); pts.Add(area / k);
                                }
                            }
                        }
                    }
                }
            }
        }

        /// Height of the ground per cell, from the map the sun shafts use.
        static float[] Ground()
        {
            var rect = AssetDatabase.LoadAssetAtPath<Material>(ShaftMat).GetVector("_ZoneRect");
            var map = Read(AssetDatabase.LoadAssetAtPath<Texture2D>(GroundMap), 512, 512, TextureFormat.RGBAFloat);
            var h = new float[NX * NZ];
            for (int j = 0; j < NZ; j++)
                for (int i = 0; i < NX; i++)
                    h[j * NX + i] = map.GetPixelBilinear((Min.x + (i + 0.5f) * Size.x / NX - rect.x) / rect.z, (Min.z + (j + 0.5f) * Size.z / NZ - rect.y) / rect.w).g;
            Object.DestroyImmediate(map);
            return h;
        }

        /// Height of the highest solid thing over half cells, plants, glass and mist left out.
        static float[] Solid()
        {
            var hidden = new List<Renderer>();
            foreach (var r in Object.FindObjectsOfType<Renderer>())
            {
                if (!r.enabled) continue;
                bool plant = r.name == "SunShafts" || Named(r.transform.parent) || (r.transform.parent != null && Named(r.transform.parent.parent));
                foreach (var m in r.sharedMaterials)
                    if (m != null && (m.name.StartsWith("M_Trees_") || m.name.StartsWith("M_HillWest_") || m.shader.name == "Descent/Foliage" || m.shader.name == "Descent/Tree" || m.renderQueue >= 2900)) plant = true;
                if (plant) { r.enabled = false; hidden.Add(r); }
            }
            const float top = 200f;
            int w = NX * 2, h = NZ * 2;
            var go = new GameObject("ShadeVolumeCamera") { hideFlags = HideFlags.HideAndDontSave };
            var cam = go.AddComponent<Camera>();
            cam.enabled = false; cam.orthographic = true; cam.useOcclusionCulling = false; cam.allowMSAA = false; cam.renderingPath = RenderingPath.Forward;
            cam.nearClipPlane = 1f; cam.farClipPlane = 301f; cam.orthographicSize = Size.z * 0.5f; cam.aspect = Size.x / Size.z;
            cam.transform.SetPositionAndRotation(new Vector3(Min.x + Size.x * 0.5f, top, Min.z + Size.z * 0.5f), Quaternion.LookRotation(Vector3.down, Vector3.forward));
            RenderTexture depth = new RenderTexture(w, h, 32, RenderTextureFormat.Depth), colour = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
            cam.SetTargetBuffers(colour.colorBuffer, depth.depthBuffer);
            float bias = QualitySettings.lodBias;
            QualitySettings.lodBias = 50f;
            try { cam.Render(); }
            finally { QualitySettings.lodBias = bias; foreach (var r in hidden) r.enabled = true; }
            var t = Read(depth, w, h, TextureFormat.RFloat);
            var y = t.GetRawTextureData<float>().ToArray();
            for (int i = 0; i < y.Length; i++) y[i] = top - (1f + (SystemInfo.usesReversedZBuffer ? 1f - y[i] : y[i]) * 300f);
            Object.DestroyImmediate(t); Object.DestroyImmediate(go); Object.DestroyImmediate(depth); Object.DestroyImmediate(colour);
            return y;
        }

        static bool Named(Transform t) => t != null && t.name.StartsWith("Veg");

        static Texture2D Read(Texture source, int w, int h, TextureFormat format)
        {
            var rt = RenderTexture.GetTemporary(w, h, 0, format == TextureFormat.RFloat ? RenderTextureFormat.RFloat : RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var keep = RenderTexture.active;
            Graphics.Blit(source, rt);
            var t = new Texture2D(w, h, format, false, true) { wrapMode = TextureWrapMode.Clamp };
            RenderTexture.active = rt;
            t.ReadPixels(new Rect(0, 0, w, h), 0, 0); t.Apply();
            RenderTexture.active = keep;
            RenderTexture.ReleaseTemporary(rt);
            return t;
        }

        static void Write(string name, float[] v)
        {
            var b = new byte[v.Length * 4];
            System.Buffer.BlockCopy(v, 0, b, 0, b.Length);
            File.WriteAllBytes(Work + name, b);
        }

        /// Imports the picture as a 3D texture (slices bottom to top) and hands it to all materials of leaves, bark and grass.
        public static string Apply()
        {
            AssetDatabase.ImportAsset(TexPath, ImportAssetOptions.ForceUpdate);
            var ti = (TextureImporter)AssetImporter.GetAtPath(TexPath);
            var st = new TextureImporterSettings();
            ti.ReadTextureSettings(st);
            st.textureShape = TextureImporterShape.Texture3D; st.flipbookColumns = 8; st.flipbookRows = 8;
            st.sRGBTexture = false; st.mipmapEnabled = false; st.alphaIsTransparency = false; st.alphaSource = TextureImporterAlphaSource.FromInput; st.npotScale = TextureImporterNPOTScale.None;
            st.wrapMode = TextureWrapMode.Clamp; st.filterMode = FilterMode.Bilinear; st.readable = false;
            ti.SetTextureSettings(st);
            ti.maxTextureSize = 4096; ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.SaveAndReimport();
            var t = AssetDatabase.LoadAssetAtPath<Texture3D>(TexPath);
            if (t == null) return "[Descent] shade volume: the picture did not become a 3D texture";
            int n = 0;
            foreach (var g in AssetDatabase.FindAssets("t:Material", new[] { "Assets/Descent/Materials" }))
            {
                var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g));
                if (CopyTo(m)) { EditorUtility.SetDirty(m); n++; }
            }
            AssetDatabase.SaveAssets();
            string msg = $"[Descent] shade volume: {t.width}x{t.height}x{t.depth} {t.format}, {n} materials";
            Debug.Log(msg);
            return msg;
        }

        public static bool CopyTo(Material m)
        {
            if (m == null || !m.HasProperty("_ShadeVol")) return false;
            var t = AssetDatabase.LoadAssetAtPath<Texture3D>(TexPath);
            m.SetTexture("_ShadeVol", t);
            m.SetVector("_VolMin", new Vector4(Min.x, Min.y, Min.z, t != null ? 1f : 0f));
            m.SetVector("_VolSize", new Vector4(Size.x, Size.y, Size.z, Sky));
            return true;
        }
    }
}
