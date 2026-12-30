using System;
using System.Collections.Generic;
using UnityEngine;

namespace Descent.EditorTools
{
    /// How much of the sky each vertex of a tree sees through the leaves of its own crown, written into the
    /// vertex colour at import (shader Descent/Tree): A = from above, B = from below. The leaf cards of LOD0 are strewn into a grid of leaf area per volume; from each
    /// vertex rays go out to all sides, and what is left of the light is exp(-share * area crossed). All levels of a
    /// tree use the grid of LOD0, so the crown keeps its light and dark places when the level changes.
    public static class DescentCrownOpenness
    {
        public const float Cell = 0.35f, Coverage = 0.5f, Extinction = 0.5f;   // half of a card is leaf; a leaf of random turn hides half of its area
        const int Rays = 48;
        static Vector3[] dirs;

        /// Trees and bushes; grass and flowers keep the shader Descent/Foliage.
        public static bool IsTreeLeaf(string material) =>
            material.StartsWith("M_Trees_Leaf_", StringComparison.Ordinal);

        public static bool Wanted(string path)
        {
            string p = path.ToLowerInvariant();
            return p.Contains("/vegetation/trees_") || p.Contains("/hill/hill_trees");
        }

        static void Directions()
        {
            if (dirs != null) return;
            var d = new List<Vector3>();
            for (int i = 0; i < Rays; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / Rays, r = Mathf.Sqrt(1f - y * y), a = i * 2.399963f;
                d.Add(new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a)));
            }
            dirs = d.ToArray();
        }

        public static string Process(GameObject root)
        {
            Directions();
            var parts = new List<(Mesh mesh, Matrix4x4 m, bool[] leaf, int lod)>();
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var r = mf.GetComponent<MeshRenderer>(); if (r == null || mf.sharedMesh == null) continue;
                var mats = r.sharedMaterials; var leaf = new bool[mf.sharedMesh.subMeshCount]; bool any = false;
                for (int i = 0; i < leaf.Length; i++) { leaf[i] = i < mats.Length && mats[i] != null && IsTreeLeaf(mats[i].name); any |= leaf[i]; }
                int k = mf.name.LastIndexOf("_LOD", StringComparison.Ordinal), lod = k >= 0 && k + 4 < mf.name.Length ? mf.name[k + 4] - '0' : 0;
                parts.Add((mf.sharedMesh, root.transform.worldToLocalMatrix * mf.transform.localToWorldMatrix, leaf, any ? lod : -1));
            }
            int first = 99; foreach (var p in parts) if (p.lod >= 0) first = Mathf.Min(first, p.lod);
            if (first == 99) return null;

            var pts = new List<Vector4>(); Vector3 lo = Vector3.one * 1e9f, hi = -lo;
            foreach (var p in parts)
            {
                if (p.lod != first) continue;
                var v = p.mesh.vertices;
                for (int i = 0; i < v.Length; i++) v[i] = p.m.MultiplyPoint3x4(v[i]);
                for (int s = 0; s < p.leaf.Length; s++)
                {
                    if (!p.leaf[s]) continue;
                    var t = p.mesh.GetTriangles(s);
                    for (int i = 0; i < t.Length; i += 3)
                    {
                        Vector3 a = v[t[i]], b = v[t[i + 1]], c = v[t[i + 2]];
                        float area = Vector3.Cross(b - a, c - a).magnitude * 0.5f; int n = Mathf.Clamp(Mathf.CeilToInt(area / 0.02f), 1, 200);
                        for (int q = 0; q < n; q++)
                        {
                            float e = Frac(0.5f + q * 0.7548777f), f = Frac(0.5f + q * 0.5698403f); if (e + f > 1f) { e = 1f - e; f = 1f - f; }
                            Vector3 x = a + (b - a) * e + (c - a) * f; pts.Add(new Vector4(x.x, x.y, x.z, area * Coverage / n));
                            lo = Vector3.Min(lo, x); hi = Vector3.Max(hi, x);
                        }
                    }
                }
            }
            lo -= Vector3.one * Cell; hi += Vector3.one * Cell;
            int nx = Mathf.CeilToInt((hi.x - lo.x) / Cell) + 1, ny = Mathf.CeilToInt((hi.y - lo.y) / Cell) + 1, nz = Mathf.CeilToInt((hi.z - lo.z) / Cell) + 1;
            var g = new float[nx * ny * nz]; float inv = 1f / (Cell * Cell * Cell);
            foreach (var x in pts)
            {
                float fx = (x.x - lo.x) / Cell - 0.5f, fy = (x.y - lo.y) / Cell - 0.5f, fz = (x.z - lo.z) / Cell - 0.5f;
                int ix = Mathf.FloorToInt(fx), iy = Mathf.FloorToInt(fy), iz = Mathf.FloorToInt(fz); fx -= ix; fy -= iy; fz -= iz;
                for (int k = 0; k < 8; k++)
                {
                    int jx = ix + (k & 1), jy = iy + (k >> 1 & 1), jz = iz + (k >> 2); if (jx < 0 || jy < 0 || jz < 0 || jx >= nx || jy >= ny || jz >= nz) continue;
                    g[(jz * ny + jy) * nx + jx] += x.w * inv * ((k & 1) == 1 ? fx : 1 - fx) * ((k >> 1 & 1) == 1 ? fy : 1 - fy) * ((k >> 2) == 1 ? fz : 1 - fz);
                }
            }

            double sum = 0; long count = 0; float low = 1f;
            foreach (var p in parts)
            {
                var v = p.mesh.vertices; var col = p.mesh.colors32;
                if (col.Length != v.Length) { col = new Color32[v.Length]; for (int i = 0; i < col.Length; i++) col[i] = new Color32(0, 0, 0, 255); }
                System.Threading.Tasks.Parallel.For(0, v.Length, i =>
                {
                    Vector3 x = p.m.MultiplyPoint3x4(v[i]); float above = 0f, below = 0f, wa = 0f, wb = 0f;
                    for (int d = 0; d < dirs.Length; d++)
                    {
                        float depth = 0f; Vector3 q = x + dirs[d] * (Cell * 0.8f), step = dirs[d] * Cell;
                        for (int k = 0; k < 60 && depth < 12f; k++, q += step)
                        {
                            int jx = (int)((q.x - lo.x) / Cell), jy = (int)((q.y - lo.y) / Cell), jz = (int)((q.z - lo.z) / Cell);
                            if (q.x < lo.x || q.y < lo.y || q.z < lo.z || jx >= nx || jy >= ny || jz >= nz) { if (k > 3) break; continue; }
                            depth += g[(jz * ny + jy) * nx + jx] * Cell;
                        }
                        float see = Mathf.Exp(-Extinction * depth), w = 0.35f + 0.65f * Mathf.Abs(dirs[d].y);
                        if (dirs[d].y > 0f) { above += w * see; wa += w; } else { below += w * see; wb += w; }
                    }
                    col[i].a = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * above / wa), 1, 255);
                    col[i].b = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * below / wb), 1, 255);
                });
                p.mesh.colors32 = col;
                if (p.lod == first) foreach (var c in col) { sum += c.a / 255.0; count++; low = Mathf.Min(low, c.a / 255f); }
            }
            return $"{root.name}: leaf area {Sum(pts):F0} m2, grid {nx}x{ny}x{nz}, openness mean {sum / Math.Max(1, count):F2}, least {low:F2}";
        }

        static float Frac(float x) => x - Mathf.Floor(x);
        static float Sum(List<Vector4> p) { float s = 0; foreach (var x in p) s += x.w; return s; }
    }
}
