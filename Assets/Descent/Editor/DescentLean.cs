using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Things the world carries although nobody ever sees them, and engine work that brings nothing.
    ///
    /// Mark (the last step of far.sh, on the saved scene) finds levels of detail that never show: a house keeps its first level to
    /// 230 m, but the visibility map or its far copy switches it off long before. Marked levels get a rendererPriority of DEAD, which
    /// the Built-in pipeline does not use otherwise. It also decides which materials are worth instancing.
    ///
    /// Trim works on the copy of the scene that is played or goes into the world (DescentFrame): marked levels are taken away, light
    /// probe volumes get a fixed box, tinted trees share the mesh of their base model, repeated models are not copied into static batches.
    public static class DescentLean
    {
        public const int DEAD = 1000;
        const float FOV = 110f;   // the widest view we allow for: a headset; levels switch nearer there than on a screen

        // ------------------------------------------------------------------ on the saved scene
        /// state: what the finished map says for every renderer; silent: things whose shadow comes from the shadow tiles.
        public static HashSet<Renderer> Mark(DescentFarPlan p, Dictionary<Renderer, byte[]> state, HashSet<Renderer> silent, out string note)
        {
            var root = GameObject.Find("/" + DescentSceneBuilder.RootName); var dead = new HashSet<Renderer>(); int groups = 0; long bytes = 0; var meshes = new HashSet<Mesh>(); float half = Mathf.Tan(FOV * 0.5f * Mathf.Deg2Rad);
            foreach (var g in root.GetComponentsInChildren<LODGroup>(false))
            {
                var ls = g.GetLODs(); if (ls.Length < 2) continue; var all = ls.SelectMany(l => l.renderers).Where(r => r != null).Distinct().ToArray(); if (all.Length == 0 || all.Any(r => !state.ContainsKey(r))) continue;
                var at = g.transform.TransformPoint(g.localReferencePoint); float far = 0; var sets = new HashSet<byte[]>(); bool shade = all.Any(r => !silent.Contains(r) && r.shadowCastingMode != ShadowCastingMode.Off);
                foreach (var r in all) if (sets.Add(state[r])) { var s = state[r]; for (int c = 0; c < s.Length; c++) { if (s[c] != 2 && !(s[c] == 1 && shade)) continue; var b = p.cellBox[c]; var d = at - b.center; var e = b.extents; float q = new Vector3(Mathf.Abs(d.x) + e.x, Mathf.Abs(d.y) + e.y, Mathf.Abs(d.z) + e.z).sqrMagnitude; if (q > far) far = q; } }
                far = Mathf.Sqrt(far); var sc = g.transform.lossyScale; float size = g.size * Mathf.Max(Mathf.Abs(sc.x), Mathf.Abs(sc.y), Mathf.Abs(sc.z)); int last = ls.Length - 1;
                for (int i = 0; i < ls.Length - 1; i++) if (far < size * 0.5f / (half * Mathf.Max(1e-5f, ls[i].screenRelativeTransitionHeight))) { last = i; break; }
                if (last == ls.Length - 1) continue; groups++; var keep = new HashSet<Renderer>(ls.Take(last + 1).SelectMany(l => l.renderers)); foreach (var r in ls.Skip(last + 1).SelectMany(l => l.renderers)) if (r != null && !keep.Contains(r)) { dead.Add(r); var f = r.GetComponent<MeshFilter>(); if (f != null && f.sharedMesh != null && meshes.Add(f.sharedMesh)) bytes += Weight(f.sharedMesh); }
            }
            int changed = 0; foreach (var r in root.GetComponentsInChildren<Renderer>(true)) { int want = dead.Contains(r) ? DEAD : 0; if (r.rendererPriority == want) continue; var so = new SerializedObject(r); so.FindProperty("m_RendererPriority").intValue = want; so.ApplyModifiedPropertiesWithoutUndo(); changed++; }
            note = $"{dead.Count} levels of detail of {groups} things never show ({bytes / 1048576} MB of meshes), {changed} marks changed; {Instancing(root, dead)}"; return dead;
        }

        static long Weight(Mesh m) { long b = 0; for (int i = 0; i < m.vertexBufferCount; i++) b += (long)m.GetVertexBufferStride(i) * m.vertexCount; for (int s = 0; s < m.subMeshCount; s++) b += m.GetIndexCount(s) * (m.indexFormat == IndexFormat.UInt16 ? 2 : 4); return b; }

        /// A material that no two equal meshes share gains nothing from instancing, but every draw of it takes the longer way through the engine
        /// (measured 2026-12-26: 0.06 to 0.14 ms of the main thread).
        static string Instancing(GameObject root, HashSet<Renderer> dead)
        {
            var use = new Dictionary<Material, Dictionary<Mesh, int>>(); int on = 0, off = 0;
            foreach (var r in root.scene.GetRootGameObjects().SelectMany(t => t.GetComponentsInChildren<MeshRenderer>(true))) { var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null || dead.Contains(r)) continue; var me = Base(f.sharedMesh); foreach (var m in r.sharedMaterials) { if (m == null) continue; Dictionary<Mesh, int> d; if (!use.TryGetValue(m, out d)) use[m] = d = new Dictionary<Mesh, int>(); int n; d.TryGetValue(me, out n); d[me] = n + 1; } }
            foreach (var kv in use) { if (!AssetDatabase.GetAssetPath(kv.Key).StartsWith("Assets/Descent/Materials")) continue; bool want = kv.Value.Values.Any(n => n > 1); if (kv.Key.enableInstancing == want) continue; kv.Key.enableInstancing = want; EditorUtility.SetDirty(kv.Key); AssetDatabase.SaveAssetIfDirty(kv.Key); if (want) on++; else off++; }
            return $"instancing switched on for {on} and off for {off} materials";
        }

        // ------------------------------------------------------------------ on the copy
        public static string Trim(GameObject root)
        {
            int gone = 0, groups = 0;
            foreach (var g in root.GetComponentsInChildren<LODGroup>(true))
            {
                var ls = g.GetLODs(); if (!ls.Any(l => l.renderers.Any(r => r != null && r.rendererPriority == DEAD))) continue; var keep = ls.TakeWhile(l => !l.renderers.Any(r => r != null && r.rendererPriority == DEAD)).ToArray(); if (keep.Length == 0) continue;
                foreach (var r in ls.Skip(keep.Length).SelectMany(l => l.renderers).Distinct()) if (r != null && r.rendererPriority == DEAD) { gone++; Remove(r); }
                keep[keep.Length - 1].screenRelativeTransitionHeight = Mathf.Min(keep[keep.Length - 1].screenRelativeTransitionHeight, ls[ls.Length - 1].screenRelativeTransitionHeight); if (keep.Length == 1) Object.DestroyImmediate(g); else g.SetLODs(keep); groups++;
            }
            string twins = Twins(root), joined = Joined(root), boxes = Boxes(root); int loose = Unbatch(root);
            return $"{gone} levels of detail that never show taken away from {groups} things, {boxes}, {twins}, {joined}, {loose} repeated things left out of the static batches";
        }

        static void Remove(Renderer r)
        {
            var go = r.gameObject; var f = go.GetComponent<MeshFilter>(); bool bare = go.transform.childCount == 0 && go.GetComponents<Component>().All(c => c is Transform || c == r || c == f);
            if (bare) { Object.DestroyImmediate(go); return; } Object.DestroyImmediate(r); if (f != null) Object.DestroyImmediate(f);
        }

        /// A volume with an automatic box looks for its box again in every frame, 0.7 microseconds each; the things never move.
        static string Boxes(GameObject root)
        {
            var users = new Dictionary<LightProbeProxyVolume, List<Renderer>>(); foreach (var r in root.GetComponentsInChildren<Renderer>(true)) { if (r.lightProbeUsage != LightProbeUsage.UseProxyVolume) continue; var v = r.lightProbeProxyVolumeOverride != null ? r.lightProbeProxyVolumeOverride.GetComponent<LightProbeProxyVolume>() : r.GetComponent<LightProbeProxyVolume>(); if (v == null) continue; List<Renderer> l; if (!users.TryGetValue(v, out l)) users[v] = l = new List<Renderer>(); l.Add(r); }
            int free = 0; foreach (var v in root.GetComponentsInChildren<LightProbeProxyVolume>(true))
            {
                List<Renderer> l; if (!users.TryGetValue(v, out l)) { Object.DestroyImmediate(v); free++; continue; }
                Bounds box = new Bounds(); bool first = true; foreach (var r in l) { var b = r.GetComponent<MeshFilter>().sharedMesh.bounds; var m = v.transform.worldToLocalMatrix * r.localToWorldMatrix; for (int i = 0; i < 8; i++) { var q = m.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1))); if (first) { box = new Bounds(q, Vector3.zero); first = false; } else box.Encapsulate(q); } }
                v.boundingBoxMode = LightProbeProxyVolume.BoundingBoxMode.Custom; v.originCustom = box.center; v.sizeCustom = box.size;
            }
            return $"{users.Count} light volumes with a fixed box and {free} without use removed";
        }

        // ------------------------------------------------------------------ twins
        static readonly Dictionary<Mesh, Mesh> twin = new Dictionary<Mesh, Mesh>();
        /// The mesh of the base model for a tinted tree (trees_x_dk, trees_x_ol: only the material differs), else the mesh itself.
        static Mesh Base(Mesh m)
        {
            Mesh b; if (twin.TryGetValue(m, out b)) return b != null ? b : m; string path = AssetDatabase.GetAssetPath(m), low = path.ToLowerInvariant(); twin[m] = null; if (!low.EndsWith("_dk.fbx") && !low.EndsWith("_ol.fbx")) return m;
            string tail = low.Substring(low.Length - 7, 3), from = path.Substring(0, path.Length - 7) + ".fbx", name = m.name.Replace(tail, ""); foreach (var o in AssetDatabase.LoadAllAssetsAtPath(from).OfType<Mesh>()) if (o.name == name && Same(m, o)) { twin[m] = o; return o; } return m;
        }
        static bool Same(Mesh a, Mesh b)
        {
            if (a.vertexCount != b.vertexCount || a.subMeshCount != b.subMeshCount || a.vertexBufferCount != b.vertexBufferCount || a.indexFormat != b.indexFormat || a.bounds != b.bounds) return false; for (int s = 0; s < a.subMeshCount; s++) if (a.GetIndexCount(s) != b.GetIndexCount(s) || a.GetIndexStart(s) != b.GetIndexStart(s)) return false; if (!a.GetVertexAttributes().SequenceEqual(b.GetVertexAttributes())) return false;
            using (var x = MeshUtility.AcquireReadOnlyMeshData(a)) using (var y = MeshUtility.AcquireReadOnlyMeshData(b)) { for (int i = 0; i < a.vertexBufferCount; i++) if (!Equal(x[0].GetVertexData<byte>(i), y[0].GetVertexData<byte>(i))) return false; return Equal(x[0].GetIndexData<byte>(), y[0].GetIndexData<byte>()); }
        }
        static bool Equal(NativeArray<byte> a, NativeArray<byte> b) { if (a.Length != b.Length) return false; return System.MemoryExtensions.SequenceEqual(a.AsReadOnlySpan(), b.AsReadOnlySpan()); }

        static string Twins(GameObject root) { int n = 0; var set = new HashSet<Mesh>(); foreach (var f in root.GetComponentsInChildren<MeshFilter>(true)) { if (f.sharedMesh == null) continue; var b = Base(f.sharedMesh); if (b == f.sharedMesh) continue; set.Add(f.sharedMesh); f.sharedMesh = b; n++; } return $"{n} tinted trees share the meshes of their base models ({set.Count} meshes less)"; }

        // ------------------------------------------------------------------ trunks and leaves in one draw
        /// From the second level of a bush (10 m) and the third of a tree (55 m) on, trunk and twigs go into the mesh of the leaves with the mean
        /// colour of their bark (see Descent/Tree). Trunks used to be a third of all draws of plants: 0.06 to 0.46 ms of the main thread.
        public const string JOINED = "_joined";
        /// What the plants had before, for comparing (perf_play.cs, variant nojoin).
        public static readonly List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>> Before = new List<KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>>();
        static string Joined(GameObject root)
        {
            Before.Clear();
            var made = new Dictionary<string, Mesh>(); int n = 0, less = 0;
            foreach (var g in root.GetComponentsInChildren<LODGroup>(true))
            {
                var ls = g.GetLODs(); for (int i = 1; i < ls.Length; i++) foreach (var r in ls[i].renderers.OfType<MeshRenderer>())
                {
                    var ms = r.sharedMaterials; if (ms.Any(m => m == null || m.shader.name != "Descent/Tree" && m.shader.name != "Descent/Bark")) continue; int leaf = System.Array.FindIndex(ms, m => m.shader.name == "Descent/Tree"); if (leaf < 0 || ms.All(m => m.shader.name == "Descent/Tree")) continue;
                    if (i == 1 && !ms.Any(m => m.name.StartsWith("M_Trees_Leaf_Shrub"))) continue; var f = r.GetComponent<MeshFilter>(); if (f == null || f.sharedMesh == null || f.sharedMesh.subMeshCount != ms.Length) continue;
                    string key = f.sharedMesh.GetInstanceID() + ":" + string.Join(",", ms.Select(m => m.shader.name == "Descent/Bark" ? m.GetInstanceID() : 0)); Mesh c; if (!made.TryGetValue(key, out c)) made[key] = c = Join(f.sharedMesh, ms, leaf);
                    Before.Add(new KeyValuePair<MeshRenderer, KeyValuePair<Mesh, Material[]>>(r, new KeyValuePair<Mesh, Material[]>(f.sharedMesh, ms))); f.sharedMesh = c; r.sharedMaterials = ms.Where(m => m.shader.name == "Descent/Tree").ToArray(); n++; less += ms.Length - r.sharedMaterials.Length;
                }
            }
            return $"{n} levels of plants drawn with trunk and leaves in one ({less} materials less, {made.Count} meshes)";
        }

        static Mesh Join(Mesh src, Material[] ms, int leaf)
        {
            var c = Object.Instantiate(src); c.name = src.name + JOINED; var wood = new Color[src.vertexCount]; var col = src.colors32; if (col.Length == 0) col = Enumerable.Repeat(new Color32(0, 0, 255, 255), src.vertexCount).ToArray(); var parts = new List<int[]>(); var add = new List<int>();
            for (int s = 0; s < ms.Length; s++) { var t = src.GetTriangles(s); if (ms[s].shader.name == "Descent/Tree") { parts.Add(t); continue; } var b = BarkColour(ms[s]); foreach (int v in t) { wood[v] = b; col[v].r = 0; col[v].g = 0; } add.AddRange(t); }
            int at = ms.Take(leaf).Count(m => m.shader.name == "Descent/Tree"); parts[at] = add.Concat(parts[at]).ToArray(); c.colors32 = col; c.subMeshCount = parts.Count; c.SetUVs(1, wood.Select(w => new Vector4(w.r, w.g, w.b, 0)).ToList()); for (int s = 0; s < parts.Count; s++) c.SetTriangles(parts[s], s, false); c.bounds = src.bounds; c.UploadMeshData(false); return c;
        }

        static readonly Dictionary<Material, Color> barks = new Dictionary<Material, Color>();
        /// Square root of the mean colour, linear. The hollows of the bark are darker in the light of the sky: half of that goes into the colour.
        static Color BarkColour(Material m)
        {
            Color c; if (barks.TryGetValue(m, out c)) return c; var a = Mean(m.GetTexture("_MainTex")); var o = m.GetTexture("_OcclusionMap") != null ? Mean(m.GetTexture("_OcclusionMap")) : Color.white; var t = m.GetColor("_Color").linear; float k = Mathf.Lerp(1, o.g, 0.5f * m.GetFloat("_OcclusionStrength"));
            c = new Color(Mathf.Sqrt(a.r * t.r * k), Mathf.Sqrt(a.g * t.g * k), Mathf.Sqrt(a.b * t.b * k)); barks[m] = c; Debug.Log($"[DescentLean] bark {m.name}: mean {a}, hollows {o.g:F2}, colour {c}"); return c;
        }
        static Color Mean(Texture t)
        {
            if (t == null) return Color.white; var rt = RenderTexture.GetTemporary(16, 16, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear); var old = RenderTexture.active; Graphics.Blit(t, rt); RenderTexture.active = rt; var x = new Texture2D(16, 16, TextureFormat.RGBAFloat, false, true); x.ReadPixels(new Rect(0, 0, 16, 16), 0, 0); RenderTexture.active = old; RenderTexture.ReleaseTemporary(rt);
            var p = x.GetPixels(); Object.DestroyImmediate(x); return new Color(p.Average(q => q.r), p.Average(q => q.g), p.Average(q => q.b), 1);
        }

        /// Static batching writes a copy of the mesh for every thing. For a model that stands several times instancing draws the same picture without copies.
        static int Unbatch(GameObject root)
        {
            var count = new Dictionary<Mesh, int>(); var fs = root.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null && (GameObjectUtility.GetStaticEditorFlags(f.gameObject) & StaticEditorFlags.BatchingStatic) != 0).ToArray(); foreach (var f in fs) { int n; count.TryGetValue(f.sharedMesh, out n); count[f.sharedMesh] = n + 1; }
            int k = 0; foreach (var f in fs) if (count[f.sharedMesh] > 1) { GameObjectUtility.SetStaticEditorFlags(f.gameObject, GameObjectUtility.GetStaticEditorFlags(f.gameObject) & ~StaticEditorFlags.BatchingStatic); k++; } return k;
        }
    }
}
