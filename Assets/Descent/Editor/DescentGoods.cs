using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Stalls, tents, tables of goods, racks and umbrellas in one draw each. They have three to six materials, and each was a draw in the
    /// picture and one more in the camera's depth: hiding all props took 1.0 of 3.0 ms off the main thread at the square (2026-12-26).
    ///
    /// The idea and the meshes are those of DescentPalette. What a palette cannot hold is the reason for a shader of its own (Descent/Goods):
    /// fabric that moves, cards with holes, inner sides of tarps that glow. The row of a material says how far it moves (0 = not at all),
    /// where it is cut out and how it glows. A thing with holes goes as a whole into a material with clip(), all others into one without.
    ///
    /// Runs before DescentPalette, which then leaves these things alone. A thing that stands once stays in its static batch: the wind is
    /// told along the axes of the surface, and the batch turns those with it. "nogoods" in _Descent/frame.txt leaves it out.
    public static class DescentGoods
    {
        public const string SUFFIX = "_goods", ShaderName = "Descent/Goods";
        const string CLOTH = "Descent/Cloth", PLUS = "Descent/StandardPlus", HOLES = "_ALPHATEST_ON";
        // albedo, normal, metal and smoothness, occlusion: as in _Descent/tools/palette/make_goods.py
        static readonly string[] Letter = { "A", "N", "M", "O" }, Source = { "_MainTex", "_BumpMap", "_MetallicGlossMap", "_OcclusionMap" };
        static readonly int[] Slots = { 24, 12, 8, 2 };
        const int NUMBERS = 6, PLUSBIT = 0x800000, QUEUE = 1950;   // before the palettes (1960 on), so that goods follow goods

        /// The model a mesh with rows was made from (its path says how it may be rounded, DescentFrame).
        public static readonly Dictionary<Mesh, Mesh> From = new Dictionary<Mesh, Mesh>();

        class Set { public bool cut, many; public readonly List<Texture>[] slot = { new List<Texture>(), new List<Texture>(), new List<Texture>(), new List<Texture>() }; public readonly Dictionary<Material, int> row = new Dictionary<Material, int>(); public Material made; public int things; }
        class Thing { public MeshRenderer r; public MeshFilter f; public Mesh mesh; public Material[] ms; public bool[] fits; public string key; public Set set; }

        /// What the things had before, for comparing (perf_play.cs and gpu_play.cs, variant nogoods).
        public static readonly List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>> Before = new List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>>();
        static readonly List<System.Action> undo = new List<System.Action>();
        /// Puts the old meshes and materials back (on = false) or the goods again, in play mode.
        public static void Show(bool on) => DescentPalette.Swap(on, Before, undo);

        public static string Apply(GameObject root)
        {
            Before.Clear(); undo.Clear(); From.Clear(); ok.Clear(); var clock = System.Diagnostics.Stopwatch.StartNew(); var shader = Shader.Find(ShaderName); if (shader == null) return "no goods in one draw: the shader is missing";
            var things = new List<Thing>();
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var f = r.GetComponent<MeshFilter>(); var me = f == null ? null : f.sharedMesh; if (me == null || !me.name.StartsWith("props_") || r.HasPropertyBlock()) continue; var ms = r.sharedMaterials;   // a house with a flag would fill a set with its own pictures to save one draw
                if (ms.Length != me.subMeshCount || me.vertexBufferCount != 1 || !me.HasVertexAttribute(VertexAttribute.Tangent) || me.GetVertexAttributeFormat(VertexAttribute.Tangent) != VertexAttributeFormat.Float32) continue;
                var fits = ms.Select((m, i) => Fits(m) && me.GetTopology(i) == MeshTopology.Triangles).ToArray(); if (fits.Count(x => x) < 2 || !ms.Where((m, i) => fits[i]).Any(m => m.shader.name == CLOTH)) continue;
                things.Add(new Thing { r = r, f = f, mesh = me, ms = ms, fits = fits, key = me.GetInstanceID() + ":" + string.Join(",", ms.Select(m => m == null ? 0 : m.GetInstanceID())) });
            }

            // equal things are drawn by instancing and get materials of their own: for the rest that way through the engine is the longer one
            var count = things.GroupBy(t => t.key).ToDictionary(g => g.Key, g => g.Count()); var sets = new List<Set>();
            foreach (var t in things)
            {
                var own = t.ms.Where((m, i) => t.fits[i]).Distinct().ToList(); bool cut = own.Any(Cut), many = count[t.key] > 1 && (GameObjectUtility.GetStaticEditorFlags(t.r.gameObject) & StaticEditorFlags.BatchingStatic) == 0;
                t.set = sets.FirstOrDefault(s => s.cut == cut && s.many == many && Room(s, own)); if (t.set == null) { var s = new Set { cut = cut, many = many }; if (!Room(s, own)) continue; sets.Add(t.set = s); }
                for (int k = 0; k < 4; k++) t.set.slot[k].AddRange(Pictures(own, k).Except(t.set.slot[k]).ToList()); foreach (var m in own) t.set.row[m] = 0; t.set.things++;
            }
            things.RemoveAll(t => t.set == null); if (things.Count == 0) return "no goods in one draw: nothing fits";

            // the table
            int rows = 0; foreach (var s in sets) foreach (var m in s.row.Keys.ToArray()) s.row[m] = rows++;
            var table = new Texture2D(NUMBERS, rows, TextureFormat.RGBAFloat, false, true) { name = "GoodsRows", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp }; var px = new Color[NUMBERS * rows]; var plus = sets.SelectMany(s => s.row.Keys).FirstOrDefault(m => m.shader.name == PLUS);
            for (int i = 0; i < sets.Count; i++)
            {
                var s = sets[i]; foreach (var kv in s.row) Row(s, kv.Key, px, kv.Value * NUMBERS); var q = s.made = new Material(shader) { name = "Goods_" + (s.cut ? "holes_" : "whole_") + (s.many ? "many_" : "still_") + i, enableInstancing = s.many, renderQueue = QUEUE + Mathf.Min(i, 9) }; if (s.cut) q.EnableKeyword(HOLES);
                q.SetTexture("_Rows", table); if (plus != null) { q.SetTexture("_MacroTex", plus.GetTexture("_MacroTex")); q.SetTexture("_GroundHeightTex", plus.GetTexture("_GroundHeightTex")); q.SetVector("_GroundRect", plus.GetVector("_GroundRect")); q.SetColor("_GrimeColor", plus.GetColor("_GrimeColor")); }
                for (int k = 0; k < 4; k++) for (int j = 0; j < s.slot[k].Count; j++) q.SetTexture($"_{Letter[k]}{j:00}", s.slot[k][j]); if (s.slot[0].Count == 0) q.SetTexture("_A00", s.slot.SelectMany(l => l).FirstOrDefault());   // it gives its filter to all
            }
            table.SetPixels(px); table.Apply(false, false);

            var made = new Dictionary<string, Mesh>(); int before = 0, after = 0, corners = 0;
            foreach (var t in things)
            {
                string key = t.key + "/" + sets.IndexOf(t.set); Mesh c; if (!made.TryGetValue(key, out c)) { made[key] = c = DescentPalette.Build(t.mesh, t.ms.Select((m, i) => t.fits[i] ? t.set.row[m] : -1).ToArray(), new int[t.ms.Length], 1, SUFFIX); From[c] = t.mesh; corners += c.vertexCount - t.mesh.vertexCount; }
                if (EditorApplication.isPlayingOrWillChangePlaymode) Before.Add(new KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>(t.r, new KeyValuePair<Mesh, Material[]>(t.mesh, t.ms)));
                t.f.sharedMesh = c; t.r.sharedMaterials = new[] { t.set.made }.Concat(t.ms.Where((m, i) => !t.fits[i])).ToArray(); before += t.ms.Length; after += t.r.sharedMaterials.Length;
            }
            return $"{things.Count} things with cloth take their {sets.SelectMany(s => s.row.Keys).Distinct().Count()} materials from {sets.Count} ({before} parts are {after} now, {rows} rows, {made.Count} meshes with {corners} corners more, {clock.Elapsed.TotalSeconds:F1} s): " + string.Join(", ", sets.Select(s => $"{s.made.name} {s.things} things {s.row.Count} rows {string.Join("/", s.slot.Select(l => l.Count))}"));
        }

        static bool Cut(Material m) => m.IsKeywordEnabled(HOLES);
        static readonly Dictionary<Material, bool> ok = new Dictionary<Material, bool>();
        static bool Fits(Material m) { bool x; if (m == null) return false; if (ok.TryGetValue(m, out x)) return x; return ok[m] = Look(m); }
        static bool Look(Material m)
        {
            string s = m.shader.name; if (s != "Standard" && s != PLUS && s != CLOTH || m.renderQueue != (Cut(m) ? 2450 : 2000)) return false;
            foreach (var k in m.shaderKeywords) if (k != "_NORMALMAP" && k != "_METALLICGLOSSMAP" && k != "_EMISSION" && k != HOLES) return false;   // relief, setts, lawn, film and glass keep their own
            foreach (var n in Source) { var t = m.GetTexture(n); if (t != null && (!(t is Texture2D) || t.wrapMode != TextureWrapMode.Repeat || t.filterMode != FilterMode.Bilinear || t.anisoLevel != 8 || t.mipMapBias != 0)) return false; }   // one filter serves all pictures
            if (m.HasProperty("_EmissionMap") && m.GetTexture("_EmissionMap") != null) return false;
            if (s == "Standard") { foreach (var n in new[] { "_DetailMask", "_DetailAlbedoMap", "_DetailNormalMap", "_ParallaxMap" }) if (m.GetTexture(n) != null) return false; if (m.GetFloat("_SmoothnessTextureChannel") != 0 || m.GetFloat("_SpecularHighlights") != 1 || m.GetFloat("_GlossyReflections") != 1) return false; }
            return true;
        }

        static bool Uses(Material m, int k) => m.GetTexture(Source[k]) != null && (k != 2 || !m.HasProperty("_HasMS") || m.GetFloat("_HasMS") > 0.5f);
        static IEnumerable<Texture> Pictures(List<Material> ms, int k) => ms.Where(m => Uses(m, k)).Select(m => m.GetTexture(Source[k])).Distinct();
        static bool Room(Set s, List<Material> ms) => Enumerable.Range(0, 4).All(k => s.slot[k].Union(Pictures(ms, k)).Count() <= Slots[k]);
        static bool Is(Material m, string property, ShaderPropertyFlags flag) => (m.shader.GetPropertyFlags(m.shader.FindPropertyIndex(property)) & flag) != 0;

        static void Row(Set s, Material m, Color[] px, int at)
        {
            bool plus = m.shader.name == PLUS, cloth = m.shader.name == CLOTH; int slots = plus ? PLUSBIT : 0; for (int k = 0; k < 4; k++) slots |= (Uses(m, k) ? s.slot[k].IndexOf(m.GetTexture(Source[k])) : k == 3 ? 31 : 63) << 6 * k;
            var t = m.GetTextureScale("_MainTex"); var o = m.GetTextureOffset("_MainTex"); var c = m.GetColor("_Color").linear; float metal = m.GetFloat("_Metallic"); if (Is(m, "_Metallic", ShaderPropertyFlags.Gamma)) metal = Mathf.GammaToLinearSpace(metal);   // Standard declares it so, our own shaders do not
            // the engine hands a colour marked [HDR] to the shader as it is. Standard glows only with its keyword, the others always (black = not)
            var e = m.shader.name == "Standard" && !m.IsKeywordEnabled("_EMISSION") ? Color.black : m.GetColor("_EmissionColor"); if (!Is(m, "_EmissionColor", ShaderPropertyFlags.HDR)) e = e.linear;
            px[at] = new Color(t.x, t.y, o.x, o.y); px[at + 1] = new Color(c.r, c.g, c.b, metal); px[at + 2] = new Color(m.GetFloat("_BumpScale"), m.GetFloat(Uses(m, 2) ? "_GlossMapScale" : "_Glossiness"), m.GetFloat("_OcclusionStrength"), slots);
            if (plus) px[at + 3] = new Color(m.GetFloat("_MacroScale"), m.GetFloat("_MacroStrength"), m.GetFloat("_MacroHue"), m.GetFloat("_GrimeStrength"));
            px[at + 4] = new Color(plus ? m.GetFloat("_GrimeHeight") : 0, plus ? m.GetFloat("_StreakStrength") : 0, cloth ? m.GetFloat("_Cloth") : 0, Cut(m) ? m.GetFloat("_Cutoff") / Mathf.Max(c.a, 1e-4f) : -1);   // alpha of the picture times that of the colour against the cut-off
            px[at + 5] = new Color(e.r, e.g, e.b, 0);
        }
    }
}
