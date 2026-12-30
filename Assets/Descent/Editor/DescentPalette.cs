using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Solid things of many materials drawn with few: the biggest cost of a view for the processor is the change of material between
    /// two draws (about a microsecond each, 450 to 700 of them), and most things have several. Measured on 2026-12-26 with one
    /// (wrong) material on everything: 0.5 to 1.0 of 3.3 ms of the main thread and as much of the render thread.
    ///
    /// A palette is one material with the pictures of some twenty to fifty materials (Descent/Palette). Every corner of a mesh knows its
    /// row in the table of materials: tangent.w = +-(1 + row). So all parts of a thing that are made of such materials become one draw,
    /// and neighbours with the same palette and light map need no change in between. No picture is copied, nothing is painted anew.
    ///
    /// Works on the copy of the scene that is played or goes into the world (DescentFrame, after DescentLean): the saved scene, its materials,
    /// the light bake, the visibility map and the far copies know nothing of it. "nopalette" in _Descent/frame.txt leaves it out.
    public static class DescentPalette
    {
        public const string SUFFIX = "_palette", ShaderName = "Descent/Palette";
        // albedo, normal, metal and smoothness, occlusion: as in _Descent/tools/palette/make_shader.py
        static readonly string[] Letter = { "A", "N", "M", "O" }, Source = { "_MainTex", "_BumpMap", "_MetallicGlossMap", "_OcclusionMap" };
        static readonly int[] Slots = { 22, 14, 11, 5 }, Sharp = { 3, 3, 0, 0 };
        const int NUMBERS = 8, PLUS = 0x800000, COPIES = 30000;   // corners

        /// The model a mesh with rows was made from (its path says how it may be rounded, DescentFrame).
        public static readonly Dictionary<Mesh, Mesh> From = new Dictionary<Mesh, Mesh>();

        class Palette { public bool many; public readonly List<Texture>[] slot = { new List<Texture>(), new List<Texture>(), new List<Texture>(), new List<Texture>() }, sharp = { new List<Texture>(), new List<Texture>(), new List<Texture>(), new List<Texture>() }; public readonly Dictionary<Material, int> row = new Dictionary<Material, int>(); public Material made; public int things, parts; }
        class Thing { public MeshRenderer r; public MeshFilter f; public Mesh mesh; public Material[] ms; public bool[] fits; public bool many; public string key; public Palette[] p; }

        /// What the things had before, for comparing (perf_play.cs and gpu_play.cs, variant nopalette).
        public static readonly List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>> Before = new List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>>();

        /// Puts the old meshes and materials back (on = false) or the palettes again, in play mode. A thing in a static batch leaves it and comes back.
        static readonly List<System.Action> undo = new List<System.Action>();
        public static void Show(bool on) => Swap(on, Before, undo);
        internal static void Swap(bool on, List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>> Before, List<System.Action> undo)   // for DescentGoods too
        {
            if (on) { foreach (var a in undo) a(); undo.Clear(); return; } if (undo.Count > 0) return;
            foreach (var kv in Before)
            {
                var r = kv.Key; if (r == null) continue; var f = r.GetComponent<MeshFilter>(); var mesh = f.sharedMesh; var ms = r.sharedMaterials; var so = new SerializedObject(r); var a = so.FindProperty("m_StaticBatchInfo.firstSubMesh"); var b = so.FindProperty("m_StaticBatchInfo.subMeshCount"); var c = so.FindProperty("m_StaticBatchRoot"); int first = a.intValue, count = b.intValue; var top = c.objectReferenceValue;
                if (count > 0) { a.intValue = 0; b.intValue = 0; c.objectReferenceValue = null; so.ApplyModifiedPropertiesWithoutUndo(); } f.sharedMesh = kv.Value.Key; r.sharedMaterials = kv.Value.Value;
                undo.Add(() => { if (r == null) return; f.sharedMesh = mesh; r.sharedMaterials = ms; if (count == 0) return; var s = new SerializedObject(r); s.FindProperty("m_StaticBatchInfo.firstSubMesh").intValue = first; s.FindProperty("m_StaticBatchInfo.subMeshCount").intValue = count; s.FindProperty("m_StaticBatchRoot").objectReferenceValue = top; s.ApplyModifiedPropertiesWithoutUndo(); });
            }
        }

        public static string Apply(GameObject root)
        {
            Before.Clear(); undo.Clear();
            var clock = System.Diagnostics.Stopwatch.StartNew(); var shader = Shader.Find(ShaderName); if (shader == null) return "no palettes: the shader is missing";
            ok.Clear(); var things = new List<Thing>(); int before = 0, after = 0;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null || r.HasPropertyBlock()) continue; var ms = r.sharedMaterials; var me = f.sharedMesh;
                if (ms.Length != me.subMeshCount || me.vertexBufferCount != 1 || !me.HasVertexAttribute(VertexAttribute.Tangent) || me.GetVertexAttributeFormat(VertexAttribute.Tangent) != VertexAttributeFormat.Float32) continue;
                var fits = ms.Select(Fits).ToArray(); if (!fits.Any(x => x)) continue; for (int s = 0; s < ms.Length; s++) if (me.GetTopology(s) != MeshTopology.Triangles) { fits = null; break; } if (fits == null) continue;
                things.Add(new Thing { r = r, f = f, mesh = me, ms = ms, fits = fits, p = new Palette[ms.Length], key = me.GetInstanceID() + ":" + string.Join(",", ms.Select(m => m == null ? 0 : m.GetInstanceID())) });
            }
            // a big model with many sets of materials (parked cars: every one has its own paint and plate) stays one mesh for all: only what is the same
            // in all of them may join, and only if that is more than one part
            foreach (var g in things.GroupBy(t => t.mesh))
            {
                var sets = g.GroupBy(t => t.key).Select(x => x.First()).ToList(); if ((sets.Count - 1) * (long)g.Key.vertexCount < COPIES) continue;
                for (int i = 0; i < sets[0].ms.Length; i++) if (sets.Any(t => t.ms[i] != sets[0].ms[i])) foreach (var t in g) t.fits[i] = false;
                foreach (var t in g) { if (t.fits.Count(x => x) < 2) for (int i = 0; i < t.fits.Length; i++) t.fits[i] = false; t.key = g.Key.GetInstanceID() + ":" + string.Join(",", t.ms.Select((m, i) => t.fits[i] ? m.GetInstanceID() : 0)); }
            }
            things.RemoveAll(t => !t.fits.Any(x => x));
            // things that are drawn by instancing get palettes of their own: for the rest that way through the engine is the longer one
            foreach (var g in things.GroupBy(t => t.key)) { bool many = g.Count() > 1; foreach (var t in g) t.many = many && (GameObjectUtility.GetStaticEditorFlags(t.r.gameObject) & StaticEditorFlags.BatchingStatic) == 0; }

            // in the order of the scene (a group is a place), so a palette holds what stands together
            var palettes = new List<Palette>(); foreach (var t in things)
            {
                var part = Enumerable.Range(0, t.ms.Length).Where(i => t.fits[i]).ToList(); while (part.Count > 0)
                {
                    Palette best = null; int least = int.MaxValue; foreach (var p in palettes) { if (p.many != t.many) continue; int n = Missing(p, t, part); if (n < least) { least = n; best = p; if (n == 0) break; } }
                    var now = part; if (best == null) { palettes.Add(best = new Palette { many = t.many }); if (Missing(best, t, part) == int.MaxValue) { now = new List<int>(); foreach (int i in part) { now.Add(i); if (Missing(best, t, now) == int.MaxValue) now.RemoveAt(now.Count - 1); } } }   // a house with more pictures than a palette holds takes two
                    Take(best, t, now); foreach (int i in now) t.p[i] = best; part = part.Except(now).ToList();
                }
            }
            if (things.Count == 0) return "no palettes: nothing fits";

            // the table
            int rows = 0; foreach (var p in palettes) foreach (var m in p.row.Keys.ToArray()) p.row[m] = rows++;
            if (rows > 2047) { Debug.LogError("[DescentPalette] " + rows + " rows: the world file keeps tangents as half floats, which count exactly to 2048 only"); return "no palettes: too many rows"; }
            var table = new Texture2D(NUMBERS, rows, TextureFormat.RGBAFloat, false, true) { name = "PaletteRows", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.None }; var px = new Color[NUMBERS * rows];
            var plus = things.SelectMany(t => t.ms.Where((m, i) => t.fits[i])).First(m => m.HasProperty("_MacroTex"));
            for (int i = 0; i < palettes.Count; i++)
            {
                var p = palettes[i]; foreach (var kv in p.row) Row(p, kv.Key, px, kv.Value * NUMBERS); var q = p.made = new Material(shader) { name = "Palette_" + (p.many ? "many_" : "still_") + i, enableInstancing = p.many, renderQueue = 1960 + Mathf.Min(i, 39) };
                q.SetTexture("_Rows", table); q.SetTexture("_MacroTex", plus.GetTexture("_MacroTex")); q.SetTexture("_GroundHeightTex", plus.GetTexture("_GroundHeightTex")); q.SetVector("_GroundRect", plus.GetVector("_GroundRect")); q.SetColor("_GrimeColor", plus.GetColor("_GrimeColor"));
                for (int k = 0; k < 4; k++) { for (int j = 0; j < p.sharp[k].Count; j++) q.SetTexture($"_{Letter[k]}{j:00}", p.sharp[k][j]); for (int j = 0; j < p.slot[k].Count; j++) q.SetTexture($"_{Letter[k]}{Sharp[k] + j:00}", p.slot[k][j]); }
                // the first texture of each half gives its filter to all: it must be there
                if (p.sharp[0].Count == 0 && p.sharp[1].Count > 0) q.SetTexture("_A00", p.sharp[1][0]); if (p.slot[0].Count == 0) { var any = p.slot.SelectMany(l => l).FirstOrDefault(); if (any != null) q.SetTexture($"_A{Sharp[0]:00}", any); }
            }
            table.SetPixels(px); table.Apply(false, false);

            var made = new Dictionary<string, Mesh>(); From.Clear(); long corners = 0, copies = 0; var first = new HashSet<Mesh>();
            foreach (var t in things)
            {
                before += t.ms.Length; var mine = t.p.Where(p => p != null).Distinct().ToList(); string key = t.key + "/" + string.Join(",", mine.Select(p => palettes.IndexOf(p))); Mesh c;
                if (!made.TryGetValue(key, out c)) { made[key] = c = Build(t.mesh, t.ms.Select((m, i) => t.fits[i] ? t.p[i].row[m] : -1).ToArray(), t.p.Select(p => mine.IndexOf(p)).ToArray(), mine.Count); From[c] = t.mesh; corners += c.vertexCount - t.mesh.vertexCount; if (!first.Add(t.mesh)) copies += t.mesh.vertexCount; }
                if (EditorApplication.isPlayingOrWillChangePlaymode) Before.Add(new KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>(t.r, new KeyValuePair<Mesh, Material[]>(t.mesh, t.ms)));
                t.f.sharedMesh = c; t.r.sharedMaterials = mine.Select(p => p.made).Concat(t.ms.Where((m, i) => !t.fits[i])).ToArray(); after += t.r.sharedMaterials.Length; foreach (var p in mine) p.things++;
            }
            return $"{things.Count} solid things take their {ok.Count(k => k.Value)} materials from {palettes.Count} palettes ({before} parts are {after} now, {rows} rows, {made.Count} meshes with {corners / 1000} thousand corners more and {copies / 1000} thousand in copies, {clock.Elapsed.TotalSeconds:F1} s): " + string.Join(", ", palettes.Select(p => $"{(p.many ? "many" : "still")} {p.things} things {p.row.Count} rows {string.Join("/", Enumerable.Range(0, 4).Select(k => p.slot[k].Count + p.sharp[k].Count))}"));
        }

        static readonly Dictionary<Material, bool> ok = new Dictionary<Material, bool>();
        static bool Fits(Material m)
        {
            bool x; if (m == null) return false; if (ok.TryGetValue(m, out x)) return x; return ok[m] = Look(m);
        }
        static bool Look(Material m)
        {
            string s = m.shader.name; if (s != "Standard" && s != "Descent/StandardPlus" || m.renderQueue != 2000) return false;
            foreach (var k in m.shaderKeywords) if (k != "_NORMALMAP" && k != "_METALLICGLOSSMAP") return false;   // relief, setts, lawn, glow, cut-out and glass keep their own
            foreach (var n in Source) { var t = m.GetTexture(n); if (t == null) continue; if (!(t is Texture2D) || t.wrapMode != TextureWrapMode.Repeat || t.filterMode == FilterMode.Point || t.anisoLevel < 2 || t.mipMapBias != 0) return false; }
            if (m.GetColor("_EmissionColor").maxColorComponent > 0 && s != "Standard") return false;
            if (s == "Standard") { foreach (var n in new[] { "_DetailMask", "_DetailAlbedoMap", "_DetailNormalMap", "_EmissionMap", "_ParallaxMap" }) if (m.GetTexture(n) != null) return false; if (m.GetFloat("_SmoothnessTextureChannel") != 0 || m.GetFloat("_SpecularHighlights") != 1 || m.GetFloat("_GlossyReflections") != 1) return false; }
            return true;
        }

        static bool HiFi(int k, Texture t) => Sharp[k] > 0 && t.anisoLevel > 9;
        static bool Uses(Material m, int k) => m.GetTexture(Source[k]) != null && (k != 2 || !m.HasProperty("_HasMS") || m.GetFloat("_HasMS") > 0.5f);
        static int Missing(Palette p, Thing t, List<int> part)
        {
            int all = 0; for (int k = 0; k < 4; k++) { var a = new HashSet<Texture>(); var b = new HashSet<Texture>(); foreach (int i in part) { if (!Uses(t.ms[i], k)) continue; var x = t.ms[i].GetTexture(Source[k]); if (HiFi(k, x)) { if (!p.sharp[k].Contains(x)) b.Add(x); } else if (!p.slot[k].Contains(x)) a.Add(x); } if (p.slot[k].Count + a.Count > Slots[k] - Sharp[k] || p.sharp[k].Count + b.Count > Sharp[k]) return int.MaxValue; all += a.Count + b.Count; }
            return all;
        }
        static void Take(Palette p, Thing t, List<int> part) { foreach (int i in part) { for (int k = 0; k < 4; k++) if (Uses(t.ms[i], k)) { var x = t.ms[i].GetTexture(Source[k]); var l = HiFi(k, x) ? p.sharp[k] : p.slot[k]; if (!l.Contains(x)) l.Add(x); } p.row[t.ms[i]] = 0; } }

        static void Row(Palette p, Material m, Color[] px, int at)
        {
            var slot = new int[4]; for (int k = 0; k < 4; k++) { slot[k] = k == 3 ? 31 : 63; if (!Uses(m, k)) continue; var x = m.GetTexture(Source[k]); slot[k] = HiFi(k, x) ? p.sharp[k].IndexOf(x) : Sharp[k] + p.slot[k].IndexOf(x); }
            bool plus = m.shader.name != "Standard", ms = slot[2] != 63; var s = m.GetTextureScale("_MainTex"); var o = m.GetTextureOffset("_MainTex"); var c = m.GetColor("_Color").linear;
            px[at] = new Color(s.x, s.y, o.x, o.y); float metal = m.GetFloat("_Metallic"); if (!plus) metal = Mathf.GammaToLinearSpace(metal);   // Standard declares it [Gamma]
            px[at + 1] = new Color(c.r, c.g, c.b, metal);
            px[at + 2] = new Color(m.GetFloat("_BumpScale"), m.GetFloat(ms ? "_GlossMapScale" : "_Glossiness"), m.GetFloat("_OcclusionStrength"), slot[0] | slot[1] << 6 | slot[2] << 12 | slot[3] << 18 | (plus ? PLUS : 0));
            if (plus) { px[at + 3] = new Color(m.GetFloat("_MacroScale"), m.GetFloat("_MacroStrength"), m.GetFloat("_MacroHue"), m.GetFloat("_GrimeStrength")); px[at + 4] = new Color(m.GetFloat("_GrimeHeight"), m.GetFloat("_StreakStrength"), 0, 0); }
        }

        /// row: for every part its row in the table, -1 = keeps its own material; pal: which palette of the thing. The parts of a palette become one.
        internal static Mesh Build(Mesh src, int[] row, int[] pal, int pals, string suffix = SUFFIX)
        {
            int nv = src.vertexCount, stride = src.GetVertexBufferStride(0), w = src.GetVertexAttributeOffset(VertexAttribute.Tangent) + 12; var of = new int[nv]; for (int i = 0; i < nv; i++) of[i] = -2;
            var more = new Dictionary<long, int>(); var copy = new List<int>(); var parts = new int[row.Length][]; byte[] vb;
            using (var da = MeshUtility.AcquireReadOnlyMeshData(src))
            {
                vb = da[0].GetVertexData<byte>(0).ToArray(); for (int s = 0; s < row.Length; s++) { using (var ix = new NativeArray<int>((int)src.GetIndexCount(s), Allocator.Temp)) { da[0].GetIndices(ix, s, true); parts[s] = ix.ToArray(); } }
            }
            for (int s = 0; s < row.Length; s++)
            {
                int q = row[s]; var ix = parts[s]; for (int i = 0; i < ix.Length; i++)
                {
                    int v = ix[i], was = of[v]; if (was == q) continue; if (was == -2) { of[v] = q; continue; }
                    long key = (long)v << 20 | (uint)(q + 1); int n; if (!more.TryGetValue(key, out n)) { more[key] = n = nv + copy.Count; copy.Add(v); } ix[i] = n;   // a corner that two materials share
                }
            }
            int all = nv + copy.Count; var data = new byte[all * stride]; System.Buffer.BlockCopy(vb, 0, data, 0, nv * stride); for (int i = 0; i < copy.Count; i++) System.Buffer.BlockCopy(vb, copy[i] * stride, data, (nv + i) * stride, stride);
            var rows = new int[all]; for (int i = 0; i < nv; i++) rows[i] = of[i]; foreach (var kv in more) rows[kv.Value] = (int)(kv.Key & 0xFFFFF) - 1;
            var one = new float[1]; for (int i = 0; i < all; i++) { if (rows[i] < 0) continue; int at = i * stride + w; System.Buffer.BlockCopy(data, at, one, 0, 4); one[0] = one[0] < 0 ? -1f - rows[i] : 1f + rows[i]; System.Buffer.BlockCopy(one, 0, data, at, 4); }

            var order = new List<int[]>(); for (int p = 0; p < pals; p++) order.Add(Enumerable.Range(0, row.Length).Where(s => row[s] >= 0 && pal[s] == p).SelectMany(s => parts[s]).ToArray()); for (int s = 0; s < row.Length; s++) if (row[s] < 0) order.Add(parts[s]);
            var m = new Mesh { name = src.name + suffix, indexFormat = all > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 }; m.SetVertexBufferParams(all, src.GetVertexAttributes()); m.SetVertexBufferData(data, 0, 0, data.Length);
            m.subMeshCount = order.Count; for (int s = 0; s < order.Count; s++) m.SetIndices(order[s], MeshTopology.Triangles, s, false); m.bounds = src.bounds; m.UploadMeshData(false); return m;
        }
    }
}
