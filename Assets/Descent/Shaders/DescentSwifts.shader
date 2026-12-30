// Swifts that fly in small groups round the church and over the roofs. Everything happens in the vertex shader: one
// mesh holds all birds, no script and no animator runs.
// Vertex data: position = the bird with stretched wings (x to its right, y up, z ahead, metres), colour.r = 0 at the body, 1 at
// the wing tip; uv0 = way behind the first bird (s), seed; uv1 = middle of the round (x, y, z), phase;
// uv2 = half axes x and z, rise and fall, speed (m/s).
Shader "Descent/Swifts"
{
    Properties
    {
        _Color ("Feathers", Color) = (0.29,0.265,0.245,1)
        _Sun ("Sun on the feathers", Range(0,2)) = 1
        _Sky ("Light of the sky", Range(0,2)) = 1
        _SunDir ("Towards the sun (the builder sets it)", Vector) = (0,1,0,0)
        [HDR] _SunColor ("Sun light (the builder sets it)", Color) = (1,1,1,1)
        _Beat ("Wing beats per second", Float) = 8
        _Spread ("How far the birds of a group fly apart (m)", Float) = 3.2
    }
    SubShader
    {
        Tags { "Queue"="Geometry+10" "RenderType"="Opaque" "DisableBatching"="True" "IgnoreProjector"="True" }
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            half4 _Color, _SunColor; float4 _SunDir; half _Sun, _Sky; float _Beat, _Spread;

            struct appdata
            {
                float4 vertex : POSITION; float3 normal : NORMAL; fixed4 color : COLOR;
                float4 uv0 : TEXCOORD0; float4 uv1 : TEXCOORD1; float4 uv2 : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct v2f { float4 pos : SV_POSITION; half3 light : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            // The way of a group: an uneven round that never closes twice in the same way; a bird keeps to it with its own
            // slow swings to the sides.
            float3 Way(float t, float2 bird, float4 mid, float4 size)
            {
                float a = mid.w + t * size.w / (0.5 * (size.x + size.y)), k = mid.w * 7.3;
                float3 p = mid.xyz + float3(size.x * (cos(a) + 0.22 * cos(2.3 * a + k)), size.z * (0.6 * sin(1.7 * a + k) + 0.4 * sin(0.61 * a)),
                                            size.y * (sin(a) + 0.2 * sin(2.7 * a + 1.9 * k)));
                float s = bird.y * 40;
                return p + _Spread * float3(sin(0.53 * t + s), 0.6 * sin(0.71 * t + 2.1 * s), sin(0.47 * t + 3.7 * s));
            }

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float t = _Time.y - v.uv0.x, dt = 0.12;
                float3 a = Way(t - dt, v.uv0.xy, v.uv1, v.uv2), p = Way(t, v.uv0.xy, v.uv1, v.uv2), b = Way(t + dt, v.uv0.xy, v.uv1, v.uv2);
                float3 ahead = normalize(b - a), lift = float3(0, 9.81, 0) + (a + b - 2 * p) / (dt * dt);   // a bird leans so that its wings carry it round the bend
                float3 right = normalize(cross(lift, ahead)), up = cross(ahead, right);
                // some quick beats, then a glide with the wings a little down
                float s = v.uv0.y * 63, work = smoothstep(-0.1, 0.35, sin(1.15 * t + s) + 0.5 * sin(2.7 * t + 2 * s));
                float w = v.color.r, turn = lerp(-0.10, 0.62 * sin(6.2832 * _Beat * t + s), work) * (0.35 + 0.65 * w);
                float sn, cs; sincos(turn, sn, cs);
                float3 q = v.vertex.xyz, n = v.normal; float side = sign(q.x);
                if (w > 0) { q.xy = float2(q.x * cs, q.y + abs(q.x) * sn); n.xy = float2(n.x * cs - side * n.y * sn, n.y * cs + side * n.x * sn); }
                float3 wp = p + right * q.x + up * q.y + ahead * q.z;
                float3 wn = normalize(right * n.x + up * n.y + ahead * n.z);
                o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1));
                if (dot(wn, _WorldSpaceCameraPos - wp) < 0) wn = -wn;
                half ndl = dot(wn, _SunDir.xyz);
                o.light = _SunColor.rgb * _Sun * (saturate(ndl) + 0.25 * saturate(-ndl) * w) + _Sky * max(0, ShadeSH9(half4(wn, 1)));
                return o;
            }
            half4 frag(v2f i) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i); return half4(_Color.rgb * i.light, 1); }
            ENDCG
        }
    }
}
