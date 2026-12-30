using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Bakes the far copy of each cluster of DescentFarPlan: one mesh of the triangles that show from the places where the copy is
    /// used, and one picture with the finished light of its matt surfaces (colour, relief, dirt, lightmap or probes, sun and its
    /// shadows; alpha: share of the sun). Shader Descent/Far adds what depends on the eye. A texel is as large as a pixel of a 1440p screen at the nearest place.
    ///
    /// The copies lie under /FarCopies, switched off; the visibility map switches them (DescentFarMap).
    /// Order: light bake, visibility.sh, far copies. After a rebuild of the scene they are stale and must be made anew.
    public static class DescentFar
    {
        public const string RootName = "FarCopies", Dir = "Assets/Descent/Far/";
        const float PIXEL = 0.00075f;  // width of a pixel at 1 m: 2 tan 30 / 1440 = 0.0008
        const int EYES = 96, VIEW = 2048, MAXSIDE = 4096;

        class Part { public MeshRenderer r; public int probes; }                       // probes: 0 lightmap, 1 one probe, 2 a probe at each vertex
        class Draw { public Material m; public int lm; public List<int> tri = new List<int>(); }
        class Src { public Vector3[] v, n; public Vector4[] t; public Vector2[] uv, uv2; public Color32[] c; public Mesh mesh; }
        class Geo
        {
            public List<Vector3> v = new List<Vector3>(), n = new List<Vector3>(); public List<Vector4> t = new List<Vector4>(); public List<Vector2> uv = new List<Vector2>(), lm = new List<Vector2>(); public List<Color32> c = new List<Color32>();
            public List<int> part = new List<int>(), tri = new List<int>(), draw = new List<int>(); public List<Part> parts = new List<Part>(); public List<Draw> draws = new List<Draw>();
        }

        static Material bake; static Light sun; static Vector4 sunColor;

        static void Setup()
        {
            bake = new Material(Shader.Find("Hidden/Descent/FarBake")); sun = RenderSettings.sun != null ? RenderSettings.sun : UnityEngine.Object.FindObjectsOfType<Light>().First(l => l.type == LightType.Directional);
            Color c = GraphicsSettings.lightsUseLinearIntensity ? sun.color.linear * sun.intensity : new Color(Lin(sun.color.r * sun.intensity), Lin(sun.color.g * sun.intensity), Lin(sun.color.b * sun.intensity)); sunColor = new Vector4(c.r, c.g, c.b, 0);
        }
        static float Lin(float x) => Mathf.GammaToLinearSpace(x);

        // ------------------------------------------------------------------ geometry
        static Geo Gather(DescentFarPlan.Cluster k)
        {
            var g = new Geo(); var cache = new Dictionary<Mesh, Src>(); var key = new Dictionary<string, int>();
            foreach (var r in k.things.SelectMany(t => t.src))
            {
                var mesh = r.GetComponent<MeshFilter>().sharedMesh; Src s;
                if (!cache.TryGetValue(mesh, out s))
                {
                    s = new Src { mesh = mesh, v = mesh.vertices, n = mesh.normals, t = mesh.tangents, uv = mesh.uv, uv2 = mesh.uv2, c = mesh.colors32 };
                    if (s.uv.Length == 0) s.uv = new Vector2[s.v.Length]; if (s.uv2.Length == 0) s.uv2 = s.uv; cache[mesh] = s;
                }
                bool lit = r.lightmapIndex >= 0 && r.lightmapIndex < 65534; int part = g.parts.Count; g.parts.Add(new Part { r = r, probes = lit ? 0 : r.lightProbeUsage == LightProbeUsage.UseProxyVolume ? 2 : 1 });
                var m = r.localToWorldMatrix; var mi = m.inverse.transpose; bool flip = m.determinant < 0; var st = r.lightmapScaleOffset; var ms = r.sharedMaterials;
                for (int sub = 0; sub < mesh.subMeshCount && sub < ms.Length; sub++)
                {
                    if (!DescentFarPlan.Bakes(ms[sub])) continue;
                    string dk = ms[sub].GetInstanceID() + ":" + (lit ? r.lightmapIndex : -1); int di; if (!key.TryGetValue(dk, out di)) { key[dk] = di = g.draws.Count; g.draws.Add(new Draw { m = ms[sub], lm = lit ? r.lightmapIndex : -1 }); }
                    var tr = mesh.GetTriangles(sub); var map = new Dictionary<int, int>();
                    for (int i = 0; i < tr.Length; i++)
                    {
                        int a = tr[i], to;
                        if (!map.TryGetValue(a, out to))
                        {
                            map[a] = to = g.v.Count; g.v.Add(m.MultiplyPoint3x4(s.v[a])); g.n.Add(mi.MultiplyVector(s.n[a]).normalized);
                            Vector4 t = s.t.Length > 0 ? s.t[a] : new Vector4(1, 0, 0, 1); var td = m.MultiplyVector(new Vector3(t.x, t.y, t.z)).normalized; g.t.Add(new Vector4(td.x, td.y, td.z, flip ? -t.w : t.w));
                            g.uv.Add(s.uv[a]); g.lm.Add(new Vector2(s.uv2[a].x * st.x + st.z, s.uv2[a].y * st.y + st.w)); g.c.Add(s.c.Length > 0 ? s.c[a] : new Color32(255, 255, 255, 255)); g.part.Add(part);
                        }
                        g.tri.Add(to);
                    }
                    if (flip) for (int i = g.tri.Count - tr.Length; i < g.tri.Count; i += 3) { int x = g.tri[i]; g.tri[i] = g.tri[i + 1]; g.tri[i + 1] = x; }
                    for (int i = 0; i < tr.Length / 3; i++) g.draw.Add(di);
                }
            }
            return g;
        }

        static Matrix4x4 View(Vector3 p, Quaternion q) => Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.TRS(p, q, Vector3.one).inverse;

        /// Bit 1: the triangle shows from one of the eyes (only the cluster itself hides), bit 2: from the sun.
        static uint[] Seen(Geo g, Bounds box, List<Vector3> eyes)
        {
            int n = g.tri.Count / 3; var mesh = new Mesh { indexFormat = IndexFormat.UInt32 }; mesh.SetVertices(g.v); mesh.SetTriangles(g.tri, 0); var buf = new ComputeBuffer(n, 4); buf.SetData(new uint[n]);
            var rt = RenderTexture.GetTemporary(VIEW, VIEW, 32, RenderTextureFormat.R8); var cb = new CommandBuffer(); float R = box.extents.magnitude;
            Action<Matrix4x4, Matrix4x4, int> look = (v, p, bit) =>
            {
                cb.Clear(); cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, true, Color.clear); cb.SetViewProjectionMatrices(v, p); cb.SetGlobalInt("_Bit", bit);
                cb.DrawMesh(mesh, Matrix4x4.identity, bake, 0, 0); cb.SetRandomWriteTarget(1, buf); cb.DrawMesh(mesh, Matrix4x4.identity, bake, 0, 1); cb.ClearRandomWriteTargets(); Graphics.ExecuteCommandBuffer(cb);
            };
            foreach (var e in eyes) { var d = box.center - e; float far = d.magnitude; look(View(e, Quaternion.LookRotation(d)), Matrix4x4.Perspective(2f * Mathf.Asin(Mathf.Min(0.9f, R / far)) * Mathf.Rad2Deg, 1f, Mathf.Max(1f, far - R), far + R), 1); }
            look(View(box.center - sun.transform.forward * (R + 1f), sun.transform.rotation), Matrix4x4.Ortho(-R, R, -R, R, 0, 2f * R + 2f), 2);
            var res = new uint[n]; buf.GetData(res); buf.Release(); RenderTexture.ReleaseTemporary(rt); cb.Release(); UnityEngine.Object.DestroyImmediate(mesh);
            // splinters thinner than a pixel can fall between the pixels: they stay if a neighbour in the same plane shows
            var at = new Dictionary<Vector3Int, List<Vector3>>(); Func<int, Vector3Int> weld = i => Vector3Int.RoundToInt(g.v[i] * 500f); Func<int, Vector3> nor = i => Vector3.Cross(g.v[g.tri[i + 1]] - g.v[g.tri[i]], g.v[g.tri[i + 2]] - g.v[g.tri[i]]);
            for (int b = 1; b <= 2; b++)
            {
                at.Clear(); for (int i = 0; i < n; i++) if ((res[i] & b) != 0) { var q = nor(3 * i).normalized; for (int j = 0; j < 3; j++) { List<Vector3> l; var w = weld(g.tri[3 * i + j]); if (!at.TryGetValue(w, out l)) at[w] = l = new List<Vector3>(); if (l.Count < 8) l.Add(q); } }
                for (int i = 0; i < n; i++)
                {
                    if ((res[i] & b) != 0) continue; var q = nor(3 * i); float a2 = q.magnitude, side = 0; for (int j = 0; j < 3; j++) side = Mathf.Max(side, (g.v[g.tri[3 * i + j]] - g.v[g.tri[3 * i + (j + 1) % 3]]).magnitude);
                    if (a2 / Mathf.Max(side, 1e-5f) > 0.06f) continue; q /= Mathf.Max(a2, 1e-12f);
                    for (int j = 0; j < 3; j++) { List<Vector3> l; if (at.TryGetValue(weld(g.tri[3 * i + j]), out l) && l.Any(o => Vector3.Dot(o, q) > 0.7f)) { res[i] |= (uint)b; break; } }
                }
            }
            return res;
        }

        /// Leaves out edges that are off by less than 0.6 of a pixel at the nearest distance (the tool is _Descent/tools/farsimp,
        /// "cargo build --release" there). Each material of each thing for itself, so the coordinates of the textures stay as they are.
        static string Simplify(Geo g, ref uint[] seen, float error)
        {
            string exe = Path.GetFullPath("_Descent/tools/farsimp/target/release/farsimp.exe"), a = Path.GetFullPath("Temp/farsimp_in.bin"), b = Path.GetFullPath("Temp/farsimp_out.bin"); if (!File.Exists(exe)) return "NOT SIMPLIFIED (no farsimp.exe); ";
            var groups = new Dictionary<long, List<int>>(); for (int i = 0; i < seen.Length; i++) if ((seen[i] & 1) != 0) { long key = ((long)g.part[g.tri[3 * i]] << 32) | (uint)g.draw[i]; List<int> l; if (!groups.TryGetValue(key, out l)) groups[key] = l = new List<int>(); l.Add(i); }
            var keys = groups.Keys.ToList(); using (var w = new BinaryWriter(File.Create(a))) { w.Write(keys.Count); w.Write(g.v.Count); w.Write(error); foreach (var q in g.v) { w.Write(q.x); w.Write(q.y); w.Write(q.z); } foreach (var q in g.n) { w.Write(q.x); w.Write(q.y); w.Write(q.z); } for (int i = 0; i < g.v.Count; i++) { w.Write(g.uv[i].x); w.Write(g.uv[i].y); w.Write(g.lm[i].x); w.Write(g.lm[i].y); } foreach (var k in keys) { w.Write(groups[k].Count * 3); foreach (int i in groups[k]) for (int j = 0; j < 3; j++) w.Write(g.tri[3 * i + j]); } }
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "\"" + a + "\" \"" + b + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }); string said = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(); if (p.ExitCode != 0) return "NOT SIMPLIFIED (error " + p.ExitCode + "); ";
            var tri = new List<int>(); var draw = new List<int>(); var see = new List<uint>();
            using (var r = new BinaryReader(File.OpenRead(b))) foreach (var k in keys) { int n = r.ReadInt32(); for (int i = 0; i < n; i++) tri.Add(r.ReadInt32()); for (int i = 0; i < n / 3; i++) { draw.Add((int)(k & 0xffffffff)); see.Add(1); } }
            for (int i = 0; i < seen.Length; i++) if (seen[i] == 2) { for (int j = 0; j < 3; j++) tri.Add(g.tri[3 * i + j]); draw.Add(g.draw[i]); see.Add(2); }
            g.tri = tri; g.draw = draw; seen = see.ToArray(); return "simplified " + said + "; ";
        }

        static List<Vector3> Eyes(DescentFarPlan p, DescentFarPlan.Cluster k, out float near)
        {
            var all = new List<Vector3>(); var ds = new List<float>();
            for (int c = 0; c < p.cells; c++)
            {
                float d = DescentFarPlan.Gap(p.cellBox[c], k.box); if (d < k.from || !k.things.Any(t => t.state[c] == 2)) continue; ds.Add(d);
                var b = p.cellBox[c]; all.Add(new Vector3(b.center.x, c % 2 == 0 ? b.min.y + 0.6f : b.max.y - 0.3f, b.center.z));
            }
            near = 0; if (all.Count == 0) return all; ds.Sort(); near = ds[(int)(ds.Count * 0.02f)];
            var took = new List<Vector3> { all.OrderBy(e => (e - k.box.center).sqrMagnitude).First() }; var gap = all.Select(e => (e - took[0]).sqrMagnitude).ToArray();
            while (took.Count < EYES && took.Count < all.Count) { int best = 0; for (int i = 1; i < gap.Length; i++) if (gap[i] > gap[best]) best = i; took.Add(all[best]); for (int i = 0; i < gap.Length; i++) gap[i] = Mathf.Min(gap[i], (all[i] - all[best]).sqrMagnitude); }
            return took;
        }

        // ------------------------------------------------------------------ the sun's depth picture
        public static void SaveSunDepth(DescentFarPlan.Cluster k, string file) { Setup(); var rt = SunDepth(k.box, GameObject.Find("/" + DescentSceneBuilder.RootName).transform, 2048); var t = RenderTexture.GetTemporary(1024, 1024, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear); Graphics.Blit(rt, t); File.WriteAllBytes(file, Read(t, 1024, 1024, TextureFormat.RGBA32).EncodeToPNG()); RenderTexture.ReleaseTemporary(t); rt.Release(); }
        static RenderTexture SunDepth(Bounds box, Transform root, int side)
        {
            Vector3 r = sun.transform.right, u = sun.transform.up, f = sun.transform.forward; float W = 0, Z = 0;
            for (int i = 0; i < 8; i++) { var d = Vector3.Scale(box.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)); W = Mathf.Max(W, Mathf.Abs(Vector3.Dot(d, r)), Mathf.Abs(Vector3.Dot(d, u))); Z = Mathf.Max(Z, Mathf.Abs(Vector3.Dot(d, f))); }
            W += 1f; Z += 160f; var rt = new RenderTexture(side, side, 32, RenderTextureFormat.Depth) { filterMode = FilterMode.Bilinear }; rt.Create();
            var cb = new CommandBuffer(); cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, false, Color.clear); cb.SetViewProjectionMatrices(View(box.center - f * Z, sun.transform.rotation), Matrix4x4.Ortho(-W, W, -W, W, 0, 2f * Z));
