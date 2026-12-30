using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Parked cars with two draws instead of five in the picture and one instead of three in the depth picture. Trim, paint, number plate and
    /// the closed glass of the far levels become one part with the shader Descent/CarBody, whose material holds the values of that car;
    /// panes and lamp glasses become one part with Descent/CarGlass, one material for all cars. The mesh stays one for all cars of a
    /// model (a copy for every car took 300 MB): its corners only say which part of a car they are, tangent.w = +-(1 + part).
    ///
    /// Works on the copy of the scene that is played or goes into the world (DescentFrame), before DescentPalette, which then finds
    /// nothing to do on a car. "nocars" in _Descent/frame.txt leaves it out.
    public static class DescentCars
    {
        public const string SUFFIX = "_carparts", Body = "Descent/CarBody", Glass = "Descent/CarGlass";
        const int TRIM = 0, PAINT = 1, PLATE = 2, FAR = 3, GLASS = 4;   // the first four as in DescentCarBody.shader; GLASS + n: the nth kind of glass

        /// The model a joined mesh was made from (its path says how it may be rounded, DescentFrame).
        public static readonly Dictionary<Mesh, Mesh> From = new Dictionary<Mesh, Mesh>();

        class Car { public MeshRenderer r; public MeshFilter f; public Mesh was, now; public Material[] had, has; public int[] part; }
        static readonly List<Car> played = new List<Car>();

        /// Puts the old meshes and materials back (on = false) or the joined ones again, in play mode. Cars are in no static batch.
        public static void Show(bool on)
        {
            foreach (var c in played) if (c.r != null) { c.f.sharedMesh = on ? c.now : c.was; c.r.sharedMaterials = on ? c.has : c.had; }
        }

        public static string Apply(GameObject root)
        {
            played.Clear(); From.Clear(); var clock = System.Diagnostics.Stopwatch.StartNew(); Shader body = Shader.Find(Body), glass = Shader.Find(Glass); if (body == null || glass == null) return "no joined cars: a shader is missing";
            var cars = new List<Car>(); var panes = new List<Material>(); Material far = null;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                var f = r.GetComponent<MeshFilter>(); var me = f == null ? null : f.sharedMesh; if (me == null || !me.name.StartsWith("props_car") || r.HasPropertyBlock()) continue; var ms = r.sharedMaterials;
                if (ms.Length != me.subMeshCount || me.vertexBufferCount != 1 || !me.HasVertexAttribute(VertexAttribute.TexCoord0) || !me.HasVertexAttribute(VertexAttribute.Tangent) || me.GetVertexAttributeFormat(VertexAttribute.Tangent) != VertexAttributeFormat.Float32) continue;
                if (Enumerable.Range(0, ms.Length).Any(s => me.GetTopology(s) != MeshTopology.Triangles)) continue; var part = ms.Select(Part).ToArray(); if (!part.Contains(PAINT)) continue;
                // the glass gets new texture coordinates; a mesh without coordinates for its light map would lend it the first ones
                bool lent = r.receiveGI == ReceiveGI.Lightmaps && !me.HasVertexAttribute(VertexAttribute.TexCoord1);
                for (int s = 0; s < ms.Length; s++)
                {
                    if (part[s] == GLASS) { if (lent) { part[s] = -1; continue; } int n = panes.IndexOf(ms[s]); if (n < 0) { n = panes.Count; panes.Add(ms[s]); } part[s] = GLASS + n; continue; }
                    if (part[s] == FAR) { if (far == null) far = ms[s]; if (far != ms[s]) part[s] = -1; continue; }   // the same in all cars, so a car needs no material of its own for its far levels
                    for (int b = 0; b < s && part[s] >= 0; b++) if (part[b] == part[s] && ms[b] != ms[s]) part[s] = -1;   // a second paint, trim or plate has no place in the material
                }
                cars.Add(new Car { r = r, f = f, was = me, had = ms, part = part });
            }
            if (cars.Count == 0) return "no joined cars: none found";

            Material allGlass = null; if (panes.Count > 0)
            {
                allGlass = new Material(glass) { name = "CarGlass_all", enableInstancing = panes.All(m => m.enableInstancing) };
                allGlass.SetTexture("_MainTex", Points("CarGlassTint", panes, m => m.GetColor("_Color").linear)); allGlass.SetTexture("_MetallicGlossMap", Points("CarGlassMetal", panes, m => new Color(Mathf.GammaToLinearSpace(m.GetFloat("_Metallic")), 0, 0, m.GetFloat("_Glossiness"))));   // Standard declares _Metallic [Gamma]
            }
            var bodies = new Dictionary<string, Material>(); var made = new Dictionary<string, Mesh>(); int before = 0, after = 0; long corners = 0;
            foreach (var c in cars)
            {
                string key = c.was.GetInstanceID() + ":" + string.Join(",", c.part); if (!made.TryGetValue(key, out c.now)) { made[key] = c.now = Join(c.was, c.part, panes.Count); From[c.now] = c.was; corners += c.now.vertexCount - c.was.vertexCount; }
                System.Func<int, Material> of = p => { int s = System.Array.IndexOf(c.part, p); return s < 0 ? null : c.had[s]; }; Material trim = of(TRIM), paint = of(PAINT), plate = of(PLATE), q;
                key = string.Join("|", new[] { trim, paint, plate }.Select(m => m == null ? 0 : m.GetInstanceID())); if (!bodies.TryGetValue(key, out q)) { bodies[key] = q = Painted(body, trim, paint, plate, far); q.name = "CarBody_" + bodies.Count; }
                var now = new List<Material> { q }; if (c.part.Any(p => p >= GLASS)) now.Add(allGlass); now.AddRange(c.had.Where((m, s) => c.part[s] < 0));
                c.has = now.ToArray(); c.f.sharedMesh = c.now; c.r.sharedMaterials = c.has; before += c.had.Length; after += c.has.Length; if (EditorApplication.isPlayingOrWillChangePlaymode) played.Add(c);
            }
            return $"{cars.Count} levels of parked cars are {after} parts now, {before} before ({bodies.Count} bodies, {panes.Count} glasses in one, {made.Count} meshes with {corners} corners more, {clock.Elapsed.TotalSeconds:F1} s)";
        }

        /// What a material is to a car, -1 = keeps its own draw. Keywords tell all that Standard does with it but the occlusion map and the tile.
        static int Part(Material m)
        {
            if (m == null) return -1; string s = m.shader.name; if (s == "Descent/CarPaint") return m.renderQueue == 2000 ? PAINT : -1;
            if (s != "Standard" || m.GetTexture("_OcclusionMap") != null || m.GetTextureScale("_MainTex") != Vector2.one || m.GetTextureOffset("_MainTex") != Vector2.zero) return -1;
            string k = string.Join(" ", m.shaderKeywords.OrderBy(x => x, System.StringComparer.Ordinal)); bool picture = m.GetTexture("_MainTex") != null;
            if (m.renderQueue == 2000) return k == "_METALLICGLOSSMAP _NORMALMAP" ? TRIM : k != "" ? -1 : picture ? PLATE : FAR;
            return k == "_ALPHAPREMULTIPLY_ON" && !picture && m.renderQueue == 2990 && m.GetFloat("_SrcBlend") == 1 && m.GetFloat("_DstBlend") == 10 && m.GetFloat("_ZWrite") == 0 ? GLASS : -1;   // as written in DescentCarGlass.shader
        }

        static Material Painted(Shader body, Material trim, Material paint, Material plate, Material far)
        {
            var q = new Material(body); foreach (var n in new[] { "_Metallic", "_BaseSmoothness", "_Glossiness", "_Coat", "_Dust", "_UnderShade", "_OcclusionStrength" }) q.SetFloat(n, paint.GetFloat(n)); foreach (var n in new[] { "_Color", "_DustColor" }) q.SetColor(n, paint.GetColor(n));
            if (trim != null) { q.SetTexture("_TrimTex", trim.GetTexture("_MainTex")); q.SetTexture("_TrimNormal", trim.GetTexture("_BumpMap")); q.SetTexture("_TrimMetal", trim.GetTexture("_MetallicGlossMap")); q.SetColor("_TrimColor", trim.GetColor("_Color")); q.SetFloat("_TrimBump", trim.GetFloat("_BumpScale")); q.SetFloat("_TrimGloss", trim.GetFloat("_GlossMapScale")); }
            if (plate != null) { q.SetTexture("_PlateTex", plate.GetTexture("_MainTex")); q.SetColor("_PlateColor", plate.GetColor("_Color")); q.SetFloat("_PlateMetal", plate.GetFloat("_Metallic")); q.SetFloat("_PlateGloss", plate.GetFloat("_Glossiness")); }   // [Gamma] here and there
            if (far != null) { q.SetColor("_FarColor", far.GetColor("_Color")); q.SetFloat("_FarMetal", far.GetFloat("_Metallic")); q.SetFloat("_FarGloss", far.GetFloat("_Glossiness")); } return q;
        }

        /// A picture with one point for every kind of glass.
        static Texture2D Points(string name, List<Material> panes, System.Func<Material, Color> value)
        {
            var t = new Texture2D(panes.Count, 1, TextureFormat.RGBAFloat, false, true) { name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp }; t.SetPixels(panes.Select(value).ToArray()); t.Apply(false, false); return t;
        }

        /// The solid parts become the first submesh, the glasses the next, each in the order they had; the rest follows.
        static Mesh Join(Mesh src, int[] part, int panes)
        {
            bool glass = part.Any(p => p >= GLASS); var m = DescentPalette.Build(src, part, part.Select(p => p >= GLASS ? 1 : 0).ToArray(), glass ? 2 : 1); m.name = src.name + SUFFIX; if (!glass) return m;
            var uv = m.uv; var t = m.tangents; foreach (int i in m.GetIndices(1)) uv[i] = new Vector2((Mathf.Abs(t[i].w) - 1f - GLASS + 0.5f) / panes, 0.5f); m.uv = uv; return m;   // the middle of the point of this glass
        }
    }
}
