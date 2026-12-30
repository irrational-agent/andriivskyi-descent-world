using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Renders review views from the scene's reference camera (with its post-processing) into
    /// _Descent/review/shots/<set>/<name>.png. The camera poses come from _Descent/review/shots.json:
    ///
    ///   {"width": 1600, "height": 900, "thumbnail": "T01_thumbnail",
    ///    "shots": [{"name": "S01_spawn", "pos": [0, 1.6, 0], "look_at": [0, 1.6, 20], "fov": 60},
    ///              {"name": "O1_top", "pos": [0, 300, 0], "rot": [90, 0, 0], "fov": 60},
    ///              {"name": "S02_street", "pos": [10, 1.6, -40], "above_ground": true, "rot": [0, 135, 0]}]}
    ///
    /// pos: Unity metres (x east, y up, z north). look_at (a point) or rot (pitch, yaw, roll in degrees; yaw 0 =
    /// north, 90 = east) sets the direction; fov is vertical, default 60. above_ground: pos[1] is the eye height over
    /// the ground found by a downward raycast onto the Ground_* layer (the world is a steep slope).
    public static class DescentReviewShots
    {
        public const string ShotsJson = "_Descent/review/shots.json";
        public const string ShotsDir = "_Descent/review/shots";

        [Serializable]
        public class Shot
        {
            public string name = "";
            public float[] pos = new float[0];
            public float[] look_at = new float[0];
            public float[] rot = new float[0];
            public float fov = 60f;
            public bool above_ground = false;
        }

        [Serializable]
        public class ShotFile
        {
            public int width = 1600;
            public int height = 900;
            public string thumbnail = "";
            public Shot[] shots = new Shot[0];
        }

        public static ShotFile Load() => DescentUtil.LoadJson<ShotFile>(ShotsJson);

        /// Camera position and rotation of a shot (after the ground raycast for above_ground shots).
        public static bool Pose(Shot s, out Vector3 pos, out Quaternion rot)
        {
            pos = Vector3.zero; rot = Quaternion.identity;
            if (s.pos == null || s.pos.Length != 3) return false;
            pos = new Vector3(s.pos[0], s.pos[1], s.pos[2]);
            if (s.above_ground)
            {
                Physics.SyncTransforms();
                if (Physics.Raycast(new Vector3(pos.x, 1000f, pos.z), Vector3.down, out var hit, 2000f, LayerMask.GetMask(DescentSceneBuilder.GroundLayer), QueryTriggerInteraction.Ignore))
                    pos.y = hit.point.y + s.pos[1];
            }
            if (s.look_at != null && s.look_at.Length == 3)
            {
                var d = new Vector3(s.look_at[0], s.look_at[1], s.look_at[2]) - pos;
                rot = d.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(d.normalized, Vector3.up) : Quaternion.identity;
            }
            else if (s.rot != null && s.rot.Length >= 2)
                rot = Quaternion.Euler(s.rot[0], s.rot[1], s.rot.Length > 2 ? s.rot[2] : 0f);
            return true;
        }

        /// LOD bias of the review frames: the nearest LOD switch a visitor is likely to see (see the render block).
        public const float ReviewLodBias = 1f;

        /// An editor that has just opened the scene draws every baked reflection probe black in the forward path: the
        /// lighting data hands the probes their cubemaps, but the per-object binding of the forward renderer keeps
        /// none until a texture is assigned again (a bake does that by itself). Gilding, glass and iron then lose all
        /// reflections of their surroundings and only the sun's highlight is left. Found on 2026-12-22 with a mirror
        /// sphere: 3/3/2 after opening the scene, 151/144/141 after this call; the deferred path and the sky as the
        /// default reflection were right all along. Does not dirty the scene.
        public static int RebindReflectionProbes()
        {
            int n = 0;
            foreach (var rp in UnityEngine.Object.FindObjectsOfType<ReflectionProbe>(true))
            {
                var t = rp.bakedTexture;
                if (t == null) continue;
                rp.bakedTexture = null; rp.bakedTexture = t; n++;
            }
            return n;
        }

        static void Render(Camera cam, RenderTexture rt, Texture2D tex, Vector3 pos, Quaternion rot, float fov, string file)
        {
            cam.transform.SetPositionAndRotation(pos, rot);
            cam.fieldOfView = fov;
            cam.targetTexture = rt;
            // A LOD cross-fade is animated over time, and in the editor no time passes between two renders: after a
            // camera jump the half-faded LODs freeze as a dither pattern over crowns and bushes. In the game the
            // fade ends within half a second, so the frames are taken without it.
            var faded = new System.Collections.Generic.List<LODGroup>();
            var modes = new System.Collections.Generic.List<LODFadeMode>();
            foreach (var lg in UnityEngine.Object.FindObjectsOfType<LODGroup>())
                if (lg.fadeMode != LODFadeMode.None) { faded.Add(lg); modes.Add(lg.fadeMode); lg.fadeMode = LODFadeMode.None; }
            // The VRChat SDK keeps the project's quality settings in plain Shadowmask mode; the world switches to Distance
            // Shadowmask at start (look.json, shadows.distance_shadowmask), so the frames are taken in the visitor's mode.
            var maskMode = QualitySettings.shadowmaskMode;
            if (LookConfig.Load().shadows.distance_shadowmask) QualitySettings.shadowmaskMode = ShadowmaskMode.DistanceShadowmask;
            // The project's quality level "VRC High" has LOD bias 2, but a visitor's client can run at about 1 (one
            // did on 2026-12-20: the trees switched to their card level at about 90 m, half the distance the
            // review frames showed). The frames are taken at bias 1, the nearer switch, so that a far level that
            // looks wrong is seen in the review and not first by a visitor.
            float lodBias = QualitySettings.lodBias;
            QualitySettings.lodBias = ReviewLodBias;
            try
            {
                cam.Render();
                cam.Render();   // the first render after a camera jump has no ambient occlusion yet
            }
            finally
            {
                QualitySettings.lodBias = lodBias;
                QualitySettings.shadowmaskMode = maskMode;
                for (int i = 0; i < faded.Count; i++) if (faded[i] != null) faded[i].fadeMode = modes[i];
            }
            // The camera renders into an HDR target, as it does for a visitor (an 8-bit target clipped the scene at
            // 1.0 before tone mapping and every frame had flat whites at 217); the tone-mapped result is then copied
            // into an 8-bit sRGB texture for the file.
            var ldr = RenderTexture.GetTemporary(rt.width, rt.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(rt, ldr);
            RenderTexture.active = ldr;
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(ldr);
            cam.targetTexture = null;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllBytes(file, tex.EncodeToPNG());
        }

        /// One shot from an arbitrary eye point, into _Descent/review/shots/<set>/<name>.png.
        public static string CaptureAt(string set, string name, float x, float y, float z, float yaw, float pitch = 0f, float fov = 60f, int w = 1600, int h = 900)
        {
            var cam = Camera.main;
            if (cam == null) return "no main camera";
            var savedPos = cam.transform.position; var savedRot = cam.transform.rotation; float savedFov = cam.fieldOfView;
            RebindReflectionProbes();
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR) { antiAliasing = 4 };
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            string file = Path.Combine(Directory.GetCurrentDirectory(), ShotsDir, set, name + ".png");
            try { Render(cam, rt, tex, new Vector3(x, y, z), Quaternion.Euler(pitch, yaw, 0f), fov, file); }
            finally
            {
                cam.transform.SetPositionAndRotation(savedPos, savedRot);
                cam.fieldOfView = savedFov;
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(tex);
            }
            return file.Replace('\\', '/');
        }

        [MenuItem("Descent/Capture Review Shots")]
        public static void CaptureMenu() => Debug.Log(Capture("manual", null, 0, 0));

        /// Every shot of shots.json (or those whose names start with one of the comma-separated `names`) into
        /// _Descent/review/shots/<set>/. w, h 0: the file's size. Returns the written paths, one per line.
        public static string Capture(string set, string names, int w, int h)
        {
            var cfg = Load();
            if (cfg.shots == null || cfg.shots.Length == 0) return "no shots in " + ShotsJson;
            var cam = Camera.main;
            if (cam == null) return "no main camera";
            if (w <= 0) w = cfg.width;
            if (h <= 0) h = cfg.height;
            var savedPos = cam.transform.position; var savedRot = cam.transform.rotation; float savedFov = cam.fieldOfView;
            RebindReflectionProbes();
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.DefaultHDR) { antiAliasing = 4 };
            var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            var written = new System.Collections.Generic.List<string>();
            string[] filter = string.IsNullOrEmpty(names) ? null : names.Split(',');
            try
            {
                foreach (var s in cfg.shots)
                {
                    if (filter != null && Array.Find(filter, f => s.name.StartsWith(f.Trim())) == null) continue;
                    if (!Pose(s, out var pos, out var rot)) { written.Add(s.name + ": no pos[3]"); continue; }
                    string file = Path.Combine(Directory.GetCurrentDirectory(), ShotsDir, set, s.name + ".png");
                    Render(cam, rt, tex, pos, rot, s.fov > 0f ? s.fov : 60f, file);
                    written.Add(file.Replace('\\', '/'));
                }
            }
            finally
            {
                cam.transform.SetPositionAndRotation(savedPos, savedRot);
                cam.fieldOfView = savedFov;
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(tex);
            }
            return string.Join(Environment.NewLine, written);
        }
    }
}