var own = new Dictionary<Material, Material>();
            Func<Material, Material> caster = m =>
            {
                Material c; if (own.TryGetValue(m, out c)) return c; c = own[m] = new Material(bake); bool holes = m.renderQueue >= 2450; c.SetFloat("_FarCull", m.HasProperty("_Cull") ? m.GetFloat("_Cull") : holes && m.shader.name != "Standard" ? 0 : 2); if (!holes) return c;
                var tex = T(m, "_MainTex"); if (tex != null) c.SetTexture("_FarTex", tex); c.SetVector("_FarST", new Vector4(m.mainTextureScale.x, m.mainTextureScale.y, m.mainTextureOffset.x, m.mainTextureOffset.y)); c.SetFloat("_FarCut", F(m, "_Cutoff", 0.5f)); c.SetFloat("_FarAlpha", m.HasProperty("_Color") ? m.color.a : 1); return c;
            };
            Action<Renderer> cast = x =>
            {
                if (!(x is MeshRenderer) || x.shadowCastingMode == ShadowCastingMode.Off || !x.enabled) return; var b = x.bounds; var d = b.center - box.center; float e = b.extents.magnitude;
                if (Mathf.Abs(Vector3.Dot(d, r)) > W + e || Mathf.Abs(Vector3.Dot(d, u)) > W + e || Vector3.Dot(d, f) > Z + e || Vector3.Dot(d, f) < -Z - e) return;
                var ms = x.sharedMaterials; for (int i = 0; i < ms.Length; i++) { if (ms[i] == null || ms[i].renderQueue > 2460) continue; cb.DrawRenderer(x, caster(ms[i]), i, 5); }
            };
            var taken = new HashSet<Renderer>();
            foreach (var g in root.GetComponentsInChildren<LODGroup>(false)) { var ls = g.GetLODs(); foreach (var l in ls) foreach (var x in l.renderers) if (x != null) taken.Add(x); int lv = DescentFarPlan.Level(g, DescentFarPlan.FROM); if (lv >= 0) foreach (var x in ls[lv].renderers) if (x != null) cast(x); }
            foreach (var x in root.GetComponentsInChildren<MeshRenderer>(false)) if (taken.Add(x)) cast(x);
            Graphics.ExecuteCommandBuffer(cb); cb.Release(); foreach (var m in own.Values) UnityEngine.Object.DestroyImmediate(m);
            Shader.SetGlobalTexture("_SunDepth", rt); Shader.SetGlobalVector("_SunC", V(box.center, W)); Shader.SetGlobalVector("_SunR", V(r, side)); Shader.SetGlobalVector("_SunU", V(u, 0)); Shader.SetGlobalVector("_SunF", V(f, 2f * Z)); Shader.SetGlobalVector("_SunDir", V(-f, 0)); Shader.SetGlobalVector("_SunColor", sunColor);
            return rt;
        }
        static Vector4 V(Vector3 a, float w) => new Vector4(a.x, a.y, a.z, w);

        // ------------------------------------------------------------------ material constants
        /// A number for the colour of a material: pieces with the same number lie side by side in the picture. From far away the
        /// card reads smaller and smaller versions of it, where neighbours flow into each other.
        static int Hue(Material m)
        {
            var c = m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white; var t = T(m, "_MainTex"); if (t != null) { var a = Mean(t); c *= new Color(a.x, a.y, a.z, 1); }
            float h, s, v; Color.RGBToHSV(c, out h, out s, out v); return s < 0.3f || v < 0.12f ? (v < 0.12f ? 0 : v < 0.3f ? 1 : v < 0.55f ? 2 : 3) : 4 + (int)(Mathf.Repeat(h + 0.04f, 1f) * 7f);
        }
        static Vector4 Mean(Texture t)
        {
            if (t == null) return Vector4.one; var rt = RenderTexture.GetTemporary(8, 8, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); Graphics.Blit(t, rt); var x = new Texture2D(8, 8, TextureFormat.RGBAFloat, false, true); var old = RenderTexture.active; RenderTexture.active = rt; x.ReadPixels(new Rect(0, 0, 8, 8), 0, 0); RenderTexture.active = old;
            RenderTexture.ReleaseTemporary(rt); var s = Vector4.zero; foreach (var c in x.GetPixels()) s += (Vector4)c; UnityEngine.Object.DestroyImmediate(x); return s / 64f;
        }
        static float F(Material m, string n, float d) => m.HasProperty(n) ? m.GetFloat(n) : d;
        static Texture T(Material m, string n) => m.HasProperty(n) ? m.GetTexture(n) : null;
        static bool HasMS(Material m) => m.shader.name == "Standard" ? m.IsKeywordEnabled("_METALLICGLOSSMAP") : F(m, "_HasMS", 0) > 0.5f;

        // ------------------------------------------------------------------ one cluster
        public static string Bake(DescentFarPlan p, DescentFarPlan.Cluster k)
        {
            // async: the first draw with a variant that is not compiled yet would draw nothing
            ShaderUtil.allowAsyncCompilation = false; if (bake == null) Setup(); var clock = System.Diagnostics.Stopwatch.StartNew(); var note = new StringBuilder(k.name + ": "); var root = GameObject.Find("/" + DescentSceneBuilder.RootName).transform;
            float near; var eyes = Eyes(p, k, out near); if (eyes.Count == 0) return k.name + ": never seen from afar";
            var g = Gather(k); int n0 = g.tri.Count / 3; var seen = Seen(g, k.box, eyes); note.Append($"{n0} triangles, {seen.Count(s => (s & 1) != 0)} show, {seen.Count(s => s == 2)} only shade; near {near:F0} m; {clock.Elapsed.TotalSeconds:F1} s; ");

            string fewer = Simplify(g, ref seen, PIXEL * near * 0.6f); n0 = g.tri.Count / 3; note.Append(fewer);

            // the triangles that show, unwrapped
            var show = Enumerable.Range(0, n0).Where(i => (seen[i] & 1) != 0).ToArray(); if (show.Length == 0) return note + "nothing shows"; double area = 0;
            var um = new Mesh { indexFormat = IndexFormat.UInt32 }; { var uv = new List<Vector3>(); var un = new List<Vector3>(); var ut = new List<int>(); var map = new Dictionary<int, int>(); foreach (int i in show) { for (int j = 0; j < 3; j++) { int a = g.tri[3 * i + j], to; if (!map.TryGetValue(a, out to)) { map[a] = to = uv.Count; uv.Add(g.v[a]); un.Add(g.n[a]); } ut.Add(to); } area += Tri(g, i) * 0.5; } um.SetVertices(uv); um.SetNormals(un); um.SetTriangles(ut, 0); }
            float texel = PIXEL * near; UnwrapParam up; UnwrapParam.SetDefaults(out up); up.hardAngle = 80f; up.angleError = 0.1f; up.areaError = 0.2f; up.packMargin = 0.0005f;
            var at = Unwrapping.GeneratePerTriangleUV(um, up); UnityEngine.Object.DestroyImmediate(um); if (at == null || at.Length != show.Length * 3) return note + "UNWRAP FAILED";
            float full; int N, H, pieces; var hue = g.draws.Select(d => Hue(d.m)).ToArray(); at = DescentFarLayout.Pack(at, show, g.v, g.tri, show.Select(i => hue[g.draw[i]]).ToArray(), ref texel, MAXSIDE, out N, out H, out pieces, out full);
            note.Append($"{area:F0} m2 in {pieces} pieces, layout {full * 100:F0} % full, {N} x {H}, texel {texel * 100:F1} cm; {clock.Elapsed.TotalSeconds:F1} s; ");

            // the mesh the light is drawn with; a vertex is split where pieces of the layout part
            var bv = new List<int>(); var ba = new List<Vector2>(); var split = new Dictionary<long, int>(); foreach (var d in g.draws) d.tri.Clear(); var tri = new int[at.Length];
            for (int i = 0; i < show.Length; i++) for (int j = 0; j < 3; j++) { int a = g.tri[3 * show[i] + j]; var q = at[3 * i + j]; long key = ((long)a << 32) | (uint)(Mathf.RoundToInt(q.x * 32767f) << 16 | Mathf.RoundToInt(q.y * 32767f)); int to; if (!split.TryGetValue(key, out to)) { split[key] = to = bv.Count; bv.Add(a); ba.Add(q); } tri[3 * i + j] = to; g.draws[g.draw[show[i]]].tri.Add(to); }
            var draws = g.draws.Where(d => d.tri.Count > 0).ToList(); var bm = new Mesh { indexFormat = IndexFormat.UInt32 };
            bm.SetVertices(bv.Select(a => g.v[a]).ToList()); bm.SetNormals(bv.Select(a => g.n[a]).ToList()); bm.SetTangents(bv.Select(a => g.t[a]).ToList()); bm.SetColors(bv.Select(a => g.c[a]).ToList()); bm.SetUVs(0, bv.Select(a => g.uv[a]).ToList()); bm.SetUVs(1, ba); bm.SetUVs(2, bv.Select(a => g.lm[a]).ToList());
            Probes(g, bv, bm); bm.subMeshCount = draws.Count; for (int i = 0; i < draws.Count; i++) bm.SetTriangles(draws[i].tri, i, false); bm.bounds = k.box;

            // colour, then light
            var alb = Rt(2 * N, 2 * H); var lit = Rt(2 * N, 2 * H); var more = Rt(2 * N, 2 * H); var gloss = new RenderTexture(2 * N, 2 * H, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear); gloss.Create(); var sd = SunDepth(k.box, root, 4096); var cb = new CommandBuffer(); var mats = new List<Material>(); var block = new MaterialPropertyBlock();
            cb.SetGlobalVector("unity_MetaVertexControl", new Vector4(1, 0, 0, 0)); cb.SetGlobalVector("unity_MetaFragmentControl", new Vector4(1, 0, 0, 0)); cb.SetGlobalFloat("unity_OneOverOutputBoost", 1); cb.SetGlobalFloat("unity_MaxOutputValue", 1); cb.SetGlobalFloat("unity_UseLinearSpace", 1);
            block.SetVector("unity_LightmapST", new Vector4(1, 1, 0, 0)); block.SetVector("unity_MetaVertexControl", new Vector4(1, 0, 0, 0)); block.SetVector("unity_MetaFragmentControl", new Vector4(1, 0, 0, 0)); block.SetFloat("unity_OneOverOutputBoost", 1); block.SetFloat("unity_MaxOutputValue", 1);
            var flatView = Matrix4x4.Ortho(0, 1, 0, 1, -1, 1); cb.SetRenderTarget(alb); cb.ClearRenderTarget(false, true, Color.clear); cb.SetViewProjectionMatrices(Matrix4x4.identity, flatView); string bad = "";
            for (int i = 0; i < draws.Count; i++)
            {
                var m = new Material(draws[i].m); mats.Add(m); m.SetFloat("_Metallic", 0); if (m.HasProperty("_HasMS")) m.SetFloat("_HasMS", 0); m.DisableKeyword("_METALLICGLOSSMAP"); m.SetFloat("_Glossiness", 1); int pass = m.FindPass("META"); if (pass < 0) pass = m.FindPass("Meta"); if (pass < 0) { bad += " no meta pass: " + draws[i].m.name; continue; }
                cb.DrawMesh(bm, Matrix4x4.identity, m, i, pass, block);
            }
            cb.SetRenderTarget(new RenderTargetIdentifier[] { lit, more, gloss }, lit); cb.ClearRenderTarget(false, true, Color.clear); cb.SetViewProjectionMatrices(Matrix4x4.identity, flatView); var smooth = new float[draws.Count]; var metal = new float[draws.Count]; var occ = new float[draws.Count]; var maps = LightmapSettings.lightmaps;
            var means = draws.Select(d => HasMS(d.m) ? Mean(T(d.m, "_MetallicGlossMap")) : Vector4.zero).ToArray();
            for (int i = 0; i < draws.Count; i++)
            {
                var m = draws[i].m; var b = new Material(bake); mats.Add(b); bool ms = HasMS(m); var mean = means[i];
                smooth[i] = ms ? mean.w * F(m, "_GlossMapScale", 1) : F(m, "_Glossiness", 0.3f); metal[i] = ms ? mean.x : F(m, "_Metallic", 0);
                if (m.HasProperty("_BaseSmoothness")) metal[i] = Mathf.Min(metal[i], 0.12f);   // car paint: the clear coat mirrors, the flakes under it shine as softly as a matt colour
                float os = F(m, "_OcclusionStrength", 1); var ot = T(m, "_OcclusionMap"); occ[i] = ot == null ? 1 : Mathf.Lerp(1, Mean(ot).y, os);
                if (T(m, "_BumpMap") != null) b.SetTexture("_BumpMap", T(m, "_BumpMap")); if (ot != null) b.SetTexture("_OcclusionMap", ot); if (ms) b.SetTexture("_MetallicGlossMap", T(m, "_MetallicGlossMap")); if (T(m, "_EmissionMap") != null) b.SetTexture("_EmissionMap", T(m, "_EmissionMap"));
                bool glow = m.shader.name != "Standard" || m.IsKeywordEnabled("_EMISSION"); var st = m.HasProperty("_MainTex") ? new Vector4(m.mainTextureScale.x, m.mainTextureScale.y, m.mainTextureOffset.x, m.mainTextureOffset.y) : new Vector4(1, 1, 0, 0);
                b.SetVector("_FarST", st); b.SetVector("_FarEmission", glow && m.HasProperty("_EmissionColor") ? (Vector4)m.GetColor("_EmissionColor").linear : Vector4.zero); b.SetFloat("_FarBump", F(m, "_BumpScale", 1)); b.SetFloat("_FarOcc", ot == null ? 0 : os); b.SetFloat("_FarMetal", metal[i]); b.SetFloat("_FarHasMS", ms ? 1 : 0); b.SetFloat("_FarSmooth", ms ? F(m, "_GlossMapScale", 1) : smooth[i]); b.SetFloat("_FarGold", metal[i] > 0.6f ? 1 : 0); b.SetFloat("_FarMeta", m.shader.name == "Standard" ? 1 : 0); b.SetFloat("_FarRough", 0); b.SetFloat("_FarPaint", m.HasProperty("_BaseSmoothness") ? F(m, "_Metallic", 0) : 0);
                b.SetTexture("_FarAlbedo", alb); b.SetFloat("_FarLm", draws[i].lm >= 0 ? 1 : 0); if (draws[i].lm >= 0) { b.SetTexture("_LmColor", maps[draws[i].lm].lightmapColor); b.SetTexture("_LmDir", maps[draws[i].lm].lightmapDir); }
                cb.DrawMesh(bm, Matrix4x4.identity, b, i, 2);
            }
            Graphics.ExecuteCommandBuffer(cb); cb.Release();

            // half size, edges grown, range of the light
            RenderTexture a1 = Rt(N, H), b1 = Rt(N, H), a2 = Rt(N, H), b2 = Rt(N, H); bake.SetTexture("_FarMore", more); bake.SetFloat("_Range", 1000); Pass(lit, a1, b1, 3); var info = Read(b1, N, H, TextureFormat.RGBAHalf).GetPixels();
            var tops = info.Where(c => c.g > 0.5f).Select(c => c.b).ToList(); tops.Sort(); float range = Mathf.Clamp(tops[(int)(tops.Count * 0.998f)] * 1.05f, 0.4f, 8f); bake.SetFloat("_Range", range); Pass(lit, a1, b1, 3);
            for (int i = 0; i < 6; i++) { bake.SetTexture("_FarMore", b1); Pass(a1, a2, b2, 4); var x = a1; a1 = a2; a2 = x; x = b1; b1 = b2; b2 = x; }
            var outRt = new RenderTexture(N, H, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB); outRt.Create(); Graphics.Blit(a1, outRt); var pic = Read(outRt, N, H, TextureFormat.RGBA32);
            Directory.CreateDirectory(Dir); string file = Dir + k.name + ".png"; DescentUtil.WriteBytes(file, pic.EncodeToPNG());

            // the copy: position, normal, picture, constants
            // gloss and metal of a triangle: the mean of four of its texels (panes and frames of a window lie in one map)
            // Triangles of a few texels take the mean of their material: their texels belong to the neighbours as well.
            int N2 = 2 * N, H2 = 2 * H; var gt = Read(gloss, N2, H2, TextureFormat.RGBA32); var gp = gt.GetRawTextureData<Color32>(); var drawOf = new int[bv.Count]; var tone = new Vector4[bv.Count]; var one = new Vector4[show.Length]; var mean4 = new Vector4[draws.Count];
            for (int i = 0; i < show.Length; i++)
            {
                int d = draws.IndexOf(g.draws[g.draw[show[i]]]); Vector2 mid2 = (at[3 * i] + at[3 * i + 1] + at[3 * i + 2]) / 3f, e1 = at[3 * i + 1] - at[3 * i], e2 = at[3 * i + 2] - at[3 * i]; float px = Mathf.Abs(e1.x * e2.y - e1.y * e2.x) * 0.5f * N2 * H2;
                if (px > 24f) { for (int j = 0; j < 4; j++) { var q = j == 3 ? mid2 : Vector2.Lerp(at[3 * i + j], mid2, 0.5f); var c = gp[Mathf.Clamp((int)(q.y * H2), 0, H2 - 1) * N2 + Mathf.Clamp((int)(q.x * N2), 0, N2 - 1)]; if (c.a > 250) one[i] += new Vector4(c.r, c.g, c.b, 255) / 255f; } if (one[i].w > 0) { one[i] /= one[i].w; mean4[d] += one[i] * px; } }
                for (int j = 0; j < 3; j++) drawOf[tri[3 * i + j]] = d;
            }
            for (int d = 0; d < draws.Count; d++) mean4[d] = mean4[d].w > 0 ? mean4[d] / mean4[d].w : new Vector4(smooth[d], metal[d], 0.3f, 1); UnityEngine.Object.DestroyImmediate(gt);
            for (int i = 0; i < show.Length; i++) for (int j = 0; j < 3; j++) tone[tri[3 * i + j]] += one[i].w > 0 ? one[i] : mean4[drawOf[tri[3 * i]]];
            var ov = bv.Select(a => g.v[a]).ToList(); var on = bv.Select(a => g.n[a]).ToList(); var ou = new List<Vector2>(ba); var oc = new List<Color32>(); for (int i = 0; i < bv.Count; i++) { int d = drawOf[i]; var q = tone[i] / Mathf.Max(1f, tone[i].w); if (!HasMS(draws[d].m)) { q.x = smooth[d]; q.y = metal[d]; } float me = metal[d] > 0.6f ? Mathf.Max(0.62f, q.y) : Mathf.Min(0.58f, q.y); oc.Add(new Color(Mathf.Clamp01(q.x), Mathf.Clamp01(me), Mathf.Clamp01(q.z), occ[d])); }
            var dark = new List<int>(); { var map = new Dictionary<int, int>(); for (int i = 0; i < n0; i++) if (seen[i] == 2) for (int j = 0; j < 3; j++) { int a = g.tri[3 * i + j], to; if (!map.TryGetValue(a, out to)) { map[a] = to = ov.Count; ov.Add(g.v[a]); on.Add(g.n[a]); ou.Add(Vector2.zero); oc.Add(new Color32(0, 0, 0, 255)); } dark.Add(to); } }
            var mid = k.box.center; float ext = 0; foreach (var q in ov) { var e = q - mid; ext = Mathf.Max(ext, Mathf.Abs(e.x), Mathf.Abs(e.y), Mathf.Abs(e.z)); } var mesh = Pack(k.name, ov, on, ou, oc, tri, dark, mid, ext);
            string mf = Dir + k.name + ".asset"; var had = AssetDatabase.LoadAssetAtPath<Mesh>(mf); if (had != null) AssetDatabase.DeleteAsset(mf); AssetDatabase.CreateAsset(mesh, mf); Closed(mesh);
            AssetDatabase.ImportAsset(file, ImportAssetOptions.ForceSynchronousImport); var ti = (TextureImporter)AssetImporter.GetAtPath(file);
            ti.textureType = TextureImporterType.Default; ti.sRGBTexture = true; ti.mipmapEnabled = true; ti.npotScale = TextureImporterNPOTScale.None; ti.wrapMode = TextureWrapMode.Clamp; ti.anisoLevel = 4; ti.filterMode = FilterMode.Trilinear; ti.maxTextureSize = 4096; ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.textureCompression = TextureImporterCompression.Compressed; ti.crunchedCompression = true; ti.compressionQuality = 80; ti.streamingMipmaps = false; ti.isReadable = false; ti.SaveAndReimport();
            string matf = Dir + k.name + ".mat"; var mat = AssetDatabase.LoadAssetAtPath<Material>(matf); if (mat == null) { mat = new Material(Shader.Find("Descent/Far")); AssetDatabase.CreateAsset(mat, matf); }
            mat.shader = Shader.Find("Descent/Far"); mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(file)); mat.SetFloat("_Range", range); mat.SetVector("_SunColor", sunColor); mat.SetVector("_SunDir", V(-sun.transform.forward, 0)); EditorUtility.SetDirty(mat);

            var top = GameObject.Find("/" + RootName); if (top == null) top = new GameObject(RootName); var old = top.transform.Find(k.name); if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
            var holder = new GameObject(k.name); holder.transform.SetParent(top.transform, false); holder.transform.position = mid; var go = new GameObject("copy"); go.transform.SetParent(holder.transform, false); go.transform.localScale = Vector3.one * ext; go.AddComponent<MeshFilter>().sharedMesh = mesh; var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = dark.Count > 0 ? new[] { mat, AssetDatabase.LoadAssetAtPath<Material>("Assets/Descent/Materials/Frame/M_Frame_Depth.mat") } : new[] { mat };
            mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes; mr.shadowCastingMode = ShadowCastingMode.On; mr.enabled = false;

            Rest(k, holder.transform, note);
            foreach (var m in mats) UnityEngine.Object.DestroyImmediate(m); foreach (var x in new[] { alb, lit, more, gloss, sd, a1, a2, b1, b2, outRt }) { x.Release(); UnityEngine.Object.DestroyImmediate(x); } UnityEngine.Object.DestroyImmediate(pic); UnityEngine.Object.DestroyImmediate(bm);
            note.Append($"{draws.Count} materials, {ov.Count} vertices, range {range:F2}, {new FileInfo(file).Length / 1024} KB png; {clock.Elapsed.TotalSeconds:F1} s{bad}"); return note.ToString();
        }

        /// How much of the sun reaches the thing, in quarters? From the probes around it.
        static int SunAt(Renderer r) { var sh = new SphericalHarmonicsL2[1]; var o = new Vector4[1]; LightProbes.CalculateInterpolatedLightAndOcclusionProbes(new[] { LightAt(r) }, sh, o); return Mathf.RoundToInt(o[0].x * 4f); }
        static Vector3 LightAt(Renderer r) => r.probeAnchor != null ? r.probeAnchor.position : r.bounds.center;

        /// Railings with holes, glass, marks on walls: one draw for each of these materials in the whole cluster, with the material itself.
        /// Those in the shade of a house apart from those in the sun, for the draw has the light of one place.
        static void Rest(DescentFarPlan.Cluster k, Transform copy, StringBuilder note)
        {
            string file = Dir + k.name + "_rest.asset"; if (AssetDatabase.LoadAssetAtPath<Mesh>(file) != null) AssetDatabase.DeleteAsset(file); var by = new Dictionary<string, List<KeyValuePair<MeshRenderer, int>>>();
            foreach (var r in k.things.SelectMany(t => t.src)) { var ms = r.sharedMaterials; int n = r.GetComponent<MeshFilter>().sharedMesh.subMeshCount; for (int i = 0; i < n && i < ms.Length; i++) { if (ms[i] == null || DescentFarPlan.Bakes(ms[i])) continue; string key = (int)r.shadowCastingMode + ":" + ms[i].GetInstanceID() + ":" + SunAt(r); List<KeyValuePair<MeshRenderer, int>> l; if (!by.TryGetValue(key, out l)) by[key] = l = new List<KeyValuePair<MeshRenderer, int>>(); l.Add(new KeyValuePair<MeshRenderer, int>(r, i)); } }
            int made = 0; Mesh first = null;
            foreach (var l in by.Values)
            {
                var parts = l.Select(x => new CombineInstance { mesh = Readable(x.Key.GetComponent<MeshFilter>().sharedMesh), subMeshIndex = x.Value, transform = Matrix4x4.Translate(-copy.position) * x.Key.localToWorldMatrix }).ToArray();
                var m = new Mesh { name = "far_" + k.name + "_rest" + made, indexFormat = parts.Sum(x => x.mesh.vertexCount) > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 }; m.CombineMeshes(parts, true, true, false); foreach (var x in parts) UnityEngine.Object.DestroyImmediate(x.mesh); m.uv2 = null; MeshUtility.Optimize(m);
                if (first == null) { first = m; AssetDatabase.CreateAsset(m, file); } else AssetDatabase.AddObjectToAsset(m, file);
                var r0 = l[0].Key; var go = new GameObject("rest" + made++); go.transform.SetParent(copy, false); go.AddComponent<MeshFilter>().sharedMesh = m; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = r0.sharedMaterials[l[0].Value]; r.shadowCastingMode = r0.shadowCastingMode; r.receiveShadows = r0.receiveShadows; r.lightProbeUsage = LightProbeUsage.BlendProbes; r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes; r.enabled = false;
                var centre = Vector3.zero; foreach (var x in l) centre += LightAt(x.Key) / l.Count; var place = new GameObject("light"); place.transform.SetParent(go.transform, false); place.transform.position = LightAt(l.OrderBy(x => (LightAt(x.Key) - centre).sqrMagnitude).First().Key); r.probeAnchor = place.transform; Closed(m);
            }
            if (made > 0) { AssetDatabase.SaveAssetIfDirty(first); note.Append(made + " materials beside; "); }
        }
        /// No copy for the processor in the build.
        static void Closed(Mesh m) { var so = new SerializedObject(m); so.FindProperty("m_IsReadable").boolValue = false; so.ApplyModifiedPropertiesWithoutUndo(); }
        static Mesh Readable(Mesh src) { var m = UnityEngine.Object.Instantiate(src); var so = new SerializedObject(m); so.FindProperty("m_IsReadable").boolValue = true; so.ApplyModifiedPropertiesWithoutUndo(); return m; }

        static double Tri(Geo g, int i) => Vector3.Cross(g.v[g.tri[3 * i + 1]] - g.v[g.tri[3 * i]], g.v[g.tri[3 * i + 2]] - g.v[g.tri[3 * i]]).magnitude;
        static RenderTexture Rt(int n, int h) { var r = new RenderTexture(n, h, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point }; r.Create(); return r; }
        static Texture2D Read(RenderTexture rt, int n, int h, TextureFormat f) { var t = new Texture2D(n, h, f, false, f != TextureFormat.RGBA32); var old = RenderTexture.active; RenderTexture.active = rt; t.ReadPixels(new Rect(0, 0, n, h), 0, 0, false); t.Apply(false); RenderTexture.active = old; return t; }
        static void Pass(RenderTexture src, RenderTexture a, RenderTexture b, int pass) { var cb = new CommandBuffer(); cb.SetGlobalTexture("_MainTex", src); cb.SetRenderTarget(new RenderTargetIdentifier[] { a, b }, a); cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(0, 1, 0, 1, -1, 1)); bake.SetTexture("_MainTex", src); cb.DrawMesh(Quad(), Matrix4x4.identity, bake, 0, pass); Graphics.ExecuteCommandBuffer(cb); cb.Release(); }
        static Mesh quad; static Mesh Quad() { if (quad == null) { quad = new Mesh { hideFlags = HideFlags.HideAndDontSave }; quad.vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) }; quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) }; quad.triangles = new[] { 0, 1, 2, 0, 2, 3 }; } return quad; }

        /// Light from around for things without a lightmap, as the engine gives it: one probe for the object, or the probes at each vertex
        /// where the object has a volume of them.
        static void Probes(Geo g, List<int> bv, Mesh bm)
        {
            var ar = new List<Vector4>(); var ag = new List<Vector4>(); var ab = new List<Vector4>(); var l2 = new List<Vector3>(); var one = new Dictionary<int, SphericalHarmonicsL2>(); var at = new Dictionary<Vector3Int, SphericalHarmonicsL2>();
            foreach (int a in bv)
            {
                int k = g.part[a]; var pt = g.parts[k]; var sh = new SphericalHarmonicsL2(); bool volume = pt.probes == 2;
                if (pt.probes == 1 && !one.TryGetValue(k, out sh)) { if (pt.r.lightProbeUsage == LightProbeUsage.Off) sh = RenderSettings.ambientProbe; else LightProbes.GetInterpolatedProbe(pt.r.probeAnchor != null ? pt.r.probeAnchor.position : pt.r.bounds.center, pt.r, out sh); one[k] = sh; }
                if (volume) { var q = Vector3Int.RoundToInt((g.v[a] + g.n[a] * 0.1f) * 4f); if (!at.TryGetValue(q, out sh)) { LightProbes.GetInterpolatedProbe((Vector3)q * 0.25f, pt.r, out sh); at[q] = sh; } }
                Func<int, Vector4> lin = c => new Vector4(sh[c, 3], sh[c, 1], sh[c, 2], volume ? sh[c, 0] : sh[c, 0] - sh[c, 6]); ar.Add(lin(0)); ag.Add(lin(1)); ab.Add(lin(2));
                var n = g.n[a]; Func<int, float> sq = c => sh[c, 4] * n.x * n.y + sh[c, 5] * n.y * n.z + 3f * sh[c, 6] * n.z * n.z + sh[c, 7] * n.z * n.x + sh[c, 8] * (n.x * n.x - n.y * n.y); l2.Add(volume || pt.probes == 0 ? Vector3.zero : new Vector3(sq(0), sq(1), sq(2)));
            }
            bm.SetUVs(3, ar); bm.SetUVs(4, ag); bm.SetUVs(5, ab); bm.SetUVs(6, l2);
        }

        /// 20 bytes a vertex, places in 16 bits of the box (the object is scaled): the world has a limit of size.
        static Mesh Pack(string name, List<Vector3> v, List<Vector3> n, List<Vector2> u, List<Color32> c, int[] tri, List<int> dark, Vector3 mid, float ext)
        {
            const int B = 20; var m = new Mesh { name = "far_" + name }; int V = v.Count; var data = new byte[V * B]; var box = new Bounds((v[0] - mid) / ext, Vector3.zero); Action<int, float> i16 = (o, x) => { short q = (short)Mathf.RoundToInt(Mathf.Clamp(x, -1f, 1f) * 32767f); data[o] = (byte)q; data[o + 1] = (byte)(q >> 8); };
            for (int i = 0; i < V; i++)
            {
                var p = (v[i] - mid) / ext; box.Encapsulate(p); int o = i * B; i16(o, p.x); i16(o + 2, p.y); i16(o + 4, p.z); i16(o + 6, 1); for (int j = 0; j < 3; j++) data[o + 8 + j] = (byte)(sbyte)Mathf.RoundToInt(n[i][j] * 127f);
                data[o + 12] = c[i].r; data[o + 13] = c[i].g; data[o + 14] = c[i].b; data[o + 15] = c[i].a; ushort x = (ushort)Mathf.RoundToInt(Mathf.Clamp01(u[i].x) * 65535f), y = (ushort)Mathf.RoundToInt(Mathf.Clamp01(u[i].y) * 65535f); data[o + 16] = (byte)x; data[o + 17] = (byte)(x >> 8); data[o + 18] = (byte)y; data[o + 19] = (byte)(y >> 8);
            }
            m.SetVertexBufferParams(V, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.SNorm16, 4), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.UNorm16, 2));
            m.SetVertexBufferData(data, 0, 0, data.Length); m.indexFormat = V > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16; m.subMeshCount = dark.Count > 0 ? 2 : 1; m.SetTriangles(tri, 0, false); if (dark.Count > 0) m.SetTriangles(dark, 1, false); m.bounds = box; MeshUtility.Optimize(m); m.UploadMeshData(false); return m;
        }
    }
}
