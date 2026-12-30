using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// Shafts of sunlight between the trees (shader Descent/SunShafts). Settings: _Descent/shafts.json.
    /// The sun never moves and neither do the trees, so everything heavy is done here once:
    ///   sun_map.png   how far from the sun side the first thing stands that the light meets (16 bit);
    ///   sun_bounds.png the nearest and farthest of these distances round every place, so that the shader has to read the
    ///                 map only at the edges of the shade; the picture is the same without it, only slower;
    ///   mist_noise.asset random numbers of the uneven mist, which the shader would otherwise compute again and again;
    ///   zone.exr      how much mist lies there and how high the ground is there;
    ///   net.asset     directions round the sun, the mesh whose vertex shader does the work;
    ///   SunShafts.mat the material: to change the strength, change shafts.json and call SetStrength.
    /// Run Build again whenever trees, buildings, the ground or the sun change. It does not touch lightmaps, occlusion
    /// culling or the visibility zones (those take only LODGroups).
    public static class DescentSunShafts
    {
        [Serializable] public class Trees { public string prefix = ""; public float weight = 1f; }

        [Serializable]
        public class Config
        {
            public bool enabled = true;
            public float strength = 8f;               // 6 = weak, 8 = moderate (what the world has), 14 = strong
            public int map_width = 4096;
            public float reach = 110f;                // how far from the eye the light is followed
            public float margin = 6f;                 // of the map round the mist
            public float[] mist_height = { 6f, 25f }; // all of the mist up to, none of it above
            public float mist_even = 0.3f;            // amount of mist everywhere; 0 = only round the trees of the groups
            public float open_air_share = 0.27f;
            public float[] wide_open = { 10f, 0.12f }; // no shade within so many metres: share of light left
            public float[] far = { 50f, 85f };        // from, to: light between trees counts as open air
            public float[] sky = { 0.9f, 0.4f };      // strength and evenness on the open sky
            public float[] zone_rect = { -240f, -180f, 400f, 350f };
            public float tree_radius = 9f;
            public Trees[] groups = new Trees[0];
        }

        public const string ConfigPath = "_Descent/shafts.json", ObjectName = "SunShafts", Dir = "Assets/Descent/Settings/SunShafts";
        const string BoundsPath = Dir + "/sun_bounds.png", NoisePath = Dir + "/mist_noise.asset";
        const string MapPath = Dir + "/sun_map.png", ZonePath = Dir + "/zone.exr", LeafPath = Dir + "/leaf_map.png", NetPath = Dir + "/net.asset", MatPath = Dir + "/SunShafts.mat";
        const int ZoneSize = 512, NetAround = 720, NetRings = 64;
        const float CameraWay = 600f;                 // from the centre of the map to the camera that draws it

        const string CopyShader = @"Shader ""Hidden/Descent/SunMapCopy"" { SubShader { Pass { ZTest Always ZWrite Off Cull Off
CGPROGRAM
#pragma vertex vert_img
#pragma fragment frag
#include ""UnityCG.cginc""
sampler2D_float _CameraDepthTexture; float _Far;
float frag(v2f_img i) : SV_Target { return (1 - tex2D(_CameraDepthTexture, i.uv).r) * _Far; }
ENDCG
} } }";

        [MenuItem("Descent/Sun Shafts/Build")]
        public static void Menu() => Debug.Log(Build());

        /// Only the strength from shafts.json, without drawing the map again.
        [MenuItem("Descent/Sun Shafts/Set Strength")]
        public static string SetStrength()
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (m == null) return "[Descent] sun shafts: no material, call Build first";
            float s = DescentUtil.LoadJson<Config>(ConfigPath).strength;
            m.SetFloat("_Strength", s);
            EditorUtility.SetDirty(m); AssetDatabase.SaveAssets();
            string msg = "[Descent] sun shafts: strength " + s; Debug.Log(msg); return msg;
        }

        public static string Build()
        {
            // the visibility bake forces LODs for minutes and DrawMap would take them away
            if (EditorApplication.isPlaying || Lightmapping.isRunning || DescentVisibilityBake.Busy) return "[Descent] ERROR sun shafts: the editor is busy (play mode, light bake or visibility bake)";
            var cfg = DescentUtil.LoadJson<Config>(ConfigPath);
            if (!cfg.enabled) { RemoveOld(); return "[Descent] sun shafts: off (shafts.json)"; }
            var sun = RenderSettings.sun;
            if (sun == null) return "[Descent] ERROR sun shafts: the scene has no sun";
            var shader = Shader.Find("Descent/SunShafts");
            if (shader == null || ShaderUtil.ShaderHasError(shader)) return "[Descent] ERROR sun shafts: the shader is missing or broken";
            if (!File.Exists(DescentLook.HeightTexPath)) return "[Descent] ERROR sun shafts: no " + DescentLook.HeightTexPath;
            Directory.CreateDirectory(Dir);

            // ---- where the mist lies
            var zr = new Vector4(cfg.zone_rect[0], cfg.zone_rect[1], cfg.zone_rect[2], cfg.zone_rect[3]);
            var sum = new float[ZoneSize * ZoneSize];
            int trees = 0, outside = 0;
            float rad = cfg.tree_radius;
            var lods = UnityEngine.Object.FindObjectsOfType<LODGroup>();
            foreach (var lg in lods)
            {
                float w = Weight(cfg, lg.transform.parent ? lg.transform.parent.name : "");
                if (w <= 0f) continue;
                var p = lg.transform.position;
                if (p.x < zr.x || p.z < zr.y || p.x > zr.x + zr.z || p.z > zr.y + zr.w) { outside++; continue; }
                trees++;
                int x0 = Cell(p.x - 2 * rad, zr.x, zr.z), x1 = Cell(p.x + 2 * rad, zr.x, zr.z), y0 = Cell(p.z - 2 * rad, zr.y, zr.w), y1 = Cell(p.z + 2 * rad, zr.y, zr.w);
                for (int j = y0; j <= y1; j++)
                    for (int i = x0; i <= x1; i++)
                    {
                        float dx = zr.x + (i + 0.5f) * zr.z / ZoneSize - p.x, dz = zr.y + (j + 0.5f) * zr.w / ZoneSize - p.z;
                        sum[j * ZoneSize + i] += 0.55f * w * Mathf.Exp(-(dx * dx + dz * dz) / (rad * rad));
                    }
            }
            if (trees == 0) return "[Descent] ERROR sun shafts: no trees of the groups in shafts.json";
            var ground = Readable(DescentLook.HeightTexPath);
            var gr = DescentLook.GroundRect;
            Vector3 S = -sun.transform.forward;
            var look = Quaternion.LookRotation(-S, Vector3.up);
            Vector3 right = look * Vector3.right, up = look * Vector3.up, lo = Vector3.one * 1e9f, hi = -lo;
            var zone = new Texture2D(ZoneSize, ZoneSize, TextureFormat.RGBAHalf, false, true);
            var px = new Color[ZoneSize * ZoneSize];
            for (int j = 0; j < ZoneSize; j++)
                for (int i = 0; i < ZoneSize; i++)
                {
                    float x = zr.x + (i + 0.5f) * zr.z / ZoneSize, z = zr.y + (j + 0.5f) * zr.w / ZoneSize, m = 1f - Mathf.Exp(-sum[j * ZoneSize + i]);
                    // the last cells fade out, because beyond the edge the texture goes on with them
                    m *= Mathf.Clamp01(Mathf.Min(Mathf.Min(i, j), Mathf.Min(ZoneSize - 1 - i, ZoneSize - 1 - j)) / 8f);
                    float y = ground.GetPixelBilinear((x - gr.x) / gr.z, (z - gr.y) / gr.w).r;
                    px[j * ZoneSize + i] = new Color(m, y, 0f, 1f);
                    if (m < 0.01f) continue;
                    for (int k = 0; k < 2; k++)
                    {
                        var q = new Vector3(x, k == 0 ? y - 1f : y + cfg.mist_height[1], z);
                        var v = new Vector3(Vector3.Dot(q, right), Vector3.Dot(q, up), Vector3.Dot(q, S));
                        lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v);
                    }
                }
            UnityEngine.Object.DestroyImmediate(ground);
            // Even mist fills the same map: the trees alone say how large the map is, otherwise its texels would grow.
            if (cfg.mist_even > 0f)
                for (int j = 0; j < ZoneSize; j++)
                    for (int i = 0; i < ZoneSize; i++)
                    {
                        float x = zr.x + (i + 0.5f) * zr.z / ZoneSize, z = zr.y + (j + 0.5f) * zr.w / ZoneSize, y = px[j * ZoneSize + i].g, inside = 1e9f;
                        for (int k = 0; k < 2; k++)
                        {
                            var q = new Vector3(x, k == 0 ? y - 1f : y + cfg.mist_height[1], z);
                            float a = Vector3.Dot(q, right), b = Vector3.Dot(q, up);
                            inside = Mathf.Min(inside, Mathf.Min(Mathf.Min(a - lo.x, hi.x - a), Mathf.Min(b - lo.y, hi.y - b)));
                        }
                        float edge = Mathf.Min(Mathf.Min(i, j), Mathf.Min(ZoneSize - 1 - i, ZoneSize - 1 - j)) / 8f;
                        px[j * ZoneSize + i].r = cfg.mist_even * Mathf.Clamp01(Mathf.Min(edge, (inside + cfg.margin) / cfg.margin));
                    }
            zone.SetPixels(px); zone.Apply();
            DescentUtil.WriteBytes(ZonePath, zone.EncodeToEXR(Texture2D.EXRFlags.CompressZIP));
            UnityEngine.Object.DestroyImmediate(zone);

            // ---- the map from the sun
            float width = hi.x - lo.x + 2 * cfg.margin, height = hi.y - lo.y + 2 * cfg.margin;
            int mw = Mathf.Clamp(cfg.map_width, 512, 8192), mh = Mathf.Clamp(Mathf.CeilToInt(mw * height / width / 4f) * 4, 64, 8192);
            height = width * mh / mw;
            var mid = (lo + hi) * 0.5f;
            Vector3 centre = right * mid.x + up * mid.y + S * mid.z;
            float[] far = DrawMap(lods, centre, look, S, width, height, mw, mh, false);
            float near = 1e9f, last = 0f;
            foreach (float f in far) if (f < 2 * CameraWay - 1f) { near = Mathf.Min(near, f); last = Mathf.Max(last, f); }
            if (last <= near) return "[Descent] ERROR sun shafts: the map from the sun is empty";
            near -= 1f; last += 1f;
            var raw = new ushort[far.Length];
            for (int i = 0; i < raw.Length; i++) raw[i] = (ushort)Mathf.RoundToInt(Mathf.Clamp01((far[i] - near) / (last - near)) * 65535f);
            // until the bounds of the new map are there, the shader has to read the map itself
            var old = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (old != null && old.HasProperty("_BoundsGap")) old.SetFloat("_BoundsGap", 2f);
            var map = new Texture2D(mw, mh, TextureFormat.R16, false, true);
            map.SetPixelData(raw, 0); map.Apply();
            DescentUtil.WriteBytes(MapPath, map.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(map);
            Import(MapPath, TextureImporterFormat.R16, FilterMode.Point, mw > mh ? mw : mh);
            string layers = WriteLeafMap(lods, centre, look, S, width, height, mw, mh, near, last);
            Import(ZonePath, TextureImporterFormat.RGHalf, FilterMode.Bilinear, ZoneSize);

            // ---- material, net and object
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat == null) { mat = new Material(shader); AssetDatabase.CreateAsset(mat, MatPath); }
            else
            {
                // what shafts.json does not name comes from the defaults of the shader, on every run
                var fresh = new Material(shader);
                mat.shader = shader; mat.CopyPropertiesFromMaterial(fresh);
                UnityEngine.Object.DestroyImmediate(fresh);
            }
            mat.SetFloat("_Strength", cfg.strength);
            mat.SetTexture("_SunMap", AssetDatabase.LoadAssetAtPath<Texture2D>(MapPath));
            mat.SetTexture("_Zone", AssetDatabase.LoadAssetAtPath<Texture2D>(ZonePath));
            mat.SetVector("_ZoneRect", zr);
            mat.SetVector("_SunDir", S);
            mat.SetVector("_MapCentre", centre);
            mat.SetVector("_MapRight", new Vector4(right.x, right.y, right.z, width));
            mat.SetVector("_MapUp", new Vector4(up.x, up.y, up.z, height));
            mat.SetVector("_MapRange", new Vector4(CameraWay, near, last, 0f));
            mat.SetFloat("_Reach", cfg.reach);
            mat.SetVector("_Height", new Vector4(cfg.mist_height[0], cfg.mist_height[1], 0f, 0f));
            mat.SetVector("_Open", new Vector4(2.6f, cfg.open_air_share, 0f, 0f));
            mat.SetVector("_Wide", new Vector4(cfg.wide_open[0], cfg.wide_open[1], 0f, 0f));
            mat.SetVector("_Far", new Vector4(cfg.far[0], cfg.far[1], 0f, 0f));
            mat.SetVector("_Sky", new Vector4(cfg.sky[0], cfg.sky[1], 0f, 0f));
            WriteBounds(raw, mw, mh, mat);
            WriteNoise(mat);
            EditorUtility.SetDirty(mat);

            SetTreeMaps();

            RemoveOld();   // only now: after an error the old object goes on working
            var go = new GameObject(ObjectName);
            go.AddComponent<MeshFilter>().sharedMesh = Net();
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            mr.motionVectorGenerationMode = MotionVectorGenerationMode.Camera;
            mr.allowOcclusionWhenDynamic = false;
            GameObjectUtility.SetStaticEditorFlags(go, 0);
            AssetDatabase.SaveAssets();
            EditorSceneManager.MarkSceneDirty(go.scene);
            string msg = $"[Descent] sun shafts: strength {cfg.strength}, {trees} trees ({outside} outside the zone), map {mw}x{mh} = {width:F0}x{height:F0} m ({100f * width / mw:F1} cm), {near:F0}..{last:F0} m, {layers}, file {new FileInfo(MapPath).Length / 1048576f:F1} MB";
            Debug.Log(msg);
            return msg;
        }

        /// Only the bounds and the random numbers, from the map that is already there. Needed after a change of the places or of
        /// the steps in the shader, or of _Soft, _Open.x, _Wide.x or _Reach in the material. Build does it as well.
        [MenuItem("Descent/Sun Shafts/Build Bounds")]
        public static string BuildBounds()
        {
            if (EditorApplication.isPlaying || Lightmapping.isRunning || DescentVisibilityBake.Busy) return "[Descent] ERROR sun shafts: the editor is busy (play mode, light bake or visibility bake)";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat == null || !File.Exists(MapPath)) return "[Descent] ERROR sun shafts: no map from the sun, call Build first";
            if (!mat.HasProperty("_Bounds") || !mat.HasProperty("_BoundsGap") || !mat.HasProperty("_Noise")) return "[Descent] ERROR sun shafts: the shader does not know the bounds";
            var map = Readable(MapPath);   // the same numbers that the shader reads
            int mw = map.width, mh = map.height;
            var f = map.GetPixelData<float>(0).ToArray();
            UnityEngine.Object.DestroyImmediate(map);
            var raw = new ushort[f.Length];
            for (int i = 0; i < raw.Length; i++) raw[i] = (ushort)Mathf.RoundToInt(f[i] * 65535f);
            string msg = "[Descent] sun shafts: " + WriteBounds(raw, mw, mh, mat) + ", " + WriteNoise(mat);
            EditorUtility.SetDirty(mat); AssetDatabase.SaveAssets();
            Debug.Log(msg);
            return msg;
        }

        const int BoundsCell = 8, Steps = 96;   // texels of the map in one of the bounds; STEPS of the shader

        /// The places where Lit, OpenAir and WideOpen of the shader read the map: x and y in units of their radius, way along
        /// the step. The same numbers stand in the shader. The signs along the way do not matter here.
        static readonly float[][] LitAt = { new[] { 1f, -1f, 0.375f }, new[] { -1f, 1f, 0.125f }, new[] { 1f, 1f, 0.125f }, new[] { -1f, -1f, 0.375f } };
        static readonly float[][] OpenAt = { new[] { 1f, 0.3f, 0.4375f }, new[] { -0.3f, 1f, 0.1875f }, new[] { -1f, -0.3f, 0.1875f }, new[] { 0.3f, -1f, 0.4375f },
                                             new[] { 0.45f, 0.5f, 0.0625f }, new[] { -0.5f, 0.4f, 0.3125f }, new[] { -0.4f, -0.5f, 0.3125f }, new[] { 0.5f, -0.45f, 0.0625f } };
        static readonly float[][] WideAt = { new[] { 1f, 0.1f, 0.375f }, new[] { 0.5f, 0.9f, 0.125f }, new[] { -0.5f, 0.9f, 0.125f }, new[] { -1f, 0.1f, 0.375f } };

        /// raw = the map. The sizes come from the material, because the shader takes them from there too.
        static string WriteBounds(ushort[] raw, int mw, int mh, Material mat)
        {
            int bw = (mw + BoundsCell - 1) / BoundsCell, bh = (mh + BoundsCell - 1) / BoundsCell;
            float step = mat.GetFloat("_Reach") * (1f - Mathf.Pow((Steps - 1f) / Steps, 1.5f));   // the last step is the longest
            var b = Bounds(raw, mw, mh, bw, bh, mat.GetVector("_MapRight").w, mat.GetVector("_MapUp").w, step, mat.GetFloat("_Soft"), mat.GetVector("_Open").x, mat.GetVector("_Wide").x);
            DescentUtil.WriteBytes(BoundsPath, DescentUtil.Png16(b, bw, bh));
            Import(BoundsPath, TextureImporterFormat.RGBA64, FilterMode.Point, Mathf.Max(bw, bh));
            mat.SetTexture("_Bounds", AssetDatabase.LoadAssetAtPath<Texture2D>(BoundsPath));
            mat.SetFloat("_BoundsGap", 1f / 65535f);   // one step of the 16 bits, much more than the rounding of the shader
            return $"bounds {bw}x{bh}";
        }

        /// For every point in a cell, over all that a test there can read: r = nearest distance for Lit, g = 1 - farthest one
        /// for Lit, b = nearest one for OpenAir, a = nearest one for WideOpen. Sizes of the map and the step in metres.
        static ushort[] Bounds(ushort[] raw, int mw, int mh, int bw, int bh, float width, float height, float step, float soft, float open, float wide)
        {
            var to = new ushort[bw * bh * 4];
            for (int i = 0; i < to.Length; i++) to[i] = 65535;
            float tx = mw / width, ty = mh / height;   // texels in a metre
            foreach (var p in LitAt)
                for (int k = 0; k < 2; k++) Least(raw, mw, mh, to, bw, bh, k, k == 1, p[0] * soft, p[1] * soft, p[1] * soft, p[2] * step * tx, p[2] * step * ty);
            // near the ground OpenAir moves its low places up, but never above the point itself
            foreach (var p in OpenAt) Least(raw, mw, mh, to, bw, bh, 2, false, p[0] * open * tx, p[1] * open * ty, Mathf.Max(p[1], 0f) * open * ty, p[2] * step * tx, p[2] * step * ty);
            foreach (var p in WideAt) Least(raw, mw, mh, to, bw, bh, 3, false, p[0] * wide * tx, p[1] * wide * ty, p[1] * wide * ty, p[2] * step * tx, p[2] * step * ty);
            return to;
        }

        /// Lowers channel c of every cell to the least distance (or least 1 - distance) that one place can read there. All in
        /// texels: the place lies x to the right of the point and y0..y1 above it, the step moves it by up to rx and ry.
        static void Least(ushort[] raw, int mw, int mh, ushort[] to, int bw, int bh, int c, bool inverse, float x, float y0, float y1, float rx, float ry)
        {
            Reads(mw, bw, x - rx, x + rx, out var xa, out var xb);
            Reads(mh, bh, y0 - ry, y1 + ry, out var ya, out var yb);
            var rows = new ushort[bw * mh]; int flip = inverse ? 65535 : 0;
            Parallel.For(0, mh, j =>
            {
                for (int i = 0; i < bw; i++)
                {
                    int v = 65535;
                    for (int n = j * mw + xa[i], end = j * mw + xb[i]; n <= end; n++) { int r = raw[n] ^ flip; if (r < v) v = r; }
                    rows[j * bw + i] = (ushort)v;
                }
            });
            Parallel.For(0, bh, j =>
            {
                for (int i = 0; i < bw; i++)
                {
                    int o = (j * bw + i) * 4 + c, v = to[o];
                    for (int n = ya[j]; n <= yb[j]; n++) { int r = rows[n * bw + i]; if (r < v) v = r; }
                    to[o] = (ushort)v;
                }
            });
        }

        /// First and last texel that a place from..to away from a point in each cell can read. Four texels are read round a
        /// place: half a texel before and behind it. A quarter more is for rounding (the card finds the cell to 1/512 of its
        /// size). Outside the map the texels of its border go on, so the cells of the border hold what lies outside too.
        static void Reads(int texels, int cells, float from, float to, out int[] first, out int[] last)
        {
            const double room = 0.25;
            first = new int[cells]; last = new int[cells];
            for (int i = 0; i < cells; i++)
            {
                double a = Math.Floor((double)i * texels / cells + from - 0.5 - room), b = Math.Floor((i + 1.0) * texels / cells + to - 0.5 + room) + 1;
                first[i] = i == 0 ? 0 : (int)Math.Max(0, Math.Min(texels - 1, a));
                last[i] = i == cells - 1 ? texels - 1 : (int)Math.Max(0, Math.Min(texels - 1, b));
            }
        }

        const string NoiseShader = @"Shader ""Hidden/Descent/MistNoise"" { SubShader { Pass { ZTest Always ZWrite Off Cull Off
