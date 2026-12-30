using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Builds the world from _Descent/placements.json + _Descent/placements.d/*.json into the open scene under the root
    /// "Descent". Each group becomes "Descent/<group>" and is fully rebuilt on every run (idempotent).
    /// Asset paths are relative to Assets/Descent/ (models or prefabs); pos / rot / scale are Unity values
    /// (x east, y up, z north; a Blender point (x, y, z) of the asset lands at pos + (x, z, y)).
    public static class DescentSceneBuilder
    {
        public const string JsonPath = "_Descent/placements.json";
        public const string RootName = "Descent";

        [Serializable]
        public class Item
        {
            public string asset = "";
            public string name = "";
            public float[] pos = new float[0];
            public float[] rot = new float[0];
            public float[] scale = new float[0];
            // > 0: every level of the object that is lit by probes takes its light from a probe of its own, this many
            // metres above the top of the object (an umbrella or a tent roof: the centre of its bounds lies under the
            // canvas in its own shadow, so the far levels would go dark while the lightmapped LOD0 is white)
            public float probe_above = 0f;
            // "M_Of_The_Model=M_Other": this object shows another material there (one car body in several colours,
            // each with a number plate of its own)
            public string[] materials = new string[0];
        }

        [Serializable]
        public class Group
        {
            public string name = "";
            public bool @static = true;
            public string collider = "keep";       // keep | mesh | box | none | snap (a mesh collider only while the scene is built, for snap_to_ground)
            public float lightmap_scale = 1f;
            public bool lightmapped = true;         // false: lit by light probes only
            public bool cast_shadows = true;
            public string layer = "";               // default: "Environment" for Ground_* groups, else "Default"
            public bool batching = true;            // false: no copy of the mesh in the static batches (few big meshes used several times)
            public bool snap_to_ground = false;     // pos[1] = offset above the ground (raycast onto Ground_* colliders)
            public Item[] items = new Item[0];
        }

        public const string GroundLayer = "Environment";

        [Serializable]
        class Placements { public Group[] groups = new Group[0]; }

        [MenuItem("Descent/Build Scene From Placements")]
        public static void BuildMenu() => Build(null);

        /// onlyGroups: comma-separated group names to rebuild (null/empty = all).
        public static string Build(string onlyGroups)
        {
            // _Descent/placements.json + every fragment _Descent/placements.d/*.json (group names must be unique).
            var files = new System.Collections.Generic.List<string>();
            string full = Path.Combine(Directory.GetCurrentDirectory(), JsonPath);
            if (File.Exists(full)) files.Add(full);
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "_Descent/placements.d");
            if (Directory.Exists(dir))
            {
                var frags = Directory.GetFiles(dir, "*.json");
                Array.Sort(frags, StringComparer.Ordinal);
                files.AddRange(frags);
            }
            var groups = new System.Collections.Generic.List<Group>();
            foreach (var f in files)
            {
                var d = JsonUtility.FromJson<Placements>(File.ReadAllText(f));
                if (d?.groups != null) groups.AddRange(d.groups);
            }
            var filter = string.IsNullOrEmpty(onlyGroups) ? null : onlyGroups.Split(',');
            var root = GameObject.Find("/" + RootName) ?? new GameObject(RootName);
            int count = 0, missing = 0, snapped = 0, snapMiss = 0, reimported = 0;
            var checkedUv = new System.Collections.Generic.HashSet<string>();
            probeLit = 0; lightmapTexels = 0; proxyVolumes = 0;
            var missingList = new System.Collections.Generic.HashSet<string>();
            var snapMissList = new System.Collections.Generic.List<string>();
            // Ground first, so that snapping groups can raycast onto it.
            groups.Sort((a, b) => IsGround(b).CompareTo(IsGround(a)));
            var snapOnly = new System.Collections.Generic.List<Collider>();     // ground nobody walks on: things are set down on it, then its colliders go
            if (filter != null) snapOnly.AddRange(SnapColliders(groups.Where(g => Array.IndexOf(filter, g.name) < 0)));      // also when only a part of the scene is built
            bool synced = false;
            int groundMask = LayerMask.GetMask(GroundLayer);
            foreach (var g in groups)
            {
                if (filter != null && Array.IndexOf(filter, g.name) < 0) continue;
                var old = root.transform.Find(g.name);
                if (old) UnityEngine.Object.DestroyImmediate(old.gameObject);
                var gro = new GameObject(g.name);
                gro.transform.SetParent(root.transform, false);
                string layerName = string.IsNullOrEmpty(g.layer) ? (IsGround(g) ? GroundLayer : "Default") : g.layer;
                int layer = LayerMask.NameToLayer(layerName);
                if (g.snap_to_ground && !synced) { Physics.SyncTransforms(); synced = true; }
                foreach (var it in g.items)
                {
                    if (checkedUv.Add(it.asset) && DescentLightmapUV.EnsureCurrent("Assets/Descent/" + it.asset)) reimported++;
                    var src = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Descent/" + it.asset);
                    if (src == null) { missing++; missingList.Add(it.asset); continue; }
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(src, gro.transform);
                    if (!string.IsNullOrEmpty(it.name)) go.name = it.name;
                    if (it.pos.Length == 3)
                    {
                        var p = new Vector3(it.pos[0], it.pos[1], it.pos[2]);
                        if (g.snap_to_ground)
                        {
                            if (Physics.Raycast(new Vector3(p.x, 1000f, p.z), Vector3.down, out var hit, 2000f, groundMask, QueryTriggerInteraction.Ignore))
                            { p.y = hit.point.y + it.pos[1]; snapped++; }
                            else { snapMiss++; if (snapMissList.Count < 8) snapMissList.Add($"{g.name}/{it.asset} at {p.x:F1},{p.z:F1}"); }
                        }
                        go.transform.localPosition = p;
                    }
                    if (it.rot.Length == 3) go.transform.localEulerAngles = new Vector3(it.rot[0], it.rot[1], it.rot[2]);
                    if (it.scale.Length == 3) go.transform.localScale = new Vector3(it.scale[0], it.scale[1], it.scale[2]);
                    else if (it.scale.Length == 1) go.transform.localScale = Vector3.one * it.scale[0];
                    Configure(go, g, layer);
                    if (g.collider == "snap") AddSnap(go, snapOnly);
                    SwapMaterials(go, it.materials);
                    ApplyLods(go, g);
                    if (!g.name.StartsWith("Veg") && !g.name.StartsWith("veg_") && !g.name.StartsWith("trees_")) ProxyVolume(go);
                    if (it.probe_above > 0f) ProbeAbove(go, it.probe_above);
                    count++;
                }
                if (IsGround(g)) { Physics.SyncTransforms(); synced = true; }
            }
            foreach (var c in snapOnly) if (c) UnityEngine.Object.DestroyImmediate(c);
            EditorSceneManager.MarkSceneDirty(root.scene);
            bool posters = groups.Exists(g => g.name.StartsWith(DescentPoster.Groups) && (filter == null || Array.IndexOf(filter, g.name) >= 0));
            string stands = posters || filter == null ? "; " + DescentPoster.Build(groups.ConvertAll(g => g.name)) : "";   // the stands do not stay under /Descent
            string msg = $"[Descent] Placed {count} objects, snapped {snapped} (no ground under {snapMiss}); lightmap UVs: {reimported} models imported again, {lightmapTexels / 1000} thousand texels asked, {probeLit} renderers too fine for a lightmap are lit by probes, {proxyVolumes} objects with a probe proxy volume"
                + (missing > 0 ? $"; {missing} missing assets: {string.Join(", ", missingList)}" : "")
                + (snapMiss > 0 ? "; no ground under: " + string.Join("; ", snapMissList) : "") + stands;
            Debug.Log(msg);
            return msg;
        }

        static void AddSnap(GameObject go, System.Collections.Generic.List<Collider> to)
        {
            foreach (var mf in go.GetComponentsInChildren<MeshFilter>()) { var mc = mf.gameObject.AddComponent<MeshCollider>(); mc.sharedMesh = mf.sharedMesh; to.Add(mc); }
        }

        /// Colliders for the ground that has them only while things are set down on it. Whoever asks for them destroys them again.
        public static System.Collections.Generic.List<Collider> SnapColliders(System.Collections.Generic.IEnumerable<Group> groups)
        {
            var res = new System.Collections.Generic.List<Collider>(); var root = GameObject.Find("/" + RootName); if (root == null) return res;
            foreach (var g in groups) { var t = g.collider == "snap" ? root.transform.Find(g.name) : null; if (t != null) AddSnap(t.gameObject, res); }
            Physics.SyncTransforms(); return res;
        }

        static void SwapMaterials(GameObject go, string[] pairs)
        {
            foreach (var pair in pairs)
            {
                int eq = pair.IndexOf('=');
                if (eq < 1) { Debug.LogError("[Descent] " + go.name + ": material pair without '=': " + pair); continue; }
                string from = pair.Substring(0, eq).Trim(), to = pair.Substring(eq + 1).Trim();
                var m = AssetDatabase.LoadAssetAtPath<Material>("Assets/Descent/Materials/" + to + ".mat");
                if (m == null) { Debug.LogError("[Descent] " + go.name + ": no material " + to); continue; }
                bool any = false;
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    var ms = r.sharedMaterials; bool ch = false;
                    for (int i = 0; i < ms.Length; i++) if (ms[i] != null && ms[i].name == from) { ms[i] = m; ch = true; }
                    if (ch) { r.sharedMaterials = ms; any = true; }
                }
                if (!any) Debug.LogError("[Descent] " + go.name + ": the model has no material " + from);
            }
        }

        static bool IsGround(Group g) => g.name.StartsWith("Ground_");

        // occluders: the ground (Ground_*) and buildings (groups named Bld* / bld_*, without trees in them); also any
        // group whose name ends with "_Occluder". Leaf cards and thin props would make holes and slow the bake.
        public static bool IsOccluderGroup(string name) =>
            (name.StartsWith("Ground_") && name != "Ground_WorldBounds") ||
            (name.StartsWith("Bld", System.StringComparison.OrdinalIgnoreCase) && !name.Contains("Trees")) ||
            name.EndsWith("_Occluder");

        /// Distances (m, before QualitySettings.lodBias, which is 2 in "VRC High") at which each LOD ends;
        /// the last value is the cull distance of the last LOD. They are set for a 60° vertical FOV (desktop): in VR
        /// (≈100° per eye) an object covers less of the screen and every switch happens ≈2× closer, so with bias 2
        /// the table value is roughly the VR distance and twice that on desktop.
        static float[] LodDistances(Group g)
        {
            string n = g.name;
            if (n.StartsWith("veg_")) return new[] { 20f, 45f, 120f };
            if (n.StartsWith("bld_") || n.StartsWith("lm_")) return new[] { 45f, 125f, 750f };
            if (n.Contains("Mistletoe") || n.Contains("Omela")) return new[] { 25f, 60f };
            if (n.Contains("LawnGrass")) return new[] { 16f };       // one LOD
            if (n.StartsWith("Clutter_Small")) return new[] { 10f, 25f };
            // soft dark patches under posts and bins, and stickers: a visitor reads them only close by, and each is a
            // blended draw of its own, so they are dropped at 28 m (they switch at once: the decal shader has no fade)
            if (n == "Props_Contact" || n == "Props_ContactFixed" || n == "Props_S3_Contact" || n == "Props_Alley17_Contact" || n == "Props_South_Contact" || n == "Props_PosterStandContact" || n == "Props_Stickers") return new[] { 8f, 16f, 28f };
            if (n.Contains("GrassWeeds")) return new[] { 8f, 18f };
            if (n.Contains("Grass")) return new[] { 6f, 14f };
            if (n.StartsWith("VegSward_LinkLawn")) return new[] { 12f, 26f, 62f };       // way under the hill (review/link): these three stand before the lines of VegSward and VegS
            if (n.StartsWith("VegShrubs_LinkScreen")) return new[] { 22f, 48f, 260f };
            if (n.StartsWith("VegShrubs_Link")) return new[] { 14f, 32f, 160f };
            // tufts along the crest of the church mound: they make its outline ragged as seen from the bend, 70 m away
            if (n.StartsWith("VegSward")) return new[] { 8f, 20f, 110f };
            if (n.StartsWith("VegS")) return new[] { 8f, 20f, 60f };
            // park trees: full detail to ≈24 m in VR (≈50 m on desktop); LOD0 is only 5–7k tris per tree
            // The last level is a few crossed cards. On a visitor's client (LOD scale about 1 and a wide
            // view) it showed from about 90 m and read as flat dark cards from the terrace, so the cards now start
            // at 220 m (about 110 m in a headset at LOD scale 1) and the far trees stay to 900 m.
            if (n.StartsWith("Veg")) return new[] { 25f, 55f, 220f, 900f };
            if (n.StartsWith("Bld")) return new[] { 45f, 125f, 750f };
            // the church is what visitors come for and they are never further than ~120 m from it: full detail
            // over the whole walk zone (its LOD1 is lit by probes, so a nearer switch also changes the light)
            if (n.StartsWith("Monument_Church")) return new[] { 90f, 220f, 3000f };
            if (n.StartsWith("Monument") || n.StartsWith("Sculpture")) return new[] { 25f, 60f, 200f };
            if (n.StartsWith("Transport") || n.StartsWith("Tram")) return new[] { 30f, 80f, 400f };
            // fence grilles: real bars only close by (≈11 m in VR), then one blended card per bay
            if ((n.StartsWith("GroundFence") && n.EndsWith("Grille")) || n == "GroundStairs_WoodRail" || n == "GroundFence_BendRail") return new[] { 5.5f, 30f, 120f };
            // parked cars, second generation: 50 thousand triangles close by
            if (n == "Props_Hill_Cars") return new[] { 7f, 15f, 40f, 260f };
            // way under the hill (review/link).  Lightmapped ones (stairs deck, canopy, pavilion) keep LOD0 to LightmappedLod0 all the same
            if (n == "Props_Link_Cars") return new[] { 7f, 15f, 40f, 260f };
            if (n.StartsWith("Props_Link_Lamps")) return new[] { 12f, 35f, 220f };
            if (n.StartsWith("Props_Link_Masts")) return new[] { 15f, 60f, 300f };
            if (n.StartsWith("Props_Link_Benches")) return new[] { 9f, 24f, 110f };
            if (n.StartsWith("Props_Link_Small")) return new[] { 7f, 20f, 80f };
            if (n.StartsWith("Props_Link_Rails")) return new[] { 14f, 34f, 180f };
            if (n.StartsWith("Props_Link_Gate")) return new[] { 10f, 28f, 120f };
            if (n.StartsWith("Props_Link_Flush")) return new[] { 6f, 15f, 60f };
            if (n.StartsWith("Props_Link_Pavilion")) return new[] { 22f, 55f, 300f };
            if (n.StartsWith("Props_Link_Turf")) return new[] { 16f, 38f, 130f };
            if (n.StartsWith("Props_Link_Canopy")) return new[] { 18f, 45f, 260f };
            if (n.StartsWith("Props_Link_Cart")) return new[] { 9f, 24f, 130f };
            if (n.StartsWith("Link_Stairs")) return new[] { 30f, 65f, 260f };
            if (n == "Props_Hill_Stones_Found") return new[] { 36f, 75f, 220f };      // models 26 m wide, the distance counts from the middle
            if (n.StartsWith("Props_Hill_LimeRing")) return new[] { 12f, 30f, 120f };
            if (n.StartsWith("Props_Hill_Lamps")) return new[] { 12f, 35f, 220f };
            if (n.StartsWith("Props_Hill_Benches")) return new[] { 9f, 24f, 110f };
            if (n.StartsWith("Props_Hill_Small")) return new[] { 7f, 20f, 80f };
            if (n.StartsWith("Props_Hill_Chains")) return new[] { 5f, 14f, 45f };
            if (n.StartsWith("Props_Hill_Stones")) return new[] { 15f, 40f, 180f };
            if (n.StartsWith("Props_Hill_Figures")) return new[] { 9f, 25f, 110f };
            if (n.StartsWith("Props_Hill_Sanctuary")) return new[] { 22f, 60f, 220f };
            if (n.StartsWith("Props_Hill_Mast")) return new[] { 15f, 60f, 400f };
            if (n.StartsWith("Props_Hill_Flush")) return new[] { 6f, 15f, 45f };
            if (n == "Props_South_Cars") return new[] { 7f, 15f, 40f, 260f };       // visitors walk between them; the distances of the line below would add up to 193 thousand triangles
            if (n.StartsWith("Props_") && n.Contains("Cars")) return new[] { 9f, 22f, 60f, 320f };
            // canopies of the Artists' alley: one object is a whole group up to 27 m long, measured from its middle
            if (n.StartsWith("Alley_Canop")) return new[] { 30f, 60f, 170f };
            if (n.StartsWith("Alley_Rail")) return new[] { 30f, 60f, 170f };          // pieces up to 33 m long: the distance counts from the middle
            if (n == "Alley_WallFence") return new[] { 12f, 30f, 140f };
            if (n.StartsWith("Alley_Art")) return new[] { 18f, 45f, 160f };
            // fallen leaves, bracts and dust: one level in chunks up to 43 m wide, so the distance counts from the middle
            // (exactly one number: with more of them a one-level model gets no LODGroup and is never culled)
            if (n.StartsWith("Life_Litter")) return new[] { 38f };
            // cups, books, knitting: six bend tables are one model and its outer tables stand 6.4 m from its middle
            if (n == "Life_Traces_Bend") return new[] { 20f, 24f };
            if (n.StartsWith("Life_Traces")) return new[] { 12f, 18f };
            return new[] { 15f, 35f, 125f };
        }

        /// Re-applies the LOD table to objects already in the scene (no rebuild, so lightmaps and occlusion data stay valid).
        /// groupPrefixes: comma-separated prefixes of group names, e.g. "VegA_,VegB_".
        public static string ReapplyLods(string groupPrefixes)
        {
            var root = GameObject.Find("/" + RootName);
            if (root == null) return "no /" + RootName;
            var prefixes = groupPrefixes.Split(',');
            int objects = 0, groups = 0;
            foreach (Transform gt in root.transform)
            {
                if (Array.Find(prefixes, p => gt.name.StartsWith(p.Trim())) == null) continue;
                var g = new Group { name = gt.name };
                foreach (Transform item in gt) { ApplyLods(item.gameObject, g); objects++; }
                groups++;
            }
            EditorSceneManager.MarkSceneDirty(root.scene);
            return $"[Descent] LODs re-applied: {objects} objects in {groups} groups";
        }

        const float LightmappedLod0 = 230f;   // the walk zone is about 260 m long since stage 3: the church is seen from the junction at 210 m

        static void ApplyLods(GameObject go, Group g)
        {
            var lg = go.GetComponentInChildren<LODGroup>();
            var d = LodDistances(g);
            if (lg == null && d.Length == 1)
            {
                // a single "_LOD0" mesh gets no LODGroup from the importer; one-LOD tables only need the cull distance
                lg = go.AddComponent<LODGroup>();
                lg.SetLODs(new[] { new LOD(0.01f, go.GetComponentsInChildren<Renderer>()) });
                lg.RecalculateBounds();
            }
            if (lg == null) return;
            var lods = lg.GetLODs();
            if (lods.Length == 0) return;
            // Only the first level of an object is lit by the lightmap; the lower ones are lit by probes, which know
            // nothing of the object's own relief and of the sky it hides from itself. A facade with deep relief is
            // then up to twice as bright at a distance as close by, and the visitor sees it change while walking up
            // (No 34, seen from the cafe). So an object whose first level is lightmapped keeps that level over the
            // whole walk zone: the switch moves out to LightmappedLod0 metres (at a 60 degree view and LOD bias 1).
            bool lod0Lightmapped = false;
            foreach (var r in lods[0].renderers) if (r is MeshRenderer && ((MeshRenderer)r).receiveGI == ReceiveGI.Lightmaps) lod0Lightmapped = true;
            if (lod0Lightmapped && lods.Length > 1 && d.Length > 0 && d[0] < LightmappedLod0)
            {
                var far = (float[])d.Clone();
                far[0] = LightmappedLod0;
                for (int i = 1; i < far.Length; i++) far[i] = Mathf.Max(far[i], far[i - 1] * 1.6f);
                d = far;
            }
            var s = go.transform.lossyScale;
            float size = lg.size * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            float k = 2f * Mathf.Tan(30f * Mathf.Deg2Rad);   // vertical FOV 60°
            float prev = 1f;
            for (int i = 0; i < lods.Length; i++)
            {
                float dist = i < lods.Length - 1 ? d[Mathf.Min(i, d.Length - 1)] : d[d.Length - 1];
                float h = Mathf.Clamp(size / (k * dist), 0.0005f, 0.99f);
                if (h >= prev) h = prev * 0.9f;
                lods[i].screenRelativeTransitionHeight = h;
                lods[i].fadeTransitionWidth = 0.15f;
                prev = h;
            }
            if (g.name.StartsWith("Veg") && lods.Length >= 4)
                foreach (var r in lods[lods.Length - 1].renderers)
                    if (r) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // A cross-fade draws two LOD levels at once for half a second and each hides its share of pixels by a dither.
            // Only our own shaders do that (Descent/Foliage, Descent/StandardPlus: "dithercrossfade"). Unity's built-in
            // Standard shader does not: it would draw both levels in full, one inside the other, and the two would flicker
            // where their surfaces coincide. A group with such a material switches LODs at once instead.
            bool fadeOk = true;
            foreach (var lod in lods) foreach (var r in lod.renderers) if (r) foreach (var m in r.sharedMaterials)
                if (m && m.shader && m.shader.name != "Descent/Foliage" && m.shader.name != "Descent/Tree" && m.shader.name != "Descent/Bark" && m.shader.name != "Descent/StandardPlus" && m.shader.name != "Descent/CarPaint") fadeOk = false;
            lg.fadeMode = fadeOk ? LODFadeMode.CrossFade : LODFadeMode.None;
            lg.animateCrossFading = fadeOk;
            lg.SetLODs(lods);
        }

        /// A renderer lit by probes takes its ambient light from one point, the centre of its bounds. For a railing
        /// that runs round a whole terrace, or a lower LOD of a 40 m building, that point may lie inside a wall and
        /// the sunny and the shaded side get the same light. Such a renderer (bounds longer than ProxyMinSize) is lit
        /// through a light probe proxy volume instead: a 3D grid of interpolated probes over the placed object.
        const float ProxyMinSize = 8f;
        static int proxyVolumes;

        public const string ProbeAboveName = "ProbeAnchor_Above";

        /// <summary>An anchor above the top of the object; DescentProbes.Generate puts a light probe there.</summary>
        static void ProbeAbove(GameObject go, float above)
        {
            var rs = go.GetComponentsInChildren<MeshRenderer>(true);
            if (rs.Length == 0) return;
            var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
            var a = new GameObject(ProbeAboveName);
            a.transform.SetParent(go.transform, false);
            a.transform.position = new Vector3(b.center.x, b.max.y + above, b.center.z);
            foreach (var r in rs) r.probeAnchor = a.transform;
        }

        static void ProxyVolume(GameObject go)
        {
            LightProbeProxyVolume vol = null;
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (r.receiveGI != ReceiveGI.LightProbes) continue;
                var b = r.bounds.size;
                if (Mathf.Max(b.x, b.y, b.z) < ProxyMinSize) continue;
                if (vol == null)
                {
                    vol = go.GetComponent<LightProbeProxyVolume>();
                    if (vol == null) vol = go.AddComponent<LightProbeProxyVolume>();
                    vol.boundingBoxMode = LightProbeProxyVolume.BoundingBoxMode.AutomaticLocal;
                    vol.resolutionMode = LightProbeProxyVolume.ResolutionMode.Automatic;
                    vol.probeDensity = 0.3f;                 // one cell per ~3.3 m
                    vol.probePositionMode = LightProbeProxyVolume.ProbePositionMode.CellCenter;
                    // Not Automatic: in play mode and in the VRChat client "Automatic" interpolates every cell of every
                    // volume again each frame (75 volumes = 413 000 probe samples: 122 ms of a frame in the editor,
                    // most of the frame in the client, on all cores). The scene's probes never change, so the volume
                    // is computed once when it loads; "via scripting" does exactly that when nobody calls Update().
                    vol.refreshMode = LightProbeProxyVolume.RefreshMode.ViaScripting;
                    vol.qualityMode = LightProbeProxyVolume.QualityMode.Normal;
                    proxyVolumes++;
                }
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.UseProxyVolume;
                r.lightProbeProxyVolumeOverride = go;
            }
        }

        static int probeLit; static long lightmapTexels;

        static void Configure(GameObject go, Group g, int layer)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            {
                if (layer >= 0) t.gameObject.layer = layer;
                var flags = g.@static
                    ? StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic
                    : 0;
                if (!g.batching) flags &= ~StaticEditorFlags.BatchingStatic;
                // only solid, large geometry occludes (leaf cards and thin props would make holes / slow the bake)
                if (g.@static && IsOccluderGroup(g.name)) flags |= StaticEditorFlags.OccluderStatic;
                if (g.@static && g.lightmapped) flags |= StaticEditorFlags.ContributeGI;
                GameObjectUtility.SetStaticEditorFlags(t.gameObject, flags);
                var r = t.GetComponent<MeshRenderer>();
                if (r)
                {
                    r.shadowCastingMode = g.cast_shadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
                    bool lm = g.lightmapped && g.@static;
                    float scale = g.lightmap_scale;
                    // Lightmap UVs laid out by DescentLightmapUV ask for w x h texels: Unity gives a renderer
                    // (resolution * scale)^2 * area texels, so the scale follows from that. An object whose surface is
                    // mostly smaller than a texel, and every LOD after the first, is lit by probes instead (it still
                    // casts baked shadows).
                    var mf = t.GetComponent<MeshFilter>();
                    var info = lm && mf != null && mf.sharedMesh != null
                        ? DescentLightmapUV.InfoFor(AssetDatabase.GetAssetPath(mf.sharedMesh), mf.sharedMesh.name) : null;
                    if (info != null)
                    {
                        bool lowerLod = t.name.Contains("_LOD") && !t.name.EndsWith("_LOD0");
                        string forced = DescentLightmapUV.LitFor(AssetDatabase.GetAssetPath(mf.sharedMesh));
                        // a decal lies on a lightmapped surface and has to be lit exactly like it
                        bool decal = false;
                        foreach (var dm in r.sharedMaterials) if (dm != null && dm.shader != null && dm.shader.name == "Descent/Decal") decal = true;
                        var cfg = DescentLightmapUV.Settings;
                        var sc = t.lossyScale;
                        float areaHere = info.area * (Mathf.Abs(sc.x * sc.y) + Mathf.Abs(sc.y * sc.z) + Mathf.Abs(sc.z * sc.x)) / 3f;
                        // a big body (e.g. 100 m2 of boarded wall) stays lightmapped even when half of it is narrow
                        // boards: lit by one probe sample it would have no light and shade of its own
                        bool tooFine = info.starved > cfg.probe_share && (areaHere < cfg.probe_max_area || info.starved > 0.8f)
                                       && forced != "lightmap" && !decal;
                        if (tooFine || lowerLod || forced == "probes") { lm = false; probeLit++; }
                        else
                        {
                            var s = t.lossyScale;
                            float k = (Mathf.Abs(s.x * s.y) + Mathf.Abs(s.y * s.z) + Mathf.Abs(s.z * s.x)) / 3f;
                            float res = Lightmapping.lightingSettings != null ? Lightmapping.lightingSettings.lightmapResolution : DescentLightmapUV.Settings.base_density;
                            scale = Mathf.Sqrt((float)info.w * info.h / Mathf.Max(1e-6f, info.area * k)) / Mathf.Max(0.01f, res);
                            lightmapTexels += (long)info.w * info.h;
                        }
                    }
                    r.receiveGI = lm ? ReceiveGI.Lightmaps : ReceiveGI.LightProbes;
                    var so = new SerializedObject(r);
                    var p = so.FindProperty("m_ScaleInLightmap");
                    if (p != null) { p.floatValue = scale; so.ApplyModifiedPropertiesWithoutUndo(); }
                }
            }
            switch (g.collider)
            {
                case "mesh":
                    foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                    {
                        bool lodOk = !mf.name.Contains("_LOD") || mf.name.EndsWith("_LOD0");
                        if (lodOk && !mf.GetComponent<Collider>())
                            mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
                    }
                    break;
                case "box":
                    // Bounds in the instance's LOCAL space (world AABBs would inflate rotated objects).
                    bool any = false;
                    var lb = new Bounds();
                    foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf.sharedMesh == null || mf.name.EndsWith("_COL")) continue;
                        if (mf.name.Contains("_LOD") && !mf.name.EndsWith("_LOD0")) continue;
                        var mb = mf.sharedMesh.bounds;
                        for (int i = 0; i < 8; i++)
                        {
                            var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                            var p = go.transform.InverseTransformPoint(mf.transform.TransformPoint(corner));
                            if (!any) { lb = new Bounds(p, Vector3.zero); any = true; } else lb.Encapsulate(p);
                        }
                    }
                    if (any)
                    {
                        var bc = go.AddComponent<BoxCollider>();
                        bc.center = lb.center;
                        bc.size = lb.size;
                    }
                    break;
                case "none":
                    foreach (var c in go.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(c);
                    break;
            }
        }
    }
}
