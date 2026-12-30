using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Sky, sun, lighting settings and baked lights. Every step is idempotent; values come from _Descent/look.json.
    ///
    /// Sky: with "sky.hdri" set (a path under Assets/, e.g. "Assets/Descent/Textures/Sky/<name>.hdr") the HDRI is
    /// imported as a lat-long panorama, its sun is found and clamped in a copy, and the sky is rotated so that the sun
    /// stands at look.json sun.azimuth. Without an HDRI a procedural sky (Skybox/Procedural) is used, with the sun at
    /// sun.azimuth / sun.elevation. Either way one baked directional light carries the direct sun.
    public static class DescentSky
    {
        const string SkyMatPath = "Assets/Descent/Materials/Sky_Descent.mat";
        const string LightingPath = "Assets/Descent/Settings/Lighting_Descent.lighting";
        const string SkyExrDir = "Assets/Descent/Textures/Sky/";

        [MenuItem("Descent/Look/Setup Sky And Sun")]
        public static void SkyMenu() => Debug.Log(SetupSky());

        public static string SetupSky()
        {
            var cfg = LookConfig.Load();
            string hdr = cfg.sky.hdri;
            if (!string.IsNullOrEmpty(hdr) && AssetImporter.GetAtPath(hdr) is TextureImporter)
                return SetupHdri(cfg, hdr);
            return SetupProcedural(cfg) + (string.IsNullOrEmpty(hdr) ? "" : $" (sky.hdri {hdr} not found: procedural sky used)");
        }

        static Light EnsureSun(LookConfig cfg, float elevation)
        {
            var sun = RenderSettings.sun;
            if (sun == null)
                foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                    if (l.type == LightType.Directional) { sun = l; break; }
            if (sun == null) sun = new GameObject("Directional Light").AddComponent<Light>();
            sun.name = "Sun";
            sun.type = LightType.Directional;
            // the light travels away from the sun: pitch = elevation, yaw = azimuth + 180
            sun.transform.rotation = Quaternion.Euler(Mathf.Clamp(elevation, 5f, 89f), Mathf.Repeat(cfg.sun.azimuth + 180f, 360f), 0f);
            sun.color = DescentUtil.Hex(cfg.sun.color, new Color(1f, 0.945f, 0.87f));
            sun.intensity = cfg.sun.intensity;
            sun.shadows = LightShadows.Soft;
            sun.lightmapBakeType = cfg.sun.mode == "mixed" ? LightmapBakeType.Mixed : LightmapBakeType.Baked;
            sun.shadowAngle = cfg.sun.shadow_angle;   // soft baked shadow edge
            RenderSettings.sun = sun;
            ApplyAmbient(cfg);
            return sun;
        }

        /// The ambient light source of look.json ("ambient"): the visible sky, or a gradient of its own.
        public static void ApplyAmbient(LookConfig cfg)
        {
            if (cfg.ambient.mode == "trilight")
            {
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
                RenderSettings.ambientSkyColor = Lin(cfg.ambient.sky, new Color(0.40f, 0.50f, 0.66f));
                RenderSettings.ambientEquatorColor = Lin(cfg.ambient.equator, new Color(0.52f, 0.57f, 0.63f));
                RenderSettings.ambientGroundColor = Lin(cfg.ambient.ground, new Color(0.11f, 0.10f, 0.085f));
            }
            else
            {
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
                RenderSettings.ambientIntensity = cfg.ambient.intensity;
            }
        }

        /// look.json gives the gradient in linear RGB; the RenderSettings colours are stored as gamma values and
        /// converted by Unity (they are HDR colours in a linear-space project).
        static Color Lin(float[] a, Color fallback)
        {
            var c = a != null && a.Length >= 3 ? new Color(a[0], a[1], a[2], 1f) : fallback;
            return c.gamma;
        }

        static Material EnsureSkyMaterial(string shader)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SkyMatPath));
            var mat = AssetDatabase.LoadAssetAtPath<Material>(SkyMatPath);
            if (mat == null) { mat = new Material(Shader.Find(shader)); AssetDatabase.CreateAsset(mat, SkyMatPath); }
            mat.shader = Shader.Find(shader);
            return mat;
        }

        static string SetupProcedural(LookConfig cfg)
        {
            var mat = EnsureSkyMaterial("Skybox/Procedural");
            mat.SetFloat("_SunDisk", 2f);   // high quality
            mat.SetFloat("_SunSize", cfg.sky.sun_size);
            mat.SetFloat("_SunSizeConvergence", 5f);
            mat.SetFloat("_AtmosphereThickness", cfg.sky.atmosphere);
            mat.SetColor("_SkyTint", DescentUtil.Hex(cfg.sky.tint, new Color(0.5f, 0.5f, 0.5f)));
            mat.SetColor("_GroundColor", DescentUtil.Hex(cfg.sky.ground, new Color(0.37f, 0.35f, 0.31f)));
            mat.SetFloat("_Exposure", cfg.sky.exposure);
            EditorUtility.SetDirty(mat);
            RenderSettings.skybox = mat;
            var sun = EnsureSun(cfg, cfg.sun.elevation);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(sun.gameObject.scene);
            return $"[Descent] sky: procedural, sun azimuth {cfg.sun.azimuth}, elevation {cfg.sun.elevation}; sun light euler {sun.transform.eulerAngles}";
        }

        /// Imports the HDRI as a lat-long panorama, finds its sun, rotates the sky so the sun stands at the azimuth of
        /// look.json and points the baked directional light along it.
        static string SetupHdri(LookConfig cfg, string hdrPath)
        {
            float sunClamp = cfg.sky.hdri_clamp;
            float sunAzimuth = cfg.sun.azimuth;
            string skyExrPath = SkyExrDir + Path.GetFileNameWithoutExtension(hdrPath) + "_clamped.exr";
            var ti = (TextureImporter)AssetImporter.GetAtPath(hdrPath);
            // pass 1: full size, readable, uncompressed, to find the sun and write a clamped copy
            ti.textureShape = TextureImporterShape.Texture2D;
            ti.isReadable = true;
            ti.mipmapEnabled = false;
            ti.maxTextureSize = 4096;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.SaveAndReimport();
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(hdrPath);
            var px = tex.GetPixels();
            int w = tex.width, h = tex.height, best = 0;
            float bestL = -1f;
            for (int i = 0; i < px.Length; i++)
            {
                float l = px[i].r * 0.2126f + px[i].g * 0.7152f + px[i].b * 0.0722f;
                if (l > bestL) { bestL = l; best = i; }
            }
            float u = (best % w + 0.5f) / w, v = (best / w + 0.5f) / h;
            // Skybox/Panoramic: u = 0.5 - atan2(z, x) / 2pi, v = 1 - acos(y) / pi  ->  compass azimuth = (u - 0.25) * 360
            float azimuthTo = Mathf.Repeat((u - 0.25f) * 360f, 360f);           // direction TOWARD the sun
            float elevation = 90f - (1f - v) * 180f;
            // look.json sun.elevation is honoured with an HDRI too: when it differs from the height of the HDRI's sun by
            // more than 0.3 degrees, the sky above the horizon is remapped vertically so that its sun stands there. The
            // remap is monotone and smooth (two slopes, blended over 16 degrees round the sun), keeps the horizon and the
            // zenith in place, and is done before the clamp, the dimmings and the cloud layer, so the clouds keep their
            // shape. Before 2026-12-20 the field only fed unity_look.py, and a look that asked for a lower sun got the
            // HDRI's height without a word.
            float wantEl = cfg.sun.elevation;
            string warpNote = "";
            if (wantEl >= 5f && wantEl <= 80f && elevation > 5f && Mathf.Abs(wantEl - elevation) > 0.3f)
            {
                const int N = 1800;                                             // table step 0.05 degrees
                var ta = new float[N + 1];
                var tb = new float[N + 1];
                for (int i = 1; i <= N; i++)
                {
                    float e = (i - 0.5f) * 90f / N;
                    float sm = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(wantEl - 8f, wantEl + 8f, e));
                    ta[i] = ta[i - 1] + (1f - sm) * 90f / N;
                    tb[i] = tb[i - 1] + sm * 90f / N;
                }
                // source elevation F(e) = s1 * ta(e) + s2 * tb(e), with F(wantEl) = elevation and F(90) = 90
                int iw = Mathf.Clamp(Mathf.RoundToInt(wantEl * N / 90f), 1, N - 1);
                float a1 = ta[iw], b1 = tb[iw], a2 = ta[N], b2 = tb[N];
                float det = a1 * b2 - a2 * b1;
                float s1 = (elevation * b2 - 90f * b1) / det, s2 = (a1 * 90f - a2 * elevation) / det;
                if (Mathf.Abs(det) > 1e-3f && s1 > 0.2f && s2 > 0.2f)
                {
                    var src = px;
                    px = new Color[src.Length];
                    for (int y = 0; y < h; y++)
                    {
                        float eOut = ((y + 0.5f) / h - 0.5f) * 180f;
                        if (eOut <= 0f) { Array.Copy(src, y * w, px, y * w, w); continue; }
                        float ft = eOut * N / 90f;
                        int i0 = Mathf.Min(N - 1, (int)ft);
                        float tt = ft - i0;
                        float eIn = s1 * Mathf.Lerp(ta[i0], ta[i0 + 1], tt) + s2 * Mathf.Lerp(tb[i0], tb[i0 + 1], tt);
                        float fy = (eIn / 180f + 0.5f) * h - 0.5f;
                        int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, h - 1), y1 = Mathf.Min(h - 1, y0 + 1);
                        float t = Mathf.Clamp01(fy - y0);
                        for (int x = 0; x < w; x++) px[y * w + x] = Color.LerpUnclamped(src[y0 * w + x], src[y1 * w + x], t);
                    }
                    // the sun keeps its column and stands at the wanted height
                    int by = Mathf.Clamp(Mathf.RoundToInt((wantEl / 180f + 0.5f) * h - 0.5f), 0, h - 1);
                    best = by * w + best % w;
                    v = (best / w + 0.5f) / h;
                    warpNote = $"; sky remapped: its sun stood at {elevation:F1}, look.json asks for {wantEl:F1} (slopes {s1:F2} below the sun, {s2:F2} above)";
                    elevation = wantEl;
                }
            }
            float sunFrom = azimuthTo;                                          // the sun is seen in this direction
            // Skybox/Panoramic turns the sky mesh by _Rotation but samples the texture with the unturned direction, so
            // a texel of texture azimuth t is seen at world azimuth t - _Rotation (measured in the frames of 2026-12-13:
            // with the opposite sign the sun glow stood 60 degrees north of the sun light).
            float rotation = Mathf.Repeat(sunFrom - sunAzimuth, 360f);

            // The HDRI sun (values up to 65504) would flood bloom and the baked ambient on top of the directional light,
            // so the skybox uses a copy with the sun disc clamped; the directional light carries the direct sun.
            int clamped = 0;
            // sky.aureole [k, from, to]: the sky round the sun is dimmed, by k next to the sun, rising to 1 between
            // `from` and `to` degrees from it. The wide bright aureole of this HDRI lands on the shoulder of the tone
            // curve with the exposure the scene needs and comes out as a white veil over the western sky; the evening
            // photos show blue sky a few degrees from a small sun. The disc itself (above the clamp) is left alone.
            var au = cfg.sky.aureole;
            bool dim = au != null && au.Length >= 3 && au[0] < 0.999f && au[2] > au[1];
            // sky.horizon_gain [k, from, to]: the sky near the horizon is dimmed, by k up to `from` degrees of elevation,
            // rising to 1 at `to` degrees. The horizon of this HDRI is pale, and with the exposure the scene needs it
            // came out near-white all round, so the far bank and the skyline had nothing to stand against. Where both
            // dimmings reach, the stronger one counts; they are not multiplied.
            var hg = cfg.sky.horizon_gain;
            bool low = hg != null && hg.Length >= 3 && hg[0] < 0.999f && hg[2] > hg[1];
            float bu = (best % w + 0.5f) / w, bv = (best / w + 0.5f) / h;
            Vector3 sunDir = LatLong(bu, bv);
            for (int i = 0; i < px.Length; i++)
            {
                var p = px[i];
                float m = Mathf.Max(p.r, Mathf.Max(p.g, p.b));
                if (m > sunClamp) { float k = sunClamp / m; px[i] = new Color(p.r * k, p.g * k, p.b * k, 1f); clamped++; }
                else if (dim || low)
                {
                    Vector3 d = LatLong((i % w + 0.5f) / w, (i / w + 0.5f) / h);
                    float k = 1f;
                    if (dim)
                    {
                        float ang = Vector3.Angle(sunDir, d);
                        if (ang < au[2]) k = Mathf.Lerp(Mathf.Clamp01(au[0]), 1f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(au[1], au[2], ang)));
                    }
                    if (low)
                    {
                        float el = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;
                        if (el < hg[2]) k = Mathf.Min(k, Mathf.Lerp(Mathf.Clamp01(hg[0]), 1f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(hg[1], hg[2], el))));
                    }
                    if (k < 0.999f) px[i] = new Color(p.r * k, p.g * k, p.b * k, 1f);
                }
            }
            // sky.cloud_layer: cumulus cut out of a second CC0 sky (_Descent/tools/make_cloud_layer.py) goes on top. It is
            // laid on after the dimmings above, because a sunlit cloud near the horizon stays bright where the hazy
            // sky behind it is pale; dimmed together with the sky the clouds came out grey.
            string cloudNote = "";
            if (!string.IsNullOrEmpty(cfg.sky.cloud_layer))
            {
                string rgbPath = cfg.sky.cloud_layer + "_rgb.hdr", alphaPath = cfg.sky.cloud_layer + "_alpha.png";
                if (File.Exists(rgbPath) && File.Exists(alphaPath))
                {
                    var crgb = ReadableLayer(rgbPath);
                    var calpha = ReadableLayer(alphaPath);
                    var cp = crgb.GetPixels();
                    var ap = calpha.GetPixels();
                    int cw = crgb.width, ch = crgb.height, aw = calpha.width, ah = calpha.height;
                    var ct = cfg.sky.cloud_tint;
                    float gr = cfg.sky.cloud_gain * (ct != null && ct.Length >= 3 ? ct[0] : 1f);
                    float gg = cfg.sky.cloud_gain * (ct != null && ct.Length >= 3 ? ct[1] : 1f);
                    float gb = cfg.sky.cloud_gain * (ct != null && ct.Length >= 3 ? ct[2] : 1f);
                    long covered = 0;
                    for (int y = 0; y < h; y++)
                    {
                        int cy = Mathf.Min(ch - 1, y * ch / h), ay = Mathf.Min(ah - 1, y * ah / h);
                        for (int x = 0; x < w; x++)
                        {
                            float a = ap[ay * aw + Mathf.Min(aw - 1, x * aw / w)].r;
                            if (a <= 0.004f) continue;
                            var c = cp[cy * cw + Mathf.Min(cw - 1, x * cw / w)];   // colour times alpha
                            var p = px[y * w + x];
                            px[y * w + x] = new Color(p.r * (1f - a) + c.r * gr, p.g * (1f - a) + c.g * gg, p.b * (1f - a) + c.b * gb, 1f);
                            if (a > 0.5f) covered++;
                        }
                    }
                    cloudNote = $"; clouds from {Path.GetFileName(cfg.sky.cloud_layer)} over {100.0 * covered / px.Length:F1} % of the panorama";
                    ReleaseLayer(rgbPath);
                    ReleaseLayer(alphaPath);
                }
                else cloudNote = $"; sky.cloud_layer {cfg.sky.cloud_layer} not found (_rgb.hdr and _alpha.png)";
            }
            var outTex = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            outTex.SetPixels(px);
            outTex.Apply();
            Directory.CreateDirectory(SkyExrDir);
            File.WriteAllBytes(skyExrPath, outTex.EncodeToEXR(Texture2D.EXRFlags.CompressZIP));
            UnityEngine.Object.DestroyImmediate(outTex);
            ti.isReadable = false;
            ti.maxTextureSize = 512;
            ti.textureCompression = TextureImporterCompression.CompressedHQ;
            ti.SaveAndReimport();
            AssetDatabase.ImportAsset(skyExrPath, ImportAssetOptions.ForceUpdate);
            var si = (TextureImporter)AssetImporter.GetAtPath(skyExrPath);
            si.textureShape = TextureImporterShape.Texture2D;
            si.sRGBTexture = false;
            si.mipmapEnabled = false;
            si.maxTextureSize = 4096;
            si.textureCompression = TextureImporterCompression.CompressedHQ;   // BC6H on PC
            si.wrapModeU = TextureWrapMode.Repeat;
            si.wrapModeV = TextureWrapMode.Clamp;
            si.SaveAndReimport();

            Directory.CreateDirectory(SkyExrDir);
            var mat = EnsureSkyMaterial("Skybox/Panoramic");
            mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(skyExrPath));
            mat.SetFloat("_Mapping", 1f);      // latitude-longitude
            mat.SetFloat("_ImageType", 0f);    // 360 degrees
            mat.SetFloat("_Rotation", rotation);
            mat.SetFloat("_Exposure", cfg.sky.exposure);
            EditorUtility.SetDirty(mat);
            RenderSettings.skybox = mat;
            var sun = EnsureSun(cfg, elevation);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(sun.gameObject.scene);
            return $"[Descent] sky: HDRI sun at u {u:F3} v {v:F3} (azimuth {sunFrom:F1}, elevation {elevation:F1}, peak {bestL:F0}, {clamped} px clamped); " +
                   $"sky rotation {rotation:F1} puts it at {sunAzimuth}; sun light euler {sun.transform.eulerAngles}" + warpNote + cloudNote;
        }

        /// A cloud layer file as a readable, uncompressed, linear texture of full size.
        static Texture2D ReadableLayer(string path)
        {
            AssetDatabase.ImportAsset(path);
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureShape = TextureImporterShape.Texture2D;
            ti.sRGBTexture = false;
            ti.isReadable = true;
            ti.mipmapEnabled = false;
            ti.npotScale = TextureImporterNPOTScale.None;
            ti.maxTextureSize = 4096;
            ti.textureCompression = TextureImporterCompression.Uncompressed;
            ti.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// The layer files are sources only: keep them small in the editor's memory.
        static void ReleaseLayer(string path)
        {
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.isReadable = false;
            ti.maxTextureSize = 512;
            ti.textureCompression = TextureImporterCompression.Compressed;
            ti.SaveAndReimport();
        }

        /// Direction of a texel of a latitude-longitude panorama (u, v from the lower left corner; v = 1 is the zenith).
        static Vector3 LatLong(float u, float v)
        {
            float lon = (u - 0.5f) * 2f * Mathf.PI, lat = (v - 0.5f) * Mathf.PI, c = Mathf.Cos(lat);
            return new Vector3(c * Mathf.Cos(lon), Mathf.Sin(lat), c * Mathf.Sin(lon));
        }

        [MenuItem("Descent/Look/Configure Lighting (GPU bake)")]
        public static void LightingMenu() => Debug.Log(ConfigureLighting());

        /// texelsPerMetre / indirectSamples 0: from look.json "bake".
        public static string ConfigureLighting(int texelsPerMetre = 0, int indirectSamples = 0)
        {
            var bake = LookConfig.Load().bake;
            if (texelsPerMetre <= 0) texelsPerMetre = bake.texels_per_m;
            if (indirectSamples <= 0) indirectSamples = bake.indirect_samples;
            Directory.CreateDirectory(Path.GetDirectoryName(LightingPath));
            var ls = AssetDatabase.LoadAssetAtPath<LightingSettings>(LightingPath);
            if (ls == null) { ls = new LightingSettings { name = "Lighting_Descent" }; AssetDatabase.CreateAsset(ls, LightingPath); }
            ls.bakedGI = true;
            ls.realtimeGI = false;
            ls.lightmapper = LightingSettings.Lightmapper.ProgressiveGPU;
            ls.lightmapResolution = texelsPerMetre;
            ls.lightmapMaxSize = bake.max_lightmap;
            ls.lightmapPadding = 3;
            ls.lightmapCompression = LightmapCompression.NormalQuality;
            ls.directionalityMode = LightmapsMode.CombinedDirectional;
            ls.ao = bake.ao_distance > 0.001f;   // 0 switches the lightmapper's extra occlusion off (the path tracer still occludes)
            ls.aoMaxDistance = bake.ao_distance;
            ls.aoExponentDirect = 0f;
            ls.aoExponentIndirect = 1f;
            ls.directSampleCount = bake.direct_samples;     // 32 left colour noise from long area lights in another world
            ls.indirectSampleCount = indirectSamples;
            ls.environmentSampleCount = bake.environment_samples;
            ls.maxBounces = bake.bounces;
            ls.filteringMode = LightingSettings.FilterMode.Auto;
            ls.prioritizeView = false;
            ls.mixedBakeMode = LookConfig.Load().sun.mode == "mixed" ? MixedLightingMode.Shadowmask : MixedLightingMode.Subtractive;
            // 1 is physical. The street between the stylobate and the houses is lit mostly by light bounced off sunlit
            // walls; with 1 it bakes twice as dark as the evening footage shows (look.json: bake.albedo_boost).
            ls.albedoBoost = Mathf.Clamp(bake.albedo_boost, 1f, 10f);
            ls.indirectScale = Mathf.Clamp(bake.indirect_scale, 0f, 5f);
            EditorUtility.SetDirty(ls);
            Lightmapping.lightingSettings = ls;
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            return $"[Descent] lighting: GPU, {texelsPerMetre} texels/m, max {ls.lightmapMaxSize}, direct {ls.directSampleCount}, indirect {indirectSamples}, directional, AO";
        }

        // ---------- baked lights from _Descent/lights.json + lights.d/*.json ----------
        [Serializable] public class LightDef { public string name = ""; public string type = "point"; public float[] pos; public float[] rot; public float[] size; public string color = "#FFD9B0"; public float intensity = 1f; public float range = 6f; public float spot_angle = 80f; public float shadow_radius = 0.05f; }
        [Serializable] public class LightFile { public LightDef[] lights = new LightDef[0]; }

        [MenuItem("Descent/Look/Build Baked Lights")]
        public static void LightsMenu() => Debug.Log(BuildLights());

        public static string BuildLights()
        {
            var files = new List<string>();
            if (File.Exists("_Descent/lights.json")) files.Add("_Descent/lights.json");
            if (Directory.Exists("_Descent/lights.d")) { var lf0 = Directory.GetFiles("_Descent/lights.d", "*.json"); Array.Sort(lf0, StringComparer.Ordinal); files.AddRange(lf0); }
            var root = GameObject.Find("/Lights");
            if (root != null) UnityEngine.Object.DestroyImmediate(root);
            root = new GameObject("Lights");
            int n = 0;
            var sb = new StringBuilder();
            foreach (var f in files)
            {
                LightFile lf;
                try { lf = JsonUtility.FromJson<LightFile>(File.ReadAllText(f)); }
                catch (Exception e) { sb.Append($" {f}: {e.Message};"); continue; }
                foreach (var d in lf.lights)
                {
                    var go = new GameObject(string.IsNullOrEmpty(d.name) ? "Light_" + n : d.name);
                    go.transform.SetParent(root.transform, false);
                    go.transform.position = new Vector3(d.pos[0], d.pos[1], d.pos[2]);
                    if (d.rot != null && d.rot.Length == 3) go.transform.rotation = Quaternion.Euler(d.rot[0], d.rot[1], d.rot[2]);
                    var l = go.AddComponent<Light>();
                    l.type = d.type == "spot" ? LightType.Spot : d.type == "area" ? LightType.Rectangle : LightType.Point;
                    l.lightmapBakeType = LightmapBakeType.Baked;
                    ColorUtility.TryParseHtmlString(d.color, out var c);
                    l.color = c;
                    l.intensity = d.intensity;
                    l.range = d.range;
                    l.shadows = LightShadows.Soft;
                    l.shadowRadius = d.shadow_radius;
                    if (l.type == LightType.Spot) l.spotAngle = d.spot_angle;
                    if (l.type == LightType.Rectangle && d.size != null && d.size.Length == 2) l.areaSize = new Vector2(d.size[0], d.size[1]);
                    n++;
                }
            }
            sb.Append(FixtureShadowsOff(root));
            EditorSceneManager.MarkSceneDirty(root.scene);
            return $"[Descent] {n} baked lights from {files.Count} files{sb}";
        }

        /// A lamp's own housing must not shade its surroundings. A baked point or spot light sits inside or right beside its
        /// fixture (lantern, chandelier, spot housing), and the fixture would throw soft blobs several metres wide on
        /// the walls. A mesh under /Descent that has such a light (intensity 1 or more) in or within 0.35 m of its
        /// bounds, and at least half of its vertices within 1.2 m of those lights, is a fixture: it stops casting shadows.
        static string FixtureShadowsOff(GameObject lightsRoot)
        {
            var world = GameObject.Find("/" + DescentSceneBuilder.RootName);
            if (world == null) return "";
            var pts = new List<Vector3>();
            foreach (var l in lightsRoot.GetComponentsInChildren<Light>())
                if ((l.type == LightType.Point || l.type == LightType.Spot) && l.intensity >= 1f) pts.Add(l.transform.position);
            const float R = 1.2f;
            var names = new List<string>();
            foreach (var f in world.GetComponentsInChildren<MeshFilter>())
            {
                var r = f.GetComponent<MeshRenderer>();
                if (r == null || f.sharedMesh == null || r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.Off) continue;
                var b = r.bounds; b.Expand(0.7f);
                var near = new List<Vector3>();
                foreach (var p in pts) if (b.Contains(p)) near.Add(f.transform.InverseTransformPoint(p));
                if (near.Count == 0) continue;
                float s = Mathf.Max(1e-4f, f.transform.lossyScale.x);
                float rr = (R / s) * (R / s);
                var vs = f.sharedMesh.vertices;
                int cnt = 0;
                for (int i = 0; i < vs.Length; i++)
                    for (int k = 0; k < near.Count; k++)
                        if ((vs[i] - near[k]).sqrMagnitude < rr) { cnt++; break; }
                if (vs.Length == 0 || cnt * 2 < vs.Length) continue;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                names.Add(f.name);
            }
            return names.Count == 0 ? "" : $"; {names.Count} light fixtures cast no shadows: {string.Join(", ", names)}";
        }
    }
}
