// The light of Unity's Standard shader (metallic, same property names) for fabrics that move in the evening wind
// (DescentCloth.cginc). For the materials of materials.d with the field "cloth"; opaque or cut out (_ALPHATEST_ON).
// A shader of its own and not a keyword of Descent/StandardPlus: that shader takes its shadow pass from Standard and shares it
// with all Standard materials, so the shadow casters of the whole street draw in common batches. A moving variant needs its
// own shadow pass, which would have split them for every wall and floor. This way nothing changes for the rest of the world.
// The shadow pass (addshadow) moves in the same way; it also draws the depth picture that the sun shafts, the ambient
// occlusion and the shadows of the sun read.
Shader "Descent/Cloth"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _MainTex ("Albedo", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        [Normal] _BumpMap ("Normal", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Float) = 1
        [NoScaleOffset] _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _HasMS ("Has Metallic/Smoothness Map", Float) = 0
        _Glossiness ("Smoothness", Range(0,1)) = 0.3
        _GlossMapScale ("Smoothness Scale", Range(0,1)) = 1
        _Metallic ("Metallic", Range(0,1)) = 0
        [NoScaleOffset] _OcclusionMap ("Occlusion", 2D) = "white" {}
        _OcclusionStrength ("Occlusion Strength", Range(0,1)) = 1
        [HDR] _EmissionColor ("Emission", Color) = (0,0,0,1)
        [NoScaleOffset] _EmissionMap ("Emission Map", 2D) = "white" {}
        _Cloth ("Way In The Wind (1 = as computed)", Range(0,3)) = 1
        [HideInInspector] _Mode ("Mode", Float) = 0
        [HideInInspector] _SrcBlend ("Src", Float) = 1
        [HideInInspector] _DstBlend ("Dst", Float) = 0
        [HideInInspector] _ZWrite ("ZWrite", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf Standard vertex:vert addshadow fullforwardshadows nodynlightmap
        #pragma multi_compile_instancing
        #pragma shader_feature_local _ALPHATEST_ON
        #pragma target 3.5
        #include "DescentCloth.cginc"

        sampler2D _MainTex, _BumpMap, _MetallicGlossMap, _OcclusionMap, _EmissionMap;
        fixed4 _Color;
        half4 _EmissionColor;
        half _Cutoff, _BumpScale, _HasMS, _Glossiness, _GlossMapScale, _Metallic, _OcclusionStrength;
        float _Cloth;

        struct appdata_cloth
        {
            float4 vertex : POSITION;
            float4 tangent : TANGENT;
            float3 normal : NORMAL;
            float4 texcoord : TEXCOORD0;
            float4 texcoord1 : TEXCOORD1;
            float4 texcoord2 : TEXCOORD2;
            float2 cloth0 : TEXCOORD3;
            float2 cloth1 : TEXCOORD4;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Input { float2 uv_MainTex; };

        void vert(inout appdata_cloth v)
        {
        #if !defined(UNITY_PASS_META)
            DESCENT_CLOTH_VERTEX(v, _Cloth)
        #endif
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float2 uv = IN.uv_MainTex;
            fixed4 c = tex2D(_MainTex, uv) * _Color;
        #if defined(_ALPHATEST_ON)
            clip(c.a - _Cutoff);
        #endif
            half4 ms = tex2D(_MetallicGlossMap, uv);
            o.Albedo = c.rgb;
            o.Normal = UnpackScaleNormal(tex2D(_BumpMap, uv), _BumpScale);
            o.Metallic = _HasMS > 0.5 ? ms.r : _Metallic;
            o.Smoothness = _HasMS > 0.5 ? ms.a * _GlossMapScale : _Glossiness;
            o.Occlusion = lerp(1.0, tex2D(_OcclusionMap, uv).g, _OcclusionStrength);
            o.Emission = tex2D(_EmissionMap, uv).rgb * _EmissionColor.rgb;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Standard"
}
