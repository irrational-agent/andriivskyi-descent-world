using System.IO;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// The light maps, the far copies of the houses, the shadow tiles, the visibility map and the arrays of leaf pictures are made by bakes that
    /// take a strong graphics card and hours, and they are too big for git. They come as an archive with every release (README.md). Without
    /// them the scene opens, but the light is wrong and it runs slowly, so whoever opens such a copy is told once.
    [InitializeOnLoad]
    static class DescentBaked
    {
        static readonly string[] Parts = { "Assets/Descent/Scenes/Descent/LightingData.asset", "Assets/Descent/Scenes/visibility_map.bytes", "Assets/Descent/ShadowTiles/tiles.asset", "Assets/Descent/Far", "Assets/Descent/Materials/Frame/LeafPictures.asset", "_Descent/review/shadow_tiles_stamp.txt" };

        static DescentBaked() { EditorApplication.update += Once; }

        /// Not delayCall: it waits as long as the window of Unity is not in front.
        static void Once() { if (EditorApplication.isCompiling || EditorApplication.isUpdating) return; EditorApplication.update -= Once; Tell(); }

        static void Tell()
        {
            if (SessionState.GetBool("Descent.BakedTold", false)) return; SessionState.SetBool("Descent.BakedTold", true);
            string gone = ""; foreach (var p in Parts) if (!File.Exists(p) && !Directory.Exists(p)) gone += "\n" + p; if (gone == "") return;
            string s = "The baked data is not in this copy, so the light will look wrong and the scene will run slowly.\n\nDownload the archive with the baked data from the newest release on GitHub, close Unity and unpack the archive into the folder of the project. README.md tells more.";
            Debug.LogWarning("[Descent] " + s + "\n\nMissing:" + gone); if (!Application.isBatchMode) EditorUtility.DisplayDialog("Andriivskyi Descent", s, "OK");
        }
    }
}
