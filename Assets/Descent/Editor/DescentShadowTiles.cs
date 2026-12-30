using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// What throws the sun's realtime shadows in the world. A house of 35 materials was drawn 35 times into the shadow map, a parked
    /// car 5 times, and so on: 700 to 1100 draws in a view of the street, half a millisecond of the main thread (2026-12-26). Here
    /// all still things but the plants are joined into one mesh per square of the ground, without what the sun does not reach
    /// first (it never moves; _Descent/tools/farsimp, src/shadow.rs), and the things themselves throw nothing any more.
    ///
    /// Cloth that moves, glass and cards with holes keep their materials: one mesh per material and square (Rest). Plants on a
    /// stall need their own place in the world for the wind: one object each.
    ///
    /// Build (part of far.sh, after the copies) makes the tiles under /ShadowTiles, switched off, and DescentFarMap puts them into the
    /// visibility map. The saved scene is not changed otherwise: the light bake, the visibility bake and the review pictures work with
    /// the things themselves. Only in play mode and in the world file DescentFrame calls Use, which hands the shadows over to the tiles.
    public static class DescentShadowTiles
    {
        public const string RootName = "ShadowTiles", Dir = "Assets/Descent/ShadowTiles/";
        const string STAMP = "_Descent/review/shadow_tiles_stamp.txt";
        const float TILE = 20f, REACH = 155f, FINE = 0.004f, COARSE = 0.03f, NEAR = 32f, PIXEL = 0.01f;
        static readonly string[] Skip = { "veg", "trees_", "vista", "birds", "animals", "flag",
            "props_clothes_rack" };   // its second level lies up to 15 cm under the first one, which would shade it

        /// A thing with all its levels of detail; src is the level its shadow near by is made from, low the one from NEAR on. A shadow made
        /// from the first level falls on the sunny side of a lower one wherever that lies deeper.
        public class Caster { public string name; public MeshRenderer[] all, src, low; }

        enum Kind { None, Solid, Joined, Alone }
        static Kind Of(Material m)
        {
            if (m == null) return Kind.None;
            switch (m.shader.name)
            {
                case "Standard": return m.renderQueue < 2450 ? Kind.Solid : Kind.Joined;
                case "Descent/StandardPlus": case "Descent/CarPaint": case "Descent/GroundBlend": case "Descent/Bark": return Kind.Solid;
                case "Descent/Cloth": return Kind.Joined;                                       // its still corners go with the solid things
                case "Descent/Foliage": case "Descent/Tree": return Kind.Alone;
                case "Descent/Decal": case "Descent/BarCard": return Kind.None;                 // no shadow pass
                default: return Kind.Alone;
            }
        }

        public static List<Caster> Casters(Transform root)
        {
            var res = new List<Caster>(); var taken = new HashSet<Renderer>(); Func<Transform, bool> skip = t => { bool s = false; for (; t != null && t != root; t = t.parent) if (Skip.Any(p => t.name.ToLowerInvariant().StartsWith(p))) s = true; return s; };
            Func<IEnumerable<MeshRenderer>, bool> casts = l => l.Any(r => r.enabled && r.shadowCastingMode != ShadowCastingMode.Off && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly && r.GetComponent<MeshFilter>() != null && r.GetComponent<MeshFilter>().sharedMesh != null);
            foreach (var g in root.GetComponentsInChildren<LODGroup>(false))
            {
                var ls = g.GetLODs(); var all = ls.SelectMany(l => l.renderers).OfType<MeshRenderer>().Where(r => r != null).Distinct().ToArray(); foreach (var r in all) taken.Add(r); if (all.Length == 0 || !casts(all) || skip(g.transform)) continue;
                var src = ls[0].renderers.OfType<MeshRenderer>().Where(r => r != null && casts(new[] { r })).ToArray(); if (src.Length == 0) continue; int far = DescentFarPlan.Level(g, NEAR * 1.4f); var low = far < 0 ? new MeshRenderer[0] : ls[far].renderers.OfType<MeshRenderer>().Where(r => r != null && casts(new[] { r })).ToArray(); if (far == 0 || low.Any(r => r.sharedMaterials.Any(m => Of(m) == Kind.Alone))) low = src; res.Add(new Caster { name = g.name, all = all, src = src, low = low });
            }
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(false)) if (taken.Add(r) && casts(new[] { r }) && !skip(r.transform)) res.Add(new Caster { name = r.name, all = new[] { r }, src = new[] { r }, low = new[] { r } });
            res.RemoveAll(c => c.src.Any(r => Skip.Any(p => r.name.ToLowerInvariant().StartsWith(p))));
            // what is made of a shader of the living things (cats, birds) stays itself
            res.RemoveAll(c => c.src.Any(r => r.sharedMaterials.Any(m => m != null && !m.shader.name.StartsWith("Standard") && Of(m) == Kind.Alone && m.shader.name != "Descent/Foliage" && m.shader.name != "Descent/Tree")));
            return res;
        }

        /// What the shadow of a thing depends on: its places, models and kinds of material. The models count by the contents of their files, not by
        /// what Unity knows of them, so that a stamp made on one computer holds on every other one, whatever line ends git writes there.
        static string Id(Caster c)
        {
            var h = new Hash128();
            foreach (var r in c.src.Union(c.low))
            {
                h.Append(r.name); var m = r.localToWorldMatrix; h.Append(ref m); var me = r.GetComponent<MeshFilter>().sharedMesh; h.Append(me.name + me.vertexCount + ":" + DescentUtil.FileId(AssetDatabase.GetAssetPath(me)));
                foreach (var x in r.sharedMaterials) if (x != null) h.Append(x.shader.name + x.renderQueue);
            }
            return h.ToString();
        }

        /// All of them, and this script; the lines after the first one of the stamp file are the things one by one.
        static string Stamp(List<string> ids) { var h = new Hash128(); h.Append(File.ReadAllText("Assets/Descent/Editor/DescentShadowTiles.cs").Replace("\r", "")); foreach (string s in ids) h.Append(s); return h.ToString(); }

        /// Writes the stamp for the tiles that are there. Only right after they were made, or when it is known that they fit the scene.
        public static string WriteStamp() { var ids = Casters(GameObject.Find("/" + DescentSceneBuilder.RootName).transform).Select(Id).ToList(); File.WriteAllText(STAMP, Stamp(ids) + "\n" + string.Join("\n", ids) + "\n"); return ids.Count + " things stamped"; }

        static bool Good(List<Caster> all) => GameObject.Find("/" + RootName) != null && File.Exists(STAMP) && File.ReadAllText(STAMP).StartsWith(Stamp(all.Select(Id).ToList()));

        /// "" when the tiles fit the scene (visibility_ok.cs asks before an upload).
        public static string Check() => Good(Casters(GameObject.Find("/" + DescentSceneBuilder.RootName).transform)) ? "" : "the shadow tiles are missing or older than the scene (run Descent > Bake > Far Copies And Shadow Tiles)";

        // ------------------------------------------------------------------ making
        class Joined { public Material m; public List<Vector3> v = new List<Vector3>(), n = new List<Vector3>(); public List<Vector4> t = new List<Vector4>(); public List<Vector2> uv = new List<Vector2>(), c0 = new List<Vector2>(), c1 = new List<Vector2>(); public List<int> tri = new List<int>(); public HashSet<int> of = new HashSet<int>(); public bool cloth; }

        static readonly Dictionary<string, HashSet<int>> members = new Dictionary<string, HashSet<int>>();      // object under /ShadowTiles -> numbers of the casters in it

        public static string Build(bool force = false)
        {
            var root = GameObject.Find("/" + DescentSceneBuilder.RootName).transform; var all = Casters(root); if (!force && Good(all) && File.Exists(MEMBERS)) return "shadow tiles are up to date";
            var clock = System.Diagnostics.Stopwatch.StartNew(); var z = UnityEngine.Object.FindObjectOfType<DescentVisibilityZones>(); var places = z.cellPos.Select(p => new Vector2(z.x0 + (p % z.nx + 0.5f) * z.size, z.z0 + (p / z.nx + 0.5f) * z.size)).ToArray();
            var tileOf = new Dictionary<long, int>(); var corner = new List<Vector2>(); var gap = new List<float>(); var of = new List<HashSet<int>>(); var joined = new Dictionary<string, Joined>(); var alone = new List<KeyValuePair<int, KeyValuePair<MeshRenderer, int[]>>>(); var cache = new Dictionary<Mesh, object[]>();
            Func<Vector3, int> tile = p => { int x = Mathf.FloorToInt(p.x / TILE), y = Mathf.FloorToInt(p.z / TILE); long k = ((long)x << 32) | (uint)y; int i; if (tileOf.TryGetValue(k, out i)) return i; var lo = new Vector2(x * TILE, y * TILE); float best = places.Min(q => { var d = Vector2.Max(Vector2.zero, Vector2.Max(lo - q, q - lo - Vector2.one * TILE)); return d.sqrMagnitude; }); i = best > REACH * REACH ? -1 : corner.Count; tileOf[k] = i; if (i >= 0) { corner.Add(lo); gap.Add(Mathf.Sqrt(best)); of.Add(new HashSet<int>()); } return i; };
            string fi = Path.GetFullPath("Temp/shadow_in.bin"), fo = Path.GetFullPath("Temp/shadow_out.bin"); long count = 0; var sun = RenderSettings.sun != null ? RenderSettings.sun : UnityEngine.Object.FindObjectsOfType<Light>().First(l => l.type == LightType.Directional);
            using (var w = new BinaryWriter(new BufferedStream(File.Create(fi), 1 << 20)))
            {
                w.Write(0u); w.Write(0u); foreach (var d in new[] { sun.transform.right, sun.transform.up, sun.transform.forward }) { w.Write(d.x); w.Write(d.y); w.Write(d.z); } w.Write(PIXEL); w.Write(2u); w.Write(FINE); w.Write(COARSE);
                for (int ci = 0; ci < all.Count; ci++) foreach (var r in all[ci].src.Union(all[ci].low))
                {
                    bool fine0 = all[ci].src.Contains(r), coarse0 = all[ci].low.Contains(r); uint part = (fine0 ? 0u : 1u << 24) | (coarse0 ? 0u : 1u << 25);
                    var me = r.GetComponent<MeshFilter>().sharedMesh; object[] o; if (!cache.TryGetValue(me, out o)) { var g1 = new List<Vector2>(); me.GetUVs(4, g1); var g0 = new List<Vector2>(); me.GetUVs(3, g0); cache[me] = o = new object[] { me.vertices, me.normals, me.tangents, me.uv, g0.ToArray(), g1.ToArray() }; }
                    var v = (Vector3[])o[0]; var n = (Vector3[])o[1]; var tg = (Vector4[])o[2]; var uv = (Vector2[])o[3]; var c0 = (Vector2[])o[4]; var c1 = (Vector2[])o[5]; var m4 = r.localToWorldMatrix; var mi = m4.inverse.transpose; bool flip = m4.determinant < 0; var ms = r.sharedMaterials; var p = new Vector3[v.Length]; for (int i = 0; i < v.Length; i++) p[i] = m4.MultiplyPoint3x4(v[i]);
                    var lone = new List<int>(); bool twoSided = r.shadowCastingMode == ShadowCastingMode.TwoSided;
                    for (int s = 0; s < me.subMeshCount && s < ms.Length; s++)
                    {
                        var kind = Of(ms[s]); if (kind == Kind.None) continue; if (kind == Kind.Alone) { if (fine0) lone.Add(s); continue; }
                        bool cloth = ms[s].shader.name == "Descent/Cloth", holes = ms[s].renderQueue >= 2450, both = twoSided || ms[s].HasProperty("_Cull") && ms[s].GetFloat("_Cull") == 0; var tr = me.GetTriangles(s); var maps = new Dictionary<int, Dictionary<int, int>>();
                        for (int i = 0; i < tr.Length; i += 3)
                        {
                            int a = tr[i], b = tr[i + (flip ? 2 : 1)], c = tr[i + (flip ? 1 : 2)]; int k = tile((p[a] + p[b] + p[c]) / 3f); if (k < 0) continue;
                            bool moves = cloth && c1.Length > 0 && (c1[a].y < -0.999f || c1[b].y < -0.999f || c1[c].y < -0.999f);
                            if (!moves && !holes) { of[k].Add(ci); count++; w.Write((uint)k | part | (both ? 0x80000000u : 0u)); foreach (int q in new[] { a, b, c }) { w.Write(p[q].x); w.Write(p[q].y); w.Write(p[q].z); } continue; }
                            if (!fine0) continue;
                            string key = k + ":" + ms[s].GetInstanceID(); Joined j; if (!joined.TryGetValue(key, out j)) joined[key] = j = new Joined { m = ms[s], cloth = cloth }; j.of.Add(ci); Dictionary<int, int> map; if (!maps.TryGetValue(k, out map)) maps[k] = map = new Dictionary<int, int>();
                            foreach (int q in new[] { a, b, c })
                            {
                                int to; if (!map.TryGetValue(q, out to))
                                {
                                    map[q] = to = j.v.Count; j.v.Add(p[q]); j.n.Add(n.Length > 0 ? mi.MultiplyVector(n[q]).normalized : Vector3.up); j.uv.Add(uv.Length > 0 ? uv[q] : Vector2.zero);
                                    if (cloth) { var t = tg.Length > 0 ? tg[q] : new Vector4(1, 0, 0, 1); var td = m4.MultiplyVector(new Vector3(t.x, t.y, t.z)).normalized; j.t.Add(new Vector4(td.x, td.y, td.z, flip ? -t.w : t.w)); j.c0.Add(c0.Length > 0 ? c0[q] : Vector2.zero); j.c1.Add(c1.Length > 0 ? c1[q] : Vector2.zero); }
                                }
                                j.tri.Add(to);
                            }
                        }
                    }
                    if (lone.Count > 0) alone.Add(new KeyValuePair<int, KeyValuePair<MeshRenderer, int[]>>(ci, new KeyValuePair<MeshRenderer, int[]>(r, lone.ToArray())));
                }
                w.Seek(0, SeekOrigin.Begin); w.Write((uint)count); w.Write((uint)corner.Count);
            }
            string note = $"{all.Count} things, {count} triangles read in {clock.Elapsed.TotalSeconds:F0} s; ";
            var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetFullPath("_Descent/tools/farsimp/target/release/farsimp.exe"), $"shadow \"{fi}\" \"{fo}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }); string said = run.StandardOutput.ReadToEnd().Trim(), err = run.StandardError.ReadToEnd(); run.WaitForExit(); if (run.ExitCode != 0) return note + "FAILED: farsimp " + err;
            note += said + $"; {clock.Elapsed.TotalSeconds:F0} s; ";

            var old = GameObject.Find("/" + RootName); if (old != null) UnityEngine.Object.DestroyImmediate(old); AssetDatabase.DeleteAsset(Dir + "tiles.asset"); Directory.CreateDirectory(Dir); members.Clear(); var top = new GameObject(RootName).transform;
            var plain = AssetDatabase.LoadAssetAtPath<Material>("Assets/Descent/Materials/Frame/M_Frame_Depth.mat"); Mesh first = null; Action<Mesh> keep = m => { Closed(m); if (first == null) { first = m; AssetDatabase.CreateAsset(m, Dir + "tiles.asset"); } else AssetDatabase.AddObjectToAsset(m, Dir + "tiles.asset"); };
            Func<string, Transform, Mesh, Material[], MeshRenderer> make = (name, parent, mesh, ms) => { var go = new GameObject(name); go.transform.SetParent(parent, false); go.AddComponent<MeshFilter>().sharedMesh = mesh; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterials = ms; r.shadowCastingMode = ShadowCastingMode.ShadowsOnly; r.receiveShadows = false; r.lightProbeUsage = LightProbeUsage.Off; r.reflectionProbeUsage = ReflectionProbeUsage.Off; r.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion; r.allowOcclusionWhenDynamic = false; r.enabled = false; keep(mesh); return r; };
            long fine = 0, coarse = 0; int made = 0;
            using (var r = new BinaryReader(new BufferedStream(File.OpenRead(fo), 1 << 20)))
                for (int k = 0; k < corner.Count; k++)
                {
                    var geo = new List<KeyValuePair<Vector3[], int[]>>(); var nor = new List<Vector3[]>();
                    for (int l = 0; l < 2; l++) { int nv = r.ReadInt32(), ni = r.ReadInt32(); var v = new Vector3[nv]; var n = new Vector3[nv]; for (int i = 0; i < nv; i++) { v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); n[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); } var t = new int[ni]; for (int i = 0; i < ni; i++) t[i] = r.ReadInt32(); geo.Add(new KeyValuePair<Vector3[], int[]>(v, t)); nor.Add(n); }
                    if (geo[0].Value.Length == 0) continue; made++; if (gap[k] > 2f * NEAR && geo[1].Value.Length > 0) { geo[0] = geo[1]; nor[0] = nor[1]; } fine += geo[0].Value.Length / 3; coarse += geo[1].Value.Length / 3; var box = new Bounds(geo[0].Key[0], Vector3.zero); foreach (var q in geo[0].Key) box.Encapsulate(q); foreach (var q in geo[1].Key) box.Encapsulate(q); float ext = Mathf.Max(box.extents.x, box.extents.y, box.extents.z) + 0.01f;
                    var holder = new GameObject($"S{Mathf.RoundToInt(corner[k].x / TILE)}_{Mathf.RoundToInt(corner[k].y / TILE)}").transform; holder.SetParent(top, false); holder.position = box.center; members[holder.name] = of[k];
                    bool two = geo[1].Value.Length > 0 && geo[1].Value.Length < geo[0].Value.Length * 0.8f && geo[0].Value.Length > 1500; var rs = new List<Renderer>();
                    for (int l = 0; l < (two ? 2 : 1); l++) { var x = make("solid" + l, holder, Pack(holder.name + "_" + l, geo[l].Key, nor[l], geo[l].Value, box.center, ext), new[] { plain }); x.transform.localScale = Vector3.one * ext; rs.Add(x); }
                    if (two) { var g = holder.gameObject.AddComponent<LODGroup>(); g.SetLODs(new[] { new LOD(0.5f, new[] { rs[0] }), new LOD(0.0001f, new[] { rs[1] }) }); g.RecalculateBounds(); var ls = g.GetLODs(); ls[0].screenRelativeTransitionHeight = Mathf.Clamp(g.size / (2f * Mathf.Tan(30f * Mathf.Deg2Rad) * (NEAR + g.size * 0.3f)), 0.01f, 0.99f); g.SetLODs(ls); }
                }
            int num = 0; long loose = 0; foreach (var j in joined.Values)
            {
                var c = Vector3.zero; foreach (var q in j.v) c += q / j.v.Count; var m = Slim("rest" + num, j, c); m.indexFormat = j.v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16; m.SetTriangles(j.tri, 0); if (j.cloth) { var b = m.bounds; b.Expand(1f); m.bounds = b; } MeshUtility.Optimize(m);
                var r = make("rest" + num++, top, m, new[] { j.m }); r.transform.position = c; members[r.name] = j.of; loose += j.tri.Count / 3;
            }
            int single = 0; foreach (var a in alone)
            {
                var r = a.Value.Key; var src = Readable(r.GetComponent<MeshFilter>().sharedMesh); var m = new Mesh { name = "alone" + single, indexFormat = src.indexFormat }; m.CombineMeshes(a.Value.Value.Select(s => new CombineInstance { mesh = src, subMeshIndex = s, transform = Matrix4x4.identity }).ToArray(), false, true, false); UnityEngine.Object.DestroyImmediate(src); var ms = r.sharedMaterials;
                var x = make("alone" + single++, top, m, a.Value.Value.Select(s => ms[s]).ToArray()); x.transform.SetPositionAndRotation(r.transform.position, r.transform.rotation); x.transform.localScale = r.transform.lossyScale; members[x.name] = new HashSet<int> { a.Key };
            }
            AssetDatabase.SaveAssetIfDirty(first); File.WriteAllLines(MEMBERS, members.Select(kv => kv.Key + " " + string.Join(" ", kv.Value.OrderBy(i => i).Select(i => i.ToString()).ToArray()))); WriteStamp(); EditorSceneManager.MarkSceneDirty(root.gameObject.scene); File.Delete(fi); File.Delete(fo);
            return note + $"{made} tiles with {fine / 1000}k triangles near, {coarse / 1000}k far; {num} meshes of cloth, glass and cards ({loose / 1000}k), {single} plants alone; {new FileInfo(Dir + "tiles.asset").Length / 1048576} MB; {clock.Elapsed.TotalSeconds:F0} s";
        }
        const string MEMBERS = "_Descent/review/shadow_tiles_members.txt";

        /// 12 bytes a corner: place in 16 bits of the box, normal (the shadow pass draws a caster in by a part of a texel along it).
        static Mesh Pack(string name, Vector3[] v, Vector3[] n, int[] tri, Vector3 mid, float ext)
        {
            const int B = 12; var m = new Mesh { name = "shadow_" + name }; var data = new byte[v.Length * B]; var box = new Bounds((v[0] - mid) / ext, Vector3.zero);
            for (int i = 0; i < v.Length; i++) { var p = (v[i] - mid) / ext; box.Encapsulate(p); for (int j = 0; j < 4; j++) { short q = (short)Mathf.RoundToInt(Mathf.Clamp(j < 3 ? p[j] : 1f, -1f, 1f) * 32767f); data[i * B + 2 * j] = (byte)q; data[i * B + 2 * j + 1] = (byte)(q >> 8); } for (int j = 0; j < 3; j++) data[i * B + 8 + j] = (byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(n[i][j], -1f, 1f) * 127f); }
            m.SetVertexBufferParams(v.Length, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.SNorm16, 4), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4));
            m.SetVertexBufferData(data, 0, 0, data.Length); m.indexFormat = v.Length > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16; m.SetTriangles(tri, 0, false); m.bounds = box; MeshUtility.Optimize(m); m.UploadMeshData(false); return m;
        }
        /// Cloth, glass and cards: 20 bytes a corner, 32 with the wind.
        static Mesh Slim(string name, Joined j, Vector3 mid)
        {
            var m = new Mesh { name = name }; int n = j.v.Count, B = j.cloth ? 32 : 20; var at = new List<VertexAttributeDescriptor> { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4) };
            if (j.cloth) at.Add(new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.SNorm8, 4)); at.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2)); if (j.cloth) { at.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float16, 2)); at.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord4, VertexAttributeFormat.Float16, 2)); }
            using (var s = new MemoryStream(n * B)) using (var w = new BinaryWriter(s))
            {
                Action<float> small = x => w.Write((sbyte)Mathf.RoundToInt(Mathf.Clamp(x, -1f, 1f) * 127f)); Action<Vector2> half = p => { w.Write(Mathf.FloatToHalf(p.x)); w.Write(Mathf.FloatToHalf(p.y)); };
                for (int i = 0; i < n; i++) { var p = j.v[i] - mid; w.Write(p.x); w.Write(p.y); w.Write(p.z); small(j.n[i].x); small(j.n[i].y); small(j.n[i].z); small(0); if (j.cloth) { small(j.t[i].x); small(j.t[i].y); small(j.t[i].z); small(j.t[i].w); } half(j.uv[i]); if (j.cloth) { half(j.c0[i]); half(j.c1[i]); } }
                w.Flush(); m.SetVertexBufferParams(n, at.ToArray()); m.SetVertexBufferData(s.ToArray(), 0, 0, n * B);
            }
            return m;
        }
        static void Closed(Mesh m) { var so = new SerializedObject(m); so.FindProperty("m_IsReadable").boolValue = false; so.ApplyModifiedPropertiesWithoutUndo(); }
        static Mesh Readable(Mesh src) { var m = UnityEngine.Object.Instantiate(src); var so = new SerializedObject(m); so.FindProperty("m_IsReadable").boolValue = true; so.ApplyModifiedPropertiesWithoutUndo(); return m; }

        // ------------------------------------------------------------------ use
        /// For the visibility map: the renderers of the tiles with the things whose shadow they hold, and all renderers that throw none themselves then.
        public static Dictionary<Renderer, MeshRenderer[]> Tiles(out HashSet<Renderer> silent)
        {
            silent = new HashSet<Renderer>(); var res = new Dictionary<Renderer, MeshRenderer[]>(); var top = GameObject.Find("/" + RootName); if (top == null) return res; var all = Casters(GameObject.Find("/" + DescentSceneBuilder.RootName).transform); if (!Good(all) || !File.Exists(MEMBERS)) return res;
            foreach (var l in File.ReadAllLines(MEMBERS)) { var w = l.Split(' '); var t = top.transform.Find(w[0]); if (t == null) continue; var of = w.Skip(1).SelectMany(i => all[int.Parse(i)].src).ToArray(); foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true)) res[r] = of; }
            foreach (var c in all) foreach (var r in c.all) silent.Add(r); return res;
        }

        /// What Use switched off, for measurements (perf_play.cs, option notiles).
        public static readonly List<KeyValuePair<MeshRenderer, ShadowCastingMode>> Was = new List<KeyValuePair<MeshRenderer, ShadowCastingMode>>();

        /// The copy of the scene that is played or goes into the world: the tiles throw the shadows, the things and their far copies do not.
        public static string Use(Transform root, GameObject tiles, GameObject copies)
        {
            // Tiles that are missing or older than the scene do not stop a build: whoever moved a bench wants to try it out. What has changed since
            // the tiles were made throws its own shadow then, only the old shadow stays where the thing was. An upload asks Check() before.
            if (tiles == null) { Debug.LogWarning("[Descent] No shadow tiles in this copy: everything throws its own shadow, frames take longer. They belong to the baked data, see README.md."); return "no shadow tiles"; }
            var all = Casters(root); var ids = all.Select(Id).ToList(); int own = 0;
            var stamp = File.Exists(STAMP) ? File.ReadAllLines(STAMP) : new string[0]; if (stamp.Length == 0 || stamp[0] != Stamp(ids))
            {
                var known = new HashSet<string>(stamp.Skip(1)); if (known.Count == 0) { UnityEngine.Object.DestroyImmediate(tiles); Debug.LogWarning("[Descent] The shadow tiles have no stamp, so they are left out: everything throws its own shadow."); return "shadow tiles without a stamp left out"; }
                own = all.Count; all = all.Where((c, i) => known.Contains(ids[i])).ToList(); own -= all.Count; Debug.LogWarning($"[Descent] The shadow tiles are older than the scene: {own} things that are new or have moved throw their own shadow, their old shadows stay until the next bake.");
            }
            int n = 0; Was.Clear(); foreach (var c in all) foreach (var r in c.all) if (r.shadowCastingMode != ShadowCastingMode.Off) { Was.Add(new KeyValuePair<MeshRenderer, ShadowCastingMode>(r, r.shadowCastingMode)); r.shadowCastingMode = ShadowCastingMode.Off; n++; }
            if (copies != null) foreach (var r in copies.GetComponentsInChildren<MeshRenderer>(true)) r.shadowCastingMode = ShadowCastingMode.Off;
            foreach (var r in tiles.GetComponentsInChildren<MeshRenderer>(true)) r.enabled = true; return $"{tiles.transform.childCount} shadow tiles for {n} renderers" + (own > 0 ? $", {own} things changed since" : "");
        }
    }
}
