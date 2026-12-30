// Alpha-blended surface decal (cracks, patches, stains, leaf litter) lying 1-2 cm above the ground mesh.
// Standard PBR lighting with lightmaps (decal meshes are static and lightmapped like the ground under them).
Shader "Descent/Decal"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
        _MainTex ("Albedo (RGB) Opacity (A)", 2D) = "white" {}
        [Normal] _BumpMap ("Normal", 2D) = "bump" {}
        _BumpScale ("Normal Strength", Range(0,2)) = 1
        _Glossiness ("Smoothness", Range(0,1)) = 0.2
        _Opacity ("Opacity", Range(0,1)) = 1
        _GrazingAlpha ("Denser At Sharp Angles (cards of bars)", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest+20" "RenderType"="Transparent" "IgnoreProjector"="True" "ForceNoShadowCasting"="True" }
        LOD 300
        Offset -1, -1
        ZWrite Off

        CGPROGRAM
        #pragma surface surf Standard decal:blend
        #pragma multi_compile_instancing
        #pragma target 3.0

        sampler2D _MainTex;
        sampler2D _BumpMap;
        fixed4 _Color;
        half _Glossiness, _BumpScale, _Opacity, _GrazingAlpha;

        struct Input { float2 uv_MainTex; float3 viewDir; };

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Normal = UnpackScaleNormal(tex2D(_BumpMap, IN.uv_MainTex), _BumpScale);
            o.Smoothness = _Glossiness;
            o.Metallic = 0;
            half a = c.a * _Opacity;
            // A card that stands for a row of bars (far LOD of a fence grille): real bars close up when the fence is
            // seen at a sharp angle, because the gaps narrow and the bars do not. Coverage grows as 1 / cos.
            half nv = max(abs(normalize(IN.viewDir).z), 0.2);
            o.Alpha = lerp(a, min(a / nv, max(a, 0.92)), _GrazingAlpha);
        }
        ENDCG
    }
    FallBack Off
}
