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
    /// What the far copies (DescentFar) are made of: the still things of the world, gathered into clusters by place, and for
    /// every cell of the visibility map which clusters can be shown by their copy there.
    ///
    /// Why: on 2026-12-25 more than half of the draws of the main pass were things farther than 40 m. A house is 35 materials
    /// at any distance, and a draw costs about 2 microseconds. Without anything beyond 40 m a frame took 2 to 3.5 ms instead of 5.
    public class DescentFarPlan
    {
        public const float FROM = 45f;      // a cluster is shown by its copy in cells that lie farther than this from its box
        public const float TILE = 22f;      // small things are gathered in squares of this size
        static readonly string[] Skip = { "veg", "ground", "vista", "mound", "life", "birds", "flag" };

        public class Thing
        {
            public LODGroup lod;
            public string name, group; public MeshRenderer[] all;      // everything that is switched off when the copy shows
            public MeshRenderer[] src;                                 // the level of detail the copy is made from
            public Bounds box; public int slots, tris; public float area; public byte[] state;
            public void Take(MeshRenderer[] from)
            {
                src = from.Where(r => r.shadowCastingMode != ShadowCastingMode.ShadowsOnly && r.sharedMaterials.Any(Bakes)).ToArray(); slots = tris = 0; if (src.Length == 0) return; box = src[0].bounds;
                foreach (var r in src) { box.Encapsulate(r.bounds); var me = r.GetComponent<MeshFilter>().sharedMesh; var ms = r.sharedMaterials; for (int i = 0; i < me.subMeshCount && i < ms.Length; i++) if (Bakes(ms[i])) { slots++; tris += (int)me.GetIndexCount(i) / 3; } }
            }
        }

        /// from: the far copy stands for the cluster in cells farther than this; from2: beyond this distance a second, coarser one does (DescentFarSecond), 0 = there is none.
        public class Cluster
        {
            public string name; public List<Thing> things = new List<Thing>(); public Bounds box; public float from = FROM, from2; public int farCells, seenFar; public long saved;
            public float Area => things.Sum(t => t.area); public int Tris => things.Sum(t => t.tris); public int Slots => things.Sum(t => t.slots);
            /// Takes the levels of detail shown at this distance; what is too small to be drawn there keeps to itself.
            public void SetFrom(float d)
            {
                from = d; foreach (var t in things) if (t.lod != null) { int l = Level(t.lod, d); t.Take(l < 0 ? new MeshRenderer[0] : t.lod.GetLODs()[l].renderers.OfType<MeshRenderer>().Where(r => r != null).ToArray()); }
                things.RemoveAll(t => t.src.Length == 0); if (things.Count > 0) Fit();
            }
            public void Fit() { box = things[0].box; foreach (var t in things) box.Encapsulate(t.box); }
        }

        public DescentVisibilityZones zones; public DescentFarMap.BaseMap map; public int cells; public List<Cluster> clusters; public List<Thing> things; public Bounds[] cellBox;

        /// Colour, relief and gloss come from maps every one of these shaders names in the same way (DescentFar bakes them).
        public static bool Bakes(Material m)
        {
            if (m == null || m.renderQueue >= 2450) return false;
            switch (m.shader.name) { case "Standard": case "Descent/Cloth": return m.GetFloat("_Mode") == 0; case "Descent/StandardPlus": case "Descent/CarPaint": return true; default: return false; }
        }

        /// Clear film, marks on walls: they take the shade of the houses from the lightmap, which a joined mesh does not have. A film
        /// in the shade shone in its copy as if it stood in the sun. A house with a pane or two of that kind is copied all the same.
        static bool Alone(MeshRenderer r)
        {
            if (r.lightmapIndex < 0 || r.lightmapIndex > 65000) return false; var ms = r.sharedMaterials.Where(m => m != null).ToArray(); Func<Material, bool> blended = m => m.renderQueue > 2460;
            return ms.Length > 0 && (ms.All(blended) || ms.Any(blended) && r.bounds.size.magnitude < 8f);
        }

        public const string CHOICE = "_Descent/far_copies.txt";   // written by far_choose.cs
        /// chosen: only the clusters of the list, each with its own distance (or two of them: see from2).
        public static DescentFarPlan Make(bool chosen = false)
        {
            var p = new DescentFarPlan(); var root = GameObject.Find("/" + DescentSceneBuilder.RootName).transform;
            var map = DescentFarMap.Base(); var z = p.zones = map.zones; p.cells = z.cellPos.Length; p.map = map;
            p.cellBox = new Bounds[p.cells];
            for (int c = 0; c < p.cells; c++)
            {
                int ix = z.cellPos[c] % z.nx, iz = z.cellPos[c] / z.nx; var b = new Bounds(); float m = 0.5f;
                b.SetMinMax(new Vector3(z.x0 + ix * z.size - m, z.cellLow[c] + 0.5f, z.z0 + iz * z.size - m), new Vector3(z.x0 + (ix + 1) * z.size + m, z.cellTop[c], z.z0 + (iz + 1) * z.size + m)); p.cellBox[c] = b;
            }
            var always = Enumerable.Repeat((byte)2, p.cells).ToArray(); Func<Renderer, byte[]> stateOf = r => { int u; return map.unitOf.TryGetValue(r, out u) ? map.state[u] : always; };

            p.things = new List<Thing>(); var taken = new HashSet<Renderer>();
            Func<Transform, string> top = t => { while (t.parent != root) t = t.parent; return t.name; };
            Func<string, bool> skip = g => Skip.Any(s => g.ToLowerInvariant().StartsWith(s));
            Action<string, string, MeshRenderer[], MeshRenderer[], LODGroup> add = (name, group, all, src, lod) =>
            {
                var t = new Thing { name = name, group = group, all = all, lod = lod }; t.Take(src); if (t.src.Length == 0 || t.src.Any(r => Alone(r))) return;
                t.state = new byte[p.cells]; foreach (var r in all) { var s = stateOf(r); if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue; for (int c = 0; c < p.cells; c++) if (s[c] > t.state[c]) t.state[c] = s[c]; }
                p.things.Add(t);
            };
            foreach (var g in root.GetComponentsInChildren<LODGroup>(false))
            {
                var all = g.GetLODs().SelectMany(l => l.renderers).OfType<MeshRenderer>().Where(r => r != null).Distinct().ToArray(); foreach (var r in all) taken.Add(r);
                string gr = top(g.transform); if (all.Length == 0 || skip(gr) || skip(g.name)) continue;
                int lv = Level(g, FROM); if (lv < 0) continue;   // too small to be drawn at that distance anyway: it keeps its own level of detail
                add(g.name, gr, all, g.GetLODs()[lv].renderers.OfType<MeshRenderer>().Where(r => r != null && r.enabled).ToArray(), g);
            }
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(false)) if (r.enabled && taken.Add(r)) { string gr = top(r.transform); if (skip(gr) || skip(r.name)) continue; add(r.name, gr, new[] { r }, new[] { r }, null); }

            // --- clusters: every building group and the church; the rest joins the building it stands at, or a square of the ground
            p.clusters = new List<Cluster>(); Func<string, string> home = g => g.StartsWith("Monument_Church") ? "Church" : g.StartsWith("Bld_Stylobate") ? "Stylobate" : g.StartsWith("Bld_") ? g : null;
            foreach (var g in p.things.Where(t => home(t.group) != null).GroupBy(t => home(t.group))) { var c = new Cluster { name = g.Key, things = g.ToList() }; c.Fit(); p.clusters.Add(c); }
            var houses = p.clusters.ToArray(); var tiles = new Dictionary<string, Cluster>();
            foreach (var t in p.things.Where(t => home(t.group) == null).OrderByDescending(t => t.box.size.magnitude))
            {
                Cluster best = null; float grow = 3f; foreach (var h in houses) { var b = h.box; b.Encapsulate(t.box); float d = (b.size - h.box.size).magnitude; if (d < grow && h.box.size.magnitude < 60f) { grow = d; best = h; } }
                if (best == null) { string k = $"T{Mathf.FloorToInt(t.box.center.x / TILE)}_{Mathf.FloorToInt(t.box.center.z / TILE)}"; if (!tiles.TryGetValue(k, out best)) { tiles[k] = best = new Cluster { name = k }; p.clusters.Add(best); } }
                best.things.Add(t);
            }
            foreach (var c in p.clusters) c.Fit();
            if (chosen) { var from = new Dictionary<string, float[]>(); foreach (var l in File.ReadAllLines(CHOICE)) { var w = l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); if (w.Length < 2 || w.Length > 3 || l.StartsWith("#")) continue; var d = w.Skip(1).Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); if (d.Length > 1 && d[1] <= d[0]) throw new Exception(CHOICE + ": the second distance has to be the larger one: " + l); from[w[0]] = d; } p.clusters = p.clusters.Where(c => from.ContainsKey(c.name)).ToList(); foreach (var c in p.clusters) { var d = from[c.name]; c.SetFrom(d[0]); c.from2 = d.Length > 1 ? d[1] : 0; } p.clusters.RemoveAll(c => c.things.Count == 0); }
            foreach (var c in p.clusters) p.Count(c);
            return p;
        }

        /// The level of detail the camera shows at this distance at the client's lowest setting; -1 = it shows nothing.
        public static int Level(LODGroup g, float dist)
        {
            float s = Mathf.Max(Mathf.Abs(g.transform.lossyScale.x), Mathf.Abs(g.transform.lossyScale.y), Mathf.Abs(g.transform.lossyScale.z)), rel = g.size * s * 0.5f / (dist + g.size * s * 0.3f) / Mathf.Tan(30f * Mathf.Deg2Rad);
            var ls = g.GetLODs(); int k = 0; while (k < ls.Length && rel < ls[k].screenRelativeTransitionHeight) k++; return k < ls.Length ? k : -1;
        }

        public static float Gap(Bounds a, Bounds b)
        {
            Vector3 d = Vector3.Max(Vector3.zero, Vector3.Max(a.min - b.max, b.min - a.max)); return d.magnitude;
        }

        void Count(Cluster k)
        {
            k.farCells = k.seenFar = 0; k.saved = 0;
            for (int c = 0; c < cells; c++) { if (Gap(cellBox[c], k.box) < k.from) continue; k.farCells++; int s = 0; foreach (var t in k.things) if (t.state[c] == 2) s += t.slots; if (s > 0) k.seenFar++; k.saved += Mathf.Max(0, s - 1); }
        }

        public static float Area(MeshRenderer r)
        {
            var me = r.GetComponent<MeshFilter>().sharedMesh; var ms = r.sharedMaterials; var v = me.vertices; var m = r.localToWorldMatrix; for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]); double a = 0;
            for (int s = 0; s < me.subMeshCount && s < ms.Length; s++) if (Bakes(ms[s])) { var t = me.GetTriangles(s); for (int i = 0; i < t.Length; i += 3) a += Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]).magnitude * 0.5; }
            return (float)a;
        }

        public string Report(string path)
        {
            foreach (var t in things) t.area = t.src.Sum(Area);
            double all = 0; foreach (var t in things) for (int c = 0; c < cells; c++) if (t.state[c] == 2) all += t.slots;
            var sb = new StringBuilder("cluster\tthings\tslots\tktris\tarea m2\tbox\tcells far\tof them seen\tslots saved per cell\n");
            foreach (var k in clusters.OrderByDescending(k => k.saved)) sb.AppendLine($"{k.name}\t{k.things.Count}\t{k.Slots}\t{k.Tris / 1000}\t{k.Area:F0}\t{k.box.size.x:F0}x{k.box.size.y:F0}x{k.box.size.z:F0}\t{k.farCells}\t{k.seenFar}\t{(double)k.saved / cells:F1}");
            File.WriteAllText(path, sb.ToString());
            return $"{things.Count} things in {clusters.Count} clusters, {cells} cells; all round {all / cells:F0} draws seen per cell, {clusters.Sum(k => (double)k.saved) / cells:F0} of them saved";
        }
    }
}
