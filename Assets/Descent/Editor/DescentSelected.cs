using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Two shortcuts for work on a few things at a time. The scene is made from the files in _Descent/placements.d, so a thing that was only
    /// moved in the scene goes back to its old place with the next build: its numbers have to get into the file.
    public static class DescentSelected
    {
        [System.Serializable] class Placements { public DescentSceneBuilder.Group[] groups = new DescentSceneBuilder.Group[0]; }

        /// The things under /Descent/<group> that are selected, or that the selected parts belong to.
        static List<Transform> Things()
        {
            var res = new List<Transform>();
            foreach (var t in Selection.transforms) { var x = t; while (x.parent != null && !(x.parent.parent != null && x.parent.parent.parent == null && x.parent.parent.name == DescentSceneBuilder.RootName)) x = x.parent; if (x.parent != null && !res.Contains(x)) res.Add(x); }
            return res;
        }

        /// Copies the lines of the selected things, as they stand in the scene now, for a file in _Descent/placements.d.
        [MenuItem("Descent/Selected/Copy As Placements")]
        static void Copy()
        {
            var groups = new Dictionary<string, (string file, DescentSceneBuilder.Group g)>();
            foreach (var f in Directory.GetFiles("_Descent/placements.d", "*.json")) foreach (var g in JsonUtility.FromJson<Placements>(File.ReadAllText(f)).groups) groups[g.name] = (f.Replace('\\', '/'), g);
            string F(float v) => (Mathf.Round(v * 1000f) / 1000f).ToString("0.###", CultureInfo.InvariantCulture); string V(Vector3 v) => "[" + F(v.x) + ", " + F(v.y) + ", " + F(v.z) + "]";
            var lines = new List<string>(); var where = new HashSet<string>(); var ground = DescentSceneBuilder.SnapColliders(groups.Values.Select(x => x.g));
            foreach (var t in Things())
            {
                string asset = AssetDatabase.GetAssetPath(PrefabUtility.GetCorrespondingObjectFromSource(t.gameObject)), dir = "Assets/Descent/"; if (!asset.StartsWith(dir)) { Debug.LogWarning("[Descent] " + t.name + " is not a model of Assets/Descent, left out"); continue; }
                var p = t.localPosition; if (groups.TryGetValue(t.parent.name, out var of)) { where.Add(of.file + ", group " + of.g.name); if (of.g.snap_to_ground && Physics.Raycast(new Vector3(p.x, 1000f, p.z), Vector3.down, out var hit, 2000f, LayerMask.GetMask(DescentSceneBuilder.GroundLayer), QueryTriggerInteraction.Ignore)) p.y -= hit.point.y; }
                var old = of.g == null ? null : of.g.items.FirstOrDefault(i => i.name == t.name); string more = "";   // what the scene does not show stays as it was
                if (old != null && old.probe_above > 0f) more += ", \"probe_above\": " + F(old.probe_above); if (old != null && old.materials.Length > 0) more += ", \"materials\": [" + string.Join(", ", old.materials.Select(m => "\"" + m + "\"")) + "]";
                lines.Add("{\"asset\": \"" + asset.Substring(dir.Length) + "\", \"name\": \"" + t.name + "\", \"pos\": " + V(p) + ", \"rot\": " + V(t.localEulerAngles) + ((t.localScale - Vector3.one).sqrMagnitude < 1e-8f ? "" : ", \"scale\": " + V(t.localScale)) + more + "}");
            }
            foreach (var c in ground) if (c) Object.DestroyImmediate(c);
            if (lines.Count == 0) { Debug.LogWarning("[Descent] Select things under /Descent first."); return; }
            EditorGUIUtility.systemCopyBuffer = string.Join(",\n", lines); Debug.Log("[Descent] Copied " + lines.Count + " for " + string.Join("; ", where) + ":\n" + string.Join(",\n", lines));
        }

        /// Builds the groups of the selected things anew from their files. The rest of the scene keeps its baked light, these groups lose theirs until the next bake.
        [MenuItem("Descent/Selected/Build Their Groups")]
        static void Build()
        {
            var names = Things().Select(t => t.parent.name).Distinct().ToArray(); if (names.Length == 0) { Debug.LogWarning("[Descent] Select things under /Descent first."); return; }
            DescentSceneBuilder.Build(string.Join(",", names));
        }
    }
}
