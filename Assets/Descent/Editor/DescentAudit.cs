using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// What a 3D artist checks in a scene, measured instead of eyeballed. Writes tab-separated tables to
    /// _Descent/review/audit/ and returns a summary.
    ///   uv.tsv        per renderer and material: texel density of UV0 (texture pixels per metre) and how much of the
    ///                 area is stretched (the two directions of the texture are scaled differently) or has no UV area;
    ///   shading.tsv   per renderer: vertex normals that bend across a flat surface (a gradient on a wall), hard
    ///                 edges at shallow angles (a faceted round), duplicate, degenerate and sliver triangles;
    ///   lightmap.tsv  per lightmapped renderer: lightmap texels per metre, UV2 charts that share or touch texels
    ///                 at the baked resolution (light bleeding from one surface to another);
    ///   totals.txt    triangles, meshes, materials, textures, lightmaps, lights, colliders.
    /// It also writes _Descent/texture_sizes.json: the largest size each texture needs for 1024 pixels per metre on
    /// rooms and 2048 on small objects and scale models (seen from half a metre). The texture importer caps the
    /// import size by it, so a 2048 px plaster laid at half a metre per tile no longer costs 5 MB to show 512 px.
    /// Measured in world space, so the scale of a placement counts.
    public static class DescentAudit
    {
        public const string OutDir = "_Descent/review/audit";

        [Serializable] public class TextureSize { public string path = ""; public int max = 2048; }
        [Serializable] public class TextureSizes { public List<TextureSize> sizes = new List<TextureSize>(); }

        [MenuItem("Descent/Audit/Scene Audit")]
        public static void RunMenu() { Debug.Log(Run()); }

        static string F(double v, string f = "F2") { return v.ToString(f, System.Globalization.CultureInfo.InvariantCulture); }

        static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (var q = t; q != null; q = q.parent) parts.Add(q.name);
            parts.Reverse();
            // drop the scene root "Descent"
            if (parts.Count > 1) parts.RemoveAt(0);
            return string.Join("/", parts);
        }

        static double WeightedPercentile(List<KeyValuePair<double, double>> vals, double p)
        {
            if (vals.Count == 0) return 0;
            double tot = 0; foreach (var kv in vals) tot += kv.Value;
            double acc = 0, want = tot * p;
            foreach (var kv in vals) { acc += kv.Value; if (acc >= want) return kv.Key; }
            return vals[vals.Count - 1].Key;
        }

        public static string Run()
        {
            string dir = Path.Combine(Directory.GetCurrentDirectory(), OutDir);
            Directory.CreateDirectory(dir);
            var uvRows = new List<string>(); var shRows = new List<string>(); var lmRows = new List<string>();
            var uvKey = new List<double>(); var shKey = new List<double>(); var lmKey = new List<double>();
            long trisAll = 0, vertsAll = 0; int renderers = 0, submeshDraws = 0;
            var meshes = new HashSet<Mesh>(); var mats = new HashSet<Material>();
            double areaAll = 0, stretchedAll = 0, noUvAll = 0, badNormalAll = 0, flatGradAll = 0;
            long sharedTexelsAll = 0, touchTexelsAll = 0, occTexelsAll = 0;
            var perModelTris = new Dictionary<string, long>();
            var texNeed = new Dictionary<string, double>();          // texture asset path -> pixels it needs across one repeat
            var lightmaps = LightmapSettings.lightmaps;

            foreach (var mr in UnityEngine.Object.FindObjectsOfType<MeshRenderer>(true))
            {
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var mesh = mf.sharedMesh;
                string model = AssetDatabase.GetAssetPath(mesh);
                renderers++;
                meshes.Add(mesh);
                foreach (var m in mr.sharedMaterials) if (m != null) mats.Add(m);
                submeshDraws += mesh.subMeshCount;
                long tcount = 0; for (int s = 0; s < mesh.subMeshCount; s++) tcount += mesh.GetIndexCount(s) / 3;
                trisAll += tcount; vertsAll += mesh.vertexCount;
                string mk = string.IsNullOrEmpty(model) ? "(scene)" : model;
                perModelTris.TryGetValue(mk, out long pm); perModelTris[mk] = pm + tcount;
                if (!model.StartsWith("Assets/Descent/Models/")) continue;     // boards and built-in quads are not models

                string path = PathOf(mr.transform);
                var l2w = mr.transform.localToWorldMatrix;
                var vs = mesh.vertices; var ns = mesh.normals; var uv0 = mesh.uv; var uv2 = mesh.uv2;
                int nv = vs.Length;
                var wp = new Vector3[nv]; var wn = new Vector3[nv];
                bool hasN = ns != null && ns.Length == nv;
                for (int i = 0; i < nv; i++)
                {
                    wp[i] = l2w.MultiplyPoint3x4(vs[i]);
                    if (hasN) wn[i] = mr.transform.TransformDirection(ns[i]).normalized;
                }
                // weld by position (0.1 mm)
                var key = new Dictionary<long, int>(nv); var wid = new int[nv]; int nw = 0;
                for (int i = 0; i < nv; i++)
                {
                    var p = wp[i];
                    long kx = (long)Mathf.RoundToInt(p.x * 10000f) + 1048576L, ky = (long)Mathf.RoundToInt(p.y * 10000f) + 1048576L, kz = (long)Mathf.RoundToInt(p.z * 10000f) + 1048576L;
                    long kk = (kx << 42) | (ky << 21) | kz;
                    if (!key.TryGetValue(kk, out int id)) { id = nw++; key[kk] = id; }
                    wid[i] = id;
                }
                var mlist = mr.sharedMaterials;

                // ---------------- UV0 per submesh
                var allTri = new List<int>();
                double meshArea = 0;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var tt = mesh.GetTriangles(s);
                    allTri.AddRange(tt);
                    var mat = s < mlist.Length ? mlist[s] : null;
                    Texture tex = null; Vector2 sc = Vector2.one;
                    if (mat != null && mat.HasProperty("_MainTex")) { tex = mat.mainTexture; sc = mat.mainTextureScale; }
                    double tw = tex != null ? tex.width : 1024, th = tex != null ? tex.height : 1024;
                    double area = 0, stretched = 0, stretched2 = 0, noUv = 0, anisoSum = 0;
                    var dens = new List<KeyValuePair<double, double>>();
                    bool hasUv = uv0 != null && uv0.Length == nv;
                    for (int i = 0; i < tt.Length; i += 3)
                    {
                        Vector3 e1 = wp[tt[i + 1]] - wp[tt[i]], e2 = wp[tt[i + 2]] - wp[tt[i]];
                        double a = 0.5 * Vector3.Cross(e1, e2).magnitude;
                        if (a < 1e-10) continue;
                        area += a;
                        if (!hasUv) { noUv += a; continue; }
                        // UV in texture pixels
                        double u1 = (uv0[tt[i + 1]].x - uv0[tt[i]].x) * sc.x * tw, v1 = (uv0[tt[i + 1]].y - uv0[tt[i]].y) * sc.y * th;
                        double u2 = (uv0[tt[i + 2]].x - uv0[tt[i]].x) * sc.x * tw, v2 = (uv0[tt[i + 2]].y - uv0[tt[i]].y) * sc.y * th;
                        double det = u1 * v2 - u2 * v1;
                        if (Math.Abs(det) < 1e-9 * (Math.Abs(u1 * v2) + Math.Abs(u2 * v1) + 1e-12) || Math.Abs(det) < 1e-12) { noUv += a; continue; }
                        // dP/du, dP/dv: metres per texture pixel along the two texture directions
                        Vector3 su = (e1 * (float)(v2 / det)) - (e2 * (float)(v1 / det));
                        Vector3 sv = (e2 * (float)(u1 / det)) - (e1 * (float)(u2 / det));
                        double A = Vector3.Dot(su, su), B = Vector3.Dot(su, sv), C = Vector3.Dot(sv, sv);
                        double disc = Math.Sqrt(Math.Max(0, (A - C) * (A - C) + 4 * B * B));
                        double s1 = Math.Sqrt(Math.Max(0, (A + C + disc) / 2)), s2 = Math.Sqrt(Math.Max(0, (A + C - disc) / 2));
                        if (s2 < 1e-12) { noUv += a; continue; }
                        double aniso = s1 / s2;
                        anisoSum += Math.Min(aniso, 20) * a;
                        if (aniso > 1.25) stretched += a;
                        if (aniso > 2.0) stretched2 += a;
                        dens.Add(new KeyValuePair<double, double>(1.0 / Math.Sqrt(s1 * s2), a));
                    }
                    meshArea += area;
                    if (area <= 0) continue;
                    dens.Sort((x, y) => x.Key.CompareTo(y.Key));
                    double used = area - noUv;
                    // what the textures of this material need here: target pixels per metre times the metres one repeat
                    // covers. A small object or a scale model is looked at from half a metre, a room from a metre or more.
                    double dMed = WeightedPercentile(dens, 0.5);
                    if (mat != null && tex != null && dMed > 0 && area >= 0.02)
                    {
                        var wb = mr.bounds.size;
                        bool close = Mathf.Max(wb.x, Mathf.Max(wb.y, wb.z)) < 2.5f || DescentLightmapUV.DensityFor(model) > 2f * DescentLightmapUV.Settings.base_density;
                        double metresPerRepeat = tex.width / dMed;
                        var sh = mat.shader; int pc = ShaderUtil.GetPropertyCount(sh);
                        for (int pi = 0; pi < pc; pi++)
                        {
                            if (ShaderUtil.GetPropertyType(sh, pi) != ShaderUtil.ShaderPropertyType.TexEnv) continue;
                            var tx = mat.GetTexture(ShaderUtil.GetPropertyName(sh, pi));
                            string tp = tx != null ? AssetDatabase.GetAssetPath(tx) : "";
                            if (!tp.StartsWith("Assets/Descent/Textures/") || tp.Contains("/shared/")) continue;
                            string tn = Path.GetFileNameWithoutExtension(tp).ToLowerInvariant();
                            double target = (close ? 2048.0 : 1024.0) * (tn.EndsWith("_ms") || tn.EndsWith("_ao") || tn.EndsWith("_mask") || tn.EndsWith("_height") ? 0.5 : 1.0);
                            double need = target * metresPerRepeat;
                            if (!texNeed.TryGetValue(tp, out double cur) || need > cur) texNeed[tp] = need;
                        }
                    }
                    uvRows.Add(string.Join("\t", new[] {
                        path, Path.GetFileNameWithoutExtension(model), mat != null ? mat.name : "?", mat != null ? mat.shader.name : "?",
                        tex != null ? tex.width + "x" + tex.height : "-", F(sc.x, "F3") + "x" + F(sc.y, "F3"), (tt.Length / 3).ToString(), F(area),
                        F(WeightedPercentile(dens, 0.5), "F0"), F(WeightedPercentile(dens, 0.1), "F0"), F(WeightedPercentile(dens, 0.9), "F0"),
                        F(used > 0 ? anisoSum / used : 0), F(100 * stretched / area, "F1"), F(100 * stretched2 / area, "F1"), F(100 * noUv / area, "F1") }));
                    uvKey.Add(stretched + noUv);
                    areaAll += area; stretchedAll += stretched; noUvAll += noUv;
                }

                // ---------------- shading and topology
                int nt = allTri.Count / 3;
                var faceN = new Vector3[nt]; var triArea = new double[nt];
                var parent = new int[nt]; for (int i = 0; i < nt; i++) parent[i] = i;
                Func<int, int> find = null;
                find = x => { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; };
                int degenerate = 0, sliver = 0, duplicate = 0, nonManifold = 0;
                var triKeys = new HashSet<long>();
                for (int t = 0; t < nt; t++)
                {
                    int a = allTri[t * 3], b = allTri[t * 3 + 1], c = allTri[t * 3 + 2];
                    Vector3 e1 = wp[b] - wp[a], e2 = wp[c] - wp[a], e3 = wp[c] - wp[b];
                    var cr = Vector3.Cross(e1, e2);
                    double ar = 0.5 * cr.magnitude;
                    triArea[t] = ar; faceN[t] = ar > 1e-12 ? cr.normalized : Vector3.zero;
                    if (ar < 1e-9) { degenerate++; continue; }
                    double longest = Math.Max(e1.sqrMagnitude, Math.Max(e2.sqrMagnitude, e3.sqrMagnitude));
                    if (longest / (2 * ar) > 60 && Math.Sqrt(longest) > 0.3) sliver++;       // longer than 30 cm and thinner than 1:60
                    int w0 = wid[a], w1 = wid[b], w2 = wid[c];
                    int lo = Math.Min(w0, Math.Min(w1, w2)), hi = Math.Max(w0, Math.Max(w1, w2)), mid = w0 + w1 + w2 - lo - hi;
                    long tk = ((long)lo << 42) ^ ((long)mid << 21) ^ (long)hi;
                    if (!triKeys.Add(tk)) duplicate++;
                }
                var edgeFirst = new Dictionary<long, int>(nt * 3);
                double hardShallow = 0, hardMid = 0, smoothLen = 0, openLen = 0;
                for (int t = 0; t < nt; t++)
                {
                    if (triArea[t] < 1e-9) continue;
                    for (int e = 0; e < 3; e++)
                    {
                        int i0 = allTri[t * 3 + e], i1 = allTri[t * 3 + (e + 1) % 3];
                        int u = wid[i0], v = wid[i1];
                        if (u == v) continue;
                        long ek = u < v ? (long)u * nw + v : (long)v * nw + u;   // not u << 32 | v: the hash of a long is low ^ high, neighbouring indices would share buckets
                        if (!edgeFirst.TryGetValue(ek, out int first)) { edgeFirst[ek] = t * 3 + e; continue; }
                        if (first < 0) { nonManifold++; continue; }
                        edgeFirst[ek] = -1;
                        int t2 = first / 3, e2 = first % 3;
                        int j0 = allTri[t2 * 3 + e2], j1 = allTri[t2 * 3 + (e2 + 1) % 3];
                        double len = (wp[i1] - wp[i0]).magnitude;
                        double dih = Vector3.Angle(faceN[t], faceN[t2]);
                        if (dih < 0.5) { int ra = find(t), rb = find(t2); if (ra != rb) parent[rb] = ra; }
                        if (!hasN) continue;
                        // the same corner of the edge in the other triangle
                        int ju = wid[j0] == u ? j0 : j1, jv = wid[j0] == u ? j1 : j0;
                        bool smooth = Vector3.Angle(wn[i0], wn[ju]) < 2f && Vector3.Angle(wn[i1], wn[jv]) < 2f;
                        if (smooth) smoothLen += len;
                        else if (dih >= 4 && dih < 32) hardShallow += len;
                        else if (dih >= 32 && dih < 62) hardMid += len;
                    }
                }
                foreach (var kv in edgeFirst)
                    if (kv.Value >= 0) { int t = kv.Value / 3, e = kv.Value % 3; openLen += (wp[allTri[t * 3 + (e + 1) % 3]] - wp[allTri[t * 3 + e]]).magnitude; }
                var regionArea = new Dictionary<int, double>();
                for (int t = 0; t < nt; t++) { int r = find(t); regionArea.TryGetValue(r, out double ra); regionArea[r] = ra + triArea[t]; }
                double badNormal = 0, flatGrad = 0;
                if (hasN)
                    for (int t = 0; t < nt; t++)
                    {
                        if (triArea[t] < 1e-9) continue;
                        float dev = Mathf.Max(Vector3.Angle(wn[allTri[t * 3]], faceN[t]), Mathf.Max(Vector3.Angle(wn[allTri[t * 3 + 1]], faceN[t]), Vector3.Angle(wn[allTri[t * 3 + 2]], faceN[t])));
                        if (dev > 30f) badNormal += triArea[t];
                        if (dev > 5f && regionArea[find(t)] >= 0.25) flatGrad += triArea[t];
                    }
                shRows.Add(string.Join("\t", new[] {
                    path, Path.GetFileNameWithoutExtension(model), nt.ToString(), nv.ToString(), F(meshArea),
                    F(meshArea > 0 ? 100 * badNormal / meshArea : 0, "F1"), F(badNormal), F(meshArea > 0 ? 100 * flatGrad / meshArea : 0, "F1"), F(flatGrad),
                    F(hardShallow, "F1"), F(hardMid, "F1"), F(smoothLen, "F1"), F(openLen, "F1"),
                    degenerate.ToString(), sliver.ToString(), duplicate.ToString(), nonManifold.ToString() }));
                shKey.Add(badNormal + flatGrad + 0.05 * hardShallow);
                badNormalAll += badNormal; flatGradAll += flatGrad;

                // ---------------- lightmap UV at the baked resolution
                int li = mr.lightmapIndex;
                if (li >= 0 && li < lightmaps.Length && lightmaps[li].lightmapColor != null)
                {
                    var lmTex = lightmaps[li].lightmapColor; var so = mr.lightmapScaleOffset;
                    var uvl = (uv2 != null && uv2.Length == nv) ? uv2 : uv0;
                    if (uvl != null && uvl.Length == nv)
                    {
                        // charts = triangles connected through vertices that share a position and a UV2 point (a vertex split
                        // only for its normal or UV0 does not cut a chart)
                        var vp = new int[nv]; for (int i = 0; i < nv; i++) vp[i] = i;
                        Func<int, int> vf = null;
                        vf = x => { while (vp[x] != x) { vp[x] = vp[vp[x]]; x = vp[x]; } return x; };
                        var seenPU = new Dictionary<(int, int, int), int>(nv);
                        for (int i = 0; i < nv; i++)
                        {
                            var k3 = (wid[i], Mathf.RoundToInt(uvl[i].x * 100000f), Mathf.RoundToInt(uvl[i].y * 100000f));
                            if (seenPU.TryGetValue(k3, out int j)) { int ra = vf(i), rb = vf(j); if (ra != rb) vp[rb] = ra; }
                            else seenPU[k3] = i;
                        }
                        for (int t = 0; t < nt; t++)
                        {
                            int ra = vf(allTri[t * 3]), rb = vf(allTri[t * 3 + 1]); if (ra != rb) vp[rb] = ra;
                            ra = vf(allTri[t * 3]); int rc = vf(allTri[t * 3 + 2]); if (ra != rc) vp[rc] = ra;
                        }
                        var chartId = new Dictionary<int, int>();
                        double minX = 1e9, minY = 1e9, maxX = -1e9, maxY = -1e9;
                        var tx = new double[nv]; var ty = new double[nv];
                        for (int i = 0; i < nv; i++)
                        {
                            tx[i] = (uvl[i].x * so.x + so.z) * lmTex.width; ty[i] = (uvl[i].y * so.y + so.w) * lmTex.height;
                        }
                        foreach (int i in allTri) { minX = Math.Min(minX, tx[i]); maxX = Math.Max(maxX, tx[i]); minY = Math.Min(minY, ty[i]); maxY = Math.Max(maxY, ty[i]); }
                        int ox = (int)Math.Floor(minX) - 1, oy = (int)Math.Floor(minY) - 1;
                        int gw = (int)Math.Ceiling(maxX) - ox + 2, gh = (int)Math.Ceiling(maxY) - oy + 2;
                        if (gw > 0 && gh > 0 && (long)gw * gh < 40000000L)
                        {
                            var grid = new int[gw * gh];           // chart id + 1 of the first chart that touches the texel
                            var shared = new bool[gw * gh];
                            double uvArea = 0;
                            for (int t = 0; t < nt; t++)
                            {
                                int a = allTri[t * 3], b = allTri[t * 3 + 1], c = allTri[t * 3 + 2];
                                int root = vf(a);
                                if (!chartId.TryGetValue(root, out int cid)) { cid = chartId.Count + 1; chartId[root] = cid; }
                                double ax = tx[a] - ox, ay = ty[a] - oy, bx = tx[b] - ox, by = ty[b] - oy, cx = tx[c] - ox, cy = ty[c] - oy;
                                double sa = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                                uvArea += Math.Abs(sa) * 0.5;
                                if (sa < 0) { double q = bx; bx = cx; cx = q; q = by; by = cy; cy = q; }
                                int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), x1 = Math.Min(gw - 1, (int)Math.Floor(Math.Max(ax, Math.Max(bx, cx))));
                                int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), y1 = Math.Min(gh - 1, (int)Math.Floor(Math.Max(ay, Math.Max(by, cy))));
                                // a texel counts when the triangle covers its centre (what the baker samples)
                                double o1 = 0, o2 = 0, o3 = 0;
                                for (int y = y0; y <= y1; y++)
                                    for (int x = x0; x <= x1; x++)
                                    {
                                        double px = x + 0.5, py = y + 0.5;
                                        if ((bx - ax) * (py - ay) - (by - ay) * (px - ax) < -o1) continue;
                                        if ((cx - bx) * (py - by) - (cy - by) * (px - bx) < -o2) continue;
                                        if ((ax - cx) * (py - cy) - (ay - cy) * (px - cx) < -o3) continue;
                                        int g = y * gw + x;
                                        if (grid[g] == 0) grid[g] = cid;
                                        else if (grid[g] != cid) shared[g] = true;
                                    }
                            }
                            long occ = 0, sharedN = 0, touchN = 0;
                            for (int y = 0; y < gh; y++)
                                for (int x = 0; x < gw; x++)
                                {
                                    int g = y * gw + x; int id = grid[g];
                                    if (id == 0) continue;
                                    occ++;
                                    if (shared[g]) { sharedN++; continue; }
                                    bool touch = false;
                                    for (int dy = -1; dy <= 1 && !touch; dy++)
                                        for (int dx = -1; dx <= 1; dx++)
                                        {
                                            int xx = x + dx, yy = y + dy;
                                            if (xx < 0 || yy < 0 || xx >= gw || yy >= gh) continue;
                                            int o = grid[yy * gw + xx];
                                            if (o != 0 && o != id) { touch = true; break; }
                                        }
                                    if (touch) touchN++;
                                }
                            double texPerM = meshArea > 0 ? Math.Sqrt(uvArea / meshArea) : 0;
                            var soR = new SerializedObject(mr); var pScale = soR.FindProperty("m_ScaleInLightmap");
                            lmRows.Add(string.Join("\t", new[] {
                                path, Path.GetFileNameWithoutExtension(model), li.ToString(), gw + "x" + gh, F(texPerM, "F1"), chartId.Count.ToString(),
                                occ.ToString(), sharedN.ToString(), touchN.ToString(), F(occ > 0 ? 100.0 * (sharedN + touchN) / occ : 0, "F1"),
                                pScale != null ? F(pScale.floatValue) : "?", F(meshArea) }));
                            lmKey.Add(sharedN * 2 + touchN);
                            sharedTexelsAll += sharedN; touchTexelsAll += touchN; occTexelsAll += occ;
                        }
                    }
                }
            }

            Action<string, string, List<string>, List<double>> write = (name, head, rows, keys) =>
            {
                var idx = Enumerable.Range(0, rows.Count).OrderByDescending(i => keys[i]).ToArray();
                var sb = new StringBuilder(); sb.AppendLine(head);
                foreach (int i in idx) sb.AppendLine(rows[i]);
                File.WriteAllText(Path.Combine(dir, name), sb.ToString());
            };
            write("uv.tsv", "object\tmodel\tmaterial\tshader\ttexture\ttiling\ttris\tarea_m2\tpx_per_m_median\tpx_per_m_p10\tpx_per_m_p90\taniso_mean\tstretched_pct(>1.25)\tstretched_pct(>2)\tno_uv_pct", uvRows, uvKey);
            write("shading.tsv", "object\tmodel\ttris\tverts\tarea_m2\tnormal_off_face_pct(>30deg)\tnormal_off_face_m2\tgradient_on_flat_pct\tgradient_on_flat_m2\thard_edge_m(4-32deg)\thard_edge_m(32-62deg)\tsmooth_edge_m\topen_edge_m\tdegenerate\tsliver\tduplicate\tnonmanifold_edges", shRows, shKey);
            write("lightmap.tsv", "object\tmodel\tlightmap\ttexels\ttexels_per_m\tcharts\toccupied\tshared_texels\ttouching_texels\tbleed_pct\tscale_in_lightmap\tarea_m2", lmRows, lmKey);

            // ---------------- totals
            var tot = new StringBuilder();
            tot.AppendLine("renderers " + renderers + ", unique meshes " + meshes.Count + ", triangles " + trisAll + ", vertices " + vertsAll + ", submesh draws " + submeshDraws + ", materials " + mats.Count);
            tot.AppendLine("model surface " + F(areaAll, "F0") + " m2: stretched UV0 (>1.25) " + F(stretchedAll, "F0") + " m2 = " + F(100 * stretchedAll / Math.Max(1, areaAll), "F1") + " %, no UV area " + F(noUvAll, "F0") + " m2");
            tot.AppendLine("normals more than 30 deg off the face: " + F(badNormalAll, "F0") + " m2; gradient on flat regions >= 0.25 m2: " + F(flatGradAll, "F0") + " m2");
            tot.AppendLine("lightmap texels occupied " + occTexelsAll + ", shared by two charts " + sharedTexelsAll + ", touching another chart " + touchTexelsAll);
            long lmBytes = 0;
            foreach (var l in lightmaps)
            {
                if (l.lightmapColor != null) lmBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(l.lightmapColor);
                if (l.lightmapDir != null) lmBytes += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(l.lightmapDir);
            }
            tot.AppendLine("lightmaps " + lightmaps.Length + (lightmaps.Length > 0 && lightmaps[0].lightmapColor != null ? " of " + lightmaps[0].lightmapColor.width + " px" : "") + ", memory " + (lmBytes >> 20) + " MB");
            var ls = Lightmapping.lightingSettings;
            if (ls != null) tot.AppendLine("lighting: " + ls.lightmapper + ", " + ls.lightmapResolution + " texels/m, max size " + ls.lightmapMaxSize + ", padding " + ls.lightmapPadding + ", " + ls.directionalityMode + ", compression " + ls.lightmapCompression);
            // textures used by the scene's materials
            var texs = new Dictionary<Texture, long>();
            foreach (var m in mats)
            {
                var sh = m.shader; int n = ShaderUtil.GetPropertyCount(sh);
                for (int i = 0; i < n; i++)
                    if (ShaderUtil.GetPropertyType(sh, i) == ShaderUtil.ShaderPropertyType.TexEnv)
                    {
                        var t = m.GetTexture(ShaderUtil.GetPropertyName(sh, i));
                        if (t != null && !texs.ContainsKey(t)) texs[t] = UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t);
                    }
            }
            long texBytes = 0; foreach (var kv in texs) texBytes += kv.Value;
            tot.AppendLine("textures on materials " + texs.Count + ", memory " + (texBytes >> 20) + " MB");
            var tsb = new StringBuilder(); tsb.AppendLine("texture\tsize\tformat\tMB\tpath");
            foreach (var kv in texs.OrderByDescending(k => k.Value))
            {
                var t2 = kv.Key as Texture2D;
                tsb.AppendLine(kv.Key.name + "\t" + kv.Key.width + "x" + kv.Key.height + "\t" + (t2 != null ? t2.format.ToString() : kv.Key.GetType().Name) + "\t" + F(kv.Value / 1048576.0) + "\t" + AssetDatabase.GetAssetPath(kv.Key));
            }
            File.WriteAllText(Path.Combine(dir, "textures.tsv"), tsb.ToString());
            int lightsBaked = 0, lightsRt = 0;
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>(true)) { if (l.lightmapBakeType == LightmapBakeType.Baked) lightsBaked++; else lightsRt++; }
            int mcN = 0; long mcTris = 0; int bcN = 0;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Collider>(true))
            {
                var mc = c as MeshCollider;
                if (mc != null && mc.sharedMesh != null) { mcN++; for (int s = 0; s < mc.sharedMesh.subMeshCount; s++) mcTris += mc.sharedMesh.GetIndexCount(s) / 3; }
                else bcN++;
            }
            tot.AppendLine("lights baked " + lightsBaked + ", realtime or mixed " + lightsRt + "; reflection probes " + UnityEngine.Object.FindObjectsOfType<ReflectionProbe>(true).Length + "; LOD groups " + UnityEngine.Object.FindObjectsOfType<LODGroup>(true).Length);
            tot.AppendLine("mesh colliders " + mcN + " with " + mcTris + " triangles; other colliders " + bcN + "; audio sources " + UnityEngine.Object.FindObjectsOfType<AudioSource>(true).Length);
            tot.AppendLine("occlusion data " + (StaticOcclusionCulling.umbraDataSize / 1024) + " KB");
            tot.AppendLine("triangles per model:");
            foreach (var kv in perModelTris.OrderByDescending(k => k.Value).Take(60)) tot.AppendLine("  " + kv.Value + "\t" + kv.Key);
            // texture sizes the scene needs (read by DescentModelPostprocessor.OnPreprocessTexture)
            var sizes = new TextureSizes();
            long before = 0, after = 0;
            foreach (var kv in texNeed.OrderBy(k => k.Key))
            {
                var ti = AssetImporter.GetAtPath(kv.Key) as TextureImporter;
                if (ti == null) continue;
                ti.GetSourceTextureWidthAndHeight(out int sw, out int sh2);
                int src = Mathf.Max(sw, sh2);
                // the next power of two, letting a texture be up to a quarter short of the target
                // The need is a width in pixels, and the importer's cap limits the larger side: a 512 x 1024 map that needs
                // a width of 512 must get the cap 1024, or it would be imported at 256 x 512.
                double needLarger = kv.Value * src / Math.Max(1, sw);
                int want = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.CeilToInt((float)(needLarger / 1.25))), 128, 2048);
                if (want >= src) continue;
                sizes.sizes.Add(new TextureSize { path = kv.Key, max = want });
                before += (long)sw * sh2; after += (long)sw * sh2 * want / src * want / src;
            }
            File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), DescentModelPostprocessor.TextureSizesPath), JsonUtility.ToJson(sizes, true));
            tot.AppendLine("texture sizes: " + sizes.sizes.Count + " textures can be smaller (" + (before >> 20) + " -> " + (after >> 20) + " megapixels), table " + DescentModelPostprocessor.TextureSizesPath);
            File.WriteAllText(Path.Combine(dir, "totals.txt"), tot.ToString());
            return tot.ToString();
        }
    }
}
