using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// One entry point for the whole scene build: materials → placements (geometry) → seats.
    /// Lights, probes, look and bake are separate steps (DescentRebuild, snippets rebuild.cs / rebuild_bake.cs).
    public static class DescentBuild
    {
        [MenuItem("Descent/Build All (materials, scene, seats)")]
        public static void Menu() => Debug.Log(BuildAll());

        public static string BuildAll()
        {
            var sb = new StringBuilder();
            DescentVisibilityBake.Remove();   // it points at renderers that are made anew here; bake it again afterwards
            if (File.Exists("_Descent/materials.json") || Directory.Exists("_Descent/materials.d")) sb.AppendLine(DescentMaterialLibrary.Build());
            if (File.Exists("_Descent/placements.json") || Directory.Exists("_Descent/placements.d")) sb.AppendLine(DescentSceneBuilder.Build(null));
            if (Directory.Exists("_Descent/seats.d")) sb.AppendLine(DescentSeats.Build());
            if (File.Exists(DescentAudio.File_)) sb.AppendLine(DescentAudio.Build());
            return sb.ToString();
        }
    }
}
