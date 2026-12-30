using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace Descent.EditorTools
{
    /// Photographic look: sun/ambient balance, fog, colour grading (post-processing profile PP_Day), and the world
    /// height map used by Descent/StandardPlus for grime near the ground. All values come from _Descent/look.json
    /// (LookConfig in DescentUtil.cs; every field has a default). Tune them against reference photos with
    /// _Descent/tools/img_stats.py on review shots.
    public static class DescentLook
    {
        public const string HeightTexPath = "Assets/Descent/Textures/shared/ground_height_mask.exr";
        public const string ProfilePath = "Assets/Descent/Settings/PP_Day.asset";

        /// minX, minZ, sizeX, sizeZ of the ground height map (look.json ground_rect).
        public static Vector4 GroundRect
        {
            get
            {
                var r = LookConfig.Load().ground_rect;
                return r != null && r.Length == 4 ? new Vector4(r[0], r[1], r[2], r[3]) : new Vector4(-400f, -400f, 800f, 800f);
            }
        }

        [MenuItem("Descent/Look/Bake Ground Height Map")]
        public static void BakeHeightMenu() => Debug.Log(BakeGroundHeight());

        /// Height of the ground (Ground_* colliders, layer Environment) on a 0.5 m grid -> RFloat EXR. StandardPlus reads
        /// it to darken the foot of a wall. Each cell keeps the lowest ground within 0.5 m around it: a wall that stands
        /// at a drop (a retaining wall, the terrace edge) has its foot at the lower level, and where the map is wrong it
        /// must be wrong downwards, because ground that is too high would cover the wall with dirt to the top.
        /// Without this map the shader takes the ground as y 0 and every wall below the terrace is dirty all over.
        public static string BakeGroundHeight()
        {
            Physics.SyncTransforms();
            var rect = GroundRect;
            const float cell = 0.5f;
            int w = Mathf.Clamp(Mathf.RoundToInt(rect.z / cell), 1, 4096), h = Mathf.Clamp(Mathf.RoundToInt(rect.w / cell), 1, 4096);
            var raw = new float[w * h];
            int mask = LayerMask.GetMask(DescentSceneBuilder.GroundLayer);
            int misses = 0;
            for (int j = 0; j < h; j++)
            {
                float last = float.NaN;
                for (int i = 0; i < w; i++)
                {
                    float x = rect.x + (i + 0.5f) * rect.z / w, z = rect.y + (j + 0.5f) * rect.w / h;
                    if (Physics.Raycast(new Vector3(x, 1000f, z), Vector3.down, out var hit, 2000f, mask, QueryTriggerInteraction.Ignore))
                        last = hit.point.y;
                    else misses++;
                    raw[j * w + i] = last;
                }
                // cells before the first hit of the row take the first hit
                float first = float.NaN;
                for (int i = 0; i < w; i++) if (!float.IsNaN(raw[j * w + i])) { first = raw[j * w + i]; break; }
                for (int i = 0; i < w && float.IsNaN(raw[j * w + i]); i++) raw[j * w + i] = float.IsNaN(first) ? 0f : first;
            }
            if (misses == w * h) return "[Descent] ground height map: no ground colliders found, map not written";
            var tex = new Texture2D(w, h, TextureFormat.RFloat, false, true);
            var px = new Color[w * h];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    float m = raw[j * w + i];
                    for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int ii = Mathf.Clamp(i + di, 0, w - 1), jj = Mathf.Clamp(j + dj, 0, h - 1);
                            m = Mathf.Min(m, raw[jj * w + ii]);
                        }
                    px[j * w + i] = new Color(m, 0, 0, 1);
                }
            tex.SetPixels(px);
            tex.Apply();
            Directory.CreateDirectory(Path.GetDirectoryName(HeightTexPath));
            File.WriteAllBytes(HeightTexPath, tex.EncodeToEXR(Texture2D.EXRFlags.OutputAsFloat));
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(HeightTexPath, ImportAssetOptions.ForceUpdate);
            var ti = (TextureImporter)AssetImporter.GetAtPath(HeightTexPath);
            if (ti.wrapMode != TextureWrapMode.Clamp || ti.mipmapEnabled || ti.textureCompression != TextureImporterCompression.Uncompressed || ti.sRGBTexture)
            {
                ti.wrapMode = TextureWrapMode.Clamp;
                ti.mipmapEnabled = false;
                ti.sRGBTexture = false;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                ti.SaveAndReimport();
            }
            // the materials made before the map existed have no texture in the slot
            var map = AssetDatabase.LoadAssetAtPath<Texture2D>(HeightTexPath);
            int set = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets/Descent/Materials" }))
            {
                var mat = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                if (mat == null || !mat.HasProperty("_GroundHeightTex")) continue;
                if (mat.GetTexture("_GroundHeightTex") != map || mat.GetVector("_GroundRect") != rect)
                {
                    mat.SetTexture("_GroundHeightTex", map);
                    mat.SetVector("_GroundRect", rect);
                    EditorUtility.SetDirty(mat);
                    set++;
                }
            }
            if (set > 0) AssetDatabase.SaveAssets();
            return $"[Descent] ground height map {w}x{h} cells of {cell} m from ({rect.x}, {rect.y}), {misses} cells without ground, set on {set} materials";
        }

        [MenuItem("Descent/Look/Apply Photographic Look")]
        public static void ApplyMenu() => Debug.Log(Apply());

        /// Sun, ambient, fog and grading from look.json. Lessons of the earlier worlds: in the ACES toe about 2.5x sky
        /// light gives about 4x display luminance; a positive contrast crushes shade to black (museum qa2: ambient 1.6,
        /// contrast 0, exposure 0.38 kept shade readable without washing out sunlit walls).
        public static string Apply()
        {
            var cfg = LookConfig.Load();
            var sun = RenderSettings.sun;
            if (sun == null) return "[Descent] look: no sun yet (run DescentSky.Setup first)";
            sun.intensity = cfg.sun.intensity;
            sun.color = DescentUtil.Hex(cfg.sun.color, new Color(1f, 0.945f, 0.87f));
            sun.shadowStrength = cfg.sun.shadow_strength;
            sun.shadowNormalBias = cfg.sun.shadow_normal_bias;
            DescentSky.ApplyAmbient(cfg);
            RenderSettings.reflectionIntensity = cfg.ambient.reflection;
            if (RenderSettings.skybox && RenderSettings.skybox.HasProperty("_Exposure")) RenderSettings.skybox.SetFloat("_Exposure", cfg.sky.exposure);
            RenderSettings.fog = cfg.fog.on;
            RenderSettings.fogMode = cfg.fog.mode == "exp" ? FogMode.Exponential : FogMode.ExponentialSquared;
            RenderSettings.fogDensity = cfg.fog.density;
            RenderSettings.fogColor = cfg.fog.linear != null && cfg.fog.linear.Length >= 3
                ? new Color(cfg.fog.linear[0], cfg.fog.linear[1], cfg.fog.linear[2], 1f).gamma
                : DescentUtil.Hex(cfg.fog.color, new Color(0.76f, 0.83f, 0.89f));

            var profile = AssetDatabase.LoadAssetAtPath<PostProcessProfile>(ProfilePath);
            if (profile == null) return "[Descent] look: no " + ProfilePath + " (run DescentSceneSetup.Setup first)";
            var cg = Get<ColorGrading>(profile);
            cg.gradingMode.Override(GradingMode.HighDefinitionRange);
            cg.tonemapper.Override(Tonemapper.ACES);
            cg.postExposure.Override(cfg.grading.exposure);
            cg.temperature.Override(cfg.grading.temperature);
            cg.tint.Override(cfg.grading.tint);
            cg.saturation.Override(cfg.grading.saturation);
            cg.contrast.Override(cfg.grading.contrast);
            cg.lift.Override(DescentUtil.V4(cfg.grading.lift, new Vector4(1f, 1f, 1f, 0f)));
            cg.gamma.Override(DescentUtil.V4(cfg.grading.gamma, new Vector4(1f, 1f, 1f, 0f)));
            cg.gain.Override(DescentUtil.V4(cfg.grading.gain, new Vector4(1f, 1f, 1f, 0f)));
            // Saturation against scene luminance (linear, before tone mapping, clamped to 0..1).
            // grading.shadow_saturation [multiplier at black, luminance from which colours are left alone]: shadows lose
            // saturation. grading.highlight_saturation [multiplier at luminance 1 and above, luminance where the rise
            // starts]: the ACES shoulder pulls bright colours toward white, so sunlit plaster lost the warmth of the evening
            // sun and the sky near the sun went white; a multiplier above 1 gives part of it back (PPv2 allows up to 2).
            // The curve is always written, flat when both are off: a switched-off curve kept its last shape in the editor.
            var ss = cfg.grading.shadow_saturation; var hl = cfg.grading.highlight_saturation;
            bool shade = ss != null && ss.Length >= 2 && ss[0] < 0.999f && ss[1] > 0.001f;
            bool high = hl != null && hl.Length >= 2 && hl[0] > 1.001f && hl[1] < 0.98f;
            float knee = shade ? Mathf.Clamp(ss[1], 0.01f, 0.9f) : 0f;
            var lumKeys = new System.Collections.Generic.List<Keyframe> { new Keyframe(0f, shade ? 0.5f * Mathf.Clamp01(ss[0]) : 0.5f) };
            if (shade) lumKeys.Add(new Keyframe(knee, 0.5f));
            if (high) lumKeys.Add(new Keyframe(Mathf.Clamp(hl[1], knee + 0.02f, 0.98f), 0.5f));
            lumKeys.Add(new Keyframe(1f, high ? 0.5f * Mathf.Clamp(hl[0], 1f, 2f) : 0.5f));
            var lumCurve = new AnimationCurve(lumKeys.ToArray());
            for (int k = 0; k < lumCurve.length; k++)
            {
                AnimationUtility.SetKeyLeftTangentMode(lumCurve, k, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetKeyRightTangentMode(lumCurve, k, AnimationUtility.TangentMode.Linear);
            }
            cg.lumVsSatCurve.Override(new Spline(lumCurve, 0.5f, false, new Vector2(0f, 1f)));
            // grading.hue_sat [hue, half width, saturation multiplier, hue shift, ...] (degrees; any number of groups of
            // four): saturation and hue of one hue band only. The turquoise paint in shade came out bluer and far more
            // saturated than in the photos (the shade light is blue and the paint is blue-green), while the general
            // shadow desaturation that used to hold it down made every tree crown grey. The hue is the one PPv2 sees: HSV
            // of the linear ACEScg colour before tone mapping, which is 10-15 degrees further to blue than the hue of the
            // pixel on screen. (The master curve is no tool here: PPv2 ignores it in HDR mode.) With no bands the curves
            // are written flat instead of switched off, because a switched-off curve kept its last shape in the editor.
            var hs = cfg.grading.hue_sat;
            var satKeys = new System.Collections.Generic.List<Keyframe>();
            var hueKeys = new System.Collections.Generic.List<Keyframe>();
            for (int k = 0; hs != null && k + 3 < hs.Length; k += 4)
            {
                float c = Mathf.Repeat(hs[k], 360f) / 360f, hw = Mathf.Clamp(hs[k + 1], 2f, 60f) / 360f;
                float mul = Mathf.Clamp(hs[k + 2], 0f, 2f), shift = Mathf.Clamp(hs[k + 3], -60f, 60f) / 360f;
                if (c - hw < 0f || c + hw > 1f) { Debug.LogWarning("[Descent] look: hue band across 0/360 is not supported, skipped"); continue; }
                satKeys.Add(new Keyframe(c - hw, 0.5f, 0f, 0f)); satKeys.Add(new Keyframe(c, 0.5f * mul, 0f, 0f)); satKeys.Add(new Keyframe(c + hw, 0.5f, 0f, 0f));
                hueKeys.Add(new Keyframe(c - hw, 0.5f, 0f, 0f)); hueKeys.Add(new Keyframe(c, 0.5f + shift, 0f, 0f)); hueKeys.Add(new Keyframe(c + hw, 0.5f, 0f, 0f));
            }
            if (satKeys.Count == 0) { satKeys.Add(new Keyframe(0f, 0.5f, 0f, 0f)); satKeys.Add(new Keyframe(1f, 0.5f, 0f, 0f)); hueKeys.AddRange(satKeys); }
            satKeys.Sort((a, b) => a.time.CompareTo(b.time)); hueKeys.Sort((a, b) => a.time.CompareTo(b.time));
            cg.hueVsSatCurve.Override(new Spline(new AnimationCurve(satKeys.ToArray()), 0.5f, false, new Vector2(0f, 1f)));
            cg.hueVsHueCurve.Override(new Spline(new AnimationCurve(hueKeys.ToArray()), 0.5f, false, new Vector2(0f, 1f)));
            var bl = Get<Bloom>(profile);
            bl.intensity.Override(cfg.bloom.intensity);
            bl.threshold.Override(cfg.bloom.threshold);
            bl.softKnee.Override(cfg.bloom.soft_knee);
            bl.diffusion.Override(cfg.bloom.diffusion);
            bl.clamp.Override(cfg.bloom.clamp);   // no bloom flood from very bright pixels
            bl.fastMode.Override(true);           // fewer samples per step: 0.1 ms at 1440p, 0.3 in a headset, at most 0.013 % of the pixels differ by 5 levels
            var ao = Get<AmbientOcclusion>(profile);
            ao.mode.Override(AmbientOcclusionMode.MultiScaleVolumetricObscurance);
            ao.intensity.Override(cfg.ao.intensity);
            ao.thicknessModifier.Override(cfg.ao.thickness);
            ao.color.Override(DescentUtil.Hex(cfg.ao.color, new Color(0.08f, 0.07f, 0.06f)));
            EditorUtility.SetDirty(profile);
            string film = DescentFilm.Apply(profile, cg, cfg);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(sun.gameObject.scene);
            return $"[Descent] look: sun {cfg.sun.intensity}, ambient {(cfg.ambient.mode == "trilight" ? "trilight" : "sky x " + cfg.ambient.intensity)}, ACES exposure {cfg.grading.exposure}, fog {(cfg.fog.on ? cfg.fog.mode + " " + cfg.fog.density : "off")}" + film;
        }

        public static T Get<T>(PostProcessProfile profile) where T : PostProcessEffectSettings
        {
            if (profile.TryGetSettings<T>(out var s)) return s;
            s = profile.AddSettings<T>();
            s.enabled.Override(true);
            AssetDatabase.AddObjectToAsset(s, profile);
            return s;
        }
    }
}
