// Standard (metallic) PBR for tiling surfaces, plus photographic "life":
//  - macro variation: world-space low-frequency noise modulates brightness/hue (kills visible tiling on big areas);
//  - grime: walls get darker, desaturated dirt near the ground (height above the terrain from a world heightmap)
//    and faint vertical rain streaks;
//  - relief (_PARALLAXMAP): parallax occlusion mapping from a height map, faded out with distance, plus darkening of
//    the low parts (gaps between grass blades, joints between pavers);
//  - lawn mask (_GRASSMASK): the grass field mask (G = dryness, R = density) tints lawns towards straw and bare soil,
//    so the texture matches the 3D grass growing on it and the lawn reads the same when the grass fades out;
//  - setts (_SETTS): split stone paving. The albedo holds only the detail (0.5 linear = the colour itself), a stone map
//    holds two random numbers per stone (R, G), the order in which mortar covers the surface (B, equalised) and the
//    stone mask (A). The tone of every stone and the cover of pale mortar also depend on the place in the world, so
//    neither repeats with the tile.
// Property names match Standard so DescentMaterialLibrary can fill both.
Shader "Descent/StandardPlus"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Albedo", 2D) = "white" {}
        [Normal] _BumpMap ("Normal", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Float) = 1
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _HasMS ("Has Metallic/Smoothness Map", Float) = 0
        _Glossiness ("Smoothness", Range(0,1)) = 0.3
        _GlossMapScale ("Smoothness Scale", Range(0,1)) = 1
        _Metallic ("Metallic", Range(0,1)) = 0
        _OcclusionMap ("Occlusion", 2D) = "white" {}
        _OcclusionStrength ("Occlusion Strength", Range(0,1)) = 1
        // a plain colour, no map: no surface with this shader glows, and a map would cost a sample at every pixel
        [HDR] _EmissionColor ("Emission", Color) = (0,0,0,1)

        _MacroTex ("Macro Noise (R lum, G hue)", 2D) = "gray" {}
        _MacroScale ("Macro Tile (m)", Float) = 37
        _MacroStrength ("Macro Strength", Range(0,1)) = 0.2
        _MacroHue ("Macro Hue Shift", Range(0,1)) = 0.3

        _GrimeStrength ("Grime Strength", Range(0,1)) = 0
        _GrimeHeight ("Grime Height (m)", Float) = 0.9
        _GrimeColor ("Grime Color", Color) = (0.32,0.29,0.24,1)
        _StreakStrength ("Rain Streaks", Range(0,1)) = 0
        _GroundHeightTex ("Ground Height (R, metres)", 2D) = "black" {}
        _GroundRect ("Ground Rect (minX, minZ, sizeX, sizeZ)", Vector) = (-200,-260,460,460)

        [Toggle(_PARALLAXMAP)] _UseParallax ("Relief (POM)", Float) = 0
        _ParallaxMap ("Height (R, 1 = top)", 2D) = "white" {}
        _Parallax ("Relief Depth (UV units)", Float) = 0
        _ParallaxSteps ("Relief Max Steps", Range(4,32)) = 16
        _ParallaxFade ("Relief Fade Start/End (m)", Vector) = (6,20,0,0)
        _HeightOcclusion ("Height Occlusion", Range(0,1)) = 0.35

        [Toggle(_GRASSMASK)] _UseGrassMask ("Lawn Mask", Float) = 0
        _GrassMaskTex ("Grass Mask (R density, G dryness)", 2D) = "black" {}
        _GrassRect ("Grass Mask Rect (minX, minZ, sizeX, sizeZ)", Vector) = (-72,-104,172,160)
        _DryColor ("Dry Grass Color", Color) = (0.75,0.68,0.48,1)
        _DryStrength ("Dryness Tint", Range(0,1)) = 0.6
        _BareColor ("Bare Soil Color", Color) = (0.55,0.48,0.38,1)
        _BareStrength ("Bare Soil Tint", Range(0,1)) = 0.35
        _Desaturate ("Lawn Desaturate", Range(0,1)) = 0.3

        [Toggle(_SETTS)] _UseSetts ("Setts", Float) = 0
        [NoScaleOffset] _StoneMap ("Stone Map (R, G random per stone, B mortar order, A stone)", 2D) = "gray" {}
        _StoneDark ("Darkest stones", Color) = (0.2,0.2,0.21,1)
        _StoneLight ("Lightest stones", Color) = (0.45,0.44,0.43,1)
        _StoneWarm ("Pink-brown stones", Color) = (0.45,0.36,0.32,1)
        _StonePale ("Pale stones", Color) = (0.6,0.6,0.6,1)
        _JointColor ("Grit in the joints", Color) = (0.25,0.23,0.2,1)
        _MortarColor ("Mortar", Color) = (0.65,0.64,0.6,1)
        _MossColor ("Moss in the joints (the mesh says where: vertex colour R = 1 - moss)", Color) = (0.361,0.384,0.196,1)
        _StoneShare ("Share of warm stones, share of pale stones, tile (m), size of the tone drift (m)", Vector) = (0.08,0.1,4,80)
        _Mortar ("Mortar cover, spread of the cover, size of the spread (m), edge softness", Vector) = (0.1,0.08,9,0.04)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf Standard fullforwardshadows dithercrossfade
        #pragma multi_compile_instancing
        #pragma shader_feature_local _PARALLAXMAP
        #pragma shader_feature_local _GRASSMASK
        #pragma shader_feature_local _SETTS
        #pragma target 3.0

        UNITY_DECLARE_TEX2D(_MainTex);
        UNITY_DECLARE_TEX2D_NOSAMPLER(_StoneMap);   // same uv and filter as the albedo
        sampler2D _BumpMap, _MetallicGlossMap, _OcclusionMap, _MacroTex, _GroundHeightTex;
        sampler2D _ParallaxMap, _GrassMaskTex;
        fixed4 _Color, _GrimeColor, _DryColor, _BareColor;
        half4 _EmissionColor;
        half _BumpScale, _HasMS, _Glossiness, _GlossMapScale, _Metallic, _OcclusionStrength;
        half _MacroScale, _MacroStrength, _MacroHue, _GrimeStrength, _GrimeHeight, _StreakStrength;
        half _Parallax, _ParallaxSteps, _HeightOcclusion, _DryStrength, _BareStrength, _Desaturate;
        float4 _GroundRect, _ParallaxFade, _GrassRect, _ParallaxMap_TexelSize;
        fixed4 _StoneDark, _StoneLight, _StoneWarm, _StonePale, _JointColor, _MortarColor, _MossColor;
        float4 _StoneShare, _Mortar;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            float3 viewDir;   // tangent space (the shader writes o.Normal)
            float3 worldNormal; INTERNAL_DATA
            float4 color : COLOR;   // R = 1 - moss (setts only); meshes without vertex colours read white
        };

        // one step of the march. A long footprint: two plain samples, each stands for one half of its long axis. A round one
        // (a wall seen from the front, the ground at the feet): the filter takes one probe there and is the cheaper way.
        half ReliefStep(float2 uv, float2 along, float lod, bool roundPixel, float2 dx, float2 dy)
        {
            half height;
            UNITY_BRANCH
            if (roundPixel) height = tex2Dgrad(_ParallaxMap, uv, dx, dy).r;
            else height = 0.5 * (tex2Dlod(_ParallaxMap, float4(uv + along, 0, lod)).r + tex2Dlod(_ParallaxMap, float4(uv - along, 0, lod)).r);
            return height;
        }

        // Parallax occlusion mapping: march the view ray down from the top of the relief (height 1 = mesh surface)
        // and return the uv where it meets the height field; h = height there (for the occlusion of the low parts).
        // The march only looks for the two layers around the hit. On flat ground the anisotropic filter takes 4 to 10
        // probes per sample, so the march does without it; only the heights of these two layers are read with it.
        float2 Relief(float2 uv, float3 viewTS, float dist, out half h)
        {
            float2 dx = ddx(uv), dy = ddy(uv), hit = uv;
            half fade = 0;
        #if defined(_PARALLAXMAP) && !defined(UNITY_PASS_META)
            if (_Parallax > 0) fade = 1.0 - smoothstep(_ParallaxFade.x, _ParallaxFade.y, dist);
        #endif
            UNITY_BRANCH
            if (fade > 0.001)
            {
                // the level at which a round probe covers half of the footprint's area (in texels)
                float2 size = _ParallaxMap_TexelSize.zw;
                float area = abs(dx.x * dy.y - dx.y * dy.x), lx = dot(dx, dx), ly = dot(dy, dy);
                float lod = 0.5 * log2(max(0.5 * size.x * size.y * area, 1e-6));
                float2 along = 0.25 * (lx > ly ? dx : dy);
                bool roundPixel = max(lx, ly) < 1.5 * area;

                float3 v = normalize(viewTS);
                // the relief gets flatter with the distance, so the same spacing of the layers needs fewer of them (paving is
                // 0.001 to 0.013 deep; a deep bowl or lid keeps its layers longer)
                float steps = max(3.0, ceil(floor(lerp(_ParallaxSteps, 4.0, saturate(v.z))) * saturate(fade * max(1.0, _Parallax * 50.0))));
                float2 delta = v.xy / max(v.z, 0.2) * (_Parallax * fade) / steps;
                float layer = 1.0 / steps;
                float depth = 0, prevDepth = 0;
                float mapDepth = 1.0 - ReliefStep(uv, along, lod, roundPixel, dx, dy), prevMap = mapDepth;
                float2 cur = uv;
                [loop] for (int i = 0; i < 32 && depth < mapDepth; i++)
                {
                    if (i >= steps) break;
                    prevDepth = depth; prevMap = mapDepth;
                    cur -= delta;
                    depth += layer;
                    mapDepth = 1.0 - ReliefStep(cur, along, lod, roundPixel, dx, dy);
                }
                // secant refinement between the last two layers
                UNITY_BRANCH
                if (!roundPixel)
                {
                    mapDepth = 1.0 - tex2Dgrad(_ParallaxMap, cur, dx, dy).r;
                    prevMap = 1.0 - tex2Dgrad(_ParallaxMap, cur + delta, dx, dy).r;
                }
                float after = mapDepth - depth, before = prevMap - prevDepth;
                float w = saturate(after / min(after - before, -1e-4));
                h = 1.0 - lerp(mapDepth, prevMap, w);
                hit = lerp(cur, cur + delta, w);
            }
            else h = tex2Dgrad(_ParallaxMap, uv, dx, dy).r;
            return hit;
        }

        // Setts: detail (0.5 = the colour itself) -> albedo; mortar = how much mortar lies here (0..1);
        // mossIn = how much moss the mesh asks for, h = height of the relief here
        half3 Setts(half3 detail, float2 uv, float2 mp, out half mortar, half mossIn, half h)
        {
            half4 st = UNITY_SAMPLE_TEX2D_SAMPLER(_StoneMap, _MainTex, uv);
            // metres of paving per pixel along the longer axis: single stones melt together from about 0.1 m on
            float2 fw = fwidth(uv) * _StoneShare.z;
            half near = 1.0 - smoothstep(0.08, 0.35, max(fw.x, fw.y));
            // a triangle wave of (random number + slow drift over the street): still uniform 0..1 per stone, but another
            // value in every repeat of the tile, and it filters without garbage in the mips
            float2 drift = float2(dot(mp, float2(0.071, 0.053)), dot(mp, float2(-0.047, 0.067))) + tex2D(_MacroTex, mp / _StoneShare.w).rg * float2(1.3, 0.7);
            half2 rnd = abs(frac((float2)st.rg + drift) * 2.0 - 1.0);
            half tone = lerp(1.0 / 3.0, rnd.r * rnd.r, near);
            half warm = lerp(_StoneShare.x, smoothstep(1.0 - _StoneShare.x - 0.03, 1.0 - _StoneShare.x + 0.03, rnd.g), near);
            half pale = lerp(_StoneShare.y, 1.0 - smoothstep(_StoneShare.y - 0.03, _StoneShare.y + 0.03, rnd.g), near);
            half3 tint = lerp(_StoneDark.rgb, _StoneLight.rgb, tone);
            tint = lerp(tint, _StoneWarm.rgb * (0.8 + 0.6 * tone), saturate(warm) * step(0.001, _StoneShare.x));
            tint = lerp(tint, _StonePale.rgb * (0.8 + 0.6 * tone), saturate(pale) * step(0.001, _StoneShare.y));
            // mortar: the stone map gives the order in which the surface gets covered, the street gives how far it goes
            half field = tex2D(_MacroTex, mp / _Mortar.z + 0.61).r * 0.7 + tex2D(_MacroTex, mp / (_Mortar.z * 0.21) + 0.13).r * 0.3;
            half cover = saturate(_Mortar.x + (field - 0.5) * 5.5 * _Mortar.y);
            mortar = 1.0 - smoothstep(cover - _Mortar.w, cover + _Mortar.w, st.b);
            mortar = lerp(cover, mortar, near) * saturate(cover * 25.0);
            // where little mortar lies it stays in the joints: a thin cover does not run over whole stones
            mortar *= lerp(1.0, smoothstep(0.06, 0.22, cover), st.a * near);
            half3 col = detail * 2.0 * lerp(_JointColor.rgb, tint, st.a);
            col = lerp(col, _MortarColor.rgb * (0.55 + 0.9 * dot(detail, 0.3333)), mortar);
            // moss: in the joints and on the low edges of the stones, in runs with gaps between them
            // (most meshes ask for none; derivatives must be taken outside of the branch)
            float2 mdx = ddx(mp), mdy = ddy(mp);
            half moss = 0;
            UNITY_BRANCH
            if (mossIn > 0.0002)
            {
                half mn = tex2Dgrad(_MacroTex, mp / 1.3 + 0.29, mdx / 1.3, mdy / 1.3).r * 0.6
                        + tex2Dgrad(_MacroTex, mp / 0.31 + 0.71, mdx / 0.31, mdy / 0.31).r * 0.4;
                half low = max(1.0 - st.a, 1.0 - smoothstep(0.44, 0.63, h));
                moss = saturate(mossIn * 25.0) * smoothstep(0.58, 0.68, mn + 0.32 * mossIn) * lerp(0.25, low, near) * 0.9;
            }
            mortar *= 1.0 - moss;
            return lerp(col, _MossColor.rgb * (0.5 + dot(detail, 0.3333)), moss);
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float3 wp = IN.worldPos;
            float2 uv = IN.uv_MainTex;
            half h = 1;
        #if defined(_PARALLAXMAP)
            uv = Relief(uv, IN.viewDir, distance(_WorldSpaceCameraPos, wp), h);
        #endif
            fixed4 c = UNITY_SAMPLE_TEX2D(_MainTex, uv) * _Color;
            float3 wn = WorldNormalVector(IN, float3(0, 0, 1));

            // --- macro variation (two octaves, projected on the dominant plane)
            float2 mp = abs(wn.y) > 0.6 ? wp.xz : (abs(wn.x) > abs(wn.z) ? wp.zy : wp.xy);
            half mortar = 0;
        #if defined(_SETTS)
            c.rgb = Setts(c.rgb, uv, mp, mortar, 1.0 - IN.color.r, h);
        #endif
            half2 m1 = tex2D(_MacroTex, mp / _MacroScale).rg;
            half2 m2 = tex2D(_MacroTex, mp / (_MacroScale * 0.23) + 0.37).rg;
            half lum = (m1.r * 0.65 + m2.r * 0.35) - 0.5;
            half hue = (m1.g - 0.5);
            c.rgb *= 1.0 + lum * 2.0 * _MacroStrength;
            c.rgb *= lerp(1.0, float3(1.0 + hue * 0.35, 1.0 + hue * 0.12, 1.0 - hue * 0.45), _MacroHue * _MacroStrength * 2.0);

        #if defined(_GRASSMASK)
            // --- lawn: straw where the grass field is dry, soil where it is thin (same mask as Descent/Grass)
            // hue changes at the texture's own brightness (straw is a little lighter than green grass)
            half4 gm = tex2D(_GrassMaskTex, (wp.xz - _GrassRect.xy) / _GrassRect.zw);
            const half3 luma = half3(0.299, 0.587, 0.114);
            half cl = dot(c.rgb, luma);
            half3 straw = _DryColor.rgb * (cl / max(dot(_DryColor.rgb, luma), 0.001)) * 1.1;
            half3 bare = _BareColor.rgb * (cl / max(dot(_BareColor.rgb, luma), 0.001));
            c.rgb = lerp(c.rgb, straw, gm.g * _DryStrength);
            c.rgb = lerp(c.rgb, bare, saturate(1.0 - gm.r * 1.6) * _BareStrength);
            c.rgb = lerp(c.rgb, cl * half3(1.0, 0.97, 0.86), _Desaturate);
        #endif

            // --- grime near the ground on walls
            half grime = 0;
            if (_GrimeStrength > 0.001 || _StreakStrength > 0.001)
            {
                float wall = saturate(1.0 - abs(wn.y) * 1.5);
                if (_GrimeStrength > 0.001)
                {
                    float2 guv = (wp.xz - _GroundRect.xy) / _GroundRect.zw;
                    float ground = tex2D(_GroundHeightTex, guv).r;
                    float above = wp.y - ground;
                    half splash = 1.0 - smoothstep(0.0, _GrimeHeight, above + (m2.r - 0.5) * 0.35);
                    grime = splash * wall * _GrimeStrength;
                }
                // faint vertical streaks (drips from sills and cornices). A wall that faces x is unwrapped along z and
                // the other way round, so the streaks are narrow on a wall of any direction (one fixed diagonal axis
                // gave bands 1 to 3 m wide on walls that run across it).
                if (_StreakStrength > 0.001)
                {
                    half sAlongZ = saturate((tex2D(_MacroTex, float2(wp.z * 0.9, wp.y * 0.02)).r - 0.55) * 3.0);
                    half sAlongX = saturate((tex2D(_MacroTex, float2(wp.x * 0.9 + 0.37, wp.y * 0.02 + 0.5)).r - 0.55) * 3.0);
                    float2 n2 = wn.xz * wn.xz;
                    half streak = lerp(sAlongX, sAlongZ, n2.x / (n2.x + n2.y + 1e-4));
                    grime = max(grime, wall * _StreakStrength * streak * 0.5);
                }
            }
            half3 lumc = dot(c.rgb, half3(0.299, 0.587, 0.114));
            c.rgb = lerp(c.rgb, lerp(lumc, c.rgb, 0.6) * _GrimeColor.rgb * 1.6, grime);

            o.Albedo = c.rgb;
            o.Normal = UnpackScaleNormal(tex2D(_BumpMap, uv), _BumpScale * (1.0 - 0.5 * mortar));
            half4 ms = tex2D(_MetallicGlossMap, uv);
            o.Metallic = _HasMS > 0.5 ? ms.r : _Metallic;
            o.Smoothness = (_HasMS > 0.5 ? ms.a * _GlossMapScale : _Glossiness) * (1.0 - grime * 0.5) * (1.0 - 0.75 * mortar);
            o.Occlusion = lerp(1.0, tex2D(_OcclusionMap, uv).g, _OcclusionStrength);
        #if defined(_PARALLAXMAP)
            o.Occlusion *= lerp(1.0, h, _HeightOcclusion);
        #endif
            o.Occlusion = lerp(o.Occlusion, 1.0, 0.6 * mortar);
            o.Emission = _EmissionColor.rgb;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Standard"
}
