using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Builds/updates Assets/Descent/Materials/*.mat from _Descent/materials.json (outside Assets).
    /// Texture paths in the JSON are relative to Assets/Descent/Textures/.
    public static class DescentMaterialLibrary
    {
        public const string JsonPath = "_Descent/materials.json";
        const string TexRoot = "Assets/Descent/Textures/";

        [Serializable]
        public class Entry
        {
            public string name = "";
            public string shader = "standard";   // standard | cutout | foliage | transparent | unlit | groundblend
            public string color = "#FFFFFF";
            public float[] color_gain;           // optional [r, g, b]: multiplies the colour in linear light, may exceed 1 (a hex colour cannot)
            public string albedo = "";
            public string normal = "";
            public float normal_scale = 1f;
            public string ms = "";                 // metallic (R) + smoothness (A)
            public string ao = "";
            public float ao_strength = 1f;
            public float smoothness = 0.2f;
            public float metallic = 0f;
            public float tile_m = 0f;               // >0: UV0 is in metres, texture covers tile_m metres
            public float[] tiling = new float[0];   // explicit tiling (overrides tile_m)
            public string emission = "";            // hex colour; enables emission
            public float emission_intensity = 0f;
            public string emission_map = "";
            public float cutoff = 0.5f;
            public float wind = 0f;                 // foliage wind strength
            public float cloth = 0f;                // standard and cutout: > 0 = fabric that moves in the wind (shader Descent/Cloth), 1 = as far as _Descent/cloth/rules.json says
            public float translucency = 0.5f;       // foliage back-light
            public float crown_radius = 0f;         // foliage: radius (m, object space) of the crown whose inside is darkened; 0 = shader default (4.5, a tree). A plant needs its own: the sunflowers, 0.3 m wide, came out half as bright
            public float hue_variation = -1f;       // foliage: hue shift per plant (each instance gets its own from its position), 0..0.5; negative = shader default (0.12)
            public float cluster_variation = -1f;   // foliage: brightness variation per 0.6 m leaf cluster, 0..0.3; negative = shader default (0.1)
            public float inner_occlusion = -1f;     // foliage: how much the inside of the crown is darkened, 0..1; negative = shader default (0.45)
            public float shade_through = -1f;       // foliage: share of the sun light that reaches a leaf in the shadow of the leaves above it, 0..1; negative = 0.35 (a broadleaf crown). A dense conifer or a hedge lets less through (about 0.15)
            public float saturation = -1f;          // foliage: saturation of the leaf colour, 0..1.5; negative = 0.8 (the leaf textures are about a quarter too saturated for the grading without the shadow wash). 1 leaves the texture as it is.
            public float gain = -1f;                // tree: brightness of the leaves; negative = shader default
            public float far_open = 0f;             // tree: > 0 marks a far card (impostor) and is its openness to the sky
            public float far_sun = -1f;             // tree: share of the sun a far card gets; negative = shader default
            public float[] through;                 // tree: light through a leaf by colour, share of the reflected
            public float crown_shade = 0f;          // bark (shader Descent/Bark): 1 = darker where the own crown hides the sky
            public float neighbours = -1f;          // tree, foliage, bark: shade of the plants around, 0 = none; negative = shader default
            public float scatter = -1f, wrap = -1f, open_floor = -1f;   // tree: see the shader Descent/Tree; negative = its default
            public bool instancing = true;
            public string height = "";              // height map (1 = top) for relief (StandardPlus POM)
            public float parallax_m = 0f;           // real depth of the height range 0..1, metres
            public float macro_m = 0f;              // size of the world-space brightness variation that hides the tile repeat (StandardPlus); 0 = by kind. A scale model needs about 0.6
            public float macro_strength = -1f;      // its strength 0..1; negative = by kind
            public float grime = 0f;                // StandardPlus walls: darker, greyer dirt near the ground, 0..1 (0 = clean)
            public float grime_height_m = 0.9f;     // how high above the ground that dirt reaches
            public float streaks = 0f;              // StandardPlus walls: faint vertical rain streaks, 0..1
            // StandardPlus split stone paving (needs height, ms and albedo of the same set): colours as sRGB hex, empty map = off
            public string setts_map = "";           // R, G random per stone, B mortar order, A stone
            public string setts_dark = "#333336", setts_light = "#75736F", setts_warm = "#756054", setts_pale = "#999A9C";
            public string setts_joint = "#3F3B36", setts_mortar = "#A6A49C";
            public float setts_warm_share = 0.08f, setts_pale_share = 0.1f, setts_drift_m = 80f;
            public float setts_mortar_cover = 0.1f, setts_mortar_spread = 0.08f, setts_mortar_m = 9f, setts_mortar_soft = 0.04f;
            public int render_queue = 0;            // decal: 0 = the shader's own queue (before the skybox); 3000 for a blended card that is seen against open sky
            public float base_smoothness = 0.5f;    // carpaint: the base coat under the clear coat ("smoothness" is the clear coat's)
            public float dust = 0.6f;               // carpaint: strength of the dust that the vertex colour G asks for
            public string dust_color = "";          // carpaint; empty = the shader's default
            public float grazing_alpha = 0f;        // decal: 1 = a card that stands for a row of bars gets denser at sharp view angles, as real bars do
            // shader "grass" (Descent/Grass, WP grass_field): masks over a world rectangle
            public string grass_mask = "";          // RGBA: R lawn density, G dryness, B tall density, A height
            public string grass_ground_y = "";      // 16-bit ground height
            public float[] grass_rect = new float[0];      // minX, minZ, sizeX, sizeZ
            public float[] grass_y_range = new float[0];   // height of 0 and of 1 in grass_ground_y
            public float[] grass_fade = new float[0];      // fade start, end (m)
            public string dry_color = "";
            // shader "groundblend" (Descent/GroundBlend): three tiling layers (UV0 in metres) blended by a world mask
            // (RGB = weights of layers 1, 2, 3) and by their heights. Flat fields, because JsonUtility does not read
            // arrays of objects reliably. Height maps: R height (1 = top), G ambient occlusion.
            public string layer1_albedo = "", layer1_normal = "", layer1_height = "";
            public string layer2_albedo = "", layer2_normal = "", layer2_height = "";
            public string layer3_albedo = "", layer3_normal = "", layer3_height = "";
            public float layer1_tile_m = 0f, layer2_tile_m = 0f, layer3_tile_m = 0f;                 // 0 = tile_m
            public float layer1_smoothness = -1f, layer2_smoothness = -1f, layer3_smoothness = -1f;  // negative = smoothness
            public float[] indirect_tint = null;   // groundblend: rgb factor of the scattered light only (lightmap, probes); grass is yellower in the shade than the sky makes it
            public float specular_f0 = 0.04f;   // groundblend: reflection seen head-on; 0.04 = Standard, grass about 0.01 (blades shade each other)
            public float layer1_normal_scale = 1f, layer2_normal_scale = 1f, layer3_normal_scale = 1f;
            public float layer1_height_scale = 1f, layer2_height_scale = 1f, layer3_height_scale = 1f;  // weight of the height in the blend
            public float layer1_ao_strength = 1f, layer2_ao_strength = 1f, layer3_ao_strength = 1f;    // AO from G of the height map
            public string blend_mask = "";                 // RGB weights over blend_rect (linear: name it *_mask)
            public float[] blend_rect = new float[0];      // minX, minZ, sizeX, sizeZ (Unity world)
            public float blend_soft = 0.1f;                // width of the height blend band, in height units 0..1
            // groundblend: relief of tufts of 10 to 40 cm on a big lawn slope (its grain at 15 to 70 m); empty = off
            public string sward_normal = "", sward_mask = "";
            public float sward_tile_m = 6f;
            public float sward_axis_deg = 0f;              // azimuth (from north, clockwise) of the main contour direction of the slope
            public float[] sward_params = new float[0];    // normal scale, tone, openness on light, tint by tuft kind
            public string notes = "";
        }

        /// The grass field material entry (if any): lawn materials take its mask so the texture matches the 3D grass.
        static Entry grassField;

        [Serializable]
        class Library { public Entry[] materials = new Entry[0]; }

        [MenuItem("Descent/Build Material Library")]
        public static void BuildMenu() => Build();

        /// All entries from _Descent/materials.json plus every fragment _Descent/materials.d/*.json (later files win).
        public static System.Collections.Generic.List<Entry> LoadEntries(System.Collections.Generic.List<string> sources)
        {
            var files = new System.Collections.Generic.List<string>();
            string main = Path.Combine(Directory.GetCurrentDirectory(), JsonPath);
            if (File.Exists(main)) files.Add(main);
            string dir = Path.Combine(Directory.GetCurrentDirectory(), "_Descent/materials.d");
            if (Directory.Exists(dir))
            {
                var frags = Directory.GetFiles(dir, "*.json");
                Array.Sort(frags, StringComparer.Ordinal);
                files.AddRange(frags);
            }
            var byName = new System.Collections.Generic.Dictionary<string, Entry>();
            var order = new System.Collections.Generic.List<string>();
            foreach (var f in files)
            {
                var lib = JsonUtility.FromJson<Library>(File.ReadAllText(f));
                if (lib?.materials == null) continue;
                sources?.Add(Path.GetFileName(f));
                foreach (var e in lib.materials)
                {
                    if (string.IsNullOrEmpty(e.name)) continue;
                    if (!byName.ContainsKey(e.name)) order.Add(e.name);
                    byName[e.name] = e;
                }
            }
            return order.ConvertAll(n => byName[n]);
        }

        public static string Build()
        {
            var sources = new System.Collections.Generic.List<string>();
            var entries = LoadEntries(sources);
            grassField = entries.Find(x => x.shader == "grass" && !string.IsNullOrEmpty(x.grass_mask));
            Directory.CreateDirectory(DescentModelPostprocessor.MaterialsRoot);
            int created = 0, updated = 0;
            var missing = new System.Collections.Generic.List<string>();
            foreach (var e in entries)
            {
                if (string.IsNullOrEmpty(e.name)) continue;
                string path = DescentModelPostprocessor.MaterialsRoot + e.name + ".mat";
                var m = AssetDatabase.LoadAssetAtPath<Material>(path);
                Shader sh = IsBark(e) ? Shader.Find("Descent/Bark") : IsBarCard(e) ? Shader.Find("Descent/BarCard") : IsCloth(e) ? Shader.Find(DescentCloth.ShaderName) ?? Shader.Find("Standard") : PlusKind(e) != null ? Shader.Find("Descent/StandardPlus") : e.shader == "unlit" && string.IsNullOrEmpty(e.albedo) ? Shader.Find("Unlit/Color") : ShaderFor(e.shader);
                if (m == null)
                {
                    m = new Material(sh) { name = e.name };
                    AssetDatabase.CreateAsset(m, path);
                    created++;
                }
                else { m.shader = sh; updated++; }
                Apply(m, e, missing);
                EditorUtility.SetDirty(m);
            }
            AssetDatabase.SaveAssets();
            DescentModelPostprocessor.RemapAll();
            string msg = $"[Descent] Materials: {created} created, {updated} updated from {string.Join(", ", sources)}" + (missing.Count > 0 ? "; missing textures: " + string.Join(", ", missing) : "");
            Debug.Log(msg);
            return msg;
        }

        static Shader ShaderFor(string kind)
        {
            switch (kind)
            {
                case "foliage": return Shader.Find("Descent/Foliage") ?? Shader.Find("Standard");
                case "tree": return Shader.Find("Descent/Tree") ?? Shader.Find("Standard");
                case "grass": return Shader.Find("Descent/Grass") ?? Shader.Find("Standard");
                case "decal": return Shader.Find("Descent/Decal") ?? Shader.Find("Standard");
                case "groundblend": return Shader.Find("Descent/GroundBlend") ?? Shader.Find("Standard");
                case "carpaint": return Shader.Find("Descent/CarPaint") ?? Shader.Find("Standard");
                case "unlit": return Shader.Find("Unlit/Texture");
                default: return Shader.Find("Standard");
            }
        }

        /// The far picture of a row of bars. It is blended, so Unity gives it no sun shadow; its own shader asks the sun map.
        static bool IsBarCard(Entry e) => e.shader == "decal" && e.grazing_alpha > 0f;
        static bool IsBark(Entry e) => e.shader == "standard" && e.crown_shade > 0f;
        static bool IsCloth(Entry e) => e.cloth > 0f && (e.shader == "standard" || e.shader == "cutout");

        static void ShaderDefaults(Material m)
        {
            for (int i = 0; i < m.shader.GetPropertyCount(); i++)
            {
                var t = m.shader.GetPropertyType(i); string p = m.shader.GetPropertyName(i);
                if (t == UnityEngine.Rendering.ShaderPropertyType.Float || t == UnityEngine.Rendering.ShaderPropertyType.Range) m.SetFloat(p, m.shader.GetPropertyDefaultFloatValue(i));
                else if (p == "_Through" || p == "_SkyTint") m.SetVector(p, m.shader.GetPropertyDefaultVectorValue(i));
            }
        }

        /// Tiling opaque surfaces get Descent/StandardPlus (macro variation; walls also grime). null = keep the plain shader
        /// (not tiling, emissive, or another shader kind).
        static string PlusKind(Entry e)
        {
            if (IsBark(e) || IsCloth(e)) return null;
            if (e.shader != "standard" || e.tile_m <= 0f || !string.IsNullOrEmpty(e.emission)) return null;
            string n = e.name;
            string[] ground = { "Grass", "Soil", "Asphalt", "Pavers", "Ballast", "Concrete_Slab", "Concrete_Curb", "M_Ground_", "Sett", "Bikelane" };
            string[] walls = { "Brick", "Plaster", "Facade", "Concrete_Panel", "Rustic", "Shuba", "Concrete_Weathered", "Wall" };
            foreach (var k in walls) if (n.Contains(k)) return "wall";
            foreach (var k in ground) if (n.Contains(k)) return n.Contains("Grass") ? "grass" : "ground";
            if (n.Contains("Roof")) return "roof";
            // every other tiling surface (wood, stone, concrete, ceilings): only the variation that hides the repeat
            return "plain";
        }

        static void ApplyPlus(Material m, Entry e, string kind)
        {
            m.SetTexture("_MacroTex", AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + "shared/macro_noise_mask.png"));
            m.SetTexture("_GroundHeightTex", AssetDatabase.LoadAssetAtPath<Texture2D>(DescentLook.HeightTexPath));
            m.SetVector("_GroundRect", DescentLook.GroundRect);
            m.SetFloat("_HasMS", m.GetTexture("_MetallicGlossMap") != null ? 1f : 0f);
            switch (kind)
            {
                case "grass": m.SetFloat("_MacroScale", 29f); m.SetFloat("_MacroStrength", 0.32f); m.SetFloat("_MacroHue", 0.75f); m.SetFloat("_GrimeStrength", 0f); break;
                case "ground": m.SetFloat("_MacroScale", 23f); m.SetFloat("_MacroStrength", 0.2f); m.SetFloat("_MacroHue", 0.25f); m.SetFloat("_GrimeStrength", 0f); break;
                case "plain": m.SetFloat("_MacroScale", 9f); m.SetFloat("_MacroStrength", 0.1f); m.SetFloat("_MacroHue", 0.15f); m.SetFloat("_GrimeStrength", 0f); m.SetFloat("_StreakStrength", 0f); break;
                case "roof": m.SetFloat("_MacroScale", 17f); m.SetFloat("_MacroStrength", 0.18f); m.SetFloat("_MacroHue", 0.2f); m.SetFloat("_GrimeStrength", 0f); m.SetFloat("_StreakStrength", 0f); break;
                default: m.SetFloat("_MacroScale", 13f); m.SetFloat("_MacroStrength", 0.12f); m.SetFloat("_MacroHue", 0.2f); m.SetFloat("_GrimeStrength", 0f); m.SetFloat("_GrimeHeight", 0.9f); m.SetFloat("_StreakStrength", 0f); break;   // anything else: clean surfaces
            }

            if (e.macro_m > 0f) m.SetFloat("_MacroScale", e.macro_m);
            if (e.macro_strength >= 0f) m.SetFloat("_MacroStrength", e.macro_strength);

            // Dirt near the ground and rain streaks are off unless the entry asks for them; the shader draws them on
            // near-vertical faces only. It skips both while _GrimeStrength is 0, so streaks alone need a token value.
            float grime = Mathf.Clamp01(e.grime), streaks = Mathf.Clamp01(e.streaks);
            m.SetFloat("_GrimeStrength", grime > 0f ? grime : (streaks > 0f ? 0.002f : 0f));
            m.SetFloat("_GrimeHeight", e.grime_height_m > 0.01f ? e.grime_height_m : 0.9f);
            m.SetFloat("_StreakStrength", streaks);

            // relief: parallax occlusion mapping; depth in UV units = metres / tile size
            var hm = string.IsNullOrEmpty(e.height) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + e.height);
            bool relief = hm != null && e.parallax_m > 0f && e.tile_m > 0f;
            m.SetTexture("_ParallaxMap", relief ? hm : null);
            m.SetFloat("_Parallax", relief ? e.parallax_m / e.tile_m : 0f);
            m.SetFloat("_ParallaxSteps", kind == "grass" ? 14f : string.IsNullOrEmpty(e.setts_map) ? 10f : 18f);   // deep joints of the split setts show steps with 10
            m.SetVector("_ParallaxFade", new Vector4(5f, 18f, 0, 0));
            m.SetFloat("_HeightOcclusion", kind == "grass" ? 0.45f : 0.3f);
            m.SetFloat("_UseParallax", relief ? 1f : 0f);
            Keyword(m, "_PARALLAXMAP", relief);

            // setts: tone per stone and mortar by place
            var stones = string.IsNullOrEmpty(e.setts_map) ? null : AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + e.setts_map);
            if (stones == null && !string.IsNullOrEmpty(e.setts_map)) Debug.LogWarning("[Descent] " + e.name + ": no stone map " + e.setts_map);
            m.SetTexture("_StoneMap", stones);
            m.SetFloat("_UseSetts", stones != null ? 1f : 0f);
            Keyword(m, "_SETTS", stones != null);
            if (stones != null)
            {
                void Col(string prop, string hex) { if (ColorUtility.TryParseHtmlString(hex, out var c)) m.SetColor(prop, c); else Debug.LogWarning("[Descent] " + e.name + ": bad colour " + hex); }
                Col("_StoneDark", e.setts_dark); Col("_StoneLight", e.setts_light); Col("_StoneWarm", e.setts_warm); Col("_StonePale", e.setts_pale);
                Col("_JointColor", e.setts_joint); Col("_MortarColor", e.setts_mortar);
                m.SetVector("_StoneShare", new Vector4(e.setts_warm_share, e.setts_pale_share, e.tile_m, Mathf.Max(0.5f, e.setts_drift_m)));
                m.SetVector("_Mortar", new Vector4(e.setts_mortar_cover, e.setts_mortar_spread, Mathf.Max(0.5f, e.setts_mortar_m), Mathf.Max(0.002f, e.setts_mortar_soft)));
            }

            // lawns take the grass field mask (dry straw, thin grass over soil)
            bool lawn = kind == "grass" && grassField != null;
            var mask = lawn ? AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + grassField.grass_mask) : null;
            lawn &= mask != null;
            m.SetTexture("_GrassMaskTex", mask);
            if (lawn)
            {
                if (grassField.grass_rect.Length == 4) m.SetVector("_GrassRect", new Vector4(grassField.grass_rect[0], grassField.grass_rect[1], grassField.grass_rect[2], grassField.grass_rect[3]));
                if (ColorUtility.TryParseHtmlString(grassField.dry_color, out var dry)) m.SetColor("_DryColor", dry);
                m.SetFloat("_DryStrength", 0.5f);
                m.SetFloat("_BareStrength", 0.35f);
                m.SetFloat("_Desaturate", 0.45f);   // mid tones of the photos: B/G ≈ 0.82 (ours were 0.69)
            }
            m.SetFloat("_UseGrassMask", lawn ? 1f : 0f);
            Keyword(m, "_GRASSMASK", lawn);
        }

        static void ApplyGrass(Material m, Entry e, System.Collections.Generic.List<string> missing)
        {
            m.SetFloat("_Cutoff", e.cutoff);
            m.SetFloat("_Wind", e.wind);
            m.SetFloat("_Translucency", e.translucency);
            m.SetFloat("_Glossiness", e.smoothness);
            SetTex(m, "_GrassMaskTex", Tex(e.grass_mask, missing));
            SetTex(m, "_GroundYTex", Tex(e.grass_ground_y, missing));
            if (e.grass_rect.Length == 4) m.SetVector("_GrassRect", new Vector4(e.grass_rect[0], e.grass_rect[1], e.grass_rect[2], e.grass_rect[3]));
            if (e.grass_y_range.Length == 2) m.SetVector("_GroundYRange", new Vector4(e.grass_y_range[0], e.grass_y_range[1], 0, 0));
            if (e.grass_fade.Length == 2) m.SetVector("_Fade", new Vector4(e.grass_fade[0], e.grass_fade[1], 0, 0));
            if (ColorUtility.TryParseHtmlString(e.dry_color, out var dry)) m.SetColor("_DryColor", dry);
            // blades stay greener than the thatch/soil between them (green with dry tips)
            m.SetFloat("_DryStrength", 0.45f);
            m.SetFloat("_Desaturate", 0.3f);
        }

        /// Descent/GroundBlend: three tiling layers blended by a world mask and by their heights (village courtyard,
        /// M_Court_Ground), with the macro variation of StandardPlus over the result.
        static void ApplyGroundBlend(Material m, Entry e, System.Collections.Generic.List<string> missing)
        {
            string[] alb = { e.layer1_albedo, e.layer2_albedo, e.layer3_albedo };
            string[] nrm = { e.layer1_normal, e.layer2_normal, e.layer3_normal };
            string[] hgt = { e.layer1_height, e.layer2_height, e.layer3_height };
            float[] tile = { e.layer1_tile_m, e.layer2_tile_m, e.layer3_tile_m };
            float[] sm = { e.layer1_smoothness, e.layer2_smoothness, e.layer3_smoothness };
            for (int i = 0; i < 3; i++)
            {
                string k = (i + 1).ToString();
                SetTex(m, "_Albedo" + k, Tex(alb[i], missing));
                SetTex(m, "_Normal" + k, Tex(nrm[i], missing));
                SetTex(m, "_Height" + k, Tex(hgt[i], missing));
                m.SetFloat("_Tile" + k, tile[i] > 0f ? tile[i] : e.tile_m > 0f ? e.tile_m : 1f);
                if (sm[i] < 0f) sm[i] = e.smoothness;
            }
            m.SetVector("_Smoothness", new Vector4(sm[0], sm[1], sm[2], 0));
            if (m.HasProperty("_SpecularF0")) m.SetFloat("_SpecularF0", e.specular_f0);
            if (m.HasProperty("_IndirectTint")) m.SetVector("_IndirectTint", e.indirect_tint != null && e.indirect_tint.Length == 3 ? new Vector4(e.indirect_tint[0], e.indirect_tint[1], e.indirect_tint[2], 0) : new Vector4(1, 1, 1, 0));
            m.SetVector("_NormalScale", new Vector4(e.layer1_normal_scale, e.layer2_normal_scale, e.layer3_normal_scale, 0));
            m.SetVector("_HeightScale", new Vector4(e.layer1_height_scale, e.layer2_height_scale, e.layer3_height_scale, 0));
            m.SetVector("_AOStrength", new Vector4(e.layer1_ao_strength, e.layer2_ao_strength, e.layer3_ao_strength, 0));
            SetTex(m, "_BlendMask", Tex(e.blend_mask, missing));
            if (e.blend_rect != null && e.blend_rect.Length == 4) m.SetVector("_BlendRect", new Vector4(e.blend_rect[0], e.blend_rect[1], e.blend_rect[2], e.blend_rect[3]));
            m.SetFloat("_BlendSoft", e.blend_soft);
            bool sward = !string.IsNullOrEmpty(e.sward_normal) && !string.IsNullOrEmpty(e.sward_mask);
            SetTex(m, "_SwardNormal", sward ? Tex(e.sward_normal, missing) : null);
            SetTex(m, "_SwardMask", sward ? Tex(e.sward_mask, missing) : null);
            m.SetFloat("_Sward", sward ? 1f : 0f);
            if (sward) m.EnableKeyword("_SWARD"); else m.DisableKeyword("_SWARD");
            m.SetFloat("_SwardTile", Mathf.Max(0.5f, e.sward_tile_m));
            m.SetFloat("_SwardAxis", e.sward_axis_deg);
            if (e.sward_params != null && e.sward_params.Length == 4) m.SetVector("_SwardParams", new Vector4(e.sward_params[0], e.sward_params[1], e.sward_params[2], e.sward_params[3]));
            // macro variation as the ground kinds of StandardPlus; the shader puts most of the hue shift on the grass
            SetTex(m, "_MacroTex", AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + "shared/macro_noise_mask.png"));
            m.SetFloat("_MacroScale", e.macro_m > 0f ? e.macro_m : 23f);
            m.SetFloat("_MacroStrength", e.macro_strength >= 0f ? e.macro_strength : 0.25f);
            m.SetFloat("_MacroHue", 0.7f);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        }

        static Texture2D Tex(string rel, System.Collections.Generic.List<string> missing)
        {
            if (string.IsNullOrEmpty(rel)) return null;
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + rel);
            if (t == null) missing.Add(rel);
            return t;
        }

        static void Apply(Material m, Entry e, System.Collections.Generic.List<string> missing)
        {
            ColorUtility.TryParseHtmlString(e.color, out var col);
            if (e.color_gain != null && e.color_gain.Length == 3)
            {
                var lin = col.linear;
                col = new Color(Mathf.LinearToGammaSpace(lin.r * e.color_gain[0]), Mathf.LinearToGammaSpace(lin.g * e.color_gain[1]), Mathf.LinearToGammaSpace(lin.b * e.color_gain[2]), col.a);
            }
            m.color = col;
            var albedo = Tex(e.albedo, missing);
            if (m.HasProperty("_MainTex"))      // Unlit/Color (colour-only unlit entries) has no texture slot
            {
                m.mainTexture = albedo;
                Vector2 scale = Vector2.one;
                if (e.tiling != null && e.tiling.Length == 2) scale = new Vector2(e.tiling[0], e.tiling[1]);
                else if (e.tile_m > 0f) scale = Vector2.one / e.tile_m;
                m.mainTextureScale = scale;
            }
            m.enableInstancing = e.instancing;

            if (e.shader == "foliage")
            {
                SetTex(m, "_BumpMap", Tex(e.normal, missing));
                if (m.HasProperty("_Cutoff")) m.SetFloat("_Cutoff", e.cutoff);
                if (m.HasProperty("_Wind")) m.SetFloat("_Wind", e.wind);
                if (m.HasProperty("_Translucency")) m.SetFloat("_Translucency", e.translucency);
                if (e.crown_radius > 0f && m.HasProperty("_CrownRadius")) m.SetFloat("_CrownRadius", e.crown_radius);
                if (e.hue_variation >= 0f && m.HasProperty("_HueVariation")) m.SetFloat("_HueVariation", e.hue_variation);
                if (e.cluster_variation >= 0f && m.HasProperty("_ClusterVariation")) m.SetFloat("_ClusterVariation", e.cluster_variation);
                if (e.inner_occlusion >= 0f && m.HasProperty("_InnerOcclusion")) m.SetFloat("_InnerOcclusion", e.inner_occlusion);
                if (m.HasProperty("_ShadeThrough")) m.SetFloat("_ShadeThrough", e.shade_through >= 0f ? Mathf.Clamp01(e.shade_through) : 0.35f);
                if (m.HasProperty("_Saturation")) m.SetFloat("_Saturation", e.saturation >= 0f ? Mathf.Clamp(e.saturation, 0f, 1.5f) : 0.8f);
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", e.smoothness);
                m.renderQueue = e.render_queue > 0 ? e.render_queue : -1;   // tufts of a lawn: a queue for each material, so that equal tufts follow each other and are drawn together
                if (m.HasProperty("_Neighbours")) m.SetFloat("_Neighbours", e.neighbours >= 0f ? e.neighbours : m.shader.GetPropertyDefaultFloatValue(m.shader.FindPropertyIndex("_Neighbours")));
                DescentShadeVolume.CopyTo(m);
                return;
            }
            if (e.shader == "tree")
            {
                // everything the list does not name comes from the defaults of the shader, on every run
                ShaderDefaults(m);
                SetTex(m, "_BumpMap", Tex(e.normal, missing));
                m.SetFloat("_Cutoff", e.cutoff); m.SetFloat("_Wind", e.wind);
                if (e.hue_variation >= 0f) m.SetFloat("_HueVariation", e.hue_variation);
                if (e.cluster_variation >= 0f) m.SetFloat("_ClusterVariation", e.cluster_variation);
                if (e.saturation >= 0f) m.SetFloat("_Saturation", Mathf.Clamp(e.saturation, 0f, 1.5f));
                if (e.gain >= 0f) m.SetFloat("_Gain", e.gain);
                m.SetFloat("_FarOpen", e.far_open);
                if (e.far_sun >= 0f) m.SetFloat("_FarSun", e.far_sun);
                if (e.scatter >= 0f) m.SetFloat("_Scatter", e.scatter);
                if (e.wrap >= 0f) m.SetFloat("_Wrap", e.wrap);
                if (e.open_floor >= 0f) m.SetFloat("_OpenFloor", e.open_floor);
                if (e.through != null && e.through.Length == 3) m.SetVector("_Through", new Vector4(e.through[0], e.through[1], e.through[2], 0f));
                DescentSunShafts.CopyMaps(m);
                if (e.neighbours >= 0f) m.SetFloat("_Neighbours", e.neighbours);
                DescentShadeVolume.CopyTo(m);
                return;
            }
            if (e.shader == "grass") { ApplyGrass(m, e, missing); return; }
            if (e.shader == "groundblend") { ApplyGroundBlend(m, e, missing); return; }
            if (e.shader == "carpaint")
            {
                m.SetFloat("_Metallic", e.metallic);
                m.SetFloat("_Glossiness", e.smoothness);
                m.SetFloat("_BaseSmoothness", e.base_smoothness);
                m.SetFloat("_Dust", e.dust);
                m.SetFloat("_OcclusionStrength", e.ao_strength);
                if (!string.IsNullOrEmpty(e.dust_color) && ColorUtility.TryParseHtmlString(e.dust_color, out var dc)) m.SetColor("_DustColor", dc);
                m.renderQueue = -1;
                return;
            }
            if (e.shader == "unlit") return;
            if (e.shader == "decal")
            {
                SetTex(m, "_BumpMap", Tex(e.normal, missing));
                m.SetFloat("_BumpScale", e.normal_scale);
                m.SetFloat("_Glossiness", e.smoothness);
                // The shader's own queue is drawn before the skybox, which then paints over a blended card that has
                // only sky behind it (far fence grilles on the crest of the mound).
                m.renderQueue = e.render_queue > 0 ? e.render_queue : -1;
                if (m.HasProperty("_GrazingAlpha")) m.SetFloat("_GrazingAlpha", Mathf.Clamp01(e.grazing_alpha));
                if (IsBarCard(e))
                {   // smoothness 0 was a remedy for the pale edge-on card of the old shader; the iron itself has 0.373
                    if (e.smoothness <= 0f) m.SetFloat("_Glossiness", 0.373f);
                    DescentSunShafts.CopyMaps(m);
                }
                return;
            }

            if (IsBark(e))
            {
                ShaderDefaults(m);
                m.shaderKeywords = new string[0];
                var gloss = Tex(e.ms, missing);
                SetTex(m, "_BumpMap", Tex(e.normal, missing)); SetTex(m, "_MetallicGlossMap", gloss); SetTex(m, "_OcclusionMap", Tex(e.ao, missing));
                SetTex(m, "_MacroTex", AssetDatabase.LoadAssetAtPath<Texture2D>(TexRoot + "shared/macro_noise_mask.png"));
                m.SetFloat("_BumpScale", e.normal_scale); m.SetFloat("_Glossiness", e.smoothness); m.SetFloat("_GlossMapScale", Mathf.Max(e.smoothness, 0.01f)); m.SetFloat("_HasMS", gloss != null ? 1f : 0f);
                m.SetFloat("_OcclusionStrength", e.ao_strength); m.SetFloat("_CrownShade", e.crown_shade);
                if (e.macro_m > 0f) m.SetFloat("_MacroScale", e.macro_m);
                if (e.macro_strength >= 0f) m.SetFloat("_MacroStrength", e.macro_strength);
                if (e.neighbours >= 0f) m.SetFloat("_Neighbours", e.neighbours);
                m.renderQueue = -1;
                DescentShadeVolume.CopyTo(m);
                return;
            }
            var normal = Tex(e.normal, missing);
            SetTex(m, "_BumpMap", normal);
            m.SetFloat("_BumpScale", e.normal_scale);
            Keyword(m, "_NORMALMAP", normal != null);

            var ms = Tex(e.ms, missing);
            SetTex(m, "_MetallicGlossMap", ms);
            Keyword(m, "_METALLICGLOSSMAP", ms != null);
            m.SetFloat("_SmoothnessTextureChannel", 0f);
            m.SetFloat("_Metallic", e.metallic);
            m.SetFloat("_Glossiness", e.smoothness);
            m.SetFloat("_GlossMapScale", ms != null ? Mathf.Max(e.smoothness, 0.01f) : 1f);

            var ao = Tex(e.ao, missing);
            SetTex(m, "_OcclusionMap", ao);
            m.SetFloat("_OcclusionStrength", e.ao_strength);

            bool emissive = !string.IsNullOrEmpty(e.emission);
            Keyword(m, "_EMISSION", emissive);
            if (emissive)
            {
                ColorUtility.TryParseHtmlString(e.emission, out var ec);
                m.SetColor("_EmissionColor", ec * Mathf.Pow(2f, e.emission_intensity));
                SetTex(m, "_EmissionMap", Tex(e.emission_map, missing));
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
            }
            else
            {
                m.SetColor("_EmissionColor", Color.black);
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
            }
            if (m.shader.name == "Descent/StandardPlus") { ApplyPlus(m, e, PlusKind(e)); return; }
            if (m.shader.name == DescentCloth.ShaderName) { m.SetFloat("_Cloth", e.cloth); m.SetFloat("_HasMS", ms != null ? 1f : 0f); }
            SetMode(m, e.shader == "cutout" ? 1 : e.shader == "transparent" ? 3 : 0, e.cutoff);
        }

        static void SetTex(Material m, string prop, Texture t) { if (m.HasProperty(prop)) m.SetTexture(prop, t); }
        static void Keyword(Material m, string k, bool on) { if (on) m.EnableKeyword(k); else m.DisableKeyword(k); }

        /// Standard shader blend modes: 0 opaque, 1 cutout, 3 transparent.
        static void SetMode(Material m, int mode, float cutoff)
        {
            m.SetFloat("_Mode", mode);
            m.SetFloat("_Cutoff", cutoff);
            switch (mode)
            {
                case 0:
                    m.SetOverrideTag("RenderType", "");
                    m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                    m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
                    m.SetInt("_ZWrite", 1);
                    m.DisableKeyword("_ALPHATEST_ON"); m.DisableKeyword("_ALPHABLEND_ON"); m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    m.renderQueue = -1;
                    break;
                case 1:
                    m.SetOverrideTag("RenderType", "TransparentCutout");
                    m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                    m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
                    m.SetInt("_ZWrite", 1);
                    m.EnableKeyword("_ALPHATEST_ON"); m.DisableKeyword("_ALPHABLEND_ON"); m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                    m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
                    break;
                case 3:
                    m.SetOverrideTag("RenderType", "Transparent");
                    m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                    m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    m.SetInt("_ZWrite", 0);
                    m.DisableKeyword("_ALPHATEST_ON"); m.DisableKeyword("_ALPHABLEND_ON"); m.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                    m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent - 10;   // before the sun shafts (2999), which lay their haze over it; blended parts of avatars (3000) come after them
                    break;
            }
        }
    }
}
