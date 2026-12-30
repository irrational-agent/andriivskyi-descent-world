using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Light probes and reflection probes for an outdoor world.
    ///
    /// Light probes: a grid over every polygon of _Descent/walk_area.json (step, default 4 m), at the listed heights
    /// (default 0.5, 1.8 and 4.0 m) above the ground found by a downward raycast onto the Ground_* layer
    /// ("Environment"). A point where nothing is hit gets no probe. A point that touches a collider (CheckSphere) or
    /// lies inside a closed model (Enclosed) gets no probe either: a probe inside a model bakes black and turns black
    /// whatever takes its light from it.
    /// Assets may add their own probe positions (world coordinates) in _Descent/blender/assets/<asset>/probes.json
    /// ("probes": [[x, y, z], ...]), used while a placement group whose name starts with the asset's name is in the scene.
    ///
    /// Reflection probes: one global probe over all walk areas, plus a box-projected one per area marked "reflection".
    public static class DescentProbes
    {
        public const string ProbesName = "_Probes";

        [MenuItem("Descent/Generate Probes")]
        public static void GenerateMenu() => Debug.Log(Generate());

        public static string Generate()
        {
            var cfg = WalkArea.Load();
            string rootName = DescentSceneBuilder.RootName;
            var root = GameObject.Find("/" + rootName) ?? new GameObject(rootName);
            var old = root.transform.Find(ProbesName);
            if (old) Object.DestroyImmediate(old.gameObject);
            var probesRoot = new GameObject(ProbesName);
            probesRoot.transform.SetParent(root.transform, false);
            Physics.SyncTransforms();

            var pts = new List<Vector3>();
            int layer = FreeLayer();
            int groundMask = LayerMask.GetMask(DescentSceneBuilder.GroundLayer);
            var test = BuildTestColliders(layer);
            int enclosed = 0, blocked = 0, noGround = 0, outdoor = 0;
            bool explicitProbes = cfg.reflection_probes != null && cfg.reflection_probes.Length > 0;
            var badReflection = new List<string>();
            bool anyBounds = false;
            var all = new Bounds();
            try
            {
                foreach (var a in cfg.areas)
                {
                    if (a.xz == null || a.xz.Length < 6) continue;
                    float step = a.step > 0f ? a.step : Mathf.Max(0.5f, cfg.step);
                    var heights = a.heights != null && a.heights.Length > 0 ? a.heights : cfg.heights;
                    float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue;
                    for (int i = 0; i + 1 < a.xz.Length; i += 2)
                    {
                        x0 = Mathf.Min(x0, a.xz[i]); x1 = Mathf.Max(x1, a.xz[i]);
                        z0 = Mathf.Min(z0, a.xz[i + 1]); z1 = Mathf.Max(z1, a.xz[i + 1]);
                    }
                    float yMin = float.MaxValue, yMax = float.MinValue;
                    // grid aligned to multiples of the step, so neighbouring areas share probe columns
                    for (float x = Mathf.Ceil(x0 / step) * step; x <= x1 + 1e-3f; x += step)
                        for (float z = Mathf.Ceil(z0 / step) * step; z <= z1 + 1e-3f; z += step)
                        {
                            if (!DescentUtil.InPolygon(x, z, a.xz)) continue;
                            if (!Physics.Raycast(new Vector3(x, cfg.ray_top, z), Vector3.down, out var hit, cfg.ray_top * 2f, groundMask, QueryTriggerInteraction.Ignore))
                            { noGround++; continue; }
                            foreach (var h in heights)
                            {
                                var p = new Vector3(x, hit.point.y + h, z);
                                if (Physics.CheckSphere(p, cfg.clearance, ~0, QueryTriggerInteraction.Ignore)) { blocked++; continue; }
                                if (layer >= 0 && Enclosed(p, 1 << layer)) { enclosed++; continue; }
                                pts.Add(p);
                                yMin = Mathf.Min(yMin, p.y); yMax = Mathf.Max(yMax, p.y);
                            }
                        }
                    if (yMin > yMax) { yMin = 0f; yMax = 10f; }
                    var ab = new Bounds(new Vector3((x0 + x1) / 2f, (yMin + yMax) / 2f, (z0 + z1) / 2f), new Vector3(x1 - x0, yMax - yMin, z1 - z0));
                    if (!anyBounds) { all = ab; anyBounds = true; } else all.Encapsulate(ab);
                    if (a.reflection && !explicitProbes)
                    {
                        float hgt = Mathf.Max(4f, a.reflection_height);
                        Reflection(probesRoot, "RP_" + (string.IsNullOrEmpty(a.name) ? "area" : a.name),
                            new Vector3(ab.center.x, yMin - 0.5f + hgt / 2f, ab.center.z), new Vector3(ab.size.x + 2f, hgt, ab.size.z + 2f), 128, 1, true);
                    }
                }
                // reflection probes at the points listed in the file
                if (explicitProbes)
                    foreach (var r in cfg.reflection_probes)
                    {
                        if (r.xz == null || r.xz.Length < 2) continue;
                        float ry = r.y;                                  // scenery without colliders (the junction behind the posts): the file gives the height itself
                        if (ry == 0f)
                        {
                            if (!Physics.Raycast(new Vector3(r.xz[0], cfg.ray_top, r.xz[1]), Vector3.down, out var rhit, cfg.ray_top * 2f, groundMask, QueryTriggerInteraction.Ignore))
                            { badReflection.Add(r.name + " (no ground)"); continue; }
                            ry = rhit.point.y + r.above_ground;
                        }
                        var rp = new Vector3(r.xz[0], ry, r.xz[1]);
                        if (layer >= 0 && Enclosed(rp, 1 << layer)) badReflection.Add(r.name + " (inside a closed model)");
                        var rs = r.size != null && r.size.Length >= 3 ? new Vector3(r.size[0], r.size[1], r.size[2]) : new Vector3(36f, 44f, 36f);
                        Reflection(probesRoot, "RP_" + r.name, rp, rs, Mathf.Max(16, r.resolution), r.importance, r.box);
                    }
                // probe positions listed by assets (scenery outside the walk areas that is lit by probes)
                var num = new System.Text.RegularExpressions.Regex(@"\[\s*(-?[0-9.eE+-]+)\s*,\s*(-?[0-9.eE+-]+)\s*,\s*(-?[0-9.eE+-]+)\s*\]");
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var seen = new System.Collections.Generic.HashSet<Vector3Int>();
                if (System.IO.Directory.Exists("_Descent/blender/assets"))
                    foreach (var file in System.IO.Directory.GetFiles("_Descent/blender/assets", "probes.json", System.IO.SearchOption.AllDirectories))
                    {
                        // the folder "vista_bridge_cables" belongs to the group "Vista_BridgeCables": compare without
                        // case and underscores (a case-sensitive StartsWith silently skipped such files until 2026-12-12)
                        string asset = Norm(System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file)));
                        bool present = false;
                        foreach (Transform c in root.transform) if (Norm(c.name).StartsWith(asset)) { present = true; break; }
                        if (!present) continue;
                        string text = System.IO.File.ReadAllText(file);
                        int at = text.IndexOf("\"probes\"", System.StringComparison.Ordinal);
                        if (at < 0) continue;
                        foreach (System.Text.RegularExpressions.Match m in num.Matches(text, at))
                        {
                            var p = new Vector3(float.Parse(m.Groups[1].Value, inv), float.Parse(m.Groups[2].Value, inv), float.Parse(m.Groups[3].Value, inv));
                            if (layer >= 0 && Enclosed(p, 1 << layer)) { enclosed++; continue; }
                            // two files may list the same point; coincident probes break the tetrahedra
                            if (!seen.Add(new Vector3Int(Mathf.RoundToInt(p.x * 5f), Mathf.RoundToInt(p.y * 5f), Mathf.RoundToInt(p.z * 5f)))) continue;
                            pts.Add(p); outdoor++;
                        }
                    }
            }
            finally { Object.DestroyImmediate(test); Physics.SyncTransforms(); }
            // objects that asked for a probe of their own above their top (placement key probe_above)
            int above = 0;
            var worldRoot = GameObject.Find("/" + DescentSceneBuilder.RootName);
            if (worldRoot != null)
                foreach (var t in worldRoot.GetComponentsInChildren<Transform>(true))
                    if (t.name == DescentSceneBuilder.ProbeAboveName) { pts.Add(t.position); above++; }
            var lpg = probesRoot.AddComponent<LightProbeGroup>();
            lpg.probePositions = pts.ToArray();
            string crowns = LookConfig.Load().bake.tree_casters ? " " + DescentBakeCasters.AnchorCrowns() : DescentBakeCasters.ClearAnchors();
            if (anyBounds)
            {
                var c = all.center;
                Reflection(probesRoot, "RP_Global", new Vector3(c.x, c.y + 20f, c.z), new Vector3(all.size.x + 200f, all.size.y + 120f, all.size.z + 200f), explicitProbes ? 256 : 128, 0, false);
            }
            return $"[Descent] {pts.Count} light probes over {cfg.areas.Length} walk areas ({outdoor} from assets' probes.json, {above} above objects that asked for one; left out: {enclosed} inside closed models, " +
                   $"{blocked} touching colliders, {noGround} grid columns without ground under them), {probesRoot.GetComponentsInChildren<ReflectionProbe>().Length} reflection probes" + crowns +
                   (badReflection.Count > 0 ? "; REFLECTION PROBES TO MOVE: " + string.Join(", ", badReflection) : "");
        }

        static string Norm(string s) => s.Replace("_", "").ToLowerInvariant();

        // A probe inside a closed model is baked black, and whatever takes its light from it turns black (a boarded
        // windmill body in another world, 2026-11-29). CheckSphere does not find such a probe, because a mesh
        // collider is hit only near its surface and many models have no collider at all. So every static mesh that
        // takes part in the bake gets a temporary mesh collider on a free layer, and a point from which at least three
        // rays leave through back faces (the inside of a closed model) gets no probe.
        static readonly Vector3[] Dirs =
        {
            Vector3.up, Vector3.down, Vector3.left, Vector3.right, Vector3.forward, Vector3.back,
            new Vector3(1, 0, 1).normalized, new Vector3(1, 0, -1).normalized, new Vector3(-1, 0, 1).normalized, new Vector3(-1, 0, -1).normalized,
        };

        public static int FreeLayer()
        {
            for (int i = 31; i >= 8; i--) if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
            return -1;
        }

        public static GameObject BuildTestColliders(int layer)
        {
            var root = new GameObject("_ProbeTest") { hideFlags = HideFlags.DontSave };
            if (layer < 0) return root;
            foreach (var mr in Object.FindObjectsOfType<MeshRenderer>())
            {
                if (!mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                if (!GameObjectUtility.AreStaticEditorFlagsSet(mr.gameObject, StaticEditorFlags.ContributeGI)) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                var go = new GameObject("c") { layer = layer, hideFlags = HideFlags.DontSave };
                go.transform.SetParent(root.transform, false);
                go.transform.SetPositionAndRotation(mf.transform.position, mf.transform.rotation);
                go.transform.localScale = mf.transform.lossyScale;
                go.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
            }
            Physics.SyncTransforms();
            return root;
        }

        public static bool Enclosed(Vector3 p, int mask)
        {
            bool prev = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = true;
            int back = 0;
            try
            {
                foreach (var d in Dirs)
                    if (Physics.Raycast(p, d, out var hit, 80f, mask, QueryTriggerInteraction.Ignore) && Vector3.Dot(hit.normal, d) > 0f) back++;
            }
            finally { Physics.queriesHitBackfaces = prev; }
            // A model built of closed solids (boards, posts) shows front faces inside as well, so a majority rule fails
            // there; three rays out through back faces mean the point is inside some closed shell (checked against a
            // bake in another world: 143 of the 157 probes that baked black found, 3 false finds).
            return back >= 3;
        }

        static void Reflection(GameObject parent, string name, Vector3 center, Vector3 size, int res, int importance, bool box)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent.transform, false);
            go.transform.position = center;
            var rp = go.AddComponent<ReflectionProbe>();
            rp.mode = UnityEngine.Rendering.ReflectionProbeMode.Baked;
            rp.size = size;
            rp.resolution = res;
            rp.importance = importance;
            rp.boxProjection = box;
            rp.hdr = true;
            rp.blendDistance = box ? 1f : 4f;
            // as far as the visitor's camera sees: with 1000 m the far city and the river were missing from reflections
            rp.farClipPlane = Mathf.Max(1000f, Mathf.Max(size.magnitude, LookConfig.Load().camera.far_clip));
        }
    }
}