CGPROGRAM
#pragma vertex vert_img
#pragma fragment frag
#include ""UnityCG.cginc""
float3 _From, _Size;
float Hash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
float frag(v2f_img i) : SV_Target
{
    uint2 t = i.uv * float2(_Size.x, _Size.y * _Size.z), n = _Size.yz;
    float3 p = float3(t.x, t.y % n.x, t.y / n.x);
    return Hash(p + _Size * ceil((_From - p) / _Size));
}
ENDCG
} } }";

        /// The numbers of the function Hash at the corners of the noise cells of the mist, which repeats after 64 x 32 x 64
        /// cells (490 x 145 x 490 m). The card computes them, because the last bits of this function differ on the processor
        /// and a few numbers would jump from 1 to 0: the mist there would look different.
        static string WriteNoise(Material mat)
        {
            const int nx = 64, ny = 32, nz = 64;   // the same in the shader
            var made = new List<UnityEngine.Object>();
            try
            {
                var sh = ShaderUtil.CreateShaderAsset(NoiseShader, true); sh.hideFlags = HideFlags.HideAndDontSave; made.Add(sh);
                var m = new Material(sh) { hideFlags = HideFlags.HideAndDontSave }; made.Add(m);
                var zr = mat.GetVector("_ZoneRect");
                float low = mat.GetVector("_MapCentre").y - 72f;   // the mist lies round this height, at most 50 m above and below it
                m.SetVector("_From", new Vector4(Mathf.Floor(zr.x * 0.13f), Mathf.Floor(low * 0.22f), Mathf.Floor(zr.y * 0.13f), 0f));
                m.SetVector("_Size", new Vector4(nx, ny, nz, 0f));
                var rt = new RenderTexture(nx, ny * nz, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { hideFlags = HideFlags.HideAndDontSave }; made.Add(rt);
                Graphics.Blit(null, rt, m);
                var t = new Texture2D(nx, ny * nz, TextureFormat.RFloat, false, true) { hideFlags = HideFlags.HideAndDontSave }; made.Add(t);
                RenderTexture.active = rt; t.ReadPixels(new Rect(0, 0, nx, ny * nz), 0, 0); RenderTexture.active = null;
                var f = t.GetPixelData<float>(0); var raw = new ushort[f.Length];
                for (int i = 0; i < raw.Length; i++) raw[i] = (ushort)Mathf.RoundToInt(Mathf.Clamp01(f[i]) * 65535f);
                var noise = AssetDatabase.LoadAssetAtPath<Texture3D>(NoisePath);
                bool fresh = noise == null;
                if (fresh) noise = new Texture3D(nx, ny, nz, TextureFormat.R16, false) { name = "mist_noise", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, anisoLevel = 0 };
                noise.SetPixelData(raw, 0); noise.Apply(false);
                if (fresh) AssetDatabase.CreateAsset(noise, NoisePath); else EditorUtility.SetDirty(noise);
                mat.SetTexture("_Noise", noise);
                return $"noise {nx}x{ny}x{nz}";
            }
            finally { RenderTexture.active = null; made.Reverse(); foreach (var o in made) UnityEngine.Object.DestroyImmediate(o); }
        }

        const string LayerShader = @"Shader ""Hidden/Descent/LeafLayers"" { Properties { _MainTex ("""", 2D) = ""white"" {} _Cutoff ("""", Float) = 0.5 }
CGINCLUDE
#include ""UnityCG.cginc""
sampler2D _MainTex; float4 _MainTex_ST; float _Cutoff; float4x4 _SunVP; float4 _SunFrom, _SunDown;
struct f { float4 p : SV_POSITION; float2 uv : TEXCOORD0; float d : TEXCOORD1; };
f vert(appdata_base i) { f o; float3 w = mul(unity_ObjectToWorld, i.vertex).xyz; o.p = mul(_SunVP, float4(w, 1)); o.uv = TRANSFORM_TEX(i.texcoord, _MainTex); o.d = dot(w - _SunFrom.xyz, _SunDown.xyz); return o; }
float one(f i) : SV_Target { clip(tex2Dbias(_MainTex, float4(i.uv, 0, -1)).a - _Cutoff); return 1; }
float way(f i) : SV_Target { clip(tex2Dbias(_MainTex, float4(i.uv, 0, -1)).a - _Cutoff); return i.d; }
ENDCG
SubShader { ZTest Always ZWrite Off Cull Off
Pass { Blend One One CGPROGRAM
#pragma vertex vert
#pragma fragment one
ENDCG }
Pass { BlendOp Min Blend One One CGPROGRAM
#pragma vertex vert
#pragma fragment way
ENDCG }
Pass { BlendOp Max Blend One One CGPROGRAM
#pragma vertex vert
#pragma fragment way
ENDCG } } }";

        /// For the leaves (shader Descent/Tree), at half the size of the map: way of the light to the first and to the last
        /// leaf, layers of leaves between them (mean of the four texels, 1 = 32), way to the first solid thing.
        static string WriteLeafMap(LODGroup[] lods, Vector3 centre, Quaternion look, Vector3 S, float width, float height, int mw, int mh, float near, float last)
        {
            int w = mw / 2, h = mh / 2;
            float[] solid = DrawMap(lods, centre, look, S, width, height, w, h, true);
            var leaves = DrawLeaves(lods, centre, look, S, width, height, mw, mh);
            var raw = new ushort[w * h * 4];
            Func<float, ushort> u = f => (ushort)Mathf.RoundToInt(Mathf.Clamp01((f - near) / (last - near)) * 65535f);
            double sum = 0; int n = 0;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    float a = 1e9f, b = 0f, c = 0f;
                    for (int k = 0; k < 4; k++) { int j = (y * 2 + (k >> 1)) * mw + x * 2 + (k & 1); a = Mathf.Min(a, leaves[1][j]); b = Mathf.Max(b, leaves[2][j]); c += leaves[0][j] * 0.25f; }
                    int o = (y * w + x) * 4;
                    raw[o] = u(a); raw[o + 1] = c > 0f ? u(b) : (ushort)65535; raw[o + 2] = (ushort)Mathf.RoundToInt(Mathf.Clamp01(c / 32f) * 65535f); raw[o + 3] = u(solid[y * w + x]);
                    if (c > 0f) { sum += c; n++; }
                }
            DescentUtil.WriteBytes(LeafPath, DescentUtil.Png16(raw, w, h));
            Import(LeafPath, TextureImporterFormat.RGBA64, FilterMode.Point, Mathf.Max(w, h));
            return $"leaves over {100f * n / (w * h):F0} % of the map, {sum / Math.Max(1, n):F1} layers on average";
        }

        /// [0] number of leaves on the way of the light, [1] way to the first, [2] to the last.
        static float[][] DrawLeaves(LODGroup[] lods, Vector3 centre, Quaternion look, Vector3 S, float width, float height, int mw, int mh)
        {
            var made = new List<UnityEngine.Object>(); var cb = new CommandBuffer();
            try
            {
                var sh = ShaderUtil.CreateShaderAsset(LayerShader, true); sh.hideFlags = HideFlags.HideAndDontSave; made.Add(sh);
                var of = new Dictionary<Material, Material>();
                var list = new List<Renderer>(); var inGroup = new HashSet<Renderer>();
                foreach (var l in lods)
                {
                    var levels = l.GetLODs();
                    for (int i = 0; i < levels.Length; i++) foreach (var r in levels[i].renderers) if (r != null) { inGroup.Add(r); if (i == 0) list.Add(r); }
                }
                foreach (var r in UnityEngine.Object.FindObjectsOfType<MeshRenderer>()) if (!inGroup.Contains(r)) list.Add(r);
                Vector3 from = centre + S * CameraWay;
                var view = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.TRS(from, look, Vector3.one).inverse;
                var proj = GL.GetGPUProjectionMatrix(Matrix4x4.Ortho(-width / 2, width / 2, -height / 2, height / 2, 0f, 2 * CameraWay), true);
                cb.SetGlobalMatrix("_SunVP", proj * view); cb.SetGlobalVector("_SunFrom", from); cb.SetGlobalVector("_SunDown", -S);
                var outp = new float[3][];
                for (int pass = 0; pass < 3; pass++)
                {
                    var rt = new RenderTexture(mw, mh, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { hideFlags = HideFlags.HideAndDontSave }; made.Add(rt); rt.Create();
                    cb.SetRenderTarget(rt); cb.ClearRenderTarget(false, true, pass == 1 ? new Color(1e9f, 0, 0, 0) : Color.clear);
                    foreach (var r in list)
                    {
                        if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                        var mats = r.sharedMaterials;
                        for (int s = 0; s < mats.Length; s++)
                        {
                            var m = mats[s]; if (m == null || !(m.name.StartsWith("M_Trees_Leaf_") || m.name.StartsWith("M_Link_Leaf_") || m.name.StartsWith("M_HillWest_"))) continue;
                            if (!of.TryGetValue(m, out var d)) { d = new Material(sh) { hideFlags = HideFlags.HideAndDontSave }; made.Add(d); d.mainTexture = m.mainTexture; d.mainTextureScale = m.mainTextureScale; d.mainTextureOffset = m.mainTextureOffset; if (m.HasProperty("_Cutoff")) d.SetFloat("_Cutoff", m.GetFloat("_Cutoff")); of[m] = d; }
                            cb.DrawRenderer(r, d, s, pass);
                        }
                    }
                    Graphics.ExecuteCommandBuffer(cb); cb.Clear();
                    cb.SetGlobalMatrix("_SunVP", proj * view);
                    var t = new Texture2D(mw, mh, TextureFormat.RFloat, false, true) { hideFlags = HideFlags.HideAndDontSave };
                    RenderTexture.active = rt; t.ReadPixels(new Rect(0, 0, mw, mh), 0, 0); RenderTexture.active = null;
                    outp[pass] = t.GetPixelData<float>(0).ToArray();
                    UnityEngine.Object.DestroyImmediate(t);
                }
                return outp;
            }
            finally { cb.Release(); RenderTexture.active = null; made.Reverse(); foreach (var o in made) UnityEngine.Object.DestroyImmediate(o); }
        }

        /// The leaves of the trees (shader Descent/Tree) read the same maps: how many leaves the sun has crossed before a
        /// point, and whether a house stands in the way. Called after Build and after the material library.
        public static string SetTreeMaps()
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat == null) return "[Descent] tree maps: no sun map yet";
            int n = 0;
            foreach (var g in AssetDatabase.FindAssets("t:Material", new[] { "Assets/Descent/Materials" }))
            {
                var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g));
                if (m == null || m.shader == null || (m.shader.name != "Descent/Tree" && m.shader.name != "Descent/BarCard")) continue;
                CopyMaps(mat, m); EditorUtility.SetDirty(m); n++;
            }
            AssetDatabase.SaveAssets();
            return "[Descent] tree maps: " + n + " materials";
        }

        public static void CopyMaps(Material tree)
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MatPath);
            if (mat != null) CopyMaps(mat, tree);
        }

        static void CopyMaps(Material shafts, Material tree)
        {
            if (tree.HasProperty("_LeafMap")) tree.SetTexture("_LeafMap", AssetDatabase.LoadAssetAtPath<Texture2D>(LeafPath));
            if (tree.HasProperty("_SunMap")) tree.SetTexture("_SunMap", AssetDatabase.LoadAssetAtPath<Texture2D>(MapPath));   // bars of far fences
            var c = shafts.GetVector("_MapCentre"); c.w = 1f; tree.SetVector("_MapCentre", c);
            foreach (var p in new[] { "_SunDir", "_MapRight", "_MapUp", "_MapRange" }) tree.SetVector(p, shafts.GetVector(p));
        }

        static bool IsPlant(Renderer r)
        {
            foreach (var m in r.sharedMaterials) if (m != null && (m.name.StartsWith("M_Trees_") || m.name.StartsWith("M_Link_Leaf_") || m.name.StartsWith("M_Link_Imp_") || m.name.StartsWith("M_HillWest_"))) return true;
            return false;
        }

        /// Also one that is switched off.
        static void RemoveOld()
        {
            var scene = EditorSceneManager.GetActiveScene();
            foreach (var root in scene.GetRootGameObjects()) if (root.name == ObjectName) UnityEngine.Object.DestroyImmediate(root);
            EditorSceneManager.MarkSceneDirty(scene);
        }

        static float Weight(Config cfg, string group)
        {
            float w = 0f; int best = -1;
            foreach (var g in cfg.groups) if (g.prefix.Length > best && group.StartsWith(g.prefix, StringComparison.Ordinal)) { best = g.prefix.Length; w = g.weight; }
            return w;
        }

        static int Cell(float v, float from, float size) => Mathf.Clamp((int)((v - from) / size * ZoneSize), 0, ZoneSize - 1);

        /// A readable copy of a picture with one channel, the ground heights or the map (the assets are not readable).
        static Texture2D Readable(string path)
        {
            var src = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(src, rt);
            var copy = new Texture2D(src.width, src.height, TextureFormat.RFloat, false, true) { wrapMode = TextureWrapMode.Clamp };
            RenderTexture.active = rt; copy.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0); copy.Apply();
            RenderTexture.active = null; RenderTexture.ReleaseTemporary(rt);
            return copy;
        }

        /// Distances from the plane CameraWay before the centre, along the light; trees in full detail or (bare) without plants.
        static float[] DrawMap(LODGroup[] lods, Vector3 centre, Quaternion look, Vector3 S, float width, float height, int mw, int mh, bool bare)
        {
            var made = new List<UnityEngine.Object>();
            CommandBuffer cb = null;
            var hidden = new List<Renderer>();
            try
            {
                if (bare) foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>()) if (!r.forceRenderingOff && IsPlant(r)) { r.forceRenderingOff = true; hidden.Add(r); }
                var sh = ShaderUtil.CreateShaderAsset(CopyShader, true); sh.hideFlags = HideFlags.HideAndDontSave; made.Add(sh);
                var cm = new Material(sh) { hideFlags = HideFlags.HideAndDontSave }; made.Add(cm);
                cm.SetFloat("_Far", 2 * CameraWay);
                var dist = new RenderTexture(mw, mh, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Point }; made.Add(dist);
                var target = new RenderTexture(mw, mh, 24, RenderTextureFormat.ARGB32) { hideFlags = HideFlags.HideAndDontSave }; made.Add(target);
                var go = new GameObject("SunMapCamera") { hideFlags = HideFlags.HideAndDontSave }; made.Add(go);
                var c = go.AddComponent<Camera>();
                c.enabled = false; c.orthographic = true; c.orthographicSize = height / 2; c.aspect = width / height;
                c.nearClipPlane = 0f; c.farClipPlane = 2 * CameraWay; c.useOcclusionCulling = false; c.allowMSAA = false;
                c.renderingPath = RenderingPath.Forward; c.clearFlags = CameraClearFlags.SolidColor; c.depthTextureMode = DepthTextureMode.Depth;
                if (Camera.main) c.cullingMask = Camera.main.cullingMask;
                go.transform.SetPositionAndRotation(centre + S * CameraWay, look);
                c.targetTexture = target; c.aspect = width / height;
                cb = new CommandBuffer();
                cb.Blit(new RenderTargetIdentifier("_CameraDepthTexture"), dist, cm);
                c.AddCommandBuffer(CameraEvent.AfterDepthTexture, cb);
                foreach (var l in lods) l.ForceLOD(0);
                c.Render();
                c.targetTexture = null;
                var t = new Texture2D(mw, mh, TextureFormat.RFloat, false, true) { hideFlags = HideFlags.HideAndDontSave }; made.Add(t);
                RenderTexture.active = dist; t.ReadPixels(new Rect(0, 0, mw, mh), 0, 0); RenderTexture.active = null;
                return t.GetPixelData<float>(0).ToArray();
            }
            finally
            {
                foreach (var l in lods) if (l) l.ForceLOD(-1);
                foreach (var r in hidden) if (r) r.forceRenderingOff = false;
                cb?.Release();
                made.Reverse();
                foreach (var o in made) UnityEngine.Object.DestroyImmediate(o);
            }
        }

        static void Import(string path, TextureImporterFormat format, FilterMode filter, int size)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var ti = (TextureImporter)AssetImporter.GetAtPath(path);
            ti.textureType = TextureImporterType.Default; ti.sRGBTexture = false; ti.mipmapEnabled = false; ti.isReadable = false;
            ti.alphaSource = format == TextureImporterFormat.RGBA64 ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None; ti.npotScale = TextureImporterNPOTScale.None;
            ti.filterMode = filter; ti.wrapMode = TextureWrapMode.Clamp; ti.anisoLevel = 0;
            var ps = ti.GetPlatformTextureSettings("Standalone");
            ps.overridden = true; ps.format = format; ps.maxTextureSize = Mathf.NextPowerOfTwo(size);
            ti.SetPlatformTextureSettings(ps);
            ti.SaveAndReimport();
        }

        /// x = 0..1 round the sun, y = 0..1 from the sun to the opposite side. The bounds hold the whole world, so the
        /// engine never leaves the net out.
        static Mesh Net()
        {
            var m = AssetDatabase.LoadAssetAtPath<Mesh>(NetPath);
            if (m == null) { m = new Mesh { name = "SunShaftsNet" }; AssetDatabase.CreateAsset(m, NetPath); }
            var v = new Vector3[(NetAround + 1) * (NetRings + 1)];
            for (int r = 0; r <= NetRings; r++) for (int q = 0; q <= NetAround; q++) v[r * (NetAround + 1) + q] = new Vector3((float)q / NetAround, (float)r / NetRings, 0f);
            var t = new int[NetAround * NetRings * 6]; int o = 0;
            // Whole rings one after another. Narrow bands from the sun outwards compute fewer vertices twice, but on an
            // RTX 3070 Ti the effect took 0.46 ms with them against 0.36 ms with rings (1920x1080, towards the sun).
            for (int r = 0; r < NetRings; r++)
                for (int q = 0; q < NetAround; q++)
                {
                    int b = r * (NetAround + 1) + q;
                    t[o++] = b; t[o++] = b + 1; t[o++] = b + NetAround + 1; t[o++] = b + 1; t[o++] = b + NetAround + 2; t[o++] = b + NetAround + 1;
                }
            m.Clear(); m.indexFormat = IndexFormat.UInt32; m.vertices = v; m.triangles = t;
            m.bounds = new Bounds(Vector3.zero, Vector3.one * 4000f);
            EditorUtility.SetDirty(m);
            return m;
        }
    }
}
