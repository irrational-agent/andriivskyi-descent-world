using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Looks round from every place a visitor can reach and writes down which objects can be seen from there
    /// (DescentVisibilityZones switches them in the world). Why: measured 2026-12-22, the engine's occlusion culling
    /// leaves about two thirds of the hidden draws in the frame; without them a frame takes 1.3 to 2 times less.
    ///
    /// Per cell of SIZE metres and per floor in it: five cubes of six views (eye 0.7, 1.6 and 2.3 m over the floor; whoever is taller gets the whole world) with the
    /// audit shaders. An object counts as seen if any of its pixels lies in front of the opaque surfaces; leaves and
    /// glass hide nothing. LOD groups are one unit and are forced to LOD 0. Then one view from the sun: an object that
    /// is not seen but shades a visible surface nearer than SHADOW metres stays in the shadow map.
    /// A cell shows what is seen from any place inside it or up to MARGIN metres beyond its edge; shadows are taken from the
    /// cell and its eight neighbours. On open ground (COARSE, Starokyivska Hora) four cells share their places and their result:
    /// the view hardly changes there within five metres, and the hill alone has more cells than all the streets together.
    ///
    /// Input: _Descent/review/audit/walk_floors.txt (check_walk_barrier.cs). Run after every rebuild of the scene, not
    /// while a bake runs; the lightmaps do not matter. Rebuilding removes the component (Remove), then the world simply
    /// shows everything. Progress: Status / Busy, _Descent/review/visibility_log.txt.
    public static class DescentVisibilityBake
    {
        public const string ObjectName = "VisibilityZones";
        public const string MapPath = "Assets/Descent/Scenes/visibility_map.bytes";   // the tables of the component
        public const float SIZE = 2.5f, SHADOW = 160f, MARGIN = 1f;
        const string ScriptDir = "Assets/Descent/Udon/", LogPath = "_Descent/review/visibility_log.txt", FloorsPath = "_Descent/review/audit/walk_floors.txt";
        static readonly Rect COARSE = Rect.MinMaxRect(-240f, -240f, -34f, -40f);   // x and z of the open ground where 2 x 2 cells are one
        static readonly float[] Eyes = { 1.6f, 2.3f, 0.7f, 2.3f, 1.6f };
        public static string Status = "idle";
        public static bool Busy;

        /// The camera, buffers and unit table; also used by the check (check_visibility.cs).
        public class Rig : IDisposable
        {
            public Renderer[] rs; public int[] unitOf; public int units; public List<int>[] members; public bool[] casts;
            LODGroup[] groups; readonly Camera cam; readonly RenderTexture rt, rt2; readonly ComputeBuffer seen, sun; readonly uint[] res, zero;
            readonly Shader shV, shD, shC; readonly Material receive; readonly Vector4 sunC, sunR, sunU, sunF; readonly Camera sunCam; readonly RenderTexture sunRt; uint epoch;
            static readonly Quaternion[] Faces = { Quaternion.Euler(0, 0, 0), Quaternion.Euler(0, 90, 0), Quaternion.Euler(0, 180, 0), Quaternion.Euler(0, 270, 0), Quaternion.Euler(90, 0, 0), Quaternion.Euler(-90, 0, 0) };

            public Rig(Vector3 centre, float half, int side = 1280, int sunSide = 2048)
            {
                var root = GameObject.Find("/" + DescentSceneBuilder.RootName);
                rs = root.GetComponentsInChildren<Renderer>(false).Where(r => r.enabled && r is MeshRenderer && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly).ToArray();
                var index = new Dictionary<Renderer, int>(); for (int i = 0; i < rs.Length; i++) index[rs[i]] = i;
                unitOf = Enumerable.Repeat(-1, rs.Length).ToArray(); var mem = new List<List<int>>();
                groups = root.GetComponentsInChildren<LODGroup>(false);
                foreach (var g in groups)
                {
                    var l = new List<int>();
                    foreach (var lod in g.GetLODs()) foreach (var r in lod.renderers) { int i; if (r != null && index.TryGetValue(r, out i) && unitOf[i] < 0) { unitOf[i] = mem.Count; l.Add(i); } }
                    if (l.Count > 0) mem.Add(l);
                    g.ForceLOD(0);
                }
                for (int i = 0; i < rs.Length; i++) if (unitOf[i] < 0) { unitOf[i] = mem.Count; mem.Add(new List<int> { i }); }
                members = mem.ToArray(); units = members.Length;
                casts = members.Select(m => m.Any(i => rs[i].shadowCastingMode != ShadowCastingMode.Off)).ToArray();
                for (int i = 0; i < rs.Length; i++) { var b = new MaterialPropertyBlock(); if (rs[i].HasPropertyBlock()) rs[i].GetPropertyBlock(b); b.SetInt("_AuditId", unitOf[i]); rs[i].SetPropertyBlock(b); }

                cam = NewCam("vis_eye"); cam.nearClipPlane = 0.05f; cam.farClipPlane = 30000f; cam.fieldOfView = 90f; cam.aspect = 1f;
                rt = new RenderTexture(side, side, 32, RenderTextureFormat.ARGBFloat) { filterMode = FilterMode.Point }; rt.Create(); rt2 = new RenderTexture(side, side, 32); rt2.Create();
                seen = new ComputeBuffer(units * 2, 4); res = new uint[units * 2]; zero = new uint[units * 2];
                sun = new ComputeBuffer(sunSide * sunSide, 4); sun.SetData(new uint[sunSide * sunSide]);
                shV = Shader.Find("Hidden/Descent/AuditVisible"); shD = Shader.Find("Hidden/Descent/AuditDepth"); shC = Shader.Find("Hidden/Descent/AuditCast");
                receive = new Material(Shader.Find("Hidden/Descent/AuditReceive"));
                var light = RenderSettings.sun != null ? RenderSettings.sun : UnityEngine.Object.FindObjectsOfType<Light>().First(x => x.type == LightType.Directional);
                var t = light.transform; sunC = centre; sunC.w = half; sunR = t.right; sunR.w = sunSide; sunU = t.up; sunF = t.forward;
                sunCam = NewCam("vis_sun"); sunCam.orthographic = true; sunCam.orthographicSize = half; sunCam.aspect = 1f; sunCam.nearClipPlane = 1f; sunCam.farClipPlane = 3000f;
                sunCam.transform.SetPositionAndRotation(centre - t.forward * 1500f, t.rotation); sunRt = new RenderTexture(sunSide, sunSide, 0, RenderTextureFormat.R8); sunRt.Create(); sunCam.targetTexture = sunRt;
                Shader.SetGlobalInt("_AuditBy", 0); Shader.SetGlobalVector("_AuditSunC", sunC); Shader.SetGlobalVector("_AuditSunR", sunR); Shader.SetGlobalVector("_AuditSunU", sunU); Shader.SetGlobalVector("_AuditSunF", sunF);
            }

            static Camera NewCam(string name)
            {
                var c = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave }.AddComponent<Camera>();
                c.enabled = false; c.useOcclusionCulling = false; c.allowMSAA = false; c.allowHDR = false; c.renderingPath = RenderingPath.Forward; c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = Color.clear;
                return c;
            }

            /// States of all units for a visitor whose eye can be at any of the points: 2 seen, 1 only the shadow, 0 nothing.
            /// pixels (optional): how many pixels of each unit were seen in all views together.
            public byte[] Look(IList<Vector3> eyes, bool shadows, uint[] pixels = null) { byte[][] each; return Look(eyes, shadows, pixels, false, out each); }
            /// The same, and in addition what is seen (1) or not (0) from every single point.
            public byte[] LookEach(IList<Vector3> eyes, out byte[][] each) => Look(eyes, true, null, true, out each);

            byte[] Look(IList<Vector3> eyes, bool shadows, uint[] pixels, bool single, out byte[][] each)
            {
                each = single ? new byte[eyes.Count][] : null; int done = 0; var before = single ? new uint[units] : null;
                epoch++; if (epoch >= 8191) { epoch = 1; sun.SetData(new uint[sun.count]); }
                seen.SetData(zero); Shader.SetGlobalInt("_AuditEpoch", (int)epoch);
                int at = 0;
                foreach (var e in eyes) { int faces = at++ < 2 ? 6 : 4;   // straight up and down from two places only: the four sides reach 45 degrees up and down
                for (int f = 0; f < faces; f++)
                {
                    var q = Faces[f];
                    cam.transform.SetPositionAndRotation(e, q);
                    cam.targetTexture = rt; cam.RenderWithShader(shD, "RenderType");
                    Shader.SetGlobalTexture("_AuditDepth", rt); cam.targetTexture = rt2;
                    Graphics.SetRandomWriteTarget(1, seen); cam.RenderWithShader(shV, ""); Graphics.ClearRandomWriteTargets();
                    if (!shadows) continue;
                    receive.SetVector("_AuditCamPos", new Vector4(e.x, e.y, e.z, SHADOW)); receive.SetVector("_AuditCamRight", q * Vector3.right); receive.SetVector("_AuditCamUp", q * Vector3.up); receive.SetVector("_AuditCamFwd", q * Vector3.forward);
                    Graphics.SetRandomWriteTarget(1, sun); Graphics.Blit(null, rt2, receive); Graphics.ClearRandomWriteTargets();
                }
                if (single) { seen.GetData(res); var one = new byte[units]; for (int u = 0; u < units; u++) { uint n = res[2 * u + 1]; if (n > before[u]) one[u] = 1; before[u] = n; } each[done++] = one; }
                }
                seen.GetData(res); var st = new byte[units];
                for (int u = 0; u < units; u++) { if (res[2 * u + 1] > 0) st[u] = 2; if (pixels != null) pixels[u] = res[2 * u + 1]; }
                if (shadows)
                {
                    seen.SetData(zero); Shader.SetGlobalBuffer("_AuditSunIn", sun);
                    Graphics.SetRandomWriteTarget(1, seen); sunCam.RenderWithShader(shC, ""); Graphics.ClearRandomWriteTargets();
                    seen.GetData(res); for (int u = 0; u < units; u++) if (st[u] == 0 && casts[u] && res[2 * u + 1] > 0) st[u] = 1;
                }
                return st;
            }

            public void Dispose()
            {
                foreach (var g in groups) if (g != null) g.ForceLOD(-1);
                foreach (var r in rs) if (r != null) { var b = new MaterialPropertyBlock(); r.SetPropertyBlock(b.isEmpty ? null : b); }
                cam.targetTexture = null; sunCam.targetTexture = null; seen.Release(); sun.Release(); rt.Release(); rt2.Release(); sunRt.Release();
                UnityEngine.Object.DestroyImmediate(cam.gameObject); UnityEngine.Object.DestroyImmediate(sunCam.gameObject); UnityEngine.Object.DestroyImmediate(receive);
            }
        }

        public static List<Vector3> Floors()
        {
            var ci = CultureInfo.InvariantCulture; var l = new List<Vector3>();
            foreach (var line in File.ReadAllLines(FloorsPath)) { var p = line.Split(' '); if (p.Length == 3) l.Add(new Vector3(float.Parse(p[0], ci), float.Parse(p[2], ci), float.Parse(p[1], ci))); }
            return l;
        }

        public static Rig NewRig(List<Vector3> floors)
        {
            var b = new Bounds(floors[0], Vector3.zero); foreach (var f in floors) b.Encapsulate(f);
            return new Rig(b.center, Mathf.Max(b.extents.x, b.extents.z) + SHADOW + 10f);
        }

        // --- the bake, a slice per editor update
        static Rig rig; static DateTime started; static float x0, z0; static int nx, nz, next;
        static List<int> cells; static Dictionary<int, List<Vector3>> eyes; static Dictionary<int, Vector2> range; static byte[][] home; static byte[][][] single; static Dictionary<int, List<Vector3>> extra; static int widened;
        static List<int> lead;   // cell -> the first cell of its block (itself on the streets); eyes and results of a block are shared

        [MenuItem("Descent/Bake/3. Visibility Map")]
        public static void Menu() => Debug.Log(Start());

        public static string Start()
        {
            if (Busy) return "already running: " + Status;
            if (EditorApplication.isPlaying || Lightmapping.isRunning || DescentRebuild.Busy) return "the editor is busy (play mode or bake)";
            if (!File.Exists(FloorsPath)) return "no " + FloorsPath + ": choose Descent > Bake > 2. Walkable Floors first";
            string prog = EnsureProgram(); if (prog.StartsWith("ERROR")) return prog;
            Remove();
            var floors = Floors(); x0 = floors.Min(f => f.x) - 2f * SIZE; z0 = floors.Min(f => f.z) - 2f * SIZE;
            nx = Mathf.CeilToInt((floors.Max(f => f.x) - x0) / SIZE) + 2; nz = Mathf.CeilToInt((floors.Max(f => f.z) - z0) / SIZE) + 2;
            eyes = new Dictionary<int, List<Vector3>>(); extra = new Dictionary<int, List<Vector3>>(); range = new Dictionary<int, Vector2>(); cells = new List<int>(); lead = new List<int>();
            System.Func<Vector3, int> cellAt = f => Mathf.FloorToInt((f.z - z0) / SIZE) * nx + Mathf.FloorToInt((f.x - x0) / SIZE);
            // a block of open ground has the negative number of its first cell
            System.Func<Vector3, int> blockAt = f => { int c = cellAt(f), ix = c % nx, iz = c / nx; return COARSE.Contains(new Vector2(x0 + (ix + 0.5f) * SIZE, z0 + (iz + 0.5f) * SIZE)) ? -1 - (iz / 2 * 2 * nx + ix / 2 * 2) : c; };
            foreach (var g in floors.GroupBy(blockAt))
            {
                bool block = g.Key < 0; int first = block ? -1 - g.Key : g.Key, half = block ? 8 : Eyes.Length; float to = block ? 1f : 0.5f;
                var mid = new Vector2(x0 + (first % nx + to) * SIZE, z0 + (first / nx + to) * SIZE); var l = new List<Vector3>(); var l2 = new List<Vector3>();
                // floors over one another (gallery and terrace) are looked at one by one
                var left = g.OrderBy(f => f.y).ToList();
                while (left.Count > 0)
                {
                    var level = new List<Vector3> { left[0] }; for (int i = 1; i < left.Count && left[i].y - level[level.Count - 1].y < 1f; i++) level.Add(left[i]);
                    left.RemoveRange(0, level.Count);
                    // the first place is the middle, each further one the farthest from those already taken
                    var took = new List<Vector3> { level.OrderBy(f => (new Vector2(f.x, f.z) - mid).sqrMagnitude).First() };
                    while (took.Count < 2 * half && took.Count < level.Count) took.Add(level.OrderByDescending(f => took.Min(t => (f - t).sqrMagnitude)).First());
                    for (int i = 0; i < took.Count; i++) (i < half ? l : l2).Add(took[i] + Vector3.up * Eyes[i % Eyes.Length]);
                    if (took.Count == 1) l.Add(took[0] + Vector3.up * Eyes[1]);
                }
                int one = cells.Count;
                foreach (var c in g.GroupBy(cellAt)) { cells.Add(c.Key); lead.Add(one); eyes[c.Key] = l; extra[c.Key] = l2; range[c.Key] = new Vector2(c.Min(f => f.y) - 0.3f, c.Max(f => f.y) + 2.6f); }
            }
            home = new byte[cells.Count][]; single = new byte[cells.Count][][]; next = 0; widened = 0; started = DateTime.Now; Busy = true; DescentUtil.HoldImports(true);
            File.WriteAllText(LogPath, ""); rig = NewRig(floors);
            Log($"{cells.Count} cells of {SIZE} m, {cells.Where((c, i) => lead[i] == i).Sum(c => eyes[c].Count)} places to look from, {rig.units} units of {rig.rs.Length} renderers");
            EditorApplication.update -= Step; EditorApplication.update += Step;
            return Status;
        }

        static void Step()
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (next < cells.Count && sw.ElapsedMilliseconds < 700) LookCell(next++);
                Status = $"looking: {next} of {cells.Count} cells, {(DateTime.Now - started).TotalSeconds:F0} s";
                if (next < cells.Count) return;
                EditorApplication.update -= Step;
                string r = Write(); rig.Dispose(); rig = null; Busy = false; DescentUtil.HoldImports(false);
                Log("DONE in " + (DateTime.Now - started).TotalSeconds.ToString("F0") + " s: " + r);
            }
            catch (Exception e) { EditorApplication.update -= Step; if (rig != null) { rig.Dispose(); rig = null; } Busy = false; DescentUtil.HoldImports(false); Log("FAILED: " + e); }
        }

        /// Five places first. Where they see different things (a railing, a parapet, a gap between houses) the view changes with
        /// every step, so as many places again are looked at.
        static void LookCell(int i)
        {
            if (lead[i] != i) { home[i] = home[lead[i]]; single[i] = single[lead[i]]; return; }
            var pts = eyes[cells[i]]; home[i] = rig.LookEach(pts, out single[i]);
            var more = extra[cells[i]]; if (more.Count == 0) return;
            int any = 0, lone = 0; for (int u = 0; u < rig.units; u++) { int n = 0; foreach (var one in single[i]) n += one[u]; if (n > 0) any++; if (n == 1) lone++; }
            if (lone < 0.12f * any) return;
            byte[][] each; var h = rig.LookEach(more, out each); widened++;
            for (int u = 0; u < rig.units; u++) if (h[u] > home[i][u]) home[i][u] = h[u];
            single[i] = single[i].Concat(each).ToArray(); pts.AddRange(more);
        }

        static void Log(string m) { Status = m; Debug.Log("[DescentVisibility] " + m); File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss ") + m + "\n"); }

        static string Write()
        {
            int U = rig.units; int[] ring = { -nx - 1, -nx, -nx + 1, -1, 0, 1, nx - 1, nx, nx + 1 };
            var at = new Dictionary<int, int>(); for (int i = 0; i < cells.Count; i++) at[cells[i]] = i;
            // places next to a cell where nobody can stand, but where a head can lean over the railing, are cells too
            var all = new List<int>(cells); foreach (int c in cells) foreach (int o in ring) if (!at.ContainsKey(c + o)) { at[c + o] = all.Count; all.Add(c + o); }
            var state = new byte[all.Count][]; var low = new float[all.Count]; var top = new float[all.Count];
            for (int i = 0; i < all.Count; i++)
            {
                var s = new byte[U]; var near = new List<byte[]>(); var done = new HashSet<int>(); low[i] = float.MaxValue; top[i] = float.MinValue;
                foreach (int o in ring)
                {
                    int k; if (!at.TryGetValue(all[i] + o, out k) || k >= cells.Count) continue;
                    var h = home[k]; for (int u = 0; u < U; u++) if (h[u] > 0) s[u] = 1;   // not seen from here: its shadow may be
                    var kr = range[cells[k]]; low[i] = Mathf.Min(low[i], kr.x); top[i] = Mathf.Max(top[i], kr.y);
                    if (!done.Add(lead[k])) continue;   // another cell of a block already taken
                    bool whole = i < cells.Count ? lead[i] == lead[k] : COARSE.Contains(new Vector2(x0 + (cells[k] % nx + 0.5f) * SIZE, z0 + (cells[k] / nx + 0.5f) * SIZE));
                    var pts = eyes[cells[k]]; float cx = x0 + (all[i] % nx + 0.5f) * SIZE, cz = z0 + (all[i] / nx + 0.5f) * SIZE, reach = SIZE * 0.5f + (i < cells.Count ? MARGIN : SIZE);
                    for (int e = 0; e < pts.Count; e++) if (whole || Mathf.Abs(pts[e].x - cx) <= reach && Mathf.Abs(pts[e].z - cz) <= reach) near.Add(single[k][e]);
                }
                foreach (var one in near) for (int u = 0; u < U; u++) if (one[u] > 0) s[u] = 2;
                state[i] = s;
            }
            // units with the same state everywhere are switched together; units seen from everywhere need no switching
            var sets = new Dictionary<string, List<int>>(); var key = new char[all.Count];
            for (int u = 0; u < U; u++)
            {
                bool always = true; for (int i = 0; i < all.Count; i++) { key[i] = (char)('0' + state[i][u]); if (state[i][u] != 2) always = false; }
                if (always) continue;
                foreach (var g in rig.members[u].GroupBy(i => (int)rig.rs[i].shadowCastingMode))
                { string k = g.Key + new string(key); List<int> l; if (!sets.TryGetValue(k, out l)) sets[k] = l = new List<int>(); l.AddRange(g); }
            }
            var units = sets.ToList(); int M = units.Count, row = (M + 3) / 4;
            var z = MakeComponent(); z.x0 = x0; z.z0 = z0; z.size = SIZE; z.nx = nx; z.nz = nz; z.rowBytes = row;
            z.cellOf = Enumerable.Repeat(-1, nx * nz).ToArray(); for (int i = 0; i < all.Count; i++) z.cellOf[all[i]] = i;
            z.cellPos = all.ToArray(); z.cellLow = low; z.cellTop = top;
            var rends = new List<Renderer>(); var start = new List<int>(); var mode = new byte[M]; var packed = new byte[all.Count * row]; var st = new byte[all.Count, M];
            for (int m = 0; m < M; m++)
            {
                start.Add(rends.Count); foreach (int i in units[m].Value) rends.Add(rig.rs[i]); mode[m] = (byte)rig.rs[units[m].Value[0]].shadowCastingMode;
                for (int i = 0; i < all.Count; i++)
                {
                    byte s = (byte)(units[m].Key[i + 1] - '0'); if (s == 1 && mode[m] == 0) s = 0; st[i, m] = s; packed[i * row + (m >> 2)] |= (byte)(s << ((m & 3) * 2));
                }
            }
            start.Add(rends.Count); z.rends = rends.ToArray(); z.unitStart = start.ToArray(); z.unitCasts = mode; z.farFrom = M; z.statesLength = packed.Length;
            var ds = new List<int>(); var diffs = new List<int>(); int[] dir = { 1, -1, nx, -nx }; long steps = 0; int worst = 0;
            for (int i = 0; i < all.Count; i++) foreach (int o in dir)
            {
                ds.Add(diffs.Count); int k; if (!at.TryGetValue(all[i] + o, out k)) continue; steps++; int n0 = diffs.Count;
                for (int pass = 0; pass < 2; pass++) for (int m = 0; m < M; m++) { byte a = st[i, m], b = st[k, m]; if (a != b && (b > a) == (pass == 0)) diffs.Add(m * 4 + b); }
                worst = Mathf.Max(worst, diffs.Count - n0);
            }
            ds.Add(diffs.Count); z.diffStart = ds.ToArray();
            var file = new byte[packed.Length + diffs.Count * 4]; System.Buffer.BlockCopy(packed, 0, file, 0, packed.Length); System.Buffer.BlockCopy(diffs.ToArray(), 0, file, packed.Length, diffs.Count * 4);
            DescentUtil.WriteBytes(MapPath, file); AssetDatabase.ImportAsset(MapPath, ImportAssetOptions.ForceUpdate); z.map = AssetDatabase.LoadAssetAtPath<TextAsset>(MapPath);
            UdonSharpEditorUtility.CopyProxyToUdon(z); EditorUtility.SetDirty(z); var ub = UdonSharpEditorUtility.GetBackingUdonBehaviour(z); if (ub != null) EditorUtility.SetDirty(ub);
            EditorSceneManager.MarkSceneDirty(z.gameObject.scene); EditorSceneManager.SaveOpenScenes();
            double on = 0, sh = 0; int real = cells.Count; for (int i = 0; i < real; i++) for (int m = 0; m < M; m++) { int n = units[m].Value.Count; if (st[i, m] == 2) on += n; else if (st[i, m] == 1) sh += n; }
            return $"{all.Count} cells ({cells.Count} walkable, {widened} looked at from twice as many places), {M} switched units with {rends.Count} renderers of {rig.rs.Length}; mean per cell: {on / real:F0} renderers seen, {sh / real:F0} shadow only, " +
                   $"{rends.Count - (on + sh) / real:F0} off; a step to the next cell changes {diffs.Count / Math.Max(1.0, steps):F0} units, at most {worst}; data {(packed.Length + diffs.Count * 4 + rends.Count * 4) / 1024} KB; Udon {(ub != null ? "ok" : "MISSING")}";
        }

        public static void Remove()
        {
            foreach (var go in EditorSceneManager.GetActiveScene().GetRootGameObjects())   // also one that KeepStaleMapOut has switched off
                if (go.name == ObjectName) { EditorSceneManager.MarkSceneDirty(go.scene); UnityEngine.Object.DestroyImmediate(go); }
        }

        /// A map older than the last rebuild of a group points at objects that are gone. In play mode the component stopped at the
        /// first of them with half of the scene switched off: on 2026-12-24 the castle was missing and the trees behind it
        /// flickered. Such a map is switched off before play mode, then everything is drawn.
        [InitializeOnLoadMethod]
        static void KeepStaleMapOut()
        {
            EditorApplication.playModeStateChanged += change =>
            {
                const string OFF = "Descent.VisibilityOff";
                if (change == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(OFF, false))
                {
                    SessionState.EraseBool(OFF); foreach (var g in EditorSceneManager.GetActiveScene().GetRootGameObjects()) if (g.name == ObjectName) g.SetActive(true);
                }
                if (change != PlayModeStateChange.ExitingEditMode) return;
                var go = GameObject.Find("/" + ObjectName); var z = go == null ? null : go.GetComponent<DescentVisibilityZones>();
                if (z == null || Fits(z)) return;
                go.SetActive(false); SessionState.SetBool(OFF, true);      // the scene is not marked as changed, and the object comes back after the game
                Debug.LogWarning(Stale);
            };
        }
        const string Stale = "[Descent] The visibility map is missing or older than the scene, so it is switched off: everything is drawn, frames take longer. It belongs to the baked data (README.md); a new one: Descent > Bake > 3. Visibility Map, then step 4.";

        /// Every object of the map is there, and so is its file (it is not in git but in the baked data).
        static bool Fits(DescentVisibilityZones z) => z.map != null && z.rends != null && z.rends.Length > 0 && z.rends.All(r => r != null);

        /// "" when the map fits the open scene.
        public static string Check() { var go = GameObject.Find("/" + ObjectName); var z = go == null ? null : go.GetComponent<DescentVisibilityZones>(); return z == null ? "the scene has no visibility map" : Fits(z) ? "" : "the visibility map is missing or older than the scene"; }

        /// The same for the copy of the scene that goes into a world file (DescentFrame).
        public static void DropStale(UnityEngine.SceneManagement.Scene scene)
        {
            foreach (var go in scene.GetRootGameObjects()) { if (go.name != ObjectName) continue; var z = go.GetComponent<DescentVisibilityZones>(); if (z == null || Fits(z)) continue; UnityEngine.Object.DestroyImmediate(go); Debug.LogWarning(Stale); }
        }

        static DescentVisibilityZones MakeComponent()
        {
            Remove(); return UdonSharpComponentExtensions.AddUdonSharpComponent<DescentVisibilityZones>(new GameObject(ObjectName));
        }

        public static string EnsureProgram(string name = nameof(DescentVisibilityZones))
        {
            string path = ScriptDir + name + ".asset";
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(ScriptDir + name + ".cs"); if (script == null) return "ERROR script not imported: " + name;
            var program = AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path); bool changed = false;
            if (program == null) { program = ScriptableObject.CreateInstance<UdonSharpProgramAsset>(); program.sourceCsScript = script; program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion; AssetDatabase.CreateAsset(program, path); AssetDatabase.SaveAssets(); changed = true; }
            else if (program.sourceCsScript == null || program.ScriptVersion < UdonSharpProgramVersion.CurrentVersion) { program.sourceCsScript = script; program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion; EditorUtility.SetDirty(program); AssetDatabase.SaveAssets(); changed = true; }
            if (!changed && !UdonSharpProgramAsset.IsAnyProgramAssetSourceDirty() && program.CompiledVersion >= UdonSharpProgramVersion.CurrentVersion) return "program ok";
            UdonSharp.Compiler.UdonSharpCompilerV1.CompileSync();
            if (program.CompiledVersion < UdonSharpProgramVersion.CurrentVersion || UdonSharpProgramAsset.AnyUdonSharpScriptHasError()) return "ERROR U# compile errors (see the console)";
            return "program compiled";
        }
    }
}
