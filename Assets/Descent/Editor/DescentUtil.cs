using System;
using System.IO;
using UnityEngine;

namespace Descent.EditorTools
{
    public static class DescentUtil
    {
        /// GetComponent returns a "fake null" object in the Editor, so `GetComponent<T>() ?? AddComponent<T>()` never adds.
        public static T GetOrAdd<T>(GameObject go) where T : Component
        {
            var c = go.GetComponent<T>();
            return c != null ? c : go.AddComponent<T>();
        }

        /// While a bake runs nothing may be imported. When the editor window gets the focus it imports whatever changed on disk by
        /// itself; on 2026-12-24 that happened in the middle of a visibility bake (another program was writing models), and from
        /// that moment on every plant was missing in the map.
        public static void HoldImports(bool on)
        {
            if (on == held) return;
            held = on;
            if (on) UnityEditor.AssetDatabase.DisallowAutoRefresh(); else UnityEditor.AssetDatabase.AllowAutoRefresh();
        }
        static bool held;

        /// Writes a file of the project; the same content is left alone. Another program that has the file mapped at that moment
        /// (error 1224) lets go of it within seconds.
        public static void WriteBytes(string path, byte[] data)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length == data.Length && System.Linq.Enumerable.SequenceEqual(System.IO.File.ReadAllBytes(path), data)) return;
                    System.IO.File.WriteAllBytes(path, data); return;
                }
                catch (System.IO.IOException) { if (i == 40) throw; System.Threading.Thread.Sleep(500); }
            }
        }

        /// A PNG with 16 bits per channel, RGBA, rows from the bottom up like SetPixelData. Unity 2022.3 writes such data
        /// (Texture2D.EncodeToPNG, ImageConversion.EncodeArrayToPNG) with 8 bits and says nothing; it reads 16 bits well.
        public static byte[] Png16(ushort[] rgba, int w, int h)
        {
            var lines = new byte[(w * 8 + 1) * h];
            for (int y = 0; y < h; y++)
            {
                int o = y * (w * 8 + 1), s = (h - 1 - y) * w * 4;
                lines[o] = 1;                                  // each byte is stored as the difference to the texel before
                for (int i = 0; i < w * 4; i++)
                {
                    ushort v = rgba[s + i], b = i >= 4 ? rgba[s + i - 4] : (ushort)0;
                    lines[o + 1 + i * 2] = (byte)((v >> 8) - (b >> 8)); lines[o + 2 + i * 2] = (byte)((v & 255) - (b & 255));
                }
            }
            uint a1 = 1, a2 = 0;
            foreach (byte b in lines) { a1 = (a1 + b) % 65521; a2 = (a2 + a1) % 65521; }
            var table = new uint[256];
            for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; table[n] = c; }
            var png = new System.IO.MemoryStream();
            System.Action<uint> be = v => { for (int k = 24; k >= 0; k -= 8) png.WriteByte((byte)(v >> k)); };
            System.Action<string, byte[]> chunk = (name, data) =>
            {
                be((uint)data.Length);
                uint c = 0xFFFFFFFFu; var head = System.Text.Encoding.ASCII.GetBytes(name);
                foreach (byte b in head) c = table[(c ^ b) & 255] ^ (c >> 8);
                foreach (byte b in data) c = table[(c ^ b) & 255] ^ (c >> 8);
                png.Write(head, 0, 4); png.Write(data, 0, data.Length); be(c ^ 0xFFFFFFFFu);
            };
            png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
            chunk("IHDR", new byte[] { (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, 16, 6, 0, 0, 0 });
            var z = new System.IO.MemoryStream(); z.WriteByte(0x78); z.WriteByte(0x9C);
            using (var d = new System.IO.Compression.DeflateStream(z, System.IO.Compression.CompressionLevel.Optimal, true)) d.Write(lines, 0, lines.Length);
            for (int k = 24; k >= 0; k -= 8) z.WriteByte((byte)((a2 << 16 | a1) >> k));
            chunk("IDAT", z.ToArray()); chunk("IEND", new byte[0]);
            return png.ToArray();
        }

        static readonly System.Collections.Generic.Dictionary<string, string> fileIds = new System.Collections.Generic.Dictionary<string, string>();

        /// What a source file holds and how it is imported, as a short text: the same on every computer. AssetDatabase.GetAssetDependencyHash is
        /// not: it also counts what the importer of this computer made of it.
        public static string FileId(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath) || !File.Exists(assetPath)) return "none";
            string meta = assetPath + ".meta", key = assetPath + File.GetLastWriteTimeUtc(assetPath).Ticks + (File.Exists(meta) ? File.GetLastWriteTimeUtc(meta).Ticks : 0), id; if (fileIds.TryGetValue(key, out id)) return id;
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] a; using (var s = File.OpenRead(assetPath)) a = md5.ComputeHash(s);
                byte[] b = File.Exists(meta) ? md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(meta).Replace("\r", ""))) : new byte[0];
                return fileIds[key] = System.BitConverter.ToString(a, 0, 8).Replace("-", "") + System.BitConverter.ToString(b, 0, Math.Min(8, b.Length)).Replace("-", "");
            }
        }

        /// A JSON file of the pipeline folder (path relative to the project root) read into T; a missing or broken
        /// file gives the defaults of T (and a warning for a broken one).
        public static T LoadJson<T>(string relPath) where T : new()
        {
            string full = Path.Combine(Directory.GetCurrentDirectory(), relPath);
            if (!File.Exists(full)) return new T();
            try
            {
                var v = JsonUtility.FromJson<T>(File.ReadAllText(full));
                return v != null ? v : new T();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Descent] " + relPath + ": " + e.Message + " (defaults used)");
                return new T();
            }
        }

        public static Color Hex(string hex, Color fallback)
        {
            return !string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out var c) ? c : fallback;
        }

        public static Vector4 V4(float[] a, Vector4 fallback)
        {
            return a != null && a.Length >= 3 ? new Vector4(a[0], a[1], a[2], a.Length > 3 ? a[3] : 0f) : fallback;
        }

        /// Point (x, z) inside the polygon xz = [x0, z0, x1, z1, ...] (even-odd rule).
        public static bool InPolygon(float x, float z, float[] xz)
        {
            if (xz == null || xz.Length < 6) return false;
            int n = xz.Length / 2;
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = xz[2 * i], zi = xz[2 * i + 1], xj = xz[2 * j], zj = xz[2 * j + 1];
                if ((zi > z) != (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi + 1e-12f) + xi) inside = !inside;
            }
            return inside;
        }
    }

    // ------------------------------------------------------------------ _Descent/look.json
    /// Sun, sky, ambient, fog, grading, camera and bake settings of the world. Every field has a default, so the file
    /// may list only what differs. Read by DescentSky, DescentLook and DescentSceneSetup.
    [Serializable]
    public class LookConfig
    {
        public const string Path = "_Descent/look.json";
        public static LookConfig Load() => DescentUtil.LoadJson<LookConfig>(Path);

        [Serializable] public class Sun { /* "baked": the sun is only in the lightmaps; "mixed": realtime sun (specular, shadows of trees and avatars) with a baked shadowmask */ public string mode = "baked"; public float azimuth = 200f; public float elevation = 45f; public string color = "#FFF1DE"; public float intensity = 2.8f; public float shadow_angle = 0.8f; public float shadow_strength = 1f; public float shadow_normal_bias = 0.3f; }
        /* cloud_layer: path prefix of a cloud layer made by _Descent/tools/make_cloud_layer.py (<prefix>_rgb.hdr and
           <prefix>_alpha.png, lat-long panoramas in the frame of `hdri`); it is laid over the sky after the sun clamp,
           `aureole` and `horizon_gain`. cloud_gain scales its brightness, cloud_tint (linear RGB) its colour. */
        [Serializable] public class Sky { public string cloud_layer = ""; public float cloud_gain = 1f; public float[] cloud_tint = { 1f, 1f, 1f }; public string hdri = ""; public float hdri_clamp = 12f; public float exposure = 1.05f; public float sun_size = 0.04f; public float atmosphere = 1.0f; public string tint = "#7F8FA6"; public string ground = "#5E5850"; public float[] aureole = { 1f, 5f, 45f }; public float[] horizon_gain = { 1f, 3f, 30f }; }
        /* mode "skybox": the ambient light is the visible sky times `intensity` (a clear-sky HDRI gives a deep blue shade).
           mode "trilight": the ambient light is the gradient sky / equator / ground (linear RGB, may exceed 1) and does not
           depend on the visible sky; `intensity` does not act then. The lightmapper bakes whichever is set. */
        [Serializable] public class Ambient { public string mode = "skybox"; public float[] sky = { 0.40f, 0.50f, 0.66f }; public float[] equator = { 0.52f, 0.57f, 0.63f }; public float[] ground = { 0.11f, 0.10f, 0.085f }; public float intensity = 1.6f; public float reflection = 0.85f; }
        /* mode "exp2" (exponential squared: clear nearby, a wall far away) or "exp" (exponential: aerial perspective that grows evenly) */
        /* `linear` (three numbers, linear RGB, may exceed 1) replaces `color` when given: the sky at the horizon is brighter than
           white before tone mapping, and a fog colour that cannot exceed white leaves a dark step where the far land meets the sky. */
        [Serializable] public class Fog { public bool on = true; public string mode = "exp2"; public float density = 0.0006f; public string color = "#C3D3E4"; public float[] linear = new float[0]; }
        /* distance_shadowmask: static objects within the shadow distance cast realtime shadows (sharp shadows of railings and
           grilles near the visitor); farther away the baked shadow mask is used. The VRChat client starts every world in
           plain Shadowmask mode, so the scene carries the SDK's WorldQualitySettings behaviour that switches it at start. */
        [Serializable] public class Shadows { public bool distance_shadowmask = true; }
        [Serializable] public class Grading { public float exposure = 0.38f; public float temperature = 2f; public float tint = 2f; public float saturation = -8f; public float contrast = 0f; public float[] lift = { 0.97f, 0.99f, 1.04f, 0f }; public float[] gamma = { 1f, 1f, 1f, 0f }; public float[] gain = { 1.01f, 1.0f, 0.99f, 0f }; public float[] shadow_saturation = new float[0]; public float[] hue_sat = new float[0]; public float[] highlight_saturation = { 1f, 0.5f }; public float[] film_curve = new float[0]; public float film_chroma = 0.5f; }
        [Serializable] public class Bloom { public float intensity = 0.35f; public float threshold = 1.3f; public float soft_knee = 0.6f; public float diffusion = 6f; public float clamp = 8f; }
        [Serializable] public class Ao { public float intensity = 0.65f; public float thickness = 1.4f; public string color = "#141210"; }
        [Serializable] public class Cam { public float near_clip = 0.05f; public float far_clip = 6000f; }
        [Serializable] public class Bake { public int texels_per_m = 10; public int max_lightmap = 2048; public int direct_samples = 128; public int indirect_samples = 256; public int environment_samples = 256; public int bounces = 3; public float ao_distance = 0.8f; public float albedo_boost = 1f; public float indirect_scale = 1f; public bool tree_casters = false; public bool tree_casters_far = false; public float tree_caster_opacity = 0.5f; }

        public Sun sun = new Sun();
        public Sky sky = new Sky();
        public Ambient ambient = new Ambient();
        public Fog fog = new Fog();
        public Shadows shadows = new Shadows();
        public Grading grading = new Grading();
        public Bloom bloom = new Bloom();
        public Ao ao = new Ao();
        public Cam camera = new Cam();
        public Bake bake = new Bake();
        /// minX, minZ, sizeX, sizeZ (m) of the ground height map (StandardPlus wall grime), 1 texel per metre
        public float[] ground_rect = { -400f, -400f, 800f, 800f };
    }

    // ------------------------------------------------------------------ _Descent/scene.json
    /// Spawn points and respawn height of the scene (DescentSceneSetup).
    [Serializable]
    public class SceneConfig
    {
        public const string Path = "_Descent/scene.json";
        public static SceneConfig Load() => DescentUtil.LoadJson<SceneConfig>(Path);

        [Serializable] public class Spawn { public float[] pos = { 0f, 0.03f, 0f }; public float yaw = 0f; }
        /// Occlusion culling bake parameters (m). Outdoors a larger smallest occluder keeps the data small.
        [Serializable] public class Occlusion { public float smallest_occluder = 3f; public float smallest_hole = 0.25f; public float backface_threshold = 100f; }
        /// Movement of the visitor (DescentPlayer, the U# behaviour DescentPlayerMotion): full speeds in m/s, the share of
        /// the full speed at the first step, and the seconds the speed takes to grow to the full one and to fall back.
        [Serializable] public class Player { public float walk = 6f; public float run = 10f; public float strafe = 6f; public float jump = 3f; public float start_factor = 0.33f; public float accel_time = 1.2f; public float decel_time = 0.35f; }
        public Spawn[] spawns = { new Spawn() };
        public float respawn_height = -120f;
        public Occlusion occlusion = new Occlusion();
        public Player player = new Player();
    }

    // ------------------------------------------------------------------ _Descent/walk_area.json
    /// Where visitors walk: light probes are placed over these polygons (DescentProbes), check_inside.cs looks for
    /// holes there. xz = [x0, z0, x1, z1, ...] in Unity metres (x east, z north).
    [Serializable]
    public class WalkArea
    {
        public const string Path = "_Descent/walk_area.json";
        public static WalkArea Load() => DescentUtil.LoadJson<WalkArea>(Path);

        [Serializable]
        public class Area
        {
            public string name = "";
            public float[] xz = new float[0];
            public float step = 0f;                 // 0: the file's step
            public float[] heights = new float[0];  // empty: the file's heights (above the ground found by raycast)
            public bool reflection = false;         // a box-projected reflection probe over the area's bounds
            public float reflection_height = 12f;
        }

        /// A reflection probe at a chosen point. When the file lists any, the automatic probe per area is not made:
        /// the centre of an area's bounding box may lie inside a building (it did, twice, until 2026-12-13).
        [Serializable]
        public class Reflection
        {
            public string name = "";
            public float[] xz = new float[0];        // Unity metres
            public float above_ground = 2.2f;       // height above the ground found by raycast
            public float y;                          // absolute height of the probe; 0: found by raycast (above_ground)
            public float[] size = { 36f, 44f, 36f }; // the box inside which objects use this probe
            public int resolution = 256;
            public int importance = 1;
            public bool box = false;                // box projection suits a room, not a street that runs diagonally
        }

        public float step = 4f;
        public float[] heights = { 0.5f, 1.8f, 4.0f };
        public float clearance = 0.25f;             // no probe where a sphere of this radius touches a collider
        public float ray_top = 1000f;               // the ground is searched downward from this height
        public Area[] areas = new Area[0];
        public Reflection[] reflection_probes = new Reflection[0];
    }
}
