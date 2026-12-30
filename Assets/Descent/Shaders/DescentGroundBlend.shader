// Ground of several soils that pass into each other (village courtyard: dry mud, worn soil with sparse tufts, grass).
//  - three tiling layers, each albedo + normal + height (R height, 1 = top; G ambient occlusion), tiled in metres by
//    UV0 (UV0 is in metres, _TileN = metres one repeat of layer N covers);
//  - a blend mask (RGB = weights of layers 1, 2, 3) sampled in world XZ over the rectangle _BlendRect;
//  - height blending: in a soft band the layer whose height plus weight is higher wins, so grass gives way to earth
//    in tufts and patches instead of a straight line or a smooth smear (_BlendSoft = width of the band in height units);
//  - the world-space macro variation of Descent/StandardPlus over the result.
// Cost: at most 12 texture samples (mask 1, layers 3 x 3, macro 2), 3 sampler states (all layer maps share layer 1's
// sampler). The colour and the normal of a layer are read only where the layer shows.
// Lightmaps, shadows and the meta pass (albedo for baking) come from the surface shader as in StandardPlus.
// Properties are filled by DescentMaterialLibrary (entry "shader": "groundblend").
Shader "Descent/GroundBlend"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)

        [Header(Layer 1 mask R)]
        [NoScaleOffset] _Albedo1 ("Albedo 1", 2D) = "gray" {}
        [NoScaleOffset][Normal] _Normal1 ("Normal 1", 2D) = "bump" {}
        [NoScaleOffset] _Height1 ("Height 1 (R height, G AO)", 2D) = "white" {}
        _Tile1 ("Tile 1 (m)", Float) = 2

        [Header(Layer 2 mask G)]
        [NoScaleOffset] _Albedo2 ("Albedo 2", 2D) = "gray" {}
        [NoScaleOffset][Normal] _Normal2 ("Normal 2", 2D) = "bump" {}
        [NoScaleOffset] _Height2 ("Height 2 (R height, G AO)", 2D) = "white" {}
        _Tile2 ("Tile 2 (m)", Float) = 2

        [Header(Layer 3 mask B)]
        [NoScaleOffset] _Albedo3 ("Albedo 3", 2D) = "gray" {}
        [NoScaleOffset][Normal] _Normal3 ("Normal 3", 2D) = "bump" {}
        [NoScaleOffset] _Height3 ("Height 3 (R height, G AO)", 2D) = "white" {}
        _Tile3 ("Tile 3 (m)", Float) = 2

        [Header(Per layer 1 2 3)]
        _NormalScale ("Normal Scale", Vector) = (1,1,1,0)
        _Smoothness ("Smoothness", Vector) = (0.1,0.08,0.08,0)
        _SpecularF0 ("Specular F0 (0.04 = Standard; grass less: the sky in it turns a shaded lawn blue)", Range(0,0.08)) = 0.04
        _IndirectTint ("Tint of the scattered light (light that reached the ground between grass blades is yellower than the sky)", Vector) = (1,1,1,0)
        _AOStrength ("AO Strength (G of the height map)", Vector) = (1,1,1,0)
        _HeightScale ("Height Weight", Vector) = (0.6,0.8,1,0)

        [Header(Blend)]
        [NoScaleOffset] _BlendMask ("Blend Mask (RGB = weights of layers 1, 2, 3)", 2D) = "red" {}
        _BlendRect ("Blend Mask Rect (minX, minZ, sizeX, sizeZ)", Vector) = (-13,36,26,26)
        _BlendSoft ("Height Blend Softness", Range(0.01,0.5)) = 0.1

        [Header(Macro variation)]
        _MacroTex ("Macro Noise (R lum, G hue)", 2D) = "gray" {}
        _MacroScale ("Macro Tile (m)", Float) = 13
        _MacroStrength ("Macro Strength", Range(0,1)) = 0.2
        _MacroHue ("Macro Hue Shift", Range(0,1)) = 0.3

        // Sward relief: tufts of 10 to 40 cm of a mown but tufty lawn. The fine grass maps above fade to one tone in the
        // mips from about 15 m, and a big lawn slope then looks like green velvet. This layer carries the grain that a
        // photo shows at 15 to 70 m. It is laid on the slope with level rows (side projections along _SwardAxis and
        // across it, height as V), on flat ground in plan.
        [Header(Sward relief)]
        [Toggle(_SWARD)] _Sward ("Sward relief on", Float) = 0
        [NoScaleOffset][Normal] _SwardNormal ("Sward normal (OpenGL, +Y uphill)", 2D) = "bump" {}
        [NoScaleOffset] _SwardMask ("Sward mask (R tone, G height, B openness, A kind)", 2D) = "gray" {}
        _SwardTile ("Sward tile (m)", Float) = 6
        _SwardAxis ("Azimuth of the first contour direction (deg); + 360: layer 2 is bare earth", Float) = 49.5
        _SwardParams ("Normal scale, tone, openness on light, kind tint", Vector) = (1,1,0.6,0.5)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf Ground fullforwardshadows vertex:vert
        #pragma multi_compile_instancing
        #pragma shader_feature_local _SWARD
        #pragma target 3.0
        #include "UnityPBSLighting.cginc"

        // one sampler state (layer 1 albedo: repeat, trilinear, anisotropic) for all nine layer maps
        UNITY_DECLARE_TEX2D(_Albedo1);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Albedo2);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Albedo3);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Normal1);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Normal2);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Normal3);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Height1);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Height2);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_Height3);
        // sample with given derivatives, for use inside branches (Unity's own analysis of surface shaders reads the old syntax)
        #ifdef UNITY_SEPARATE_TEXTURE_SAMPLER
            #define SAMPLE_LAYER_GRAD(tex, uv, dx, dy) tex.SampleGrad(sampler_Albedo1, uv, dx, dy)
        #else
            #define SAMPLE_LAYER_GRAD(tex, uv, dx, dy) tex2Dgrad(tex, uv, dx, dy)
        #endif
        sampler2D _BlendMask, _MacroTex;
        fixed4 _Color;
        float _Tile1, _Tile2, _Tile3;
        half4 _NormalScale, _Smoothness, _AOStrength, _HeightScale;
        half4 _IndirectTint;
        half _SpecularF0, _BlendSoft, _MacroScale, _MacroStrength, _MacroHue;
        float4 _BlendRect;
        #ifdef _SWARD
        sampler2D _SwardNormal, _SwardMask;
        float _SwardTile, _SwardAxis;
        half4 _SwardParams;
        #endif

        struct Input
        {
            float4 ground;     // xy = UV0, metres; zw = first contour direction of the sward (x, z), the same for the whole material
            float3 worldPos;
        #ifdef _SWARD
            float3 worldNormal;
            INTERNAL_DATA
        #endif
        };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.ground.xy = v.texcoord.xy;
        #ifdef _SWARD
            sincos(radians(_SwardAxis), o.ground.z, o.ground.w);
        #endif
        }

        // Standard lighting; only the scattered part (lightmap or probes) is tinted, the sun is not
        half4 LightingGround(SurfaceOutputStandardSpecular s, half3 viewDir, UnityGI gi) { return LightingStandardSpecular(s, viewDir, gi); }
        void LightingGround_GI(SurfaceOutputStandardSpecular s, UnityGIInput data, inout UnityGI gi)
        {
            LightingStandardSpecular_GI(s, data, gi);
            gi.indirect.diffuse *= lerp(half3(1, 1, 1), _IndirectTint.rgb, s.Alpha);
        }

        void surf(Input IN, inout SurfaceOutputStandardSpecular o)
        {
            float3 wp = IN.worldPos;
            float2 uv1 = IN.ground.xy / _Tile1;
            float2 uv2 = IN.ground.xy / _Tile2;
            float2 uv3 = IN.ground.xy / _Tile3;

            // --- weights from the world mask
        #ifdef _SWARD
            // three projections, sharply weighted by the slope's direction: 1 = contour runs along the axis,
            // 2 = across it, 3 = nearly flat ground seen from above. V is the height over the ground times 1.5, which
            // gives true lengths at 40 degrees of slope, so the rows of tufts lie level however the slope turns.
            float3 gn = WorldNormalVector(IN, float3(0, 0, 1));
            float2 ax = IN.ground.zw;                                     // unit vector of the first contour direction (x, z)
            float2 cr = float2(ax.y, -ax.x);                              // across it
            float along = dot(wp.xz, ax), across = dot(wp.xz, cr);
            half s1 = abs(dot(gn.xz, cr)), s2 = abs(dot(gn.xz, ax));
            half3 pw = half3(s1, s2, saturate((gn.y - 0.93) * 25.0) * 2.0);
            pw = pow(max(pw, 0.0001), 6.0); pw /= pw.x + pw.y + pw.z;
            // a projection with next to no weight is dropped and not sampled (on flat ground only the third one stays).
            // The threshold is taken off the others too, so a projection comes in from zero and leaves no edge.
            pw = max(pw - 0.01, 0.0); pw /= pw.x + pw.y + pw.z;
            half f1 = dot(gn.xz, cr) < 0 ? 1 : -1, f2 = dot(gn.xz, ax) < 0 ? -1 : 1;   // +U to the right when facing the slope
            float2 su1 = float2(along * f1, wp.y * 1.5) / _SwardTile;
            float2 su2 = float2(across * f2, wp.y * 1.5) / _SwardTile + 0.37;
            float2 su3 = float2(along, -across) / _SwardTile + 0.61;
            float2 dx1 = ddx(su1), dy1 = ddy(su1), dx2 = ddx(su2), dy2 = ddy(su2), dx3 = ddx(su3), dy3 = ddy(su3);
            half4 sm = 0;
            half3 sn1 = half3(0, 0, 1), sn2 = sn1, sn3 = sn1;
            UNITY_BRANCH
            if (pw.x > 0)
            {
                sm += tex2Dgrad(_SwardMask, su1, dx1, dy1) * pw.x;
                sn1 = UnpackScaleNormal(tex2Dgrad(_SwardNormal, su1, dx1, dy1), _SwardParams.x);
            }
            UNITY_BRANCH
            if (pw.y > 0)
            {
                sm += tex2Dgrad(_SwardMask, su2, dx2, dy2) * pw.y;
                sn2 = UnpackScaleNormal(tex2Dgrad(_SwardNormal, su2, dx2, dy2), _SwardParams.x);
            }
            UNITY_BRANCH
            if (pw.z > 0)
            {
                sm += tex2Dgrad(_SwardMask, su3, dx3, dy3) * pw.z;
                sn3 = UnpackScaleNormal(tex2Dgrad(_SwardNormal, su3, dx3, dy3), _SwardParams.x);
            }
        #endif
            half3 w = tex2D(_BlendMask, saturate((wp.xz - _BlendRect.xy) / _BlendRect.zw)).rgb;
            w /= max(w.r + w.g + w.b, 0.001);

            // --- height blend: the layer whose height + weight is highest wins, the others fade within _BlendSoft.
            // A layer's height counts only where it has some weight (saturate(w * 8)), so a layer absent from the mask
            // never pokes through with its tallest texels.
            half2 ha1 = UNITY_SAMPLE_TEX2D_SAMPLER(_Height1, _Albedo1, uv1).rg;
            half2 ha2 = UNITY_SAMPLE_TEX2D_SAMPLER(_Height2, _Albedo1, uv2).rg;
            half2 ha3 = UNITY_SAMPLE_TEX2D_SAMPLER(_Height3, _Albedo1, uv3).rg;
        #ifdef _SWARD
            // straw-coloured tufts pull in the dry layer, clover the lush one, high tufts are drier than the gaps
            half dry = (sm.a - 0.5) * 2.0;
            w.r = saturate(w.r + (dry * 0.8 + (sm.g - 0.5) * 0.5) * _SwardParams.w * (1.0 - w.g));
            w.b = saturate(w.b - dry * 0.8 * _SwardParams.w * (1.0 - w.g));
            w /= max(w.r + w.g + w.b, 0.001);
        #endif
            half3 a = half3(ha1.x, ha2.x, ha3.x) * _HeightScale.xyz * saturate(w * 8.0) + w;
            half top = max(a.x, max(a.y, a.z)) - _BlendSoft;
            half3 b = max(a - top, 0.0);
            b /= (b.x + b.y + b.z);   // the top layer alone gives _BlendSoft > 0

            // --- layers
            // each layer is read only where it shows: the height blend gives most pixels to one or two of the three
            // (derivatives must be taken outside of the branches)
            float2 gx = ddx(IN.ground.xy), gy = ddy(IN.ground.xy);
            fixed3 c = 0;
            half3 tn = 0;
            UNITY_BRANCH
            if (b.x > 0)
            {
                c += SAMPLE_LAYER_GRAD(_Albedo1, uv1, gx / _Tile1, gy / _Tile1).rgb * b.x;
                tn += UnpackScaleNormal(SAMPLE_LAYER_GRAD(_Normal1, uv1, gx / _Tile1, gy / _Tile1), _NormalScale.x) * b.x;
            }
            UNITY_BRANCH
            if (b.y > 0)
            {
                c += SAMPLE_LAYER_GRAD(_Albedo2, uv2, gx / _Tile2, gy / _Tile2).rgb * b.y;
                tn += UnpackScaleNormal(SAMPLE_LAYER_GRAD(_Normal2, uv2, gx / _Tile2, gy / _Tile2), _NormalScale.y) * b.y;
            }
            UNITY_BRANCH
            if (b.z > 0)
            {
                c += SAMPLE_LAYER_GRAD(_Albedo3, uv3, gx / _Tile3, gy / _Tile3).rgb * b.z;
                tn += UnpackScaleNormal(SAMPLE_LAYER_GRAD(_Normal3, uv3, gx / _Tile3, gy / _Tile3), _NormalScale.z) * b.z;
            }
            c *= _Color.rgb;
            tn = normalize(tn);
            half3 ao = lerp(half3(1, 1, 1), half3(ha1.y, ha2.y, ha3.y), _AOStrength.xyz);

            // --- macro variation (StandardPlus, ground: projected on XZ); the hue shift mostly on the grass
            half2 m1 = tex2D(_MacroTex, wp.xz / _MacroScale).rg;
            half2 m2 = tex2D(_MacroTex, wp.xz / (_MacroScale * 0.23) + 0.37).rg;
            half lum = (m1.r * 0.65 + m2.r * 0.35) - 0.5;
            half hue = (m1.g - 0.5);
            c *= 1.0 + lum * 2.0 * _MacroStrength;
            c *= lerp(1.0, float3(1.0 + hue * 0.35, 1.0 + hue * 0.12, 1.0 - hue * 0.45), _MacroHue * _MacroStrength * 2.0 * lerp(0.4, 1.0, b.z));

            half sw = 1.0;   // share of the ground that carries grass
        #ifdef _SWARD
            // an axis of 360 degrees and more (the same direction) says: layer 2 is trodden bare earth. It gets neither the
            // relief, tone and gaps of the tufts nor the grass tint of the scattered light; with them it looks like fur
            if (_SwardAxis >= 360.0) sw = 1.0 - b.y;
            c *= max(0.0, 1.0 + (sm.r - 0.5) * 2.0 * _SwardParams.y * sw);
            c *= lerp(1.0, sm.b, _SwardParams.z * sw);                         // light lost between the tufts, sun included
            // the relief in world space: contour direction and uphill direction of the slope
            half3 e1 = half3(ax.x, 0, ax.y) * f1, e2 = half3(cr.x, 0, cr.y) * f2;
            half3 up1 = normalize(cross(gn, e1)); up1 *= up1.y < 0 ? -1 : 1;
            half3 up2 = normalize(cross(gn, e2)); up2 *= up2.y < 0 ? -1 : 1;
            half3 dw = (e1 * sn1.x + up1 * sn1.y) * pw.x + (e2 * sn2.x + up2 * sn2.y) * pw.y
                     + (half3(ax.x, 0, ax.y) * sn3.x - half3(cr.x, 0, cr.y) * sn3.y) * pw.z;
            half3 wt = WorldNormalVector(IN, float3(1, 0, 0)), wb = WorldNormalVector(IN, float3(0, 1, 0));
            tn = normalize(tn + half3(dot(dw, wt), dot(dw, wb), 0) * sw);
        #endif
            o.Albedo = c;
            o.Normal = tn;
            o.Specular = _SpecularF0;
            o.Smoothness = dot(b, _Smoothness.xyz);
            o.Occlusion = dot(b, ao);
        #ifdef _SWARD
            o.Occlusion *= lerp(1.0, sm.b, sw);
        #endif
            o.Alpha = sw;   // opaque; only carries the share of grass to LightingGround_GI
        }
        ENDCG
    }
    FallBack "Standard"
}
