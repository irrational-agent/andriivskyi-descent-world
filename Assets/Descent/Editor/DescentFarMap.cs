using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Puts the far copies (DescentFar) into the visibility map: in the cells far enough from a cluster its things are off and its
    /// copy takes the highest state any of them had. The map as the visibility bake wrote it is kept in BASE, so this can be
    /// repeated. Start runs everything over many frames (far.sh): bakes the copies that are missing or out of date, then the map.
    /// A cluster with a second distance has two copies: the first one shows in the cells up to it, the coarser one (DescentFarSecond) beyond.
    public static class DescentFarMap
    {
        const string BASE = "_Descent/review/visibility_base.bin", LOG = "_Descent/review/far_log.txt", STAMPS = "_Descent/review/far_stamps.txt";

        public class BaseMap { public DescentVisibilityZones zones; public Renderer[] rends; public Dictionary<Renderer, int> unitOf = new Dictionary<Renderer, int>(); public byte[][] state; public byte[] casts; }

        static Renderer[] InOrder() => GameObject.Find("/" + DescentSceneBuilder.RootName).GetComponentsInChildren<Renderer>(false).Where(r => r is MeshRenderer && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly).ToArray();

        /// The states before any copy was put in.
        public static BaseMap Base()
        {
            var go = GameObject.Find("/" + DescentVisibilityBake.ObjectName); var z = go == null ? null : go.GetComponent<DescentVisibilityZones>(); if (z == null || z.map == null) throw new Exception("no visibility map");
            var order = InOrder(); var m = new BaseMap { zones = z }; int cells = z.cellPos.Length;
            if (z.farFrom <= 0 || z.farFrom >= z.unitCasts.Length)
            {
                // fresh from the visibility bake: keep it
                var at = new Dictionary<Renderer, int>(); for (int i = 0; i < order.Length; i++) at[order[i]] = i; var bytes = z.map.bytes;
                using (var w = new BinaryWriter(File.Create(BASE))) { w.Write(order.Length); w.Write(cells); w.Write(z.rowBytes); w.Write(z.unitCasts.Length); w.Write(z.unitCasts); foreach (int s in z.unitStart) w.Write(s); foreach (var r in z.rends) w.Write(at[r]); w.Write(bytes, 0, z.statesLength); }
            }
            using (var r = new BinaryReader(File.OpenRead(BASE)))
            {
                if (r.ReadInt32() != order.Length || r.ReadInt32() != cells) throw new Exception("visibility_base.bin belongs to another scene: run visibility.sh");
                int row = r.ReadInt32(), M = r.ReadInt32(); m.casts = r.ReadBytes(M); var start = new int[M + 1]; for (int i = 0; i <= M; i++) start[i] = r.ReadInt32(); m.rends = new Renderer[start[M]]; for (int i = 0; i < start[M]; i++) m.rends[i] = order[r.ReadInt32()];
                var packed = r.ReadBytes(cells * row); m.state = new byte[M][]; for (int u = 0; u < M; u++) { var s = m.state[u] = new byte[cells]; for (int c = 0; c < cells; c++) s[c] = (byte)((packed[c * row + (u >> 2)] >> ((u & 3) * 2)) & 3); for (int i = start[u]; i < start[u + 1]; i++) m.unitOf[m.rends[i]] = u; }
            }
            return m;
        }

        /// The map with the copies, or (copies = false) the map as it was baked.
        public static string Apply(DescentFarPlan p, bool copies = true)
        {
            var b = p.map; var z = p.zones; int C = p.cells; var state = new Dictionary<Renderer, byte[]>(); foreach (var kv in b.unitOf) state[kv.Key] = b.state[kv.Value]; var far = new HashSet<Renderer>(); var top = GameObject.Find("/" + DescentFar.RootName); var none = new List<string>(); long before = 0, after = 0;
            if (copies) foreach (var k in p.clusters)
            {
                var t = top == null ? null : top.transform.Find(k.name); if (t == null) { none.Add(k.name); continue; }
                var use = new bool[C]; for (int c = 0; c < C; c++) use[c] = DescentFarPlan.Gap(p.cellBox[c], k.box) >= k.from; var mine = new byte[C];
                foreach (var th in k.things)
                {
                    for (int c = 0; c < C; c++) if (use[c]) { if (th.state[c] > mine[c]) mine[c] = th.state[c]; if (th.state[c] == 2) before += th.slots; }
                    foreach (var r in th.all) { if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly) continue; byte[] s; s = state.TryGetValue(r, out s) ? (byte[])s.Clone() : Enumerable.Repeat((byte)2, C).ToArray(); for (int c = 0; c < C; c++) if (use[c]) s[c] = 0; state[r] = s; }
                }
                // which of the two copies: nobody ever sees both, what they have in common (rest0 ...) is in both lists
                var second = t.Find(DescentFarSecond.Child); if (k.from2 > 0 && second == null) none.Add(k.name + " (second)"); var near = mine; var beyond = new byte[C];
                if (k.from2 > 0 && second != null) { near = (byte[])mine.Clone(); for (int c = 0; c < C; c++) if (DescentFarPlan.Gap(p.cellBox[c], k.box) >= k.from2) { beyond[c] = mine[c]; near[c] = 0; } }
                foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true)) { far.Add(r); state[r] = r.name == DescentFarSecond.Child ? beyond : r.name == "copy" ? near : mine; } for (int c = 0; c < C; c++) if (mine[c] == 2) after++;
            }
            // the shadow tiles: on wherever one of their things is on or in the shadow map; the things and their copies throw nothing then
            HashSet<Renderer> silent; var tiles = DescentShadowTiles.Tiles(out silent); if (tiles.Count > 0) foreach (var r in far) silent.Add(r);
            foreach (var t in tiles) { var s = new byte[C]; foreach (var u in t.Value.Select(r => { int i; return b.unitOf.TryGetValue(r, out i) ? i : -1; }).Distinct()) for (int c = 0; c < C; c++) if (u < 0 || b.state[u][c] > 0) s[c] = 2; var box = Placed(t.Key); for (int c = 0; c < C; c++) if (s[c] > 0 && DescentFarPlan.Gap(p.cellBox[c], box) > 152f) s[c] = 0; state[t.Key] = s; }
            // levels of detail that never show leave the map; DescentFrame takes them out of the world
            string lean; foreach (var r in DescentLean.Mark(p, state, silent, out lean)) state.Remove(r);
            // renderers with the same states are one unit; the copies come last
            var sets = new Dictionary<string, List<Renderer>>(); var key = new char[C];
            foreach (var kv in state) { bool isFar = far.Contains(kv.Key), tiled = silent.Contains(kv.Key), off = tiled || kv.Key.shadowCastingMode == ShadowCastingMode.Off; for (int c = 0; c < C; c++) key[c] = (char)('0' + (off && kv.Value[c] == 1 ? 0 : kv.Value[c])); string k = (isFar ? "1" : "0") + (tiled || tiles.ContainsKey(kv.Key) ? 0 : (int)kv.Key.shadowCastingMode) + new string(key); List<Renderer> l; if (!sets.TryGetValue(k, out l)) sets[k] = l = new List<Renderer>(); l.Add(kv.Key); }
            var units = sets.OrderBy(u => u.Key[0]).ToList(); int M = units.Count, row = (M + 3) / 4; var rends = new List<Renderer>(); var start = new List<int>(); var mode = new byte[M]; var packed = new byte[C * row];
            for (int m = 0; m < M; m++) { start.Add(rends.Count); rends.AddRange(units[m].Value); mode[m] = (byte)(units[m].Key[1] - '0'); for (int c = 0; c < C; c++) packed[c * row + (m >> 2)] |= (byte)((units[m].Key[c + 2] - '0') << ((m & 3) * 2)); }
            start.Add(rends.Count); var at = new Dictionary<int, int>(); for (int c = 0; c < C; c++) at[z.cellPos[c]] = c; var ds = new List<int>(); var diffs = new List<int>(); int[] dir = { 1, -1, z.nx, -z.nx }; long steps = 0; int worst = 0;
            for (int c = 0; c < C; c++) foreach (int o in dir)
            {
                ds.Add(diffs.Count); int k; if (!at.TryGetValue(z.cellPos[c] + o, out k)) continue; steps++; int n0 = diffs.Count;
                for (int pass = 0; pass < 2; pass++) for (int q = 0; q < row; q++) { byte x = packed[c * row + q], y = packed[k * row + q]; if (x == y) continue; for (int i = 0; i < 4; i++) { int a = (x >> (2 * i)) & 3, e = (y >> (2 * i)) & 3; if (a != e && (e > a) == (pass == 0)) diffs.Add((q * 4 + i) * 4 + e); } }
                worst = Mathf.Max(worst, diffs.Count - n0);
            }
            ds.Add(diffs.Count); var file = new byte[packed.Length + diffs.Count * 4]; Buffer.BlockCopy(packed, 0, file, 0, packed.Length); Buffer.BlockCopy(diffs.ToArray(), 0, file, packed.Length, diffs.Count * 4);
            DescentUtil.WriteBytes(DescentVisibilityBake.MapPath, file); AssetDatabase.ImportAsset(DescentVisibilityBake.MapPath, ImportAssetOptions.ForceUpdate); z.map = AssetDatabase.LoadAssetAtPath<TextAsset>(DescentVisibilityBake.MapPath);
            z.perFrame = 120; z.rends = rends.ToArray(); z.unitStart = start.ToArray(); z.unitCasts = mode; z.rowBytes = row; z.statesLength = packed.Length; z.diffStart = ds.ToArray(); z.farFrom = units.Count(u => u.Key[0] == '0');
            UdonSharpEditorUtility.CopyProxyToUdon(z); EditorUtility.SetDirty(z); var ub = UdonSharpEditorUtility.GetBackingUdonBehaviour(z); if (ub != null) EditorUtility.SetDirty(ub); EditorSceneManager.MarkSceneDirty(z.gameObject.scene);
            return $"{M} units ({M - z.farFrom} of copies), {rends.Count} renderers; in a cell {before / C} draws of far things become {after / (double)C:F0} copies; a step changes {diffs.Count / Math.Max(1.0, steps):F0} units, at most {worst}; data {file.Length / 1024} KB; {lean}" + (none.Count > 0 ? "; NO COPY: " + string.Join(", ", none) : "");
        }

        /// The box of a renderer that is switched off (Renderer.bounds may be stale then).
        static Bounds Placed(Renderer r) { var b = r.GetComponent<MeshFilter>().sharedMesh.bounds; var m = r.localToWorldMatrix; var res = new Bounds(m.MultiplyPoint3x4(b.center), Vector3.zero); for (int i = 0; i < 8; i++) res.Encapsulate(m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)))); return res; }

        // ------------------------------------------------------------------ all copies, one cluster per frame
        static DescentFarPlan plan; static int at; static Dictionary<string, string> stamps; static int made, made2; static bool firstDone; static double t0;   // firstDone: the first copy of the cluster at hand is made, its second one is next
        public static bool Busy;

        /// What a copy was made from: the things, their places, materials (with textures) and light.
        static string Stamp(DescentFarPlan.Cluster k)
        {
            var h = new Hash128(); h.Append(k.from); h.Append(File.GetLastWriteTimeUtc(AssetDatabase.GetAssetPath(Lightmapping.lightingDataAsset)).Ticks.ToString()); foreach (var f in new[] { "DescentFar.cs", "DescentFarLayout.cs" }) h.Append(File.ReadAllText("Assets/Descent/Editor/" + f)); h.Append(File.ReadAllText("Assets/Descent/Shaders/DescentFarBake.shader"));
            foreach (var r in k.things.SelectMany(t => t.src)) { h.Append(r.name); var m = r.localToWorldMatrix; h.Append(ref m); var me = r.GetComponent<MeshFilter>().sharedMesh; h.Append(me.name + me.vertexCount); var so = r.lightmapScaleOffset; h.Append(r.lightmapIndex); h.Append(ref so); foreach (var x in r.sharedMaterials) if (x != null) h.Append(AssetDatabase.GetAssetDependencyHash(AssetDatabase.GetAssetPath(x)).ToString()); }
            return h.ToString();
        }

        [MenuItem("Descent/Bake/4. Far Copies And Shadow Tiles")]
        static void Menu() => Debug.Log("[Descent] far copies: " + Start());

        public static string Start()
        {
            if (Busy) return "busy"; if (EditorApplication.isPlayingOrWillChangePlaymode) return "play mode"; string prog = DescentVisibilityBake.EnsureProgram(); if (prog.StartsWith("ERROR")) return prog; File.WriteAllText(LOG, ""); try { plan = DescentFarPlan.Make(true); } catch (Exception e) { Log("FAILED: " + e); return "FAILED: " + e.Message; } at = made = made2 = 0; firstDone = false; t0 = EditorApplication.timeSinceStartup;
            stamps = File.Exists(STAMPS) ? File.ReadAllLines(STAMPS).Select(l => l.Split(' ')).Where(w => w.Length == 2).ToDictionary(w => w[0], w => w[1]) : new Dictionary<string, string>(); Busy = true; DescentUtil.HoldImports(true); EditorApplication.update += Step; return plan.clusters.Count + " clusters";
        }

        static void Log(string m) { File.AppendAllText(LOG, DateTime.Now.ToString("HH:mm:ss ") + m + "\n"); if (m.StartsWith("FAILED")) Debug.LogError("[Descent] far copies: " + m); else Debug.Log("[Descent] far copies: " + m); }

        static void Step()
        {
            try
            {
                var top = GameObject.Find("/" + DescentFar.RootName);
                while (at < plan.clusters.Count)
                {
                    var k = plan.clusters[at]; string s = Stamp(k), had, r; var t = top == null ? null : top.transform.Find(k.name);
                    if (!firstDone && !(t != null && stamps.TryGetValue(k.name, out had) && had == s)) { r = DescentFar.Bake(plan, k); if (r.Contains("FAILED")) throw new Exception(r); stamps[k.name] = s; made++; Log($"{at + 1}/{plan.clusters.Count} {r}"); firstDone = true; return; }
                    firstDone = false; at++; string n2 = k.name + DescentFarSecond.Suffix; if (k.from2 <= 0) { DescentFarSecond.Remove(t); continue; }
                    string s2 = DescentFarSecond.Stamp(k, s); if (t != null && t.Find(DescentFarSecond.Child) != null && stamps.TryGetValue(n2, out had) && had == s2) continue;
                    r = DescentFarSecond.Bake(plan, k); if (r.Contains("FAILED")) throw new Exception(r); stamps[n2] = s2; made2++; Log($"{at}/{plan.clusters.Count} {r}"); return;
                }
                EditorApplication.update -= Step; var keep = new HashSet<string>(plan.clusters.Select(k => k.name)); var twice = plan.clusters.Where(k => k.from2 > 0).Select(k => k.name + DescentFarSecond.Suffix).ToArray(); if (top != null) foreach (var t in top.transform.Cast<Transform>().ToArray()) if (!keep.Contains(t.name)) UnityEngine.Object.DestroyImmediate(t.gameObject); keep.UnionWith(twice);
                foreach (var f in Directory.GetFiles(DescentFar.Dir)) { string n = Path.GetFileNameWithoutExtension(f); if (f.EndsWith(".meta")) continue; if (n.EndsWith("_rest")) n = n.Substring(0, n.Length - 5); if (!keep.Contains(n)) AssetDatabase.DeleteAsset(DescentFar.Dir + Path.GetFileName(f)); }
                foreach (var n in stamps.Keys.ToArray()) if (!keep.Contains(n)) stamps.Remove(n); File.WriteAllLines(STAMPS, stamps.Select(x => x.Key + " " + x.Value)); string shade = DescentShadowTiles.Build(); Log(shade); if (shade.Contains("FAILED")) throw new Exception(shade); string map = Apply(plan); AssetDatabase.SaveAssets(); EditorSceneManager.SaveOpenScenes(); DescentUtil.HoldImports(false); ShaderUtil.allowAsyncCompilation = true; Busy = false; Log($"DONE {made} copies made of {plan.clusters.Count} and {made2} second ones of {twice.Length} in {EditorApplication.timeSinceStartup - t0:F0} s; {map}");
            }
            catch (Exception e) { EditorApplication.update -= Step; ShaderUtil.allowAsyncCompilation = true; Busy = false; DescentUtil.HoldImports(false); if (stamps != null) File.WriteAllLines(STAMPS, stamps.Select(x => x.Key + " " + x.Value)); Log("FAILED: " + e); }
        }
    }
}
