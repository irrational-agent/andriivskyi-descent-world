// The dark spot under a standing bird: what the body keeps of the light of the sky. Without it birds in the shade seem to float.
// One quad per bird: POSITION = corner (-1..1 in x and z), uv0.xy = half width and half length in metres, z = 1 for a thing that lies still (the cat), uv2 and uv3 as in Descent/Birds.
Shader "Descent/BirdShade"
{
    Properties
    {
        [NoScaleOffset] _Motion ("Motion table", 2D) = "black" {}
        _Dark ("Strength", Range(0,1)) = 0.5
        _Neck ("Neck", Vector) = (0,0,0,0)
        _Handle ("Handles", Vector) = (0,0,0,0)
        _Hip ("Body pivot", Vector) = (0,0,0.01,0)
        _Shoulder ("Shoulder", Vector) = (0,0,0,1)
        _Wing ("Span, beats per second, size", Vector) = (1,7,1,0)
        _Fly ("Ground clock, take-off, way back, 10 + heading", Vector) = (-17,1000000000,2000000000,0)
        _FlyLag ("Take-off heard late by, since, way back late by, since (set by DescentBirds)", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest+20" "RenderType"="Transparent" "DisableBatching"="True" "IgnoreProjector"="True" "ForceNoShadowCasting"="True" }
        Pass
        {
            Tags { "LightMode"="Always" }
            Blend DstColor Zero
            ZWrite Off
            Cull Off
            Offset -1, -1
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "DescentAnimals.cginc"
            half _Dark;
            struct appdata { float4 vertex : POSITION; float4 uv0 : TEXCOORD0; float4 uv2 : TEXCOORD2; float4 uv3 : TEXCOORD3; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float3 q : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                BirdState b = BirdAt(v.uv2, v.uv3); float s, c; sincos(b.yaw, s, c);
                float2 q = v.vertex.xz * v.uv0.xy * v.uv3.z;
                float3 p = b.pos + float3(q.x * c + q.y * s, 0.004 + b.slopeF * q.y + b.slopeS * q.x, q.y * c - q.x * s); p.y -= b.air;
                if (v.uv0.z > 0.5) { p = v.uv2.xyz + float3(q.x, 0.004, q.y); b.air = b.hop = 0; }      // the cat: lies still, no table
                o.pos = UnityObjectToClipPos(float4(p, 1));
                o.q = float3(v.vertex.xz, _Dark * saturate(1 - (b.air + b.hop) / (0.35 * _Wing.z)));
                return o;
            }
            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                half r = saturate(1 - dot(i.q.xy, i.q.xy));
                return half4((1 - i.q.z * r * r).xxx, 1);
            }
            ENDCG
        }
    }
    FallBack Off
}
