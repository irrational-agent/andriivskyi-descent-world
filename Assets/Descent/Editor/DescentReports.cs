using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Descent.EditorTools
{
    /// The scene object /WorldBugs: the U# behaviour WorldBugsPose writes where the visitor stands and looks into VRChat's log on their own PC,
    /// from where the World Bugs program (https://github.com/irrational-agent/vrc-world-bugs, the script is a copy of the one there) puts it into a report
    /// about a bug. Nothing goes over the network. Every build gives it its own time as the version of the world, so a report tells which
    /// upload the bug was seen in. Idempotent.
    public static class DescentReports
    {
        public const string ObjectName = "WorldBugs";

        /// version null: the one that is there stays.
        public static string Apply(string version = null)
        {
            string prog = DescentVisibilityBake.EnsureProgram(nameof(WorldBugsPose)); if (prog.StartsWith("ERROR")) return "places in the log: " + prog;
            var go = GameObject.Find("/" + ObjectName); if (go == null) go = new GameObject(ObjectName);
            var u = go.GetComponent<WorldBugsPose>(); if (u == null) u = UdonSharpComponentExtensions.AddUdonSharpComponent<WorldBugsPose>(go);
            if (version != null) u.worldVersion = version;
            UdonSharpEditorUtility.CopyProxyToUdon(u); EditorUtility.SetDirty(u);
            var ub = UdonSharpEditorUtility.GetBackingUdonBehaviour(u); if (ub != null) EditorUtility.SetDirty(ub);
            EditorSceneManager.MarkSceneDirty(go.scene);
            return $"places in the log: version \"{u.worldVersion}\", every {u.interval} s at most; {prog}; Udon behaviour {(ub != null ? "ok" : "MISSING")}";
        }
    }
}
