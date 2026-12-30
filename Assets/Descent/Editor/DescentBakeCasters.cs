using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Tree crowns in the light bake.
    ///
    /// Trees are lit by probes and are not static (their levels of detail cross-fade), so the baker never saw them:
    /// the ground under a lime kept the whole sky in its lightmap, and beyond the realtime shadow distance a tree
    /// threw no shadow at all. Before a bake, Create() puts a still copy of one level of detail of every tree of the
    /// VegTrees_* groups and of the thujas under one root. The copies only contribute to the bake (ContributeGI, lit
    /// by probes, so they take no lightmap texels) and Remove() deletes them when the bake is done. The root is tagged
    /// EditorOnly, so a copy that was left behind never reaches a build.
    ///
    /// A light probe that stands under a crown gets dark once the crown is in the bake, and a tree takes its own light
    /// from the probes nearest to the middle of its crown: it would darken itself, and a tree far from the walk
    /// areas would take the light of whichever edge probe happens to stand under a crown. So every tree gets a probe
    /// of its own one metre above its crown and takes its light from there (Renderer.probeAnchor). That probe also
    /// carries the sun's occlusion for the tree where realtime shadows no longer reach: a tree in the shadow of the
    /// hill or of the church stays in shadow at any distance.
    ///
    /// Switched by look.json "bake": {"tree_casters": true}.
    public static class DescentBakeCasters
    {
        public const string RootName = "BakeOnly_TreeCasters";
        public const string AnchorName = "ProbeAnchor_Crown";

        static bool IsCasterGroup(string n) => n.StartsWith("VegTrees_") || n == "VegShrubs_Thuja";

        /// The trees of the far slopes and woods stand outside the walk areas. With all 482 trees in the bake it ran
        /// out of memory on 2026-12-22, so they are left out unless look.json says "tree_casters_far": true.
        static bool IsFar(string n) => n.Contains("_far_") || n.Contains("trees_wood_");      // also Hill_SW003_far_acer_e: the slope trees of the hill are named after the plan

        /// The material of a caster. A leaf card that is opaque wherever its picture is opaque makes a crown as tight
        /// as a roof: on 2026-12-22 a lawn under a group of trees kept an eighth of its sky light and a wall behind a
        /// row of thujas went black. A real crown lets light through between the leaves and through them. So a leaf
        /// material becomes a Standard material in Fade mode for the baker, which then lets (1 - opacity) of the light
        /// pass every card it crosses (opacity = look.json "bake": {"tree_caster_opacity"}, 1 = as tight as the
        /// picture). Bark and other opaque materials stay as they are.
        static Material BakeMaterial(Material src, float opacity)
        {
            bool leaf = src.shader != null && (src.shader.name == "Descent/Foliage" || src.shader.name == "Descent/Tree");
            if (!leaf || opacity >= 0.999f) return new Material(src) { name = src.name + "_bake", doubleSidedGI = true };
            var m = new Material(Shader.Find("Standard")) { name = src.name + "_bake", doubleSidedGI = true };
            if (src.HasProperty("_MainTex"))
            {
                m.SetTexture("_MainTex", src.GetTexture("_MainTex"));
                m.SetTextureScale("_MainTex", src.GetTextureScale("_MainTex"));
                m.SetTextureOffset("_MainTex", src.GetTextureOffset("_MainTex"));
            }
            var c = src.HasProperty("_Color") ? src.GetColor("_Color") : Color.white;
            m.SetColor("_Color", new Color(c.r, c.g, c.b, opacity));
            m.SetFloat("_Mode", 2f);                       // Fade
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            m.SetInt("_ZWrite", 0);
            m.DisableKeyword("_ALPHATEST_ON"); m.EnableKeyword("_ALPHABLEND_ON"); m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            m.SetFloat("_Glossiness", 0f); m.SetFloat("_Metallic", 0f);
            m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            return m;
        }

        public static string Remove()
        {
            int n = 0;
            foreach (var go in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects())
                if (go.name == RootName) { Object.DestroyImmediate(go); n++; }
            return n > 0 ? "[Descent] bake casters removed" : "";
        }

        public static string Create()
        {
            Remove();
            var world = GameObject.Find("/" + DescentSceneBuilder.RootName);
            if (world == null) return "[Descent] bake casters: no world root";
            var root = new GameObject(RootName) { tag = "EditorOnly" };
            var mats = new Dictionary<Material, Material>();
            int trees = 0, parts = 0, skipped = 0; long tris = 0;
            bool castFar = LookConfig.Load().bake.tree_casters_far;
            float opacity = Mathf.Clamp01(LookConfig.Load().bake.tree_caster_opacity);
            foreach (Transform g in world.transform)
            {
                if (!IsCasterGroup(g.name)) continue;
                foreach (var lg in g.GetComponentsInChildren<LODGroup>(true))
                {
                    var lods = lg.GetLODs();
                    if (lods.Length == 0) continue;
                    // far trees are light already; near trees have a few thousand leaf cards in the first levels,
                    // which would only slow the baker down: their third level keeps the outline of the crown
                    bool far = IsFar(lg.name);
                    if (far && !castFar) { skipped++; continue; }
                    int idx = far ? 0 : Mathf.Min(2, lods.Length - 1);
                    if (!far && lods.Length >= 2 && idx == lods.Length - 1) idx = lods.Length - 2;   // never the flat cards
                    bool any = false;
                    foreach (var r in lods[idx].renderers)
                    {
                        var mr = r as MeshRenderer; if (mr == null) continue;
                        var mf = mr.GetComponent<MeshFilter>(); if (mf == null || mf.sharedMesh == null) continue;
                        var go = new GameObject("c_" + mf.sharedMesh.name);
                        go.transform.SetParent(root.transform, false);
                        go.transform.SetPositionAndRotation(mr.transform.position, mr.transform.rotation);
                        go.transform.localScale = mr.transform.lossyScale;
                        go.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                        var nr = go.AddComponent<MeshRenderer>();
                        var src = mr.sharedMaterials; var dst = new Material[src.Length];
                        for (int i = 0; i < src.Length; i++)
                        {
                            if (src[i] == null) continue;
                            Material m;
                            if (!mats.TryGetValue(src[i], out m))
                            {
                                m = BakeMaterial(src[i], opacity);
                                mats[src[i]] = m;
                            }
                            dst[i] = m;
                        }
                        nr.sharedMaterials = dst;
                        nr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                        nr.receiveGI = ReceiveGI.LightProbes;
                        nr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                        nr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
                        parts++; tris += mf.sharedMesh.triangles.Length / 3; any = true;
                    }
                    if (any) trees++;
                }
            }
            return $"[Descent] bake casters: {trees} trees, {parts} parts, {tris} triangles ({skipped} far trees left out), leaf opacity {opacity:0.00}";
        }

        /// Without tree casters: the trees take their light from the probe net again.
        public static string ClearAnchors()
        {
            var world = GameObject.Find("/" + DescentSceneBuilder.RootName);
            if (world == null) return "";
            foreach (Transform g in world.transform)
            {
                if (!IsCasterGroup(g.name)) continue;
                foreach (var lg in g.GetComponentsInChildren<LODGroup>(true))
                {
                    var old = lg.transform.Find(AnchorName);
                    if (old != null) Object.DestroyImmediate(old.gameObject);
                    foreach (var r in lg.GetComponentsInChildren<MeshRenderer>(true)) r.probeAnchor = null;
                }
            }
            return "";
        }

        /// A probe above the crown of every tree, and the trees' probe anchors. Called by DescentProbes.Generate
        /// after the probes of the walk areas are laid (the positions go into the same LightProbeGroup).
        public static string AnchorCrowns()
        {
            var world = GameObject.Find("/" + DescentSceneBuilder.RootName);
            var pg = Object.FindObjectOfType<LightProbeGroup>();
            if (world == null || pg == null) return "[Descent] crown anchors: no world root or no probe group";
            var list = new List<Vector3>(pg.probePositions);
            int baseCount = list.Count;
            var w2l = pg.transform.worldToLocalMatrix;
            int anchored = 0;
            bool castFar = LookConfig.Load().bake.tree_casters_far;
            foreach (Transform g in world.transform)
            {
                if (!IsCasterGroup(g.name)) continue;
                foreach (var lg in g.GetComponentsInChildren<LODGroup>(true))
                {
                    var old = lg.transform.Find(AnchorName);
                    if (old != null) Object.DestroyImmediate(old.gameObject);
                    var rs = lg.GetComponentsInChildren<MeshRenderer>(true);
                    if (rs.Length == 0) continue;
                    // a far tree casts nothing in the bake, so the probes round it are not darkened: it keeps the probe net
                    if (!castFar && IsFar(lg.name)) { foreach (var r in rs) r.probeAnchor = null; continue; }
                    var b = rs[0].bounds; foreach (var r in rs) b.Encapsulate(r.bounds);
                    var a = new GameObject(AnchorName);
                    a.transform.SetParent(lg.transform, false);
                    a.transform.position = new Vector3(b.center.x, b.max.y + 1f, b.center.z);
                    foreach (var r in rs) r.probeAnchor = a.transform;
                    list.Add(w2l.MultiplyPoint3x4(a.transform.position));
                    anchored++;
                }
            }
            pg.probePositions = list.ToArray();
            return $"[Descent] crown anchors: {anchored} trees take their light from a probe above the crown ({baseCount} + {anchored} probes)";
        }
    }
}
