// Far picture of a row of iron bars (grille of a fence, railing, net): one flat card per bay, the bars are in the alpha.
// Blended surfaces get no sun shadow from Unity, only the baked light probe near the middle of the bay. That probe may stand
// in the sun while the fence is in the shade of a hill, and then black iron turned sand yellow from a few metres on
// (mound fence by the church, 2026-12-24). This shader asks the map of the sun shafts (DescentSunShafts) at each pixel instead.
// The light is that of square bars: their fronts and their sides, by the share in which the eye sees them.
Shader "Descent/BarCard"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
        _MainTex ("Albedo (RGB) Coverage (A)", 2D) = "white" {}
        _Glossiness ("Smoothness", Range(0,1)) = 0.37
        _Opacity ("Opacity", Range(0,1)) = 1
        _GrazingAlpha ("Denser At Sharp Angles", Range(0,1)) = 1
        [NoScaleOffset] _SunMap ("Distances from the sun", 2D) = "white" {}
        _SunDir ("Towards the sun", Vector) = (0,1,0,0)
        _MapCentre ("Map: centre, w = 1 when set", Vector) = (0,0,0,0)
        _MapRight ("Map: right, width", Vector) = (1,0,0,1)
        _MapUp ("Map: up, height", Vector) = (0,0,1,1)
        _MapRange ("Map: range", Vector) = (0,0,1,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent-10" "RenderType"="Transparent" "IgnoreProjector"="True" "ForceNoShadowCasting"="True" }
        LOD 300
        Offset -1, -1
        ZWrite Off

        CGPROGRAM
        #pragma surface surf Bars decal:blend vertex:vert noforwardadd nolightmap nometa
        #pragma multi_compile_instancing
        #pragma target 3.5
        #include "UnityPBSLighting.cginc"

        sampler2D _MainTex;
        sampler2D_float _SunMap;
        float4 _SunMap_TexelSize, _SunDir, _MapCentre, _MapRight, _MapUp, _MapRange;
        fixed4 _Color;
        half _Glossiness, _Opacity, _GrazingAlpha;

        struct Input { float2 uv_MainTex; float3 viewDir; float3 map; };   // map: place in the sun map, distance from the sun (0..1)
        struct BarOutput { fixed3 Albedo; float3 Normal; half3 Emission; half Alpha; half Smoothness; half Sun; };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 q = mul(unity_ObjectToWorld, v.vertex).xyz - _MapCentre.xyz;
            o.map = float3(dot(q, _MapRight.xyz) / _MapRight.w + 0.5, dot(q, _MapUp.xyz) / _MapUp.w + 0.5,
                           (_MapRange.x - dot(q, _SunDir.xyz) - 0.25 - _MapRange.y) / (_MapRange.z - _MapRange.y));
        }

        // 1 in the sun, 0 in the shade, < 0 where the map says nothing
        half SunAt(float3 m)
        {
            if (_MapCentre.w < 0.5 || any(abs(m.xy - 0.5) > 0.498)) return -1;
            float2 x = m.xy * _SunMap_TexelSize.zw - 0.5, f = frac(x), a = (floor(x) + 0.5) * _SunMap_TexelSize.xy, d = _SunMap_TexelSize.xy;
            float4 s = step(m.zzzz, float4(tex2Dlod(_SunMap, float4(a, 0, 0)).r, tex2Dlod(_SunMap, float4(a + float2(d.x, 0), 0, 0)).r,
                                           tex2Dlod(_SunMap, float4(a + float2(0, d.y), 0, 0)).r, tex2Dlod(_SunMap, float4(a + d, 0, 0)).r));
            return lerp(lerp(s.x, s.y, f.x), lerp(s.z, s.w, f.x), f.y);
        }

        inline void LightingBars_GI(inout BarOutput s, UnityGIInput data, inout UnityGI gi)
        {
            Unity_GlossyEnvironmentData g = UnityGlossyEnvironmentSetup(s.Smoothness, data.worldViewDir, s.Normal, unity_ColorSpaceDielectricSpec.rgb);
            gi = UnityGlobalIllumination(data, 1.0, s.Normal, g);
            if (s.Sun >= 0) gi.light.color = data.light.color * s.Sun;
        }

        inline half4 LightingBars(BarOutput s, half3 viewDir, UnityGI gi)
        {
            half3 spec; half rest;
            half3 albedo = DiffuseAndSpecularFromMetallic(s.Albedo, 0, spec, rest);
            half3 n = normalize(s.Normal), t = cross(n, half3(0, 1, 0));
            half l = dot(t, t); t = l > 0.01 ? t / sqrt(l) : n;
            if (dot(t, viewDir) < 0) t = -t;
            half front = abs(dot(n, viewDir)), side = dot(t, viewDir);
            half3 a = UNITY_BRDF_PBS(albedo, spec, rest, s.Smoothness, n, viewDir, gi.light, gi.indirect).rgb;
            UnityIndirect around = gi.indirect; around.diffuse = max(0, ShadeSH9(half4(t, 1)));
            half3 b = UNITY_BRDF_PBS(albedo, spec, rest, s.Smoothness, t, viewDir, gi.light, around).rgb;
            return half4((a * front + b * side) / max(front + side, 0.01), s.Alpha);
        }

        void surf(Input IN, inout BarOutput o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;
            o.Albedo = c.rgb;
            o.Normal = float3(0, 0, 1);
            o.Smoothness = _Glossiness;
            o.Sun = SunAt(IN.map);
            // Real bars close up when the fence is seen at a sharp angle: the gaps narrow, the bars do not. Coverage grows as 1 / cos.
            half a = c.a * _Opacity, nv = max(abs(normalize(IN.viewDir).z), 0.2);
            o.Alpha = lerp(a, min(a / nv, max(a, 0.92)), _GrazingAlpha);
        }
        ENDCG
    }
    FallBack Off
}
