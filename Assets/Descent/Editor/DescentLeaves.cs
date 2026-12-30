using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// The leaves of all trees and bushes with three materials (shader Descent/Leaves): leaves with a large picture, leaves with a small one and
    /// the cards of far trees. They had 117, and in the view over the hill the processor changed the material some 200 times for them (measured
    /// with one wrong material on everything: 0.6 of 2.7 ms of the main thread in the corridor of way A, 0.3 on the hill).
    ///
    /// The pictures of the materials are the slices of a texture array. All slices of an array have one size, so leaves of 1024 have their own
    /// array (it takes a quarter of the memory). A smaller picture of a far tree is put in from its own step of the mip chain on and only the steps
    /// above it are enlarged: at the same distance the card reads the same step as before (packed anew, at most 0.5 of 255 off in the mean). The
    /// arrays are files made once by Pictures() and made again when a picture changes; like the light maps they are not in git. What differs
    /// between the materials stands in DescentLeafRows.cginc, written by Pictures() too, and tangent.w = +-(1 + row) leads there; row 0 is
    /// nobody's. The strength of the wind goes into the vertex colours.
    ///
    /// Works on the copy of the scene that is played or goes into the world (DescentFrame, after DescentLean). "noleaves" in _Descent/frame.txt
    /// leaves it out.
    public static class DescentLeaves
    {
        public const string SUFFIX = "_leaves", ShaderName = "Descent/Leaves", FreeName = "Descent/LeavesFree", WholeName = "Descent/LeavesWhole"; const int NEAR = 3; const string Dir = "Assets/Descent/Materials/Frame/", KeyFile = "_Descent/leaf_pictures.txt", RowFile = "Assets/Descent/Shaders/DescentLeafRows.cginc"; const float WIND = 0.42f; const int KINDS = 3; static readonly int[] Size = { 2048, 512, 1024 }; static readonly string[] Files = { "LeafPictures", "FarTreePictures", "SmallLeafPictures", "LeafNormals" }, Names = { "Leaves", "FarTrees", "SmallLeaves" };
        static readonly string[] Table = { "_Color", "_MainTex", "_BumpMap", "_Cutoff", "_Saturation", "_Gain", "_HueVariation", "_ClusterVariation", "_Wrap", "_Through", "_Scatter", "_OpenFloor", "_Wind" };
        public static readonly Dictionary<Mesh, Mesh> From = new Dictionary<Mesh, Mesh>();
        public static readonly List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>> Before = new List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>>(); static readonly List<System.Action> undo = new List<System.Action>();
        public static void Show(bool on) => DescentPalette.Swap(on, Before, undo);

        /// 0 = leaves with a picture of 2048, 1 = the card of a far tree, 2 = leaves with a picture of 1024, -1 = keeps its own material
        static int Kind(Material m)
        {
            if (m == null || m.shader.name != "Descent/Tree" || m.renderQueue != 2450 || m.shaderKeywords.Length > 0) return -1; var t = m.GetTexture("_MainTex") as Texture2D; if (t == null || t.width != t.height || t.graphicsFormat != GraphicsFormat.RGBA_DXT5_SRGB) return -1;
            if (m.GetColor("_Color").a != 1 || m.GetTextureScale("_MainTex") != Vector2.one || m.GetTextureOffset("_MainTex") != Vector2.zero || t.mipMapBias != 0 || t.filterMode != FilterMode.Bilinear || t.wrapMode != TextureWrapMode.Repeat) return -1;
            var n = m.GetTexture("_BumpMap"); if (m.GetFloat("_FarOpen") > 0) return n == null && t.width <= 512 ? 1 : -1; return n != null && n.width == 1024 && n.height == 1024 && n.graphicsFormat == GraphicsFormat.RGBA_DXT5_UNorm ? (t.width == 2048 ? 0 : t.width == 1024 ? 2 : -1) : -1;
        }
        static bool Alike(Material a, Material b)
        {
            var s = a.shader; for (int i = 0; i < s.GetPropertyCount(); i++)
            {
                string n = s.GetPropertyName(i); if (Table.Contains(n)) continue; var t = s.GetPropertyType(i);
                if (t == ShaderPropertyType.Texture ? a.GetTexture(n) != b.GetTexture(n) : t == ShaderPropertyType.Color || t == ShaderPropertyType.Vector ? a.GetVector(n) != b.GetVector(n) : a.GetFloat(n) != b.GetFloat(n)) return false;
            }
            return true;
        }

        public static string Apply(GameObject root)
        {
            Before.Clear(); undo.Clear(); From.Clear(); var clock = System.Diagnostics.Stopwatch.StartNew(); var shader = Shader.Find(ShaderName); var freely = Shader.Find(FreeName); var wholly = Shader.Find(WholeName); if (shader == null || freely == null || wholly == null) return "leaves as they are: the shader is missing";
            var things = new List<MeshRenderer>(); var kind = new Dictionary<Material, int>(); var first = new Material[KINDS];
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null || r.HasPropertyBlock()) continue; var ms = r.sharedMaterials; var me = f.sharedMesh; bool any = false;
                foreach (var m in ms) { if (m == null) continue; int k; if (!kind.TryGetValue(m, out k)) { k = Kind(m); if (k >= 0) { if (first[k] == null) first[k] = m; else if (!Alike(first[k], m)) k = -1; } kind[m] = k; } any |= k >= 0; }
                if (any && ms.Length == me.subMeshCount && me.vertexBufferCount == 1 && me.HasVertexAttribute(VertexAttribute.Tangent) && me.GetVertexAttributeFormat(VertexAttribute.Tangent) == VertexAttributeFormat.Float32
                    && me.HasVertexAttribute(VertexAttribute.Color) && me.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.UNorm8) things.Add(r);
            }
            var mine = kind.Where(k => k.Value >= 0).Select(k => k.Key).OrderBy(m => m.name).ToList(); if (things.Count == 0) return "leaves as they are: nothing fits";
            var p = Load(mine, kind, false); if (p == null) { Debug.LogWarning("[Descent] The arrays of leaf pictures are missing or old, so the leaves are drawn in the slower way. They belong to the baked data (README.md), or make them with Descent > Bake > Leaf Pictures."); return "leaves as they are: old pictures"; }

            var row = new Dictionary<Material, int>(); foreach (var m in mine) row[m] = row.Count + 1;
            if (!SameRows(Rows(mine, kind, p))) { Debug.LogWarning("[Descent] A leaf material has changed since its numbers were written, so the leaves are drawn in the slower way: run Descent > Bake > Leaf Pictures."); return "leaves as they are: old numbers"; }
            var flat = new Texture2DArray(4, 4, 1, TextureFormat.RGBA32, false, true) { name = "FlatNormal" }; flat.SetPixels32(Enumerable.Repeat(new Color32(255, 128, 255, 128), 16).ToArray(), 0); flat.Apply(false, false);
            // what stands there once goes another way through the engine than what is drawn by instancing: two materials of each kind
            // Each of them three times, see DescentDepthFirst.shader: crowns near by have the leaves where the depth of the picture is laid (queue 110 on) and
            // the leaves elsewhere (121 on), from the fourth level of detail on one material does both
            const int ALL = KINDS * 2; var mat = new Material[ALL * 3]; for (int i = 0; i < mat.Length; i++)
            {
                int way = i / ALL; int k = i % ALL / 2; if (first[k] == null) continue; var q = mat[i] = new Material(way == 0 ? shader : way == 1 ? freely : wholly) { name = Names[k] + (i % 2 == 0 ? "_still" : "_many") + (way == 0 ? "" : way == 1 ? "_free" : "_whole"), enableInstancing = i % 2 == 1, renderQueue = (way == 1 ? 121 : 110) + i % ALL };
                for (int j = 0; j < first[k].shader.GetPropertyCount(); j++) { string n = first[k].shader.GetPropertyName(j); if (Table.Contains(n)) continue; var t = first[k].shader.GetPropertyType(j); if (t == ShaderPropertyType.Texture) q.SetTexture(n, first[k].GetTexture(n)); else if (t == ShaderPropertyType.Vector) q.SetVector(n, first[k].GetVector(n)); else if (t == ShaderPropertyType.Color) q.SetColor(n, first[k].GetColor(n)); else q.SetFloat(n, first[k].GetFloat(n)); }
                q.SetFloat("_Wind", WIND); q.SetTexture("_Leaves", p.array[k]); q.SetTexture("_Normals", k != 1 ? p.normals : flat);
            }

            var far = new HashSet<Renderer>(things); foreach (var g in root.GetComponentsInChildren<LODGroup>(true)) foreach (var l in g.GetLODs().Take(NEAR)) foreach (var r in l.renderers) far.Remove(r);
            int before = 0, after = 0; long corners = 0, twice = 0; var made = new Dictionary<string, Mesh>(); var seen = new HashSet<Mesh>(); var wind = new float[mine.Count + 1]; wind[0] = 1; foreach (var kv in row) wind[kv.Value] = kv.Key.GetFloat("_Wind") / WIND;
            foreach (var g in things.GroupBy(r => r.GetComponent<MeshFilter>().sharedMesh))
            {
                var me = g.Key; foreach (var set in g.GroupBy(r => string.Join(",", r.sharedMaterials.Select(m => m != null && kind[m] >= 0 ? row[m] : -1)) + (far.Contains(r) ? " far" : "")))
                {
                    bool many = set.Count() > 1, one = far.Contains(set.First()); var ms = set.First().sharedMaterials; var kinds = ms.Select(m => m == null ? -1 : kind[m]).ToArray(); var pals = kinds.Where(k => k >= 0).Distinct().ToList();
                    var c = DescentPalette.Build(me, ms.Select((m, i) => kinds[i] < 0 ? -1 : row[m]).ToArray(), kinds.Select(k => pals.IndexOf(k)).ToArray(), pals.Count, SUFFIX); int own = c.subMeshCount; if (!one) c.subMeshCount = own + pals.Count; for (int i = 0; i < pals.Count && !one; i++) c.SetSubMesh(own + i, c.GetSubMesh(i), MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);   // the same triangles again
                    From[c] = me; corners += c.vertexCount; if (!seen.Add(me)) twice += c.vertexCount;
                    if (ms.Any(m => m != null && kind[m] >= 0 && wind[row[m]] != 1)) { var col = c.colors32; var tan = c.tangents; for (int i = 0; i < col.Length; i++) { float w = wind[(int)(Mathf.Abs(tan[i].w) - 0.5f)]; if (w == 1) continue; col[i].r = (byte)Mathf.RoundToInt(col[i].r * w); col[i].g = (byte)Mathf.RoundToInt(col[i].g * Mathf.Sqrt(w)); } c.colors32 = col; }   // the sway goes with the square of green
                    foreach (var r in set)
                    {
                        var old = r.sharedMaterials; if (EditorApplication.isPlayingOrWillChangePlaymode) Before.Add(new KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>(r, new KeyValuePair<Mesh, Material[]>(me, old)));
                        r.GetComponent<MeshFilter>().sharedMesh = c; r.sharedMaterials = pals.Select(k => mat[(one ? ALL * 2 : 0) + k * 2 + (many ? 1 : 0)]).Concat(old.Where((m, i) => kinds[i] < 0)).Concat(one ? new Material[0] : pals.Select(k => mat[ALL + k * 2 + (many ? 1 : 0)])).ToArray(); before += old.Length; after += r.sharedMaterials.Length;
                    }
                }
            }
            return $"{things.Count} plants take their {mine.Count} leaf materials from {mat.Count(m => m != null)} ({far.Count} far ones have one material, the others a second one for the places without a laid depth; {before} parts are {after} now, {From.Count} meshes with {corners / 1000} thousand corners, {twice / 1000} thousand of them twice, {kind.Count(k => k.Value < 0 && k.Key.shader.name == "Descent/Tree")} leaf materials stay, {clock.Elapsed.TotalSeconds:F1} s)";
        }

        static bool SameRows(string rows) => File.Exists(RowFile) && File.ReadAllText(RowFile).Replace("\r", "") == rows;   // git may write it with other line ends

        /// The numbers in which the materials differ, as constants for the shader: four of four for each material, the first four are nobody's.
        static string Rows(List<Material> mine, Dictionary<Material, int> kind, Set p)
        {
            var b = new System.Text.StringBuilder("// Written by DescentLeaves.Pictures() out of the leaf materials: change those.\n// cutoff, picture, normal map, change of hue | colour times gain, saturation | light through the leaf, scatter | clusters, wrap, open floor\n");
            System.Action<float, float, float, float> add = (x, y, z, w) => b.Append("    ").Append(string.Join(", ", new[] { x, y, z, w }.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)))).Append(",\n");
            b.Append($"static const float4 LEAF_ROWS[{4 * (mine.Count + 1)}] = {{\n"); for (int i = 0; i < 4; i++) add(0, 0, 0, 0);
            foreach (var m in mine)
            {
                int k = kind[m]; var c = m.GetColor("_Color").linear; float g = m.GetFloat("_Gain"); var th = m.GetVector("_Through"); b.Append("    // ").Append(m.name).Append('\n');
                add(m.GetFloat("_Cutoff"), p.leaf[k].IndexOf(m.GetTexture("_MainTex")), k != 1 ? p.normal.IndexOf(m.GetTexture("_BumpMap")) : 0, m.GetFloat("_HueVariation")); add(c.r * g, c.g * g, c.b * g, m.GetFloat("_Saturation"));
                add(th.x, th.y, th.z, m.GetFloat("_Scatter")); add(m.GetFloat("_ClusterVariation"), m.GetFloat("_Wrap"), m.GetFloat("_OpenFloor"), 0);
            }
            b.Length -= 2; return b.Append("\n};\n").ToString();
        }

        class Set { public List<Texture>[] leaf; public List<Texture> normal; public Texture2DArray[] array; public Texture2DArray normals; }
        static string Key(IEnumerable<Texture> l) => string.Join(" ", l.Select(t => { string f = AssetDatabase.GetAssetPath(t); return AssetDatabase.AssetPathToGUID(f) + ":" + DescentUtil.FileId(f) + ":" + t.width + "x" + t.height; }));   // the size: texture_light.json and its like change it

        /// The arrays for these materials; null if they are old and must not be made now.
        static Set Load(List<Material> mine, Dictionary<Material, int> kind, bool make)
        {
            System.Func<string, System.Func<int, bool>, List<Texture>> of = (n, fits) => mine.Where(m => fits(kind[m])).Select(m => m.GetTexture(n)).Distinct().OrderBy(AssetDatabase.GetAssetPath, System.StringComparer.Ordinal).ToList();
            var s = new Set { leaf = Enumerable.Range(0, KINDS).Select(k => of("_MainTex", x => x == k)).ToArray(), normal = of("_BumpMap", x => x != 1) };
            var lists = s.leaf.Concat(new[] { s.normal }).ToArray(); var keys = lists.Select((l, i) => Files[i] + " " + Key(l)).ToArray(); var old = File.Exists(KeyFile) ? File.ReadAllLines(KeyFile) : new string[0]; var res = new Texture2DArray[lists.Length];
            for (int i = 0; i < lists.Length; i++)
            {
                string path = Dir + Files[i] + ".asset"; if (old.Contains(keys[i])) res[i] = AssetDatabase.LoadAssetAtPath<Texture2DArray>(path); if (res[i] != null || lists[i].Count == 0) continue; if (!make) return null;
                res[i] = Array(lists[i].Cast<Texture2D>().ToList(), i < KINDS ? Size[i] : 1024, path);
            }
            if (make) File.WriteAllLines(KeyFile, keys); s.array = res.Take(KINDS).ToArray(); s.normals = res[KINDS]; return s;
        }

        [MenuItem("Descent/Bake/5. Leaf Pictures")]
        static void PicturesMenu() => Debug.Log("[Descent] leaf pictures: " + Pictures());

        /// Makes the arrays anew if a picture has changed since (nothing to do = at once). Edit mode only.
        public static string Pictures()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); var root = GameObject.Find("/" + DescentSceneBuilder.RootName); if (root == null || EditorApplication.isPlaying) return "ERROR: open the scene, no play mode"; var kind = new Dictionary<Material, int>(); var first = new Material[KINDS];
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true)) foreach (var m in r.sharedMaterials) { if (m == null || kind.ContainsKey(m)) continue; int k = Kind(m); if (k >= 0) { if (first[k] == null) first[k] = m; else if (!Alike(first[k], m)) k = -1; } kind[m] = k; }
            var ripe = kind.Where(k => k.Value >= 0).Select(k => k.Key).OrderBy(m => m.name).ToList();
            var had = Load(ripe, kind, false); if (had != null && SameRows(Rows(ripe, kind, had))) return "the pictures are as they were";
            worst = 0; var s = Load(ripe, kind, true); File.WriteAllText(RowFile, Rows(ripe, kind, s)); AssetDatabase.ImportAsset(RowFile); AssetDatabase.ImportAsset("Assets/Descent/Shaders/DescentLeaves.shader", ImportAssetOptions.ForceUpdate); return $"{s.leaf[0].Count} + {s.leaf[2].Count} pictures of leaves, {s.normal.Count} normal maps, {s.leaf[1].Count} far trees in {clock.Elapsed.TotalSeconds:F0} s, packing them again changed the most changed one by {worst:F2} of 255; other leaf materials: {string.Join(", ", kind.Where(k => k.Value < 0 && k.Key.shader.name == "Descent/Tree").Select(k => k.Key.name))}";
        }

        static float worst;

        static Texture2DArray Array(List<Texture2D> src, int size, string path)
        {
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(src[0].graphicsFormat);
            var a = new Texture2DArray(size, size, src.Count, src[0].graphicsFormat, TextureCreationFlags.MipChain) { name = Path.GetFileNameWithoutExtension(path), filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, anisoLevel = src.Max(t => t.anisoLevel) };
            // The points are read from the card and packed again. The packed bytes of a texture are of no use here: half of the pictures are
            // crunched, so their bytes are a stream of Crunch although graphicsFormat says DXT5, and reading them as blocks crashed the editor.
            for (int i = 0; i < src.Count; i++)
            {
                int up = 0; while (src[i].width << up < size) up++; Color32[] p = null;
                for (int m = 0; m < a.mipmapCount; m++)
                {
                    int n = size >> m; if (n >= 4) p = m < up ? Enlarged(Read(src[i], 0, 0, srgb), src[i].width, n, srgb) : Read(src[i], 0, m - up, srgb);   // the last two steps take the block of 4 x 4
                    var one = new Texture2D(Mathf.Max(n, 4), Mathf.Max(n, 4), TextureFormat.RGBA32, false, !srgb); one.SetPixels32(p); EditorUtility.CompressTexture(one, TextureFormat.DXT5, TextureCompressionQuality.Normal); a.SetPixelData(one.GetPixelData<byte>(0), m, i); Object.DestroyImmediate(one);
                }
            }
            a.Apply(false, false);
            for (int i = 0; i < src.Count; i++)
            {
                int up = 0; while (src[i].width << up < size) up++;
                for (int m = 0; m < 4; m++) { var p = Read(a, i, up + m, srgb); var q = Read(src[i], 0, m, srgb); long d = 0; for (int k = 0; k < p.Length; k++) d += Mathf.Abs(p[k].r - q[k].r) + Mathf.Abs(p[k].g - q[k].g) + Mathf.Abs(p[k].b - q[k].b) + Mathf.Abs(p[k].a - q[k].a); float mean = d / 4f / p.Length; worst = Mathf.Max(worst, mean); if (mean > 3) throw new System.Exception($"slice {i} is not {src[i].name}: step {m} differs by {mean} of 255"); }
            }
            AssetDatabase.DeleteAsset(path); AssetDatabase.CreateAsset(a, path); var so = new SerializedObject(a); so.FindProperty("m_IsReadable").boolValue = false; so.ApplyModifiedPropertiesWithoutUndo(); AssetDatabase.SaveAssets(); return a;
        }

        /// The points of one step of a picture as the card has them.
        static Color32[] Read(Texture t, int slice, int step, bool srgb)
        {
            int n = t.width >> step; var one = new Texture2D(n, n, t.graphicsFormat, TextureCreationFlags.None) { filterMode = FilterMode.Point }; Graphics.CopyTexture(t, slice, step, one, 0, 0);
            var rt = RenderTexture.GetTemporary(n, n, 0, RenderTextureFormat.ARGB32, srgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear); Graphics.Blit(one, rt); var old = RenderTexture.active; RenderTexture.active = rt;
            var r = new Texture2D(n, n, TextureFormat.RGBA32, false, !srgb); r.ReadPixels(new Rect(0, 0, n, n), 0, 0); var p = r.GetPixels32(); RenderTexture.active = old; RenderTexture.ReleaseTemporary(rt); Object.DestroyImmediate(one); Object.DestroyImmediate(r); return p;
        }

        /// What the card shows of the picture when it is enlarged: between the points, in linear light.
        static Color32[] Enlarged(Color32[] p, int n, int size, bool srgb)
        {
            var lin = new float[256]; for (int i = 0; i < 256; i++) lin[i] = srgb ? Mathf.GammaToLinearSpace(i / 255f) : i / 255f; var q = new Color32[size * size]; float f = (float)n / size;
            System.Threading.Tasks.Parallel.For(0, size, y =>
            {
                float v = (y + 0.5f) * f - 0.5f; int y0 = Mathf.FloorToInt(v); float b = v - y0; int ya = ((y0 + n) % n) * n, yb = ((y0 + 1 + n) % n) * n;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) * f - 0.5f; int x0 = Mathf.FloorToInt(u); float a = u - x0; int xa = (x0 + n) % n, xb = (x0 + 1 + n) % n; var c0 = p[ya + xa]; var c1 = p[ya + xb]; var c2 = p[yb + xa]; var c3 = p[yb + xb]; float w0 = (1 - a) * (1 - b), w1 = a * (1 - b), w2 = (1 - a) * b, w3 = a * b;
                    float r = lin[c0.r] * w0 + lin[c1.r] * w1 + lin[c2.r] * w2 + lin[c3.r] * w3, g = lin[c0.g] * w0 + lin[c1.g] * w1 + lin[c2.g] * w2 + lin[c3.g] * w3, h = lin[c0.b] * w0 + lin[c1.b] * w1 + lin[c2.b] * w2 + lin[c3.b] * w3, o = c0.a * w0 + c1.a * w1 + c2.a * w2 + c3.a * w3;
                    if (srgb) { r = Mathf.LinearToGammaSpace(r); g = Mathf.LinearToGammaSpace(g); h = Mathf.LinearToGammaSpace(h); } q[y * size + x] = new Color32((byte)(r * 255f + 0.5f), (byte)(g * 255f + 0.5f), (byte)(h * 255f + 0.5f), (byte)(o + 0.5f));
                }
            });
            return q;
        }
    }
}
