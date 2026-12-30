using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Lightmap UVs (UV2) for the models of the pipeline, made at import instead of Unity's "Generate Lightmap UVs".
    ///
    /// Why not Unity's: it packs the charts of a mesh into a unit square with a fixed margin and knows nothing about
    /// the resolution the object is baked at. A model made of thousands of small flat pieces (window frames of the
    /// 1:20 Ratusha, a rack of dishes) then gets charts far smaller than one texel: the Ratusha had 8906 charts on
    /// 14 thousand texels, the dishes 1577 charts on 26. The baker fills such charts from whatever is near, which
    /// shows as blotches, streaks and light on the wrong face.
    ///
    /// Here the layout is made for a known density (texels per metre, DensityFor): every chart covers whole texels,
    /// is at least MinChartTexels wide and high, and keeps two texels to its neighbours. A chart is a connected set
    /// of faces within 45 degrees of its first face, not crossing a hard edge of more than 60 degrees, projected flat.
    /// What the layout needs is written next to the import cache (Library/DescentLightmapUV/<guid>.json); the scene
    /// builder reads it to give each renderer exactly that many texels (DescentSceneBuilder.Configure), and lights an
    /// object by probes instead when most of its surface is smaller than a texel anyway.
    public static class DescentLightmapUV
    {
        public const string ConfigPath = "_Descent/lightmap.json";
        public const int Version = 5;                 // bump when the layout changes: models are then imported again

        /// lit: "" = decided by the builder (probes when the object is too fine for its lightmap), "lightmap" or "probes" = always that
        [Serializable] public class ModelDensity { public string asset = ""; public float density = 0f; public string lit = ""; public string note = ""; }
        [Serializable]
        public class Config
        {
            public float base_density = 16f;          // texels per metre at lightmap_scale 1; equals the bake resolution
            public int min_chart_texels = 2;
            public float probe_share = 0.35f;         // an object with more than this share of its area in charts too small for light and shade is lit by probes...
            public float probe_max_area = 12f;        // ...unless it is larger than this (m2) and not almost all thin parts: one probe sample makes a big body flat
            public ModelDensity[] models = new ModelDensity[0];
        }

        [Serializable] public class Info { public string mesh = ""; public int w, h, charts; public float density, area, starved; }
        [Serializable] public class InfoFile { public int version; public float density; public Info[] meshes = new Info[0]; }
        [Serializable] class Placements { public DescentSceneBuilder.Group[] groups = new DescentSceneBuilder.Group[0]; }

        static Config config; static Dictionary<string, float> groupScale; static HashSet<string> placed; static DateTime loadedAt;
        static readonly Dictionary<string, InfoFile> infoCache = new Dictionary<string, InfoFile>();

        static void Load()
        {
            if (config != null && (DateTime.Now - loadedAt).TotalSeconds < 3) return;
            loadedAt = DateTime.Now;
            string root = Directory.GetCurrentDirectory();
            string cp = Path.Combine(root, ConfigPath);
            config = File.Exists(cp) ? JsonUtility.FromJson<Config>(File.ReadAllText(cp)) : new Config();
            groupScale = new Dictionary<string, float>(); placed = new HashSet<string>();
            var files = new List<string>();
            string main = Path.Combine(root, DescentSceneBuilder.JsonPath);
            if (File.Exists(main)) files.Add(main);
            string dir = Path.Combine(root, "_Descent/placements.d");
            if (Directory.Exists(dir)) files.AddRange(Directory.GetFiles(dir, "*.json"));
            foreach (var f in files)
            {
                Placements p = null;
                try { p = JsonUtility.FromJson<Placements>(File.ReadAllText(f)); } catch (Exception) { }
                if (p?.groups == null) continue;
                foreach (var g in p.groups)
                {
                    if (g.items == null) continue;
                    foreach (var it in g.items) placed.Add("Assets/Descent/" + it.asset);
                    if (!g.@static || !g.lightmapped) continue;
                    foreach (var it in g.items)
                    {
                        string a = "Assets/Descent/" + it.asset;
                        if (!groupScale.TryGetValue(a, out float s) || g.lightmap_scale > s) groupScale[a] = g.lightmap_scale;
                    }
                }
            }
        }

        public static Config Settings { get { Load(); return config; } }

        /// Texels per metre the lightmap UVs of a model are laid out for: its entry in _Descent/lightmap.json, else
        /// base_density times the largest lightmap_scale of the lightmapped placement groups that use it; 0 (no UV2)
        /// for a model that is placed only in groups without lightmaps.
        public static float DensityFor(string assetPath)
        {
            Load();
            foreach (var m in config.models)
                if (m.density > 0f && ("Assets/Descent/" + m.asset) == assetPath) return m.density;
            if (groupScale.TryGetValue(assetPath, out float s)) return config.base_density * s;
            return placed.Contains(assetPath) ? 0f : config.base_density;      // placed, but never lightmapped: no UV2 at all
        }

        public static string LitFor(string assetPath)
        {
            Load();
            foreach (var m in config.models)
                if (("Assets/Descent/" + m.asset) == assetPath) return m.lit ?? "";
            return "";
        }

        static string InfoPath(string assetPath) =>
            Path.Combine(Directory.GetCurrentDirectory(), "Library/DescentLightmapUV/" + AssetDatabase.AssetPathToGUID(assetPath) + ".json");

        public static InfoFile InfoFor(string assetPath)
        {
            if (infoCache.TryGetValue(assetPath, out var c)) return c;
            string p = InfoPath(assetPath);
            InfoFile f = null;
            if (File.Exists(p)) { try { f = JsonUtility.FromJson<InfoFile>(File.ReadAllText(p)); } catch (Exception) { } }
            infoCache[assetPath] = f;
            return f;
        }

        public static Info InfoFor(string assetPath, string meshName)
        {
            var f = InfoFor(assetPath);
            if (f == null) return null;
            foreach (var i in f.meshes) if (i.mesh == meshName) return i;
            return null;
        }

        /// Imports the model again when its lightmap UVs were laid out for another density or by an older version.
        public static bool EnsureCurrent(string assetPath)
        {
            if (!assetPath.StartsWith("Assets/Descent/Models/") || DescentModelPostprocessor.IsNoLightmapModel(assetPath)) return false;
            infoCache.Remove(assetPath);
            var f = InfoFor(assetPath);
            if (f != null && f.version == Version && Mathf.Abs(f.density - DensityFor(assetPath)) < 1e-4f) return false;
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            infoCache.Remove(assetPath);
            return true;
        }

        [MenuItem("Descent/Lightmap UV/Reimport Stale Models")]
        public static void EnsureAllMenu() => Debug.Log(EnsureAll());

        public static string EnsureAll()
        {
            int n = 0, all = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets/Descent/Models" }))
            {
                all++;
                if (EnsureCurrent(AssetDatabase.GUIDToAssetPath(guid))) n++;
            }
            return "[Descent] lightmap UVs: " + n + " of " + all + " models imported again";
        }

        /// Called by the model postprocessor: lays out UV2 for every rendered mesh of the model.
        public static void Process(string assetPath, GameObject root)
        {
            float density = DensityFor(assetPath);
            var done = new Dictionary<Mesh, Info>();
            var infos = new List<Info>();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || mf.GetComponent<MeshRenderer>() == null || done.ContainsKey(mesh)) continue;
                var toRoot = root.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                Info info = null;
                if (density <= 0f) { done[mesh] = null; continue; }
                try { info = Generate(mesh, toRoot, density, Mathf.Max(1, Settings.min_chart_texels)); }
                catch (Exception e) { Debug.LogError("[Descent] lightmap UVs of " + assetPath + " / " + mesh.name + ": " + e); }
                done[mesh] = info;
                if (info != null) infos.Add(info);
            }
            DescentCloth.Process(assetPath, root);   // how far fabrics move in the wind; after the layout, which it must not change
            // the import made the meshes readable only for this step (DescentModelPostprocessor.OnPreprocessModel)
            foreach (var mesh in root.GetComponentsInChildren<MeshFilter>(true))
                if (mesh.sharedMesh != null && mesh.sharedMesh.isReadable) mesh.sharedMesh.UploadMeshData(true);
            foreach (var mc in root.GetComponentsInChildren<MeshCollider>(true))
                if (mc.sharedMesh != null && mc.sharedMesh.isReadable) mc.sharedMesh.UploadMeshData(true);
            string p = InfoPath(assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, JsonUtility.ToJson(new InfoFile { version = Version, density = density, meshes = infos.ToArray() }, true));
            infoCache.Remove(assetPath);
        }

        class Chart
        {
            public Vector3 n, u, v; public float minU, minV, wm, hm, area, perimeter; public int w, h, x, y; public bool turned;
            /// 4 * area / outline: the side of a square patch, twice the width of a long strip
            public float Width => perimeter > 1e-9f ? 4f * area / perimeter : 0f;
            public List<int> tris = new List<int>();
        }

        /// Axes and box of a chart seen along its normal: of the world axes laid into its plane and the longest edge
        /// of its first triangle, the one that gives the smallest box.
        static void Box(Chart ch, Vector3[] pos, List<int> tri)
        {
            var cand = new List<Vector3>(5);
            for (int a = 0; a < 3; a++)
            {
                var ax = a == 0 ? Vector3.right : (a == 1 ? Vector3.up : Vector3.forward);
                var pr = ax - ch.n * Vector3.Dot(ax, ch.n);
                if (pr.sqrMagnitude > 0.09f) cand.Add(pr.normalized);
            }
            if (ch.tris.Count > 0)
            {
                int t = ch.tris[0]; Vector3 best = Vector3.zero;
                for (int e = 0; e < 3; e++) { var d = pos[tri[t * 3 + (e + 1) % 3]] - pos[tri[t * 3 + e]]; if (d.sqrMagnitude > best.sqrMagnitude) best = d; }
                best -= ch.n * Vector3.Dot(best, ch.n);
                if (best.sqrMagnitude > 1e-12f) cand.Add(best.normalized);
            }
            if (cand.Count == 0) cand.Add(Vector3.Cross(ch.n, Vector3.right).normalized);
            float bestArea = float.MaxValue;
            foreach (var u in cand)
            {
                var v = Vector3.Cross(ch.n, u);
                float a0 = float.MaxValue, a1 = float.MinValue, b0 = float.MaxValue, b1 = float.MinValue;
                foreach (int t in ch.tris)
                    for (int k = 0; k < 3; k++)
                    {
                        var p = pos[tri[t * 3 + k]];
                        float a = Vector3.Dot(p, u), b = Vector3.Dot(p, v);
                        if (a < a0) a0 = a; if (a > a1) a1 = a; if (b < b0) b0 = b; if (b > b1) b1 = b;
                    }
                float ar = (a1 - a0) * (b1 - b0) + 1e-9f * ((a1 - a0) + (b1 - b0));
                if (ar < bestArea * 0.999f) { bestArea = ar; ch.u = u; ch.v = v; ch.minU = a0; ch.minV = b0; ch.wm = a1 - a0; ch.hm = b1 - b0; }
            }
        }

        /// Length of each chart's outline: the edges whose other side is another chart or nothing.
        static void Perimeters(List<Chart> charts, int[] chartOf, int[] nb, Vector3[] pos, List<int> tri, int nt)
        {
            foreach (var ch in charts) ch.perimeter = 0f;
            for (int t = 0; t < nt; t++)
                for (int e = 0; e < 3; e++)
                {
                    int code = nb[t * 3 + e];
                    if (code >= 0 && chartOf[code / 3] == chartOf[t]) continue;
                    charts[chartOf[t]].perimeter += (pos[tri[t * 3 + (e + 1) % 3]] - pos[tri[t * 3 + e]]).magnitude;
                }
        }

        static long Cells(Chart ch, float density, int minTex) =>
            (long)(Mathf.Max(minTex, Mathf.CeilToInt(ch.wm * density - 0.01f)) + 2) * (Mathf.Max(minTex, Mathf.CeilToInt(ch.hm * density - 0.01f)) + 2);

        static void Split(Chart ch, Vector3[] pos, List<int> tri, float[] fa, float density, int minTex, int depth, List<Chart> into)
        {
            long cells = Cells(ch, density, minTex);
            double fill = ch.area * density * density / System.Math.Max(1.0, (double)ch.wm * density * ch.hm * density);
            if (depth >= 7 || cells < 400 || fill >= 0.5 || ch.tris.Count < 2) { into.Add(ch); return; }
            bool alongU = ch.wm >= ch.hm;
            float mid = alongU ? ch.minU + ch.wm * 0.5f : ch.minV + ch.hm * 0.5f;
            var parts = new[] { new Chart { n = ch.n, u = ch.u, v = ch.v }, new Chart { n = ch.n, u = ch.u, v = ch.v } };
            foreach (int t in ch.tris)
            {
                var c = (pos[tri[t * 3]] + pos[tri[t * 3 + 1]] + pos[tri[t * 3 + 2]]) / 3f;
                var part = parts[Vector3.Dot(c, alongU ? ch.u : ch.v) < mid ? 0 : 1];
                part.tris.Add(t); part.area += fa[t];
            }
            if (parts[0].tris.Count == 0 || parts[1].tris.Count == 0) { into.Add(ch); return; }
            var sub = new List<Chart>();
            foreach (var part in parts)
            {
                float a0 = float.MaxValue, a1 = float.MinValue, b0 = float.MaxValue, b1 = float.MinValue;
                foreach (int t in part.tris)
                    for (int k = 0; k < 3; k++)
                    {
                        var p = pos[tri[t * 3 + k]];
                        float x = Vector3.Dot(p, part.u), y = Vector3.Dot(p, part.v);
                        if (x < a0) a0 = x; if (x > a1) a1 = x; if (y < b0) b0 = y; if (y > b1) b1 = y;
                    }
                part.minU = a0; part.minV = b0; part.wm = a1 - a0; part.hm = b1 - b0;
                Split(part, pos, tri, fa, density, minTex, depth + 1, sub);
            }
            long sum = 0; foreach (var q in sub) sum += Cells(q, density, minTex);
            if (sum < 0.8 * cells) into.AddRange(sub); else into.Add(ch);
        }

        public static Info Generate(Mesh mesh, Matrix4x4 toRoot, float density, int minTex)
        {
            var vs = mesh.vertices; int nv = vs.Length;
            var ns = mesh.normals; bool hasN = ns != null && ns.Length == nv;
            int sub = mesh.subMeshCount;
            var subLen = new int[sub];
            var tri = new List<int>();
            for (int s = 0; s < sub; s++) { var tt = mesh.GetTriangles(s); subLen[s] = tt.Length; tri.AddRange(tt); }
            int nt = tri.Count / 3;
            if (nt == 0 || nv == 0) return null;
            var pos = new Vector3[nv];
            for (int i = 0; i < nv; i++) pos[i] = toRoot.MultiplyPoint3x4(vs[i]);

            // weld by position (0.1 mm): Unity has already split the vertices at normal and UV seams
            var key = new Dictionary<long, int>(nv); var wid = new int[nv]; int nw = 0;
            for (int i = 0; i < nv; i++)
            {
                var p = pos[i];
                long kx = (long)Mathf.RoundToInt(p.x * 10000f) + 1048576L, ky = (long)Mathf.RoundToInt(p.y * 10000f) + 1048576L, kz = (long)Mathf.RoundToInt(p.z * 10000f) + 1048576L;
                long kk = (kx << 42) | (ky << 21) | kz;
                if (!key.TryGetValue(kk, out int id)) { id = nw++; key[kk] = id; }
                wid[i] = id;
            }
            var fn = new Vector3[nt]; var fa = new float[nt];
            double areaAll = 0;
            for (int t = 0; t < nt; t++)
            {
                var c = Vector3.Cross(pos[tri[t * 3 + 1]] - pos[tri[t * 3]], pos[tri[t * 3 + 2]] - pos[tri[t * 3]]);
                float mag = c.magnitude;
                fa[t] = 0.5f * mag; fn[t] = mag > 1e-12f ? c / mag : Vector3.up;
                areaAll += fa[t];
            }
            // neighbours across edges shared by exactly two triangles: nb[t*3+e] = t2*3+e2
            var nb = new int[nt * 3]; for (int i = 0; i < nb.Length; i++) nb[i] = -1;
            var first = new Dictionary<long, int>(nt * 3);
            for (int t = 0; t < nt; t++)
                for (int e = 0; e < 3; e++)
                {
                    int u = wid[tri[t * 3 + e]], v = wid[tri[t * 3 + (e + 1) % 3]];
                    if (u == v) continue;
                    long ek = u < v ? (long)u * nw + v : (long)v * nw + u;   // not u << 32 | v: the hash of a long is low ^ high, neighbouring indices would share buckets
                    if (!first.TryGetValue(ek, out int f)) first[ek] = t * 3 + e;
                    else if (f >= 0) { nb[t * 3 + e] = f; nb[f] = t * 3 + e; first[ek] = -1; }
                    else if (f == -1)
                    {
                        // a third face on the edge: the edge joins nothing
                        first[ek] = -2;
                    }
                }
            // undo the links of edges that turned out to carry more than two faces
            for (int t = 0; t < nt; t++)
                for (int e = 0; e < 3; e++)
                {
                    if (nb[t * 3 + e] < 0) continue;
                    int u = wid[tri[t * 3 + e]], v = wid[tri[t * 3 + (e + 1) % 3]];
                    long ek = u < v ? (long)u * nw + v : (long)v * nw + u;   // not u << 32 | v: the hash of a long is low ^ high, neighbouring indices would share buckets
                    if (first[ek] == -2) nb[t * 3 + e] = -1;
                }

            // ---- charts
            const float Tiny = 1e-10f;
            float cosCone = Mathf.Cos(45f * Mathf.Deg2Rad), cosHard = Mathf.Cos(60f * Mathf.Deg2Rad), cosSmooth = Mathf.Cos(80f * Mathf.Deg2Rad), cosJoin = Mathf.Cos(50f * Mathf.Deg2Rad);
            var chartOf = new int[nt]; for (int t = 0; t < nt; t++) chartOf[t] = -1;
            var order = new int[nt]; var negArea = new float[nt];
            for (int t = 0; t < nt; t++) { order[t] = t; negArea[t] = -fa[t]; }
            Array.Sort(negArea, order);
            var charts = new List<Chart>();
            var queue = new Queue<int>();
            foreach (int seed in order)
            {
                if (chartOf[seed] >= 0 || fa[seed] < Tiny) continue;
                var ch = new Chart { n = fn[seed] };
                int c = charts.Count; charts.Add(ch);
                chartOf[seed] = c; queue.Enqueue(seed);
                while (queue.Count > 0)
                {
                    int t = queue.Dequeue();
                    ch.tris.Add(t); ch.area += fa[t];
                    for (int e = 0; e < 3; e++)
                    {
                        int code = nb[t * 3 + e];
                        if (code < 0) continue;
                        int t2 = code / 3;
                        if (chartOf[t2] >= 0) continue;
                        if (fa[t2] < Tiny) { chartOf[t2] = c; ch.tris.Add(t2); continue; }
                        if (Vector3.Dot(fn[t2], ch.n) < cosCone) continue;
                        float d = Vector3.Dot(fn[t], fn[t2]);
                        if (d < cosHard)
                        {
                            if (d < cosSmooth || !hasN) continue;
                            // a smooth-shaded edge may bend further: the light does not jump across it
                            int e2 = code % 3;
                            int i0 = tri[t * 3 + e], i1 = tri[t * 3 + (e + 1) % 3], j0 = tri[t2 * 3 + e2], j1 = tri[t2 * 3 + (e2 + 1) % 3];
                            int ju = wid[j0] == wid[i0] ? j0 : j1, jv = wid[j0] == wid[i0] ? j1 : j0;
                            if (Vector3.Dot(ns[i0], ns[ju]) < 0.9994f || Vector3.Dot(ns[i1], ns[jv]) < 0.9994f) continue;
                        }
                        chartOf[t2] = c; queue.Enqueue(t2);
                    }
                }
            }
            for (int t = 0; t < nt; t++)
            {
                if (chartOf[t] >= 0) continue;       // a degenerate triangle nobody picked up
                int c = -1;
                for (int e = 0; e < 3 && c < 0; e++) if (nb[t * 3 + e] >= 0) c = chartOf[nb[t * 3 + e] / 3];
                if (c < 0) { c = charts.Count; charts.Add(new Chart { n = Vector3.up }); }
                chartOf[t] = c; charts[c].tris.Add(t);
            }

            // ---- flat projection of each chart, turned so that its box is smallest
            foreach (var ch in charts) Box(ch, pos, tri);
            Perimeters(charts, chartOf, nb, pos, tri, nt);

            // ---- a chart narrower than two texels (a chamfer, a shallow moulding) joins the largest chart it touches
            // that looks nearly the same way (within 50 degrees) and is projected with it: it takes the light of that
            // chart's border texels. A narrow face that looks another way (a reveal, the underside of a rim, the side
            // of a bar) keeps a chart of its own, at least two texels wide. It joins only where that costs fewer
            // texels than a chart of its own: the four sides of a cornice ring stay four charts, not one box.
            int n0 = charts.Count;
            var root = new int[n0]; for (int i = 0; i < n0; i++) root[i] = i;
            Func<int, int> find = null;
            find = x => { while (root[x] != x) { root[x] = root[root[x]]; x = root[x]; } return x; };
            var byArea = new int[n0]; var areaKey = new float[n0];
            for (int i = 0; i < n0; i++) { byArea[i] = i; areaKey[i] = charts[i].area; }
            Array.Sort(areaKey, byArea);
            var near = new List<int>(8);
            foreach (int c in byArea)
            {
                var ch = charts[c];
                if (ch.Width * density >= 2f) continue;
                near.Clear();
                foreach (int t in ch.tris)
                    for (int e = 0; e < 3; e++)
                    {
                        int code = nb[t * 3 + e];
                        if (code < 0) continue;
                        int r = find(chartOf[code / 3]);
                        if (r != c && !near.Contains(r)) near.Add(r);
                    }
                near.Sort((p, q) => charts[q].area.CompareTo(charts[p].area));
                float own = (Mathf.Max(minTex, ch.wm * density) + 2f) * (Mathf.Max(minTex, ch.hm * density) + 2f);
                for (int k = 0; k < near.Count && k < 6; k++)
                {
                    var host = charts[near[k]];
                    // Only a face that looks nearly the same way as its host may take the host's texels. The lightmaps
                    // are directional: a texel also stores where its light comes from, and the shader scales the light
                    // by how the surface normal agrees with that direction. The underside of a moulding that borrowed
                    // the texels of the wall above it came out black (the rims of the flower boxes on the square).
                    bool agrees = true;
                    foreach (int t in ch.tris)
                        if (fa[t] >= Tiny && Vector3.Dot(fn[t], host.n) < cosJoin) { agrees = false; break; }
                    if (!agrees) continue;
                    float a0 = host.minU, a1 = host.minU + host.wm, b0 = host.minV, b1 = host.minV + host.hm;
                    foreach (int t in ch.tris)
                        for (int q = 0; q < 3; q++)
                        {
                            var p = pos[tri[t * 3 + q]];
                            float x = Vector3.Dot(p, host.u), y = Vector3.Dot(p, host.v);
                            if (x < a0) a0 = x; if (x > a1) a1 = x; if (y < b0) b0 = y; if (y > b1) b1 = y;
                        }
                    float before = Mathf.Max(1f, host.wm * density) * Mathf.Max(1f, host.hm * density);
                    float after = Mathf.Max(1f, (a1 - a0) * density) * Mathf.Max(1f, (b1 - b0) * density);
                    if (after - before > Mathf.Max(2f, 0.5f * own)) continue;
                    root[c] = near[k];
                    host.tris.AddRange(ch.tris); host.area += ch.area;
                    host.minU = a0; host.minV = b0; host.wm = a1 - a0; host.hm = b1 - b0;
                    ch.tris = null;
                    break;
                }
            }
            var renum = new int[n0]; var kept = new List<Chart>();
            for (int i = 0; i < n0; i++)
                if (root[i] == i) { renum[i] = kept.Count; kept.Add(charts[i]); }
            for (int t = 0; t < nt; t++) chartOf[t] = renum[find(chartOf[t])];
            charts = kept;

            // too small to show any light and shade: a strip under 2 texels wide or a patch under 4 across
            Perimeters(charts, chartOf, nb, pos, tri, nt);
            double starved = 0;
            foreach (var ch in charts) if (ch.Width * density < 4f) starved += ch.area;

            // ---- a chart that fills little of its box (an L, a frame, a ring of wall) is cut in two across its long
            // side, again and again, as long as the pieces take fewer texels than the whole
            var leaves = new List<Chart>(charts.Count);
            foreach (var ch in charts) Split(ch, pos, tri, fa, density, minTex, 0, leaves);
            charts = leaves;
            for (int c = 0; c < charts.Count; c++) foreach (int t in charts[c].tris) chartOf[t] = c;
            foreach (var ch in charts)
            {
                ch.w = Mathf.Max(minTex, Mathf.CeilToInt(ch.wm * density - 0.01f));
                ch.h = Mathf.Max(minTex, Mathf.CeilToInt(ch.hm * density - 0.01f));
                ch.turned = ch.h > ch.w;
            }

            // ---- shelves: cells of (w + 2) x (h + 2) texels, wide side along the shelf, tallest first
            int n = charts.Count;
            var idx = new int[n]; var negH = new int[n];
            long cellArea = 0; int maxCw = 0;
            for (int i = 0; i < n; i++)
            {
                var ch = charts[i];
                int cw = (ch.turned ? ch.h : ch.w) + 2, chh = (ch.turned ? ch.w : ch.h) + 2;
                idx[i] = i; negH[i] = -(chh * 8192 + Mathf.Min(cw, 8191));
                cellArea += (long)cw * chh; if (cw > maxCw) maxCw = cw;
            }
            Array.Sort(negH, idx);
            int S = Mathf.Max(maxCw, Mathf.CeilToInt(Mathf.Sqrt(cellArea))), H;
            while (true)
            {
                int x = 0, y = 0, rowH = 0;
                foreach (int i in idx)
                {
                    var ch = charts[i];
                    int cw = (ch.turned ? ch.h : ch.w) + 2, chh = (ch.turned ? ch.w : ch.h) + 2;
                    if (x + cw > S) { y += rowH; x = 0; rowH = 0; }
                    ch.x = x; ch.y = y; x += cw; if (chh > rowH) rowH = chh;
                }
                H = y + rowH;
                if (H <= S) break;
                S = Mathf.Max(S + 1, Mathf.CeilToInt(S * 1.02f));
            }

            // ---- new vertices: one per (vertex, chart)
            var map = new Dictionary<long, int>(nv * 2);
            var src = new List<int>(nv * 2); var uv2 = new List<Vector2>(nv * 2);
            var newTri = new int[nt * 3];
            float inv = 1f / S;
            for (int t = 0; t < nt; t++)
            {
                int c = chartOf[t]; var ch = charts[c];
                for (int k = 0; k < 3; k++)
                {
                    int v = tri[t * 3 + k];
                    long mk = ((long)c << 32) | (uint)v;
                    if (!map.TryGetValue(mk, out int ni))
                    {
                        ni = src.Count; map[mk] = ni; src.Add(v);
                        var p = pos[v];
                        float fu = ch.wm > 1e-9f ? Mathf.Clamp01((Vector3.Dot(p, ch.u) - ch.minU) / ch.wm) : 0.5f;
                        float fv = ch.hm > 1e-9f ? Mathf.Clamp01((Vector3.Dot(p, ch.v) - ch.minV) / ch.hm) : 0.5f;
                        float tx = ch.turned ? ch.x + 1 + fv * ch.h : ch.x + 1 + fu * ch.w;
                        float ty = ch.turned ? ch.y + 1 + fu * ch.w : ch.y + 1 + fv * ch.h;
                        uv2.Add(new Vector2(tx * inv, ty * inv));
                    }
                    newTri[t * 3 + k] = ni;
                }
            }
            int m = src.Count;
            var nPos = new Vector3[m];
            for (int i = 0; i < m; i++) nPos[i] = vs[src[i]];
            Vector3[] nNorm = null; Vector4[] nTan = null; Color32[] nCol = null;
            if (hasN) { nNorm = new Vector3[m]; for (int i = 0; i < m; i++) nNorm[i] = ns[src[i]]; }
            var tan = mesh.tangents;
            if (tan != null && tan.Length == nv) { nTan = new Vector4[m]; for (int i = 0; i < m; i++) nTan[i] = tan[src[i]]; }
            var col = mesh.colors32;
            if (col != null && col.Length == nv) { nCol = new Color32[m]; for (int i = 0; i < m; i++) nCol[i] = col[src[i]]; }
            var uvChannels = new Dictionary<int, List<Vector4>>();
            var uvDim = new Dictionary<int, int>();
            for (int chn = 0; chn < 8; chn++)
            {
                if (chn == 1) continue;
                var attr = (UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + chn);
                if (!mesh.HasVertexAttribute(attr)) continue;
                var l = new List<Vector4>(); mesh.GetUVs(chn, l);
                if (l.Count != nv) continue;
                var o = new List<Vector4>(m); for (int i = 0; i < m; i++) o.Add(l[src[i]]);
                uvChannels[chn] = o; uvDim[chn] = mesh.GetVertexAttributeDimension(attr);
            }
            var bounds = mesh.bounds;
            mesh.Clear();
            mesh.indexFormat = m > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = nPos;
            if (nNorm != null) mesh.normals = nNorm;
            if (nTan != null) mesh.tangents = nTan;
            if (nCol != null) mesh.colors32 = nCol;
            foreach (var kv in uvChannels)
            {
                int d = uvDim[kv.Key];
                if (d <= 2) { var l2 = new List<Vector2>(m); foreach (var q in kv.Value) l2.Add(new Vector2(q.x, q.y)); mesh.SetUVs(kv.Key, l2); }
                else if (d == 3) { var l3 = new List<Vector3>(m); foreach (var q in kv.Value) l3.Add(new Vector3(q.x, q.y, q.z)); mesh.SetUVs(kv.Key, l3); }
                else mesh.SetUVs(kv.Key, kv.Value);
            }
            mesh.SetUVs(1, uv2);
            mesh.subMeshCount = sub;
            int at = 0;
            for (int s = 0; s < sub; s++)
            {
                var seg = new int[subLen[s]];
                Array.Copy(newTri, at, seg, 0, subLen[s]); at += subLen[s];
                mesh.SetTriangles(seg, s, false);
            }
            mesh.bounds = bounds;
            return new Info { mesh = mesh.name, w = S, h = H, charts = n, density = density, area = (float)areaAll, starved = areaAll > 0 ? (float)(starved / areaAll) : 0f };
        }
    }
}
