// Trunks and boughs: the Standard surface with a soft change of tone, darker where the own crown (vertex colour A from above, B from
// below, DescentCrownOpenness) and the plants around (DescentShadeVolume) hide the sky.
Shader "Descent/Bark"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Albedo", 2D) = "white" {}
        [Normal] _BumpMap ("Normal", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Float) = 1
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _HasMS ("Has MS map", Float) = 0
        _Glossiness ("Smoothness", Range(0,1)) = 0.2
        _GlossMapScale ("Smoothness Scale", Range(0,1)) = 1
        _OcclusionMap ("Occlusion (G)", 2D) = "white" {}
        _OcclusionStrength ("Occlusion Strength", Range(0,1)) = 1
        _MacroTex ("Macro Noise (RG)", 2D) = "gray" {}
        _MacroScale ("Macro Scale (m)", Float) = 9
        _MacroStrength ("Macro Brightness", Range(0,1)) = 0.1
        _MacroHue ("Macro Hue", Range(0,1)) = 0.15
        _CrownShade ("Sky hidden by the own crown", Range(0,1)) = 1
        _OpenFloor ("Sky Light Left Deep Inside", Range(0,1)) = 0.14
        _OpenPower ("Darkness Of The Holes", Range(0.3,3)) = 0.55
        [NoScaleOffset] _ShadeVol ("Light in the shade of neighbours", 3D) = "white" {}
        _VolMin ("Volume: corner, 1 = volume is set", Vector) = (0,0,0,0)
        _VolSize ("Volume: size, brightness of the open sky", Vector) = (1,1,1,0.873)
        _Neighbours ("Shade Of Neighbours (1 = as computed)", Range(0,1)) = 0.65
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf BarkStandard vertex:vert fullforwardshadows dithercrossfade
        #pragma multi_compile_instancing
        #pragma target 3.5
        #include "UnityPBSLighting.cginc"
        #include "DescentShadeVolume.cginc"
        #include "DescentSoftMirror.cginc"

        sampler2D _MainTex, _BumpMap, _MetallicGlossMap, _OcclusionMap, _MacroTex;
        fixed4 _Color;
        half _BumpScale, _HasMS, _Glossiness, _GlossMapScale, _OcclusionStrength, _MacroScale, _MacroStrength, _MacroHue, _CrownShade, _OpenFloor, _OpenPower;

        struct Input
        {
            float2 uv_MainTex;
            float3 worldPos;
            float3 worldNormal; INTERNAL_DATA
            float2 open;
            float4 vol;
        };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.open = v.color.ab;
            o.vol = ShadeAt(mul(unity_ObjectToWorld, v.vertex).xyz + UnityObjectToWorldNormal(v.normal) * 0.4);
        }

        inline half4 LightingBarkStandard(SurfaceOutputStandard s, half3 viewDir, UnityGI gi) { return LightingStandard(s, viewDir, gi); }
        inline void LightingBarkStandard_GI(SurfaceOutputStandard s, UnityGIInput data, inout UnityGI gi) { SoftMirrorGI(s, data, gi); }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float3 wp = IN.worldPos;
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            float3 wn = WorldNormalVector(IN, float3(0, 0, 1));
            float2 mp = abs(wn.y) > 0.6 ? wp.xz : (abs(wn.x) > abs(wn.z) ? wp.zy : wp.xy);
            half2 m1 = tex2D(_MacroTex, mp / _MacroScale).rg;
            half2 m2 = tex2D(_MacroTex, mp / (_MacroScale * 0.23) + 0.37).rg;
            half lum = (m1.r * 0.65 + m2.r * 0.35) - 0.5, hue = m1.g - 0.5;
            c.rgb *= 1.0 + lum * 2.0 * _MacroStrength;
            c.rgb *= lerp(1.0, float3(1.0 + hue * 0.35, 1.0 + hue * 0.12, 1.0 - hue * 0.45), _MacroHue * _MacroStrength * 2.0);
            o.Albedo = c.rgb;
            o.Normal = UnpackScaleNormal(tex2D(_BumpMap, IN.uv_MainTex), _BumpScale);
            half4 ms = tex2D(_MetallicGlossMap, IN.uv_MainTex);
            o.Smoothness = _HasMS > 0.5 ? ms.a * _GlossMapScale : _Glossiness;
            o.Occlusion = lerp(1.0, tex2D(_OcclusionMap, IN.uv_MainTex).g, _OcclusionStrength);
            half open = lerp(IN.open.y, IN.open.x, saturate(wn.y * 0.5 + 0.5));
            o.Occlusion *= lerp(1.0, lerp(_OpenFloor, 1.0, pow(saturate(open), _OpenPower)), _CrownShade);
        #if !defined(UNITY_PASS_FORWARDADD) && !defined(UNITY_PASS_SHADOWCASTER) && !defined(UNITY_PASS_META)
            o.Occlusion *= Neighbours(max(0, ShadeSH9(half4(wn, 1.0))), IN.vol, wn).g;
        #endif
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Standard"
}
