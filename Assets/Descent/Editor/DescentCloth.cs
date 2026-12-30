using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Fabric that moves in the wind (shader Descent/Cloth). _Descent/blender/assets/life_cloth/weights.py works out from the
    /// shape of the models how far each corner may move and writes _Descent/cloth/weights/<model>.bytes; here, at import, the
    /// corners are only looked up by their place and get the way into TEXCOORD3 and TEXCOORD4, told by their own tangent,
    /// bitangent and normal (static batching turns those, but no other channel). Neither the order nor the number of the
    /// vertices changes, except in the few coarse sheets with a split step (flags, long valances): their triangles are cut
    /// after the lightmap UVs were laid out, so every baked lightmap stays valid.
    public static class DescentCloth
    {
        public const string Dir = "_Descent/cloth/weights/", ShaderName = "Descent/Cloth";
        public const int Version = 2;                 // bump when the import changes: Reimport Stale Models takes the models again
        const string ModelsRoot = "Assets/Descent/Models/", InfoDir = "Library/DescentCloth/";
        const float Near = 0.0006f;                   // a corner is found when it lies this close (m)

        class Block { public string mat, alias; public float step; public Vector3[] pos, way; public float[] code; }
        class Part { public string mesh; public Block[] blocks; }
        class Data { public byte[] fbx; public Part[] parts; }

        static string FileFor(string assetPath)
        {
            if (!assetPath.StartsWith(ModelsRoot, StringComparison.Ordinal) || !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return null;
            string n = assetPath.Substring(ModelsRoot.Length, assetPath.Length - ModelsRoot.Length - 4).Replace("/", "__");
            return Path.Combine(Directory.GetCurrentDirectory(), Dir + n + ".bytes");
        }

        static string Text(BinaryReader r) => Encoding.ASCII.GetString(r.ReadBytes(r.ReadInt32()));
        static Vector3 V3(BinaryReader r) { float x = r.ReadSingle(), y = r.ReadSingle(), z = r.ReadSingle(); return new Vector3(x, y, z); }

        static Data Load(string assetPath)
        {
            string p = FileFor(assetPath);
            if (p == null || !File.Exists(p)) return null;
            using (var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(p))))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "DCW1") { Debug.LogError("[Descent] cloth: unknown format of " + p); return null; }
                var d = new Data { fbx = r.ReadBytes(16), parts = new Part[r.ReadInt32()] };
                for (int i = 0; i < d.parts.Length; i++)
                {
                    var q = new Part { mesh = Text(r) }; q.blocks = new Block[r.ReadInt32()]; d.parts[i] = q;
                    for (int k = 0; k < q.blocks.Length; k++)
                    {
                        var b = new Block { mat = Text(r), alias = Text(r), step = r.ReadSingle() }; q.blocks[k] = b;
                        int n = r.ReadInt32(); b.pos = new Vector3[n]; b.way = new Vector3[n]; b.code = new float[n];
                        for (int v = 0; v < n; v++) { b.pos[v] = V3(r); b.way[v] = V3(r); b.code[v] = r.ReadSingle(); }
                    }
                }
                return d;
            }
        }

        static string Hash(string file)
        {
            using (var md5 = MD5.Create()) return BitConverter.ToString(md5.ComputeHash(File.ReadAllBytes(file)));
        }

        /// Name of the library material a slot of this model takes instead of its own: a festoon moves, the black plastic
        /// it is made of is used all over the world and stays with the Standard shader. null = no change.
        public static string Alias(string assetPath, string material)
        {
            var d = Load(assetPath);
            if (d == null) return null;
            foreach (var q in d.parts) foreach (var b in q.blocks) if (b.mat == material && b.alias != b.mat) return b.alias;
            return null;
        }

        // ------------------------------------------------------------------ import

        /// Called by DescentLightmapUV.Process after the lightmap UVs, while the meshes can still be written.
        public static void Process(string assetPath, GameObject root)
        {
            Data d;
            try { d = Load(assetPath); } catch (Exception e) { Debug.LogError("[Descent] cloth: " + FileFor(assetPath) + ": " + e.Message); return; }
            string info = InfoPath(assetPath);
            if (d == null) { if (File.Exists(info)) File.Delete(info); return; }
            var log = new StringBuilder(); int missing = 0, all = 0;
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            foreach (var q in d.parts)
            {
                MeshFilter mf = null;
                foreach (var f in filters) if (f.name == q.mesh && f.sharedMesh != null && f.GetComponent<MeshRenderer>() != null) { mf = f; break; }
                if (mf == null) { log.Append(q.mesh + ": no such mesh; "); missing++; all++; continue; }
                try { Apply(q, mf, root.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix, log, ref missing, ref all); }
                catch (Exception e) { Debug.LogError("[Descent] cloth of " + assetPath + " / " + q.mesh + ": " + e); missing++; all++; }
            }
            bool old = BitConverter.ToString(d.fbx) != Hash(assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(info));
            File.WriteAllText(info, Version + "|" + Hash(FileFor(assetPath)) + "|" + all + "|" + missing + "|" + (old ? "old" : "ok") + "|" + log);
            if (missing > all / 100) Debug.LogError("[Descent] cloth of " + assetPath + ": " + missing + " of " + all + " corners not found" + (old ? ", the model is newer than the weights: run weights.py" : "") + ". " + log);
        }

        static string InfoPath(string assetPath) => Path.Combine(Directory.GetCurrentDirectory(), InfoDir + AssetDatabase.AssetPathToGUID(assetPath) + ".txt");

        static long Cell(int x, int y, int z) => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);

        static void Apply(Part q, MeshFilter mf, Matrix4x4 toRoot, StringBuilder log, ref int missing, ref int all)
        {
            var mesh = mf.sharedMesh; var mats = mf.GetComponent<MeshRenderer>().sharedMaterials;
            foreach (var b in q.blocks) if (b.step > 0f) for (int s = 0; s < mesh.subMeshCount; s++) if (Is(mats, s, b)) Split(mesh, s, toRoot, b.step);

            int nv = mesh.vertexCount; var pos = mesh.vertices; var nor = mesh.normals; var tan = mesh.tangents;
            if (nor.Length != nv) { log.Append(q.mesh + ": no normals; "); missing++; all++; return; }
            bool newTan = tan.Length != nv; if (newTan) { tan = new Vector4[nv]; for (int i = 0; i < nv; i++) tan[i] = AnyTangent(nor[i]); }
            var a = new Vector2[nv]; var c = new Vector2[nv]; var toNormal = toRoot.inverse.transpose; int moved = 0;
            foreach (var b in q.blocks)
            {
                const float Size = 0.002f; var cells = new Dictionary<long, List<int>>(b.pos.Length); var used = new bool[b.pos.Length];
                for (int i = 0; i < b.pos.Length; i++)
                {
                    long k = Cell(Mathf.FloorToInt(b.pos[i].x / Size), Mathf.FloorToInt(b.pos[i].y / Size), Mathf.FloorToInt(b.pos[i].z / Size));
                    if (!cells.TryGetValue(k, out var l)) cells[k] = l = new List<int>(2);
                    l.Add(i);
                }
                bool any = false;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    if (!Is(mats, s, b)) continue;
                    any = true;
                    foreach (int v in new HashSet<int>(mesh.GetIndices(s)))
                    {
                        Vector3 p = toRoot.MultiplyPoint3x4(pos[v]), way; float code;
                        int hit = Find(cells, b.pos, p, Size);
                        // front, back and hem of a sheet lie at one place and go the same way: any row will do, all count as found
                        if (hit >= 0) { way = b.way[hit]; code = b.code[hit]; MarkUsed(cells, b.pos, used, p, Size); }
                        else if (b.step > 0f && Between(b, p, out way, out code)) { }
                        else continue;                                     // hard goods in the same atlas
                        Vector3 n = toNormal.MultiplyVector(nor[v]).normalized, t = toRoot.MultiplyVector(new Vector3(tan[v].x, tan[v].y, tan[v].z)).normalized;
                        Vector3 bi = Vector3.Cross(n, t) * tan[v].w; float det = Vector3.Dot(t, Vector3.Cross(bi, n));
                        if (float.IsNaN(det) || Mathf.Abs(det) < 0.2f)
                        {
                            tan[v] = AnyTangent(nor[v]); newTan = true; t = toRoot.MultiplyVector(new Vector3(tan[v].x, tan[v].y, tan[v].z)).normalized;
                            bi = Vector3.Cross(n, t) * tan[v].w; det = Vector3.Dot(t, Vector3.Cross(bi, n));
                        }
                        a[v] = new Vector2(Vector3.Dot(way, Vector3.Cross(bi, n)), Vector3.Dot(way, Vector3.Cross(n, t))) / det;
                        c[v] = new Vector2(Vector3.Dot(way, Vector3.Cross(t, bi)) / det, -(code + 1f)); moved++;   // below -1 = moves: a mesh without this channel gets its first UV here from Unity, not zeros
                    }
                }
                all += b.pos.Length;
                if (!any) { missing += b.pos.Length; log.Append(q.mesh + ": no material " + b.mat + "; "); continue; }
                int lost = 0; for (int i = 0; i < used.Length; i++) if (!used[i]) lost++;
                if (b.step > 0f) { if (moved == 0) missing += b.pos.Length; }   // a cut sheet may have other corners than the tool's; the way between them is smooth
                else missing += lost;
                if (lost > 0) log.Append(q.mesh + " " + b.mat + ": " + lost + " of " + used.Length + (b.step > 0f ? " cut elsewhere; " : " not found; "));
            }
            if (newTan) mesh.tangents = tan;
            mesh.SetUVs(3, a); mesh.SetUVs(4, c);
            log.Append(q.mesh + ": " + moved + " of " + nv + " vertices move; ");
        }

        static bool Is(Material[] mats, int s, Block b) => s < mats.Length && mats[s] != null && (mats[s].name == b.mat || mats[s].name == b.alias);

        static int Find(Dictionary<long, List<int>> cells, Vector3[] rows, Vector3 p, float size)
        {
            int best = -1; float dist = Near * Near;
            int x0 = Mathf.FloorToInt((p.x - Near) / size), x1 = Mathf.FloorToInt((p.x + Near) / size), y0 = Mathf.FloorToInt((p.y - Near) / size), y1 = Mathf.FloorToInt((p.y + Near) / size), z0 = Mathf.FloorToInt((p.z - Near) / size), z1 = Mathf.FloorToInt((p.z + Near) / size);
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
            {
                if (!cells.TryGetValue(Cell(x, y, z), out var l)) continue;
                foreach (int i in l) { float q = (rows[i] - p).sqrMagnitude; if (q < dist) { dist = q; best = i; } }
            }
            return best;
        }

        static void MarkUsed(Dictionary<long, List<int>> cells, Vector3[] rows, bool[] used, Vector3 p, float size)
        {
            int x0 = Mathf.FloorToInt((p.x - Near) / size), x1 = Mathf.FloorToInt((p.x + Near) / size), y0 = Mathf.FloorToInt((p.y - Near) / size), y1 = Mathf.FloorToInt((p.y + Near) / size), z0 = Mathf.FloorToInt((p.z - Near) / size), z1 = Mathf.FloorToInt((p.z + Near) / size);
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                if (cells.TryGetValue(Cell(x, y, z), out var l)) foreach (int i in l) if ((rows[i] - p).sqrMagnitude < Near * Near) used[i] = true;
        }

        /// For a cut sheet: the way between the three nearest rows, none if they are more than 0.3 m away.
        static bool Between(Block b, Vector3 p, out Vector3 way, out float code)
        {
            int i0 = -1, i1 = -1, i2 = -1; float d0 = 0.09f, d1 = 0.09f, d2 = 0.09f;
            for (int i = 0; i < b.pos.Length; i++)
            {
                float q = (b.pos[i] - p).sqrMagnitude;
                if (q < d0) { d2 = d1; i2 = i1; d1 = d0; i1 = i0; d0 = q; i0 = i; }
                else if (q < d1) { d2 = d1; i2 = i1; d1 = q; i1 = i; }
                else if (q < d2) { d2 = q; i2 = i; }
            }
            way = Vector3.zero; code = 0f;
            if (i0 < 0) return false;
            float w0 = 1f / (d0 + 1e-6f), w1 = i1 >= 0 ? 1f / (d1 + 1e-6f) : 0f, w2 = i2 >= 0 ? 1f / (d2 + 1e-6f) : 0f;
            way = b.way[i0] * w0; if (i1 >= 0) way += b.way[i1] * w1; if (i2 >= 0) way += b.way[i2] * w2;
            way /= w0 + w1 + w2; code = b.code[i0];                        // the phase wraps round, so it is never mixed
            return true;
        }

        static Vector4 AnyTangent(Vector3 n)
        {
            var t = Vector3.Cross(Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right, n).normalized;
            return new Vector4(t.x, t.y, t.z, 1f);
        }

        // ------------------------------------------------------------------ cutting coarse sheets

        /// Cuts the longest edge in its middle until no edge of the submesh is longer than step (split() of weights.py).
        /// All channels are halved between the two ends, the lightmap UV too: it is flat over a triangle, so nothing shifts.
        static void Split(Mesh mesh, int sub, Matrix4x4 toRoot, float step)
        {
            int nv = mesh.vertexCount; var pos = new List<Vector3>(mesh.vertices); var nor = new List<Vector3>(mesh.normals); var tan = new List<Vector4>(mesh.tangents); var col = new List<Color32>(mesh.colors32);
            if (nor.Count != nv) return;
            var uv = new List<Vector4>[8]; var dim = new int[8];
            for (int k = 0; k < 8; k++)
            {
                var at = (VertexAttribute)((int)VertexAttribute.TexCoord0 + k); if (!mesh.HasVertexAttribute(at)) continue;
                var l = new List<Vector4>(); mesh.GetUVs(k, l); if (l.Count == nv) { uv[k] = l; dim[k] = mesh.GetVertexAttributeDimension(at); }
            }
            var w = new List<Vector3>(nv); foreach (var p in pos) w.Add(toRoot.MultiplyPoint3x4(p));
            var subs = new List<int[]>(); for (int s = 0; s < mesh.subMeshCount; s++) subs.Add(mesh.GetTriangles(s));
            var stack = new Stack<Vector3Int>(); var done = new List<int>(); var middle = new Dictionary<long, int>(); var t0 = subs[sub];
            for (int i = 0; i < t0.Length; i += 3) stack.Push(new Vector3Int(t0[i], t0[i + 1], t0[i + 2]));
            while (stack.Count > 0)
            {
                var t = stack.Pop(); float best = (w[t.y] - w[t.x]).magnitude; int e = 0;
                float e1 = (w[t.z] - w[t.y]).magnitude, e2 = (w[t.x] - w[t.z]).magnitude;
                if (e1 > best * 1.0001f) { best = e1; e = 1; }
                if (e2 > best * 1.0001f) { best = e2; e = 2; }
                if (best <= step || pos.Count > nv + 40000) { done.Add(t.x); done.Add(t.y); done.Add(t.z); continue; }
                int a = t[e], b = t[(e + 1) % 3], c = t[(e + 2) % 3]; long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (!middle.TryGetValue(key, out int m))
                {
                    m = pos.Count; middle[key] = m; pos.Add((pos[a] + pos[b]) * 0.5f); w.Add((w[a] + w[b]) * 0.5f); nor.Add((nor[a] + nor[b]).normalized);
                    if (tan.Count == m) { var x = ((Vector3)tan[a] + (Vector3)tan[b]).normalized; tan.Add(new Vector4(x.x, x.y, x.z, tan[a].w)); }
                    if (col.Count == m) col.Add(Color32.Lerp(col[a], col[b], 0.5f));
                    for (int k = 0; k < 8; k++) if (uv[k] != null) uv[k].Add((uv[k][a] + uv[k][b]) * 0.5f);
                }
                stack.Push(new Vector3Int(a, m, c)); stack.Push(new Vector3Int(m, b, c));
            }
            if (pos.Count == nv) return;
            subs[sub] = done.ToArray(); var bounds = mesh.bounds; string name = mesh.name;
            mesh.Clear(); mesh.name = name; mesh.indexFormat = pos.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(pos); mesh.SetNormals(nor); if (tan.Count == pos.Count) mesh.SetTangents(tan); if (col.Count == pos.Count) mesh.SetColors(col);
            for (int k = 0; k < 8; k++)
            {
                if (uv[k] == null) continue;
                if (dim[k] <= 2) { var l = new List<Vector2>(pos.Count); foreach (var q in uv[k]) l.Add(new Vector2(q.x, q.y)); mesh.SetUVs(k, l); }
                else if (dim[k] == 3) { var l = new List<Vector3>(pos.Count); foreach (var q in uv[k]) l.Add(new Vector3(q.x, q.y, q.z)); mesh.SetUVs(k, l); }
                else mesh.SetUVs(k, uv[k]);
            }
            mesh.subMeshCount = subs.Count; for (int s = 0; s < subs.Count; s++) mesh.SetTriangles(subs[s], s, false);
            mesh.bounds = bounds;
        }

        // ------------------------------------------------------------------ menu

        /// Imports again the models whose weights are newer than their last import (and those whose weights were deleted).
        [MenuItem("Descent/Cloth/Reimport Stale Models")]
        public static void EnsureAllMenu() => Debug.Log(EnsureAll());

        public static string EnsureAll()
        {
            int n = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets/Descent/Models" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid), file = FileFor(path), info = InfoPath(path); if (file == null) continue;
                bool want = File.Exists(file), have = File.Exists(info); if (!want && !have) continue;
                if (want && have) { var f = File.ReadAllText(info).Split('|'); if (f.Length > 1 && f[0] == Version.ToString() && f[1] == Hash(file)) continue; }
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); n++;
            }
            return "[Descent] cloth: " + n + " models imported again. " + Report();
        }

        [MenuItem("Descent/Cloth/Report")]
        public static void ReportMenu() => Debug.Log(Report());

        /// Corners found at import, and materials that should move but do not have the shader.
        public static string Report()
        {
            int models = 0, all = 0, missing = 0, old = 0; var bad = new StringBuilder(); var names = new HashSet<string>();
            string root = Path.Combine(Directory.GetCurrentDirectory(), Dir); if (!Directory.Exists(root)) return "[Descent] cloth: no weights";
            foreach (var file in Directory.GetFiles(root, "*.bytes"))
            {
                string path = ModelsRoot + Path.GetFileNameWithoutExtension(file).Replace("__", "/") + ".fbx", info = InfoPath(path); models++;
                var d = Load(path); if (d != null) foreach (var q in d.parts) foreach (var b in q.blocks) names.Add(b.alias);
                if (!File.Exists(info)) { bad.Append("\n  not imported: " + path); continue; }
                var f = File.ReadAllText(info).Split('|'); int a = int.Parse(f[2]), m = int.Parse(f[3]); all += a; missing += m; if (f[4] == "old") old++;
                if (m > 0) bad.Append("\n  " + path + ": " + m + " of " + a + " not found; " + f[5]);
            }
            foreach (var n in names)
            {
                var m = AssetDatabase.LoadAssetAtPath<Material>(DescentModelPostprocessor.MaterialsRoot + n + ".mat");
                if (m == null) bad.Append("\n  no material " + n); else if (m.shader == null || m.shader.name != ShaderName) bad.Append("\n  " + n + " has the shader " + (m.shader != null ? m.shader.name : "none") + ": field \"cloth\" in materials.d?");
            }
            // meshes without weights whose first UV could be taken for a mark
            var seen = new HashSet<Mesh>();
            foreach (var r in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
            {
                var mesh = r.TryGetComponent<MeshFilter>(out var f) ? f.sharedMesh : null; if (mesh == null || mesh.HasVertexAttribute(VertexAttribute.TexCoord4)) continue;
                var ms = r.sharedMaterials; Vector2[] uv = null; int low = 0;
                for (int k = 0; k < Mathf.Min(ms.Length, mesh.subMeshCount); k++)
                {
                    if (ms[k] == null || ms[k].shader == null || ms[k].shader.name != ShaderName) continue;
                    if (uv == null) { if (!seen.Add(mesh)) break; uv = mesh.uv; }
                    foreach (int i in mesh.GetIndices(k)) if (uv.Length > 0 && uv[i].y < -0.99f) low++;
                }
                if (low > 0) bad.Append("\n  " + mesh.name + " has no weights, but " + low + " corners of its fabric have a UV below -1 and would move");
            }
            return "[Descent] cloth: " + models + " models, " + names.Count + " materials, corners found " + (all - missing) + " of " + all + ", weights older than the model: " + old + bad;
        }
    }
}
