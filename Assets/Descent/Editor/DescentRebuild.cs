using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Whole rebuild chain after asset changes: Build All → photographic look → lightmaps → occlusion culling → save.
    /// Baking runs in the background; poll Status / Busy or _Descent/review/rebuild_log.txt (last line "DONE ..." / "FAILED ...").
    public static class DescentRebuild
    {
        public static string Status = "idle";
        public static bool Busy;
        static DateTime started, occlusionStarted;

        static string LogPath => Path.Combine(Directory.GetCurrentDirectory(), "_Descent/review/rebuild_log.txt");

        static void Log(string msg)
        {
            Status = msg;
            Debug.Log("[DescentRebuild] " + msg);
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath));
            File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss ") + msg + "\n");
        }

        [MenuItem("Descent/Bake/1. Scene And Light")]
        public static void Menu() => Start(true, false);

        /// build: Build All first (otherwise only bake); groundHeight: re-bake the ground height map (ground changed).
        public static string Start(bool build, bool groundHeight)
        {
            if (Busy) return "already running: " + Status;
            Busy = true;
            DescentUtil.HoldImports(true);
            started = DateTime.Now;
            File.WriteAllText(LogPath, "");
            try
            {
                if (build) Log(DescentBuild.BuildAll());
                if (groundHeight) Log(DescentLook.BakeGroundHeight());
                Log(DescentLook.Apply());
                string shafts = DescentSunShafts.Build(); Log(shafts);
                Log(DescentUnderlay.Build());
                Log(DescentDepthFirstBuild.Build());   // known depth laid under the picture, cubes for the players
                if (shafts.Contains("ERROR")) throw new Exception(shafts);   // before the long bake
                EditorSceneManager.SaveOpenScenes();
                Lightmapping.bakeCompleted -= OnBakeCompleted;
                Lightmapping.bakeCompleted += OnBakeCompleted;
                if (LookConfig.Load().bake.tree_casters) Log(DescentBakeCasters.Create());
                if (!Lightmapping.BakeAsync()) { Fail("lightmap bake did not start"); return Status; }
                Log("baking lightmaps");
            }
            catch (Exception e) { Fail(e.GetType().Name + ": " + e.Message); }
            return Status;
        }

        static void OnBakeCompleted()
        {
            Lightmapping.bakeCompleted -= OnBakeCompleted;
            string casters = DescentBakeCasters.Remove(); if (casters != "") Log(casters);
            Log($"lightmaps done ({(DateTime.Now - started).TotalSeconds:F0} s), {LightmapSettings.lightmaps.Length} lightmaps");
            EditorSceneManager.SaveOpenScenes();
            StaticOcclusionCulling.GenerateInBackground();
            occlusionStarted = DateTime.Now;
            Log("baking occlusion culling");
            EditorApplication.update -= PollOcclusion;
            EditorApplication.update += PollOcclusion;
        }

        static void PollOcclusion()
        {
            if (StaticOcclusionCulling.isRunning) return;
            // the data size is published a little after isRunning drops
            if (StaticOcclusionCulling.umbraDataSize < 1024 && (DateTime.Now - occlusionStarted).TotalSeconds < 120) return;
            EditorApplication.update -= PollOcclusion;
            long occlusionKb = StaticOcclusionCulling.umbraDataSize / 1024;   // read before the save: right after it the editor reports 0 for a while
            EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            EditorSceneManager.SaveOpenScenes();
            Busy = false;
            DescentUtil.HoldImports(false);
            Log($"DONE in {(DateTime.Now - started).TotalSeconds:F0} s, occlusion data {occlusionKb} KB");
        }

        static void Fail(string msg)
        {
            Busy = false;
            DescentUtil.HoldImports(false);
            DescentBakeCasters.Remove();
            Log("FAILED: " + msg);
        }
    }
}
