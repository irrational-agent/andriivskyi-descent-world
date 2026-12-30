// Pigeons, sparrows and crows. All motion comes from DescentAnimals.cginc; the light is that of Standard (light probes at the
// place of the group, realtime shadows, shadowmask of the probes beyond them). Alpha of the atlas = how much a feather shimmers.
Shader "Descent/Birds"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Plumage (RGB), shimmer (A)", 2D) = "white" {}
        [NoScaleOffset] _Motion ("Motion table", 2D) = "black" {}
        _Gain ("Brightness Of The Feathers", Range(0.5,1.5)) = 1
        _Smooth ("Smoothness", Range(0,1)) = 0.24
        _Sheen ("Neck: green to purple", Range(0,1.5)) = 1
        _Under ("Under The Wings: colour, share", Color) = (0.60,0.62,0.64,0.65)
        _Neck ("Neck base y z, head pivot y z", Vector) = (0,0,0,0)
        _Handle ("Handles of the neck", Vector) = (0,0,0,0)
        _Hip ("Body pivot y z, ankle, wing tilt", Vector) = (0,0,0.01,0)
        _Shoulder ("Shoulder x y z, wrist", Vector) = (0,0,0,1)
        _Wing ("Span, beats per second, size", Vector) = (1,7,1,0)
        _Fly ("Ground clock, take-off, way back, 10 + heading (set by DescentBirds)", Vector) = (-17,1000000000,2000000000,0)
        _FlyLag ("Take-off heard late by, since, way back late by, since (set by DescentBirds)", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Geometry+10" "RenderType"="Opaque" "DisableBatching"="True" "IgnoreProjector"="True" }
        LOD 300
        Cull Off    // a stretched wing is one sheet

        CGPROGRAM
        #pragma surface surf Standard vertex:vert addshadow nolightmap nodynlightmap nodirlightmap noforwardadd nometa exclude_path:deferred exclude_path:prepass
        #pragma multi_compile_instancing
        #pragma target 3.5
        #include "DescentAnimals.cginc"

        sampler2D _MainTex;
        half _Gain, _Smooth, _Sheen;
        fixed4 _Under;

        struct Input
        {
            float2 uv_MainTex;
            float3 viewDir;       // no o.Normal is written, so both are in world space
            float3 worldNormal;
            float2 shade;         // light left in the folds of the body times the tint of the bird, 1 = the eye looks at the wing from below
        };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 p = v.vertex.xyz, n = v.normal; float part = v.texcoord.z;
            BirdPose(BirdAt(v.texcoord2, v.texcoord3), p, n, part, v.texcoord.w, v.texcoord1, v.texcoord3.z);
            o.shade = float2(v.color.r * v.texcoord3.w, 0);
            if (part > 1.5 && part < 2.5)
            {
                float3 eye = _WorldSpaceCameraPos - mul(unity_ObjectToWorld, float4(p, 1)).xyz;
                if (dot(mul((float3x3)unity_ObjectToWorld, n), eye) < 0) { n = -n; o.shade.y = 1; }
            }
            v.vertex.xyz = p; v.normal = n;
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            fixed4 c = tex2D(_MainTex, IN.uv_MainTex);
            half facing = saturate(dot(normalize(IN.viewDir), normalize(IN.worldNormal)));
            half3 shimmer = lerp(half3(1.60, 0.98, 1.40), half3(0.80, 1.42, 1.05), smoothstep(0.30, 0.80, facing));
            half3 col = c.rgb * lerp(1, shimmer, saturate(c.a * _Sheen));
            col = lerp(col, _Under.rgb * (0.75 + 0.5 * c.g), IN.shade.y * _Under.a);
            o.Albedo = col * (_Gain * IN.shade.x);
            o.Smoothness = _Smooth + 0.15 * c.a;
            o.Metallic = 0;
            o.Occlusion = saturate(IN.shade.x);
        }
        ENDCG
    }
    FallBack Off
}
