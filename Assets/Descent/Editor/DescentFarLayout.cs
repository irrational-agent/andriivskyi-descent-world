using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Lays the pieces of an unwrapped mesh out in a picture. Unity's own layout left 40 to 80 % of the picture empty for houses.
    /// Every piece is brought to the scale of the world, turned so that its box is smallest, and set by a skyline.
    public static class DescentFarLayout
    {
        const int GAP = 2;   // empty texels between two pieces

        class Piece { public List<int> tri = new List<int>(); public Vector2 dir = Vector2.right, min; public float w, h; public int pw, ph, x, y, group; public bool turned; }

        /// uv: corners of the triangles as the unwrapper gives them; result: the same in the new picture, 0 to 1.
        /// group: a number for each triangle; pieces of one group lie together.
        /// texel: wanted size in metres, made larger if the picture would exceed `limit`.
        public static Vector2[] Pack(Vector2[] uv, int[] show, List<Vector3> v, List<int> tri, int[] group, ref float texel, int limit, out int width, out int height, out int pieces, out float full)
        {
            int n = show.Length; var parent = Enumerable.Range(0, n).ToArray(); Func<int, int> find = null; find = i => { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; };
            var first = new Dictionary<long, int>();   // corner of the layout + vertex -> triangle: triangles that share a corner are one piece
            for (int i = 0; i < n; i++) for (int j = 0; j < 3; j++) { var q = uv[3 * i + j]; long key = ((long)Mathf.RoundToInt(q.x * 4194304f) << 24 | (uint)Mathf.RoundToInt(q.y * 4194304f) & 0xFFFFFF) * 31 + 0; int o; if (first.TryGetValue(key, out o)) parent[find(i)] = find(o); else first[key] = i; }
            var byRoot = new Dictionary<int, Piece>(); for (int i = 0; i < n; i++) { Piece p; int r = find(i); if (!byRoot.TryGetValue(r, out p)) byRoot[r] = p = new Piece(); p.tri.Add(i); }
            var res = new Vector2[uv.Length]; double sum = 0; var all = new List<Piece>(); float t0 = texel;
            foreach (var p in byRoot.Values)
            {
                // to the scale of the world
                double world = 0, flat = 0; foreach (int i in p.tri) { int a = tri[3 * show[i]], b = tri[3 * show[i] + 1], c = tri[3 * show[i] + 2]; world += Vector3.Cross(v[b] - v[a], v[c] - v[a]).magnitude * 0.5; Vector2 d = uv[3 * i + 1] - uv[3 * i], e = uv[3 * i + 2] - uv[3 * i]; flat += Math.Abs(d.x * e.y - d.y * e.x) * 0.5; }
                float k = flat > 1e-14 ? Mathf.Sqrt((float)(world / flat)) : 0; sum += world; foreach (int i in p.tri) for (int j = 0; j < 3; j++) res[3 * i + j] = uv[3 * i + j] * k;
                Fit(p, res); var todo = new Stack<Piece>(); todo.Push(p);
                while (todo.Count > 0)
                {
                    // A cornice that runs round a house is a ring with nothing in it: pieces are cut as long as that makes their boxes smaller.
                    var q = todo.Pop(); Piece a1 = null, a2 = null; double best = Cost(q, t0) * 0.88; if (q.tri.Count > 1 && q.w > 6f * t0)
                        for (int axis = 0; axis < 2; axis++) foreach (float cut in new[] { 0.5f, 0.25f, 0.75f, 0.08f, 0.92f })
                        {
                            float at = axis == 0 ? q.min.x + cut * (q.turned ? q.h : q.w) : q.min.y + cut * (q.turned ? q.w : q.h); Piece l = new Piece(), r = new Piece();
                            foreach (int i in q.tri) { var c = Turn((res[3 * i] + res[3 * i + 1] + res[3 * i + 2]) / 3f, q.dir); (c[axis] < at ? l : r).tri.Add(i); } if (l.tri.Count == 0 || r.tri.Count == 0) continue;
                            Fit(l, res); Fit(r, res); double cost = Cost(l, t0) + Cost(r, t0); if (cost < best) { best = cost; a1 = l; a2 = r; }
                        }
                    if (a1 == null) all.Add(q); else { todo.Push(a1); todo.Push(a2); }
                }
            }
            foreach (var p in all) foreach (int i in p.tri) for (int j = 0; j < 3; j++) { var q = Turn(res[3 * i + j], p.dir) - p.min; res[3 * i + j] = p.turned ? new Vector2(q.y, q.x) : q; }
            foreach (var p in all) p.group = group[p.tri[0]]; pieces = all.Count; double boxes = all.Sum(p => Cost(p, t0));
            // Unity compresses pictures with mips only if both sides are powers of two; the texel then takes up the slack.
            int bits = Mathf.Max(12, Mathf.CeilToInt(Mathf.Log((float)(boxes * 1.04 / 1.3), 2f))); while (true) { width = 1 << (bits + 1) / 2; height = 1 << bits / 2; if (width <= limit) break; bits--; }
            float t = texel * Mathf.Sqrt((float)(boxes / width / height)) * 0.9f; while (!Place(all, width, height, t)) t *= 1.025f;
            texel = t; foreach (var p in all) { float ox = p.x + 0.5f, oy = p.y + 0.5f; foreach (int i in p.tri) for (int j = 0; j < 3; j++) { var q = res[3 * i + j] / t; res[3 * i + j] = new Vector2((q.x + ox) / width, (q.y + oy) / height); } }
            full = (float)(sum / (t * t) / width / height); return res;
        }
        static Vector2 Turn(Vector2 q, Vector2 d) => new Vector2(q.x * d.x + q.y * d.y, -q.x * d.y + q.y * d.x);

        static double Cost(Piece p, float t) => (p.w / t + 1.5 + GAP) * (p.h / t + 1.5 + GAP);   // texels

        /// The turn with the smallest box: the directions of the longest edges are tried.
        static void Fit(Piece p, Vector2[] c)
        {
            var edges = new Dictionary<int, float>(); foreach (int i in p.tri) for (int j = 0; j < 3; j++) { var d = c[3 * i + (j + 1) % 3] - c[3 * i + j]; float l = d.magnitude; if (l < 1e-6f) continue; int deg = Mathf.RoundToInt(Mathf.Repeat(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, 90f) * 2f) % 180; float o; edges.TryGetValue(deg, out o); edges[deg] = o + l; }
            float best = float.MaxValue; foreach (int deg in edges.OrderByDescending(x => x.Value).Take(4).Select(x => x.Key).DefaultIfEmpty(0))
            {
                float r = deg * 0.5f * Mathf.Deg2Rad; var dir = new Vector2(Mathf.Cos(r), Mathf.Sin(r)); Vector2 lo = Vector2.one * float.MaxValue, hi = Vector2.one * float.MinValue;
                foreach (int i in p.tri) for (int j = 0; j < 3; j++) { var q = Turn(c[3 * i + j], dir); lo = Vector2.Min(lo, q); hi = Vector2.Max(hi, q); }
                float a = (hi.x - lo.x + 0.05f) * (hi.y - lo.y + 0.05f); if (a < best) { best = a; p.dir = dir; p.min = lo; p.w = hi.x - lo.x; p.h = hi.y - lo.y; }
            }
            p.turned = p.h > p.w; if (p.turned) { float x = p.w; p.w = p.h; p.h = x; }
        }

        static bool Place(List<Piece> all, int side, int high, float t)
        {
            foreach (var p in all) { p.pw = Mathf.CeilToInt(p.w / t) + 1 + GAP; p.ph = Mathf.CeilToInt(p.h / t) + 1 + GAP; if (p.pw > side || p.ph > high) return false; }
            all.Sort((a, b) => a.group != b.group ? a.group.CompareTo(b.group) : b.ph != a.ph ? b.ph.CompareTo(a.ph) : b.pw.CompareTo(a.pw)); var sky = new List<Vector3Int> { new Vector3Int(0, 0, side) };   // x, height, width
            foreach (var p in all)
            {
                int best = -1, by = int.MaxValue, waste = int.MaxValue;
                for (int i = 0; i < sky.Count; i++)
                {
                    if (sky[i].x + p.pw > side) break; int y = 0, left = p.pw, j = i, w = 0; while (left > 0) { y = Mathf.Max(y, sky[j].y); left -= sky[j].z; j++; if (y > by) break; } if (y > by || y + p.ph > high) continue;
                    left = p.pw; for (j = i; left > 0 && j < sky.Count; j++) { w += (y - sky[j].y) * Mathf.Min(left, sky[j].z); left -= sky[j].z; }
                    if (y < by || y == by && w < waste) { by = y; best = i; waste = w; }
                }
                if (best < 0) return false; p.x = sky[best].x; p.y = by; int end = p.x + p.pw, k = best; sky.Insert(best, new Vector3Int(p.x, by + p.ph, p.pw)); k++;
                while (k < sky.Count && sky[k].x < end) { int over = end - sky[k].x; if (over >= sky[k].z) sky.RemoveAt(k); else { sky[k] = new Vector3Int(end, sky[k].y, sky[k].z - over); break; } }
                for (int i = Mathf.Max(0, best - 1); i < Mathf.Min(sky.Count - 1, best + 2);) if (sky[i].y == sky[i + 1].y) { sky[i] = new Vector3Int(sky[i].x, sky[i].y, sky[i].z + sky[i + 1].z); sky.RemoveAt(i + 1); } else i++;
            }
            return true;
        }
    }
}
