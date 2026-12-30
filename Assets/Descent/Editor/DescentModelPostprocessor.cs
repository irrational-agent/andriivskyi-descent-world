using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Import settings for everything exported by the Blender pipeline (_Descent/blender/lib/descent_lib.py).
    /// Models: Assets/Descent/Models/**  — scale 1, no cameras/lights/animation, lightmap UVs for static geometry (DescentLightmapUV),
    ///         embedded materials remapped by name to Assets/Descent/Materials/<name>.mat.
    /// Textures: Assets/Descent/Textures/** — suffix decides the type (_normal, _ms, _ao, _mask, _height = linear).
    public class DescentModelPostprocessor : AssetPostprocessor
    {
        const string ModelsRoot = "Assets/Descent/Models/";
        const string TexturesRoot = "Assets/Descent/Textures/";
        public const string MaterialsRoot = "Assets/Descent/Materials/";
        /// Sizes the scene needs, written by the scene audit (DescentAudit.Run): { "sizes": [ { "path", "max" } ] }
        public const string TextureSizesPath = "_Descent/texture_sizes.json";
        static Dictionary<string, int> textureSizes; static System.DateTime textureSizesAt;
        /// Smaller sizes found by other means (what a visitor can see at best, pictures without detail). They hold for every texture.
        const string TextureCapsPath = "_Descent/texture_caps.json"; static Dictionary<string, int> textureCaps;
        /// The lighter world: some textures a step smaller than all the rules say, and the directions of the baked light at half size.
        /// "on": false and apply_texture_sizes.cs put everything back as it was.
        public const string LightPath = "_Descent/texture_light.json";
        [System.Serializable] class LightList { public bool on; public int directions; public List<DescentAudit.TextureSize> sizes = new List<DescentAudit.TextureSize>(); }
        static LightList light; static LightList Light { get { if (light == null) { string full = Path.Combine(Directory.GetCurrentDirectory(), LightPath); light = File.Exists(full) ? JsonUtility.FromJson<LightList>(File.ReadAllText(full)) : new LightList(); } return light; } }

        /// Written into the import settings of a texture of that list, so that one taken off the list is found and gets its size back.
        const string LightMark = "light"; static bool IsLight(string path) => Light.on && Light.sizes.Exists(e => e.path == path);

        static int HardCap(string assetPath)
        {
            if (textureCaps == null) { textureCaps = new Dictionary<string, int>(); string full = Path.Combine(Directory.GetCurrentDirectory(), TextureCapsPath); if (File.Exists(full)) foreach (var e in JsonUtility.FromJson<DescentAudit.TextureSizes>(File.ReadAllText(full)).sizes) textureCaps[e.path] = e.max;
                if (Light.on) foreach (var e in Light.sizes) textureCaps[e.path] = Mathf.Min(e.max, textureCaps.TryGetValue(e.path, out int m0) ? m0 : 8192); }
            return textureCaps.TryGetValue(assetPath, out int m) ? m : 8192;
        }

        static int SizeCap(string assetPath)
        {
            string full = Path.Combine(Directory.GetCurrentDirectory(), TextureSizesPath);
            if (textureSizes == null || (File.Exists(full) && File.GetLastWriteTimeUtc(full) != textureSizesAt))
            {
                textureSizes = new Dictionary<string, int>();
                if (File.Exists(full))
                {
                    textureSizesAt = File.GetLastWriteTimeUtc(full);
                    var t = JsonUtility.FromJson<DescentAudit.TextureSizes>(File.ReadAllText(full));
                    if (t?.sizes != null) foreach (var e in t.sizes) textureSizes[e.path] = e.max;
                }
            }
            return Mathf.Min(textureSizes.TryGetValue(assetPath, out int m) ? m : 8192, HardCap(assetPath));
        }

        /// Imports again the textures whose size cap in the table differs from what they were imported with.
        [MenuItem("Descent/Audit/Apply Texture Sizes")]
        public static void ApplyTextureSizesMenu() => Debug.Log(ApplyTextureSizes());

        public static string ApplyTextureSizes()
        {
            textureSizes = null; textureCaps = null; light = null;
            int n = 0;
            if (Directory.Exists("Assets/Descent/Scenes/Descent")) foreach (var path in Directory.GetFiles("Assets/Descent/Scenes/Descent", "Lightmap-*_comp_dir.png"))
            {
                var ti = (TextureImporter)AssetImporter.GetAtPath(path.Replace('\\', '/')); int want = Light.on && Light.directions > 0 ? Light.directions : 2048;
                if (ti.maxTextureSize != want) { ti.maxTextureSize = want; ti.SaveAndReimport(); n++; }
            }
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { "Assets/Descent/Textures" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var ti = AssetImporter.GetAtPath(path) as TextureImporter;
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (ti == null || tex == null) continue;
                if ((ti.userData == LightMark) != IsLight(path)) { AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); n++; continue; }
                ti.GetSourceTextureWidthAndHeight(out int sw, out int sh);
                int cap = SizeCap(path);
                int now = Mathf.Max(tex.width, tex.height), src = Mathf.Max(sw, sh);
                // imported larger than the cap, or smaller than both the cap and the source and the rules would allow more
                if (now > cap || (now < Mathf.Min(cap, src) && ti.maxTextureSize < Mathf.Min(cap, src) && cap < 8192)) { AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); n++; }
            }
            return "[Descent] texture sizes: " + n + " textures imported again";
        }

        public static bool IsNoLightmapModel(string path)
        {
            string p = path.ToLowerInvariant();
            return p.Contains("/vegetation/") || p.Contains("/foliage/") || p.Contains("/people/");
        }

        void OnPreprocessModel()
        {
            if (!assetPath.StartsWith(ModelsRoot)) return;
            var mi = (ModelImporter)assetImporter;
            mi.globalScale = 1f;
            mi.useFileScale = true;
            // Keep mesh names even in single-mesh FBX (otherwise Unity renames the only node to the file name
            // and the "_COL" / "_LODn" suffixes are lost).
            mi.preserveHierarchy = true;
            mi.bakeAxisConversion = false;
            mi.importCameras = false;
            mi.importLights = false;
            mi.importVisibility = false;
            mi.importBlendShapes = false;
            mi.animationType = ModelImporterAnimationType.None;
            mi.importAnimation = false;
            mi.importNormals = ModelImporterNormals.Import;
            mi.importTangents = ModelImporterTangents.CalculateMikk;
            mi.meshCompression = ModelImporterMeshCompression.Off;
            // readable during import, so that DescentLightmapUV can rewrite the vertex data in OnPostprocessModel (a mesh
            // imported as not readable refuses every setter there); Process() marks the meshes not readable when done
            mi.isReadable = !IsNoLightmapModel(assetPath) || DescentCrownOpenness.Wanted(assetPath);
            mi.addCollider = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            mi.materialLocation = ModelImporterMaterialLocation.InPrefab;
            // lightmap UVs are laid out in OnPostprocessModel for the density the model is baked at (DescentLightmapUV);
            // Unity's generator packs with a fixed margin and left charts smaller than a texel
            mi.generateSecondaryUV = false;
        }

        void OnPostprocessModel(GameObject root)
        {
            if (!assetPath.StartsWith(ModelsRoot)) return;
            // "_COL" meshes become invisible collision geometry.
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!mf.name.EndsWith("_COL")) continue;
                var r = mf.GetComponent<MeshRenderer>();
                if (r) Object.DestroyImmediate(r);
                var mc = mf.gameObject.AddComponent<MeshCollider>();
                mc.sharedMesh = mf.sharedMesh;
                Object.DestroyImmediate(mf);
            }
            if (DescentCrownOpenness.Wanted(assetPath)) DescentCrownOpenness.Process(root);
            if (!IsNoLightmapModel(assetPath)) DescentLightmapUV.Process(assetPath, root);
            else if (DescentCrownOpenness.Wanted(assetPath)) foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true)) if (mf.sharedMesh != null && mf.sharedMesh.isReadable) mf.sharedMesh.UploadMeshData(true);
        }

        void OnPreprocessTexture()
        {
            if (assetPath.EndsWith("_comp_dir.png") && Light.on && Light.directions > 0) ((TextureImporter)assetImporter).maxTextureSize = Light.directions;   // also after a new bake
            TextureRules(); if (!assetPath.StartsWith(TexturesRoot)) return; if (IsLight(assetPath)) assetImporter.userData = LightMark; else if (assetImporter.userData == LightMark) assetImporter.userData = ""; int cap = HardCap(assetPath); if (cap >= 8192) return;
            var ti = (TextureImporter)assetImporter; ti.maxTextureSize = Mathf.Min(ti.maxTextureSize, cap); var pc = ti.GetPlatformTextureSettings("Standalone"); if (pc.overridden && pc.maxTextureSize > cap) { pc.maxTextureSize = cap; ti.SetPlatformTextureSettings(pc); }
        }

        void TextureRules()
        {
            // Baked shadow masks: the world has one mixed light, so only the red channel holds anything. Unity's own choice
            // is ARGB4444 (16 grey levels, 10.7 MB per 2048 map); BC4 keeps finer steps in a quarter of the memory.
            if (assetPath.EndsWith("_comp_shadowmask.png"))
            {
                SetFormat((TextureImporter)assetImporter, TextureImporterFormat.BC4, 4096);
                return;
            }
            if (!assetPath.StartsWith(TexturesRoot)) return;
            var ti = (TextureImporter)assetImporter;
            string n = Path.GetFileNameWithoutExtension(assetPath).ToLowerInvariant();
            if (assetPath.Contains("/shared/ground_height"))
            {
                // world height map for Descent/StandardPlus: exact float values, no compression/mips (set by DescentLook)
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = false;
                ti.mipmapEnabled = false;
                ti.wrapMode = TextureWrapMode.Clamp;
                ti.npotScale = TextureImporterNPOTScale.None;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                ti.maxTextureSize = 1024;
                return;
            }
            if (assetPath.Contains("/grass_field/grass_field_mask") || assetPath.Contains("/grass_field/grass_field_ground_y"))
            {
                // world masks of Descent/Grass (sampled in the vertex shader): exact values, no mips; height in 16 bits
                bool height = assetPath.Contains("ground_y");
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = false;
                ti.alphaSource = height ? TextureImporterAlphaSource.None : TextureImporterAlphaSource.FromInput;
                ti.alphaIsTransparency = false;
                ti.mipmapEnabled = false;
                ti.wrapMode = TextureWrapMode.Clamp;
                ti.npotScale = TextureImporterNPOTScale.None;
                ti.textureCompression = TextureImporterCompression.Uncompressed;
                SetFormat(ti, height ? TextureImporterFormat.R16 : TextureImporterFormat.RGBA32, 2048);
                return;
            }
            if (assetPath.StartsWith(TexturesRoot + "Sky/"))
            {
                // Panoramic HDRI for Skybox/Panoramic: full resolution, no mips (avoids the u=0 seam), clamp V.
                ti.textureType = TextureImporterType.Default;
                ti.textureShape = TextureImporterShape.Texture2D;
                ti.mipmapEnabled = false;
                ti.maxTextureSize = 4096;
                ti.wrapModeU = TextureWrapMode.Repeat;
                ti.wrapModeV = TextureWrapMode.Clamp;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                return;
            }
            ti.mipmapEnabled = true;
            // Paving is seen at grazing angles far along the street: with 8 its joints blur into a flat tone beyond 10 m.
            bool paving = assetPath.Contains("/Textures/ground/") || assetPath.Contains("/Textures/link/paving_") || assetPath.Contains("/Lib/setts_") || assetPath.Contains("/Lib/paver_") || assetPath.Contains("/Lib/clinker_");
            ti.anisoLevel = paving ? 16 : 8;
            ti.maxTextureSize = 2048;
            ti.textureCompression = TextureImporterCompression.Compressed; // DXT1/DXT5 instead of BC7
            if (n.EndsWith("_normal"))
            {
                ti.textureType = TextureImporterType.NormalMap;
                ti.maxTextureSize = 1024;
            }
            else if (n.EndsWith("_ms") || n.EndsWith("_ao") || n.EndsWith("_mask") || n.EndsWith("_height"))
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = false;
                ti.maxTextureSize = 512;
                if (n.EndsWith("_height") && (assetPath.Contains("/Textures/Lib/") || assetPath.Contains("/Textures/ground/") || assetPath.Contains("/Textures/ground_relief/")))
                {
                    // relief (POM) of the ground: block artefacts of DXT1 would show as steps, BC4 keeps a clean single channel.
                    // The layer maps of Descent/GroundBlend (Textures/ground/) carry two channels, R height and G occlusion:
                    // in BC4 the G channel reads 0, the shader takes that as full occlusion and the lawn loses four fifths
                    // of its baked light (shaded grass came out black, 2026-12-12). BC5 keeps both channels.
                    ti.alphaSource = TextureImporterAlphaSource.None;
                    SetFormat(ti, assetPath.Contains("/Textures/ground/") ? TextureImporterFormat.BC5 : TextureImporterFormat.BC4, 1024);
                }
            }
            else if (System.Array.Exists(new[] { "shrub_", "thuja_", "robinia_", "picea_", "salix_alba_", "mistletoe_", "forest_belt" }, n.StartsWith))
            {
                // secondary foliage atlases: the 6 main park species keep 2048
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = true;
                ti.alphaIsTransparency = true;
                ti.mipMapsPreserveCoverage = true;
                ti.maxTextureSize = 1024;
            }
            else
            {
                ti.textureType = TextureImporterType.Default;
                ti.sRGBTexture = true;
                ti.alphaIsTransparency = n.EndsWith("_albedo_a") || n.Contains("leaf") || n.Contains("foliage") || n.Contains("cutout");
                // coverage preservation is for alpha-TESTED cards; alpha-BLENDED decals (mostly alpha < 0.5) must keep their mips
                bool blendedDecal = n.StartsWith("ground_details_hard") || n.StartsWith("ground_details_litter") || n.Contains("_blend_");   // "_blend_" in the name marks any other alpha-blended texture
                ti.mipMapsPreserveCoverage = ti.alphaIsTransparency && !blendedDecal;
            }
            // no larger than the scene shows it (_Descent/texture_sizes.json from the scene audit)
            // layer weights of Descent/GroundBlend over a whole lawn: 1 m mown stripes and the trimmed line at wall feet need
            // the full 2048 (6.5 cm per pixel over 134 m), and BC7 keeps the three weights free of DXT1 blocks
            // relief of the lawn slope (Textures/sward/): four separate channels, a 6 m tile seen from 1 m
            if (assetPath.Contains("/Textures/sward/"))
            {
                ti.maxTextureSize = 2048;
                ti.anisoLevel = 16;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                if (!n.EndsWith("_normal")) { ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = false; }
                return;
            }
            // the rubble wall of the Artists' alley: one 7.2 m atlas, looked at from 0.3 m along 150 m
            if (assetPath.Contains("/Textures/alley/wall_stone_"))
            {
                ti.maxTextureSize = n.EndsWith("_ms") ? 1024 : 4096;
                ti.anisoLevel = 16;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                if (n.EndsWith("_ms")) { ti.sRGBTexture = false; ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = false; }
                return;
            }
            // paintings of the Artists' alley: seen from half a metre, 900 px per metre
            if (assetPath.Contains("/Textures/alley/art_") || assetPath.Contains("/Textures/bld34/passage_") || assetPath.Contains("/Textures/bld34/bld34_mural_"))
            {
                ti.maxTextureSize = n.EndsWith("_albedo") ? 4096 : n.EndsWith("_ms") ? 1024 : 2048;
                ti.anisoLevel = 8;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                if (n.EndsWith("_ms")) { ti.sRGBTexture = false; ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = false; }
                return;
            }
            // split stone paving (Textures/setts/): 4 m tile right at the feet; the stone map carries four separate numbers
            if (assetPath.Contains("/Textures/setts/") || assetPath.Contains("/Textures/alley/ground_"))
            {
                bool big = n.EndsWith("_albedo") || n.EndsWith("_normal");
                ti.maxTextureSize = big ? 4096 : 2048;
                ti.anisoLevel = 16;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                if (n.EndsWith("_stone")) { ti.sRGBTexture = false; ti.alphaSource = TextureImporterAlphaSource.FromInput; ti.alphaIsTransparency = false; }
                return;
            }
            if (n.EndsWith("_blend_mask"))
            {
                ti.maxTextureSize = 2048;
                ti.textureCompression = TextureImporterCompression.CompressedHQ;
                return;
            }
            ti.maxTextureSize = Mathf.Min(ti.maxTextureSize, SizeCap(assetPath));
            // smaller in the world file, the same DXT format and memory on the graphics card (_Descent/texture_crunch.txt)
            bool crunch = Crunched(assetPath);
            ti.crunchedCompression = crunch;
            ti.compressionQuality = crunch ? 100 : 50;
        }

        public const string TextureCrunchPath = "_Descent/texture_crunch.txt";
        static HashSet<string> crunched; static System.DateTime crunchedAt;

        /// Is the texture in the list of textures that are stored crunched? The server refuses a world of more than about
        /// 1.2 GB (2026-12-25: 1.25 GB, "That file is much too big"). One path per line, "#" starts a comment.
        public static bool Crunched(string path)
        {
            string full = Path.Combine(Directory.GetCurrentDirectory(), TextureCrunchPath);
            if (!File.Exists(full)) return false;
            if (crunched == null || File.GetLastWriteTimeUtc(full) != crunchedAt)
            {
                crunchedAt = File.GetLastWriteTimeUtc(full);
                crunched = new HashSet<string>();
                foreach (var l in File.ReadAllLines(full)) if (l.Length > 0 && l[0] != '#') crunched.Add(l.Trim());
            }
            return crunched.Contains(path);
        }

        static void SetFormat(TextureImporter ti, TextureImporterFormat format, int maxSize)
        {
            ti.maxTextureSize = maxSize;
            foreach (var platform in new[] { "DefaultTexturePlatform", "Standalone" })
            {
                var s = ti.GetPlatformTextureSettings(platform);
                s.overridden = platform != "DefaultTexturePlatform";
                s.format = format;
                s.maxTextureSize = maxSize;
                ti.SetPlatformTextureSettings(s);
            }
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            foreach (var path in imported)
            {
                if (!path.StartsWith(ModelsRoot) || !path.EndsWith(".fbx", System.StringComparison.OrdinalIgnoreCase)) continue;
                RemapMaterials(path);
            }
        }

        /// Point embedded material slots to library materials of the same name (if present).
        public static bool RemapMaterials(string modelPath)
        {
            var mi = AssetImporter.GetAtPath(modelPath) as ModelImporter;
            if (mi == null) return false;
            var existing = mi.GetExternalObjectMap();
            bool changed = false;
            var names = new HashSet<string>();
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(modelPath))
                if (o is Material m) names.Add(m.name);
            foreach (var kv in existing)
                if (kv.Key.type == typeof(Material)) names.Add(kv.Key.name);
            foreach (var name in names)
            {
                string own = DescentCloth.Alias(modelPath, name);   // a festoon takes a moving copy of the shared black plastic
                var lib = own != null ? AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + own + ".mat") : null;
                if (lib == null) lib = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + name + ".mat");
                if (lib == null) continue;
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), name);
                if (existing.TryGetValue(id, out var cur) && cur == lib) continue;
                mi.AddRemap(id, lib);
                changed = true;
            }
            if (changed) mi.SaveAndReimport();
            return changed;
        }

        [MenuItem("Descent/Remap All Model Materials")]
        public static void RemapAll()
        {
            int n = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { "Assets/Descent/Models" }))
                if (RemapMaterials(AssetDatabase.GUIDToAssetPath(guid))) n++;
            Debug.Log($"[Descent] Remapped materials in {n} models");
        }
    }
}
