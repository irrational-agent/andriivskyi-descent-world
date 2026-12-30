using System;
using System.Collections.Generic;
using System.IO;
using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Pigeons, sparrows, a crow and a sleeping cat under /Life/Animals. Input: _Descent/life_animals.json, _Descent/life/animals_mesh.bin
    /// and animals_motion.bin, made by _Descent/blender/assets/life_animals (export.py). One mesh per group and level; the shaders
    /// Descent/Birds and Descent/Fur move them, the U# behaviour DescentBirds tells a group when it flies up. The ground under every
    /// step is looked up again in the scene here (layer Environment), so run Build after the ground has changed.
    /// DescentLife.Build makes /Life anew: run this after it.
    public static class DescentAnimals
    {
        [Serializable] public class Bird { public float[] home; public bool on_ground; public int row; public string plumage; public float tint = 1, delay, seed, scale = 1; }
        [Serializable] public class Group { public string name, kind; public float scare, calm; public float[] away, anchor; public Bird[] birds = new Bird[0]; }
        [Serializable] public class Kind { public string name; public float[] neck, handle, hip, shoulder, wing, under, shade, lod; public float smooth; }
        [Serializable] public class MeshPart { public string kind; public int level, verts, tris, stride, start; }
        [Serializable] public class Plumage { public string name; public float[] rect; }
        [Serializable] public class Cat { public string name; public float[] pos, shade; public float yaw, scale = 1; }
        [Serializable] public class Config { public float ground_loop, flight; public int columns, rows_per_bird; public Group[] groups = new Group[0]; public Kind[] kinds; public MeshPart[] meshes; public Plumage[] plumages; public Cat[] cats = new Cat[0]; }

        public const string ConfigPath = "_Descent/life_animals.json", MeshPath = "_Descent/life/animals_mesh.bin", MotionPath = "_Descent/life/animals_motion.bin";
        public const string Dir = DescentLife.Dir, Textures = "Assets/Descent/Textures/life/";
        static readonly float[] CatLods = { 6f, 16f, 60f };

        [MenuItem("Descent/Life/Build Animals")]
        public static void Menu() => Debug.Log(Build());

        public static string Build()
        {
            if (EditorApplication.isPlaying || Lightmapping.isRunning || DescentVisibilityBake.Busy) return "[Descent] ERROR animals: the editor is busy";
            var cfg = DescentUtil.LoadJson<Config>(ConfigPath);
            if (cfg.groups.Length == 0 || cfg.kinds == null || cfg.meshes == null || cfg.plumages == null) return "[Descent] ERROR animals: " + ConfigPath + " is missing or empty";
            if (!File.Exists(MeshPath) || !File.Exists(MotionPath)) return "[Descent] ERROR animals: no " + MeshPath + " or " + MotionPath;
            var birdTex = AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + "birds_albedo.png");
            if (birdTex == null) return "[Descent] ERROR animals: no " + Textures + "birds_albedo.png";
            Shader birds = Get("Descent/Birds"), shade = Get("Descent/BirdShade"), fur = Get("Descent/Fur");
            if (birds == null || shade == null || fur == null) return "[Descent] ERROR animals: a shader is missing or broken (Descent/Birds, Descent/BirdShade, Descent/Fur)";
            string prog = Program(nameof(DescentBirds)); if (prog.StartsWith("ERROR")) return "[Descent] animals: " + prog;
            Directory.CreateDirectory(Dir);
            byte[] blob = File.ReadAllBytes(MeshPath);

            // the motion table, its steps put on the ground of the scene
            byte[] raw = File.ReadAllBytes(MotionPath); int rows = raw.Length / 8 / cfg.columns;
            if (rows * cfg.columns * 8 != raw.Length) return "[Descent] ERROR animals: " + MotionPath + " does not fit the number of columns";
            var table = new ushort[raw.Length / 2]; Buffer.BlockCopy(raw, 0, table, 0, raw.Length);
            string ground = OnGround(cfg, table);
            var motion = Table(table, cfg.columns, rows);

            var life = GameObject.Find("/" + DescentLife.RootName); if (life == null) life = new GameObject(DescentLife.RootName);
            var old = life.transform.Find("Animals"); if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
            var root = new GameObject("Animals"); root.transform.SetParent(life.transform, false);

            var plum = new Dictionary<string, Vector4>(); foreach (var p in cfg.plumages) plum[p.name] = V4(p.rect);
            var mats = new Dictionary<string, Material>(); var shades = new Dictionary<string, Material>(); var kinds = new Dictionary<string, Kind>();
            foreach (var k in cfg.kinds)
            {
                kinds[k.name] = k;
                var m = Mat("Birds_" + k.name, birds); m.SetTexture("_MainTex", birdTex); m.SetColor("_Under", new Color(k.under[0], k.under[1], k.under[2], k.under[3])); m.SetFloat("_Smooth", k.smooth); Bones(m, k, motion); mats[k.name] = m;
                var s = Mat("BirdShade_" + k.name, shade); Bones(s, k, motion); shades[k.name] = s;
            }

            var rends = new List<Renderer>(); var rendStart = new List<int>(); var homes = new List<Vector3>(); var homeStart = new List<int>();
            var scare = new List<float>(); var calm = new List<float>(); var awayMin = new List<float>(); var awayMax = new List<float>(); var wings = new List<AudioSource>(); int n = 0;
            foreach (var g in cfg.groups)
            {
                if (g.birds.Length == 0 || !kinds.ContainsKey(g.kind)) continue;
                var kind = kinds[g.kind]; var anchor = V3(g.anchor); var go = new GameObject(g.name); go.transform.SetParent(root.transform, false); go.transform.position = anchor;
                var probe = Probe(go, kind.wing[2] * 0.25f); var bounds = Reach(g, table, cfg.columns, anchor); var lods = new List<LOD>(); var mine = new List<Renderer>(); Renderer dark = null;
                var quads = ShadeMesh(g, kind, anchor); if (quads != null) { quads.bounds = bounds; dark = Put(go, "Shade", Save(quads, "bird_shade_" + g.name), shades[g.kind], probe, false); mine.Add(dark); }
                for (int l = 0; l < kind.lod.Length; l++)
                {
                    var part = Array.Find(cfg.meshes, q => q.kind == g.kind && q.level == l); if (part == null) return "[Descent] ERROR animals: no mesh " + g.kind + " " + l;
                    var mesh = BirdMesh(g, part, blob, plum, anchor); mesh.bounds = bounds;
                    var r = Put(go, "LOD" + l, Save(mesh, "birds_" + g.name + "_" + l), mats[g.kind], probe, l < 2); mine.Add(r);
                    lods.Add(new LOD(4f / (2f * Mathf.Tan(30f * Mathf.Deg2Rad) * kind.lod[l]), l == 0 && dark != null ? new[] { r, dark } : new[] { r }));
                }
                Lods(go, lods, 4f); n += g.birds.Length;
                if (g.scare <= 0) continue;
                rendStart.Add(rends.Count); homeStart.Add(homes.Count); rends.AddRange(mine); foreach (var b in g.birds) homes.Add(V3(b.home));
                scare.Add(g.scare); calm.Add(g.calm); awayMin.Add(g.away[0]); awayMax.Add(g.away[1]);
                bool small = g.kind == "sparrow"; wings.Add(DescentAudio.Shot(go.transform, "Wings", anchor + Vector3.up * 1.2f, "Assets/Descent/Audio/wings_" + (small ? "sparrows" : "pigeons") + ".ogg", 0.5f, small ? 1.5f : 2.5f, small ? 16f : 32f, 1.2f));
            }
            rendStart.Add(rends.Count); homeStart.Add(homes.Count);

            string cats = Cats(cfg, blob, fur, shade, root);

            var ub = root.AddComponentU<DescentBirds>();
            ub.rends = rends.ToArray(); ub.rendStart = rendStart.ToArray(); ub.homes = homes.ToArray(); ub.homeStart = homeStart.ToArray(); ub.scare = scare.ToArray(); ub.calm = calm.ToArray(); ub.awayMin = awayMin.ToArray(); ub.awayMax = awayMax.ToArray(); ub.way = cfg.flight; ub.wings = wings.ToArray();
            UdonSharpEditorUtility.CopyProxyToUdon(ub); EditorUtility.SetDirty(ub);
            var back = UdonSharpEditorUtility.GetBackingUdonBehaviour(ub); if (back != null) EditorUtility.SetDirty(back);
            AssetDatabase.SaveAssets(); EditorSceneManager.MarkSceneDirty(root.scene);
            string msg = "[Descent] animals: " + n + " birds in " + cfg.groups.Length + " groups, " + scare.Count + " of them fly up; " + ground + cats + "; " + prog + "; Udon behaviour " + (back != null ? "ok" : "MISSING");
            Debug.Log(msg); return msg;
        }

        // ------------------------------------------------------------------ ground
        /// Every fourth step of a walking bird: a ray from 0.6 m above it down to the visible ground. The difference to the height the table was
        /// made with is added to the table; the home of the bird moves with its first step.
        static string OnGround(Config cfg, ushort[] table)
        {
            Physics.SyncTransforms(); int mask = LayerMask.GetMask(DescentSceneBuilder.GroundLayer), N = cfg.columns, miss = 0, hits = 0; float worst = 0, sum = 0;
            foreach (var g in cfg.groups) foreach (var b in g.birds)
            {
                if (!b.on_ground) continue;
                int at = b.row * N * 4; var d = new float[N]; float last = 0; bool any = false;
                for (int c = 0; c < N; c += 4)
                {
                    float x = b.home[0] + Mathf.HalfToFloat(table[at + c * 4]), y = b.home[1] + Mathf.HalfToFloat(table[at + c * 4 + 1]), z = b.home[2] + Mathf.HalfToFloat(table[at + c * 4 + 2]);
                    if (Physics.Raycast(new Vector3(x, y + 0.6f, z), Vector3.down, out var hit, 1.1f, mask, QueryTriggerInteraction.Ignore)) { last = hit.point.y - y; if (!any) for (int k = 0; k < c; k++) d[k] = last; any = true; hits++; sum += Mathf.Abs(last); worst = Mathf.Max(worst, Mathf.Abs(last)); }
                    else miss++;
                    for (int k = c; k < Mathf.Min(N, c + 4); k++) d[k] = last;
                }
                for (int c = 0; c + 4 < N; c += 4) for (int k = 1; k < 4; k++) d[c + k] = Mathf.Lerp(d[c], d[c + 4], k / 4f);
                float first = d[0]; b.home[1] += first;
                for (int c = 0; c < N; c++) table[at + c * 4 + 1] = Mathf.FloatToHalf(Mathf.HalfToFloat(table[at + c * 4 + 1]) + d[c] - first);
            }
            return "ground: " + hits + " steps looked up, " + miss + " without ground, table off by " + (hits > 0 ? sum / hits * 1000 : 0).ToString("0") + " mm on average, " + (worst * 1000).ToString("0") + " mm at most";
        }

        static Texture2D Table(ushort[] table, int w, int h)
        {
            string path = Dir + "/animals_motion.asset"; var bytes = new byte[table.Length * 2]; Buffer.BlockCopy(table, 0, bytes, 0, bytes.Length);
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (t != null && (t.width != w || t.height != h || t.format != TextureFormat.RGBAHalf || !t.isReadable)) { AssetDatabase.DeleteAsset(path); t = null; }
            bool made = t == null; if (made) t = new Texture2D(w, h, TextureFormat.RGBAHalf, false, true) { name = "animals_motion" };
            t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear; t.anisoLevel = 0;
            t.LoadRawTextureData(bytes); t.Apply(false, false);
            if (made) AssetDatabase.CreateAsset(t, path); else EditorUtility.SetDirty(t);
            return t;
        }

        // ------------------------------------------------------------------ meshes
        static Mesh BirdMesh(Group g, MeshPart part, byte[] blob, Dictionary<string, Vector4> plum, Vector3 anchor)
        {
            Read(part, blob, out var v, out var t); int S = part.stride, N = part.verts;
            var pos = new List<Vector3>(); var nor = new List<Vector3>(); var col = new List<Color32>(); var u0 = new List<Vector4>(); var u1 = new List<Vector4>(); var u2 = new List<Vector4>(); var u3 = new List<Vector4>(); var idx = new List<int>();
            foreach (var b in g.birds)
            {
                int at = pos.Count; var tile = plum[b.plumage]; var home = V3(b.home) - anchor; var place = new Vector4(home.x, home.y, home.z, b.row); var own = new Vector4(b.delay, b.seed, b.scale, b.tint);
                for (int i = 0; i < N; i++)
                {
                    int k = i * S; pos.Add(new Vector3(v[k], v[k + 1], v[k + 2])); nor.Add(new Vector3(v[k + 3], v[k + 4], v[k + 5]));
                    u0.Add(new Vector4(tile.x + v[k + 6] * tile.z, tile.y + v[k + 7] * tile.w, v[k + 8], v[k + 9])); u1.Add(new Vector4(v[k + 10], v[k + 11], v[k + 12], v[k + 13]));
                    byte ao = (byte)Mathf.Clamp(Mathf.RoundToInt(v[k + 14] * 255), 0, 255); col.Add(new Color32(ao, ao, ao, 255)); u2.Add(place); u3.Add(own);
                }
                foreach (int i in t) idx.Add(at + i);
            }
            var m = new Mesh { indexFormat = pos.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            m.SetVertices(pos); m.SetNormals(nor); m.SetColors(col); m.SetUVs(0, u0); m.SetUVs(1, u1); m.SetUVs(2, u2); m.SetUVs(3, u3); m.SetTriangles(idx, 0, false); return m;
        }

        static Mesh ShadeMesh(Group g, Kind kind, Vector3 anchor)
        {
            var pos = new List<Vector3>(); var u0 = new List<Vector4>(); var u2 = new List<Vector4>(); var u3 = new List<Vector4>(); var idx = new List<int>();
            foreach (var b in g.birds) if (b.on_ground) { var h = V3(b.home) - anchor; Quad(pos, u0, u2, u3, idx, kind.shade, new Vector4(h.x, h.y, h.z, b.row), new Vector4(b.delay, b.seed, b.scale, 1)); }
            return pos.Count == 0 ? null : QuadMesh(pos, u0, u2, u3, idx);
        }

        static void Quad(List<Vector3> pos, List<Vector4> u0, List<Vector4> u2, List<Vector4> u3, List<int> idx, float[] size, Vector4 place, Vector4 own, float still = 0)
        {
            int at = pos.Count; pos.Add(new Vector3(-1, 0, -1)); pos.Add(new Vector3(-1, 0, 1)); pos.Add(new Vector3(1, 0, 1)); pos.Add(new Vector3(1, 0, -1));
            for (int i = 0; i < 4; i++) { u0.Add(new Vector4(size[0], size[1], still, 0)); u2.Add(place); u3.Add(own); }
            idx.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
        }

        static Mesh QuadMesh(List<Vector3> pos, List<Vector4> u0, List<Vector4> u2, List<Vector4> u3, List<int> idx)
        {
            var m = new Mesh(); m.SetVertices(pos); m.SetUVs(0, u0); m.SetUVs(2, u2); m.SetUVs(3, u3); m.SetTriangles(idx, 0, false); return m;
        }

        /// The box that holds every step and both ways of all birds of the group, in the space of the group.
        static Bounds Reach(Group g, ushort[] table, int N, Vector3 anchor)
        {
            var lo = Vector3.one * 1e9f; var hi = -lo;
            foreach (var b in g.birds) foreach (int row in new[] { b.row, b.row + 4 }) for (int c = 0; c < N; c += 4)
            {
                int k = (row * N + c) * 4; var p = V3(b.home) - anchor + new Vector3(Mathf.HalfToFloat(table[k]), Mathf.HalfToFloat(table[k + 1]), Mathf.HalfToFloat(table[k + 2])); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
            }
            var e = Vector3.one * 2f; return new Bounds((lo + hi) / 2, hi - lo + 2 * e);   // room for the wings, the turn away from the visitor and the way between two columns
        }

        // ------------------------------------------------------------------ cat
        static string Cats(Config cfg, byte[] blob, Shader fur, Shader shade, GameObject root)
        {
            if (cfg.cats == null || cfg.cats.Length == 0) return ", no cat";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(Textures + "cat_albedo.png"); if (tex == null) return ", ERROR no " + Textures + "cat_albedo.png";
            var mat = Mat("Cat", fur); mat.SetTexture("_MainTex", tex); var dark = Mat("CatShade", shade); dark.SetVector("_Wing", new Vector4(1, 1, 1, 0));
            var meshes = new Mesh[CatLods.Length];
            for (int l = 0; l < meshes.Length; l++)
            {
                var part = Array.Find(cfg.meshes, q => q.kind == "cat" && q.level == l); if (part == null) return ", ERROR no cat mesh " + l;
                Read(part, blob, out var v, out var t); int S = part.stride; var pos = new List<Vector3>(); var nor = new List<Vector3>(); var u0 = new List<Vector4>(); var u1 = new List<Vector4>(); var u2 = new List<Vector4>(); var u3 = new List<Vector4>();
                for (int i = 0; i < part.verts; i++)
                {
                    int k = i * S; pos.Add(new Vector3(v[k], v[k + 1], v[k + 2])); nor.Add(new Vector3(v[k + 3], v[k + 4], v[k + 5])); u0.Add(new Vector4(v[k + 6], v[k + 7], v[k + 8], v[k + 15]));
                    u1.Add(new Vector4(v[k + 9], v[k + 10], v[k + 11], v[k + 14])); u2.Add(new Vector4(v[k + 16], v[k + 17], v[k + 18], v[k + 12])); u3.Add(new Vector4(v[k + 13], 0, 0, 0));
                }
                var m = new Mesh(); m.SetVertices(pos); m.SetNormals(nor); m.SetUVs(0, u0); m.SetUVs(1, u1); m.SetUVs(2, u2); m.SetUVs(3, u3); m.SetTriangles(t, 0); m.RecalculateBounds(); var bb = m.bounds; bb.Expand(0.05f); m.bounds = bb; meshes[l] = Save(m, "cat_" + l);
            }
            foreach (var c in cfg.cats)
            {
                var go = new GameObject("Cat_" + c.name); go.transform.SetParent(root.transform, false); go.transform.position = V3(c.pos); go.transform.rotation = Quaternion.Euler(0, c.yaw, 0); go.transform.localScale = Vector3.one * c.scale;
                var probe = Probe(go, 0.35f); var pos = new List<Vector3>(); var u0 = new List<Vector4>(); var u2 = new List<Vector4>(); var u3 = new List<Vector4>(); var idx = new List<int>(); Quad(pos, u0, u2, u3, idx, c.shade, Vector4.zero, new Vector4(0, 0, 1, 1), 1); var q = QuadMesh(pos, u0, u2, u3, idx); q.bounds = new Bounds(Vector3.zero, Vector3.one);
                var under = Put(go, "Shade", Save(q, "cat_shade_" + c.name), dark, probe, false); var lods = new List<LOD>();
                for (int l = 0; l < meshes.Length; l++) { var r = Put(go, "LOD" + l, meshes[l], mat, probe, l < 2); lods.Add(new LOD(0.4f / (2f * Mathf.Tan(30f * Mathf.Deg2Rad) * CatLods[l]), l < 2 ? new[] { r, under } : new[] { r })); }
                Lods(go, lods, 0.4f);
            }
            return ", cats " + cfg.cats.Length;
        }

        // ------------------------------------------------------------------ small things
        static void Read(MeshPart p, byte[] blob, out float[] v, out int[] t)
        {
            v = new float[p.verts * p.stride]; t = new int[p.tris * 3]; Buffer.BlockCopy(blob, p.start, v, 0, v.Length * 4); Buffer.BlockCopy(blob, p.start + v.Length * 4, t, 0, t.Length * 4);
        }

        static Transform Probe(GameObject go, float up) { var t = new GameObject("Probe").transform; t.SetParent(go.transform, false); t.localPosition = new Vector3(0, up, 0); return t; }

        static void Lods(GameObject go, List<LOD> lods, float size)
        {
            var lg = go.AddComponent<LODGroup>(); lg.SetLODs(lods.ToArray()); lg.localReferencePoint = Vector3.zero; lg.size = size; lg.fadeMode = LODFadeMode.None;
        }

        static Renderer Put(GameObject go, string name, Mesh mesh, Material mat, Transform probe, bool shadow)
        {
            var o = new GameObject(name); o.transform.SetParent(go.transform, false); o.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = o.AddComponent<MeshRenderer>(); r.sharedMaterial = mat; r.probeAnchor = probe; r.lightProbeUsage = LightProbeUsage.BlendProbes; r.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;
            r.shadowCastingMode = shadow ? ShadowCastingMode.On : ShadowCastingMode.Off; r.receiveShadows = true; r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion; r.allowOcclusionWhenDynamic = true; return r;
        }

        static void Bones(Material m, Kind k, Texture2D motion)
        {
            m.SetTexture("_Motion", motion); m.SetVector("_Neck", V4(k.neck)); m.SetVector("_Handle", V4(k.handle)); m.SetVector("_Hip", V4(k.hip)); m.SetVector("_Shoulder", V4(k.shoulder)); m.SetVector("_Wing", V4(k.wing)); m.SetVector("_Fly", new Vector4(-17f, 1e9f, 2e9f, 0));
        }

        static Shader Get(string name) { var s = Shader.Find(name); return s == null || ShaderUtil.ShaderHasError(s) ? null : s; }

        static Material Mat(string name, Shader sh)
        {
            string path = Dir + "/" + name + ".mat"; var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) { m = new Material(sh); AssetDatabase.CreateAsset(m, path); } else m.shader = sh;
            EditorUtility.SetDirty(m); return m;
        }

        static Mesh Save(Mesh mesh, string name)
        {
            string path = Dir + "/" + name + ".asset"; var old = AssetDatabase.LoadAssetAtPath<Mesh>(path); mesh.name = name;
            if (old == null) { AssetDatabase.CreateAsset(mesh, path); return mesh; }
            DescentLife.Refill(old, mesh); UnityEngine.Object.DestroyImmediate(mesh); return old;
        }

        static Vector3 V3(float[] a) => new Vector3(a[0], a[1], a[2]);
        static Vector4 V4(float[] a) => new Vector4(a[0], a[1], a[2], a[3]);

        static T AddComponentU<T>(this GameObject go) where T : UdonSharpBehaviour => UdonSharpComponentExtensions.AddUdonSharpComponent<T>(go);

        /// The U# program next to the script, created and compiled when it is missing (as in DescentPlayer).
        static string Program(string name)
        {
            const string dir = "Assets/Descent/Udon/"; var script = AssetDatabase.LoadAssetAtPath<MonoScript>(dir + name + ".cs"); if (script == null) return "ERROR script not imported: " + dir + name + ".cs";
            string path = dir + name + ".asset"; var program = AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path); bool changed = false;
            if (program == null)
            {
                program = ScriptableObject.CreateInstance<UdonSharpProgramAsset>(); program.sourceCsScript = script; program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion;
                AssetDatabase.CreateAsset(program, path); AssetDatabase.SaveAssets(); changed = true;
            }
            else if (program.sourceCsScript == null || program.ScriptVersion < UdonSharpProgramVersion.CurrentVersion)
            {
                program.sourceCsScript = script; program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion; EditorUtility.SetDirty(program); AssetDatabase.SaveAssets(); changed = true;
            }
            if (!changed && !UdonSharpProgramAsset.IsAnyProgramAssetSourceDirty() && program.CompiledVersion >= UdonSharpProgramVersion.CurrentVersion) return "program ok";
            UdonSharp.Compiler.UdonSharpCompilerV1.CompileSync();
            if (program.CompiledVersion < UdonSharpProgramVersion.CurrentVersion) return "ERROR U# program " + name + " is not compiled (see the console)";
            if (UdonSharpProgramAsset.AnyUdonSharpScriptHasError()) return "ERROR U# compile errors (see the console)";
            return changed ? "program created and compiled" : "program recompiled";
        }
    }
}
