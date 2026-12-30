using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Descent.EditorTools
{
    /// Makes the frame cheaper for the processor without changing the picture. Works on the copy of the scene that goes into
    /// play mode or into the world file; the saved scene, the lightmaps and the visibility map stay as they are.
    ///
    /// Plants take no reflection probe. The engine cannot draw objects together that lie in the boxes of different probes, so in the
    /// view from the spawn the lawn on the slope took a draw for nearly every tuft (161 of 733 draws of the main picture). The
    /// shaders of plants do not read the probe any more: leaves of trees never did, grass, small leaves and bark take a blur of the
    /// ambient light instead (DescentSoftMirror.cginc). In 37 views the greens moved by less than one level of 255 on average.
    ///
    /// The world file only: the places and directions of the models are rounded to steps of a quarter of a millimetre and a quarter
    /// of a degree (Round). Nobody sees that, but the last digits of such numbers are noise that no packer can shorten, and the
    /// server refuses a world that is too big.
    ///
    /// The shadows of all still things but the plants come from joined meshes without materials (DescentShadowTiles). What nobody ever
    /// sees and what only keeps the engine busy goes too (DescentLean).
    ///
    /// Tried on 2026-12-25 and left out: one shared depth and shadow draw for all opaque parts of an object. It took away 700 draws,
    /// but at the client's Low settings the frame did not get shorter, and the graphics card had 150-450 thousand triangles more. Measured
    /// again on 2026-12-26: even without any solid thing in the depth picture the main thread gains only 0.06-0.18 ms; plants are the dear part.
    ///
    /// Switch for comparisons: _Descent/frame.txt with the word "none" (no file = on). A world file is not made while the file is there.
    public class DescentFrame : IProcessSceneWithReport
    {
        const string Options = "_Descent/frame.txt";
        public int callbackOrder => -100;
        public static string Last = "";

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var root = scene.GetRootGameObjects().FirstOrDefault(g => g.name == DescentSceneBuilder.RootName);
            if (root == null) return; string wish = File.Exists(Options) ? File.ReadAllText(Options).Trim() : ""; Last = ""; bool build = !EditorApplication.isPlayingOrWillChangePlaymode;
            // left over from a comparison: the visitors would get a world without the shadows of the houses (DescentShadowTiles)
            if (build && wish != "" && !wish.Contains("anyway")) throw new BuildFailedException($"{Options} says \"{wish}\": delete it, or add the word anyway if the world file shall be made like that");
            if (wish.Split(' ')[0] == "none") return;
            if (build) DescentVisibilityBake.DropStale(scene);
            var before = build ? Used(scene) : null;
            // the chairs of the SDK are switched off for good (the benches themselves are the seats), but their picture came along
            int chairs = 0; foreach (var r in scene.GetRootGameObjects().Where(g => g.name == "Seats").SelectMany(g => g.GetComponentsInChildren<MeshRenderer>(true)).Where(r => !r.gameObject.activeInHierarchy).ToArray()) { var f = r.GetComponent<MeshFilter>(); Object.DestroyImmediate(r); if (f) Object.DestroyImmediate(f); chairs++; }
            int n = 0;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.reflectionProbeUsage == ReflectionProbeUsage.Off) continue;
                var ms = r.sharedMaterials; if (ms.Length == 0 || !ms.All(NoProbe)) continue;
                r.reflectionProbeUsage = ReflectionProbeUsage.Off; n++;
            }
            var roots = scene.GetRootGameObjects(); string tiles = DescentShadowTiles.Use(root.transform, roots.FirstOrDefault(g => g.name == DescentShadowTiles.RootName), roots.FirstOrDefault(g => g.name == DescentFar.RootName));
            Last = $"{chairs} unseen chairs left out, {n} plants without a reflection probe, {tiles}, {DescentLean.Trim(root)}, {(wish.Contains("noleaves") ? "leaves as they are" : DescentLeaves.Apply(root))}, {(wish.Contains("nogoods") ? "no goods wanted" : DescentGoods.Apply(root))}, {(wish.Contains("nocars") ? "no joined cars wanted" : DescentCars.Apply(root))}, {(wish.Contains("nopalette") ? "no palettes wanted" : DescentPalette.Apply(root))}"; if (build) Last += ", " + Round(root) + ", " + Forget(scene, before); Debug.Log("[DescentFrame] " + Last);
        }

        static HashSet<Material> Used(Scene scene) => new HashSet<Material>(scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Renderer>(true)).SelectMany(r => r.sharedMaterials).Where(m => m != null));

        /// The SDK writes every material of the scene into the scene descriptor before this runs (a list for the triggers of the old SDK, which
        /// this world has not). So the materials that are drawn no more stayed in the world file, and their pictures on the card of the visitor.
        static string Forget(Scene scene, HashSet<Material> before)
        {
            var now = Used(scene); System.Func<IEnumerable<Material>, HashSet<Texture>> pictures = ms => new HashSet<Texture>(ms.SelectMany(m => m.GetTexturePropertyNames().Select(m.GetTexture)).Where(t => t != null)); int gone = 0; var free = new HashSet<Texture>();
            foreach (var d in scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<VRC.SDKBase.VRC_SceneDescriptor>(true)))
            {
                if (d.DynamicMaterials == null) continue; var keep = d.DynamicMaterials.Where(m => m != null && (now.Contains(m) || !before.Contains(m))).ToList(); free.UnionWith(pictures(d.DynamicMaterials.Where(m => m != null))); gone += d.DynamicMaterials.Count - keep.Count; d.DynamicMaterials = keep; free.ExceptWith(pictures(keep));
            }
            free.ExceptWith(pictures(now)); return $"{gone} materials that nobody draws any more left out with {free.Count} pictures";
        }

        /// What does not read the reflection probe, or would not show it.
        static bool NoProbe(Material m) => m != null && (m.shader.name == "Descent/Foliage" || m.shader.name == "Descent/Tree" || m.shader.name == "Descent/Bark"
            || (m.shader.name == "Descent/Decal" && m.GetFloat("_Glossiness") <= 0.08f && m.name != "M_Ground_DecalMoss"));   // dirt at the foot of posts, litter: too dull to mirror anything, and every post stood in a draw of its own

        static float Q(float x, float s) => Mathf.Round(x * s) / s;

        /// Gives every model of the scene a rounded copy of its mesh. The meshes of colliders stay as they are.
        public static string Round(GameObject root)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); var solid = new HashSet<Mesh>(root.GetComponentsInChildren<MeshCollider>(true).Select(c => c.sharedMesh)); var made = new Dictionary<Mesh, Mesh>(); int objects = 0; long verts = 0;
            foreach (var f in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var m = f.sharedMesh; if (m == null || solid.Contains(m)) continue;
                Mesh c; if (!made.TryGetValue(m, out c)) { made[m] = c = AssetDatabase.GetAssetPath(m).EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase) || m.name.EndsWith(DescentLean.JOINED) || m.name.EndsWith(DescentPalette.SUFFIX) || m.name.EndsWith(DescentGoods.SUFFIX) || m.name.EndsWith(DescentCars.SUFFIX) || m.name.EndsWith(DescentLeaves.SUFFIX) ? Rounded(m) : null; if (c != null) verts += m.vertexCount; }
                if (c != null) { f.sharedMesh = c; objects++; }
            }
            foreach (var kv in made) if (kv.Value != null && (kv.Key.name.EndsWith(DescentPalette.SUFFIX) || kv.Key.name.EndsWith(DescentGoods.SUFFIX) || kv.Key.name.EndsWith(DescentCars.SUFFIX) || kv.Key.name.EndsWith(DescentLeaves.SUFFIX))) Object.DestroyImmediate(kv.Key);   // half a gigabyte that nobody needs any more
            return $"{made.Values.Count(c => c != null)} meshes with {verts / 1e6:F1} M vertices rounded for {objects} objects in {sw.Elapsed.TotalSeconds:F0} s";
        }

        static Mesh Rounded(Mesh src)
        {
            Mesh model; string p = AssetDatabase.GetAssetPath(DescentPalette.From.TryGetValue(src, out model) || DescentGoods.From.TryGetValue(src, out model) || DescentCars.From.TryGetValue(src, out model) || DescentLeaves.From.TryGetValue(src, out model) ? model : src).ToLowerInvariant(); bool far = p.Contains("/vista");
            float place = far ? 256f : 4096f, dir = p.Contains("_car") ? 1024f : 256f;   // the paint of a car mirrors
            var m = Object.Instantiate(src); m.name = src.name; Readable(m, true); var box = m.bounds;
            var v = m.vertices; for (int i = 0; i < v.Length; i++) v[i] = new Vector3(Q(v[i].x, place), Q(v[i].y, place), Q(v[i].z, place)); m.vertices = v;
            var n = m.normals; if (n.Length > 0) { for (int i = 0; i < n.Length; i++) n[i] = new Vector3(Q(n[i].x, dir), Q(n[i].y, dir), Q(n[i].z, dir)); m.normals = n; }
            var t = m.tangents; if (t.Length > 0) { for (int i = 0; i < t.Length; i++) t[i] = new Vector4(Q(t[i].x, 128f), Q(t[i].y, 128f), Q(t[i].z, 128f), t[i].w); m.tangents = t; }
            m.bounds = box; if (dir <= 256f) DescentPack.Later[m] = src.name.EndsWith(DescentLeaves.SUFFIX); Readable(m, false); return m;   // a car keeps the finer directions
        }

        static void Readable(Mesh m, bool on) { var so = new SerializedObject(m); so.FindProperty("m_IsReadable").boolValue = on; so.ApplyModifiedPropertiesWithoutUndo(); }
    }
}
