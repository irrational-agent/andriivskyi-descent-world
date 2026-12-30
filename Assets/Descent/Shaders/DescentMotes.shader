// Things that float in the evening air near the visitor: fluff of poplars and, beside trees, small swarms of midges.
// They are seen only where the sun reaches them, so the shader asks the map of the sun shafts (DescentSunShafts) for
// light and ground. One mesh of quads, moved in the vertex shader; it goes on without an end round the eye.
// Vertex data: position.xy = corner (-1..1); uv0 = three random numbers and the kind (0 fluff, 1 midge); uv1 = random numbers.
Shader "Descent/Motes"
{
    Properties
    {
        _Strength ("Strength", Range(0,4)) = 1
        _FluffSize ("Fluff: radius in metres", Float) = 0.008
        _MidgeSize ("Midges: radius in metres", Float) = 0.0022
        _Box ("Box round the eye: size x, y, z", Vector) = (22,9,22,0)
        _Wind ("Wind (m/s)", Vector) = (0.42,-0.045,0.16,0)
        _Shade ("Light in the shade", Range(0,1)) = 0.05
        [NoScaleOffset] _SunMap ("Distances from the sun", 2D) = "white" {}
        [NoScaleOffset] _Zone ("Amount of mist, height of the ground", 2D) = "black" {}
        _ZoneRect ("Zone rect", Vector) = (0,0,1,1)
        _SunDir ("Towards the sun", Vector) = (0,1,0,0)
        _MapCentre ("Map: centre", Vector) = (0,0,0,0)
        _MapRight ("Map: right, width", Vector) = (1,0,0,1)
        _MapUp ("Map: up, height", Vector) = (0,0,1,1)
        _MapRange ("Map: range", Vector) = (0,0,1,0)
        [HDR] _SunColor ("Light", Color) = (1,0.85,0.62,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent-10" "RenderType"="Transparent" "IgnoreProjector"="True" "DisableBatching"="True" "ForceNoShadowCasting"="True" }
        Pass
        {
            Blend One OneMinusSrcAlpha
            ColorMask RGB
            ZWrite Off Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            Texture2D<float> _SunMap; SamplerState sampler_point_clamp;
            Texture2D<float4> _Zone; SamplerState sampler_linear_clamp;
            float4 _SunMap_TexelSize, _ZoneRect, _SunDir, _MapCentre, _MapRight, _MapUp, _MapRange, _Box, _Wind, _SunColor;
            float _Strength, _FluffSize, _MidgeSize, _Shade, _VRChatMirrorMode;

            struct appdata { float4 vertex : POSITION; float4 uv0 : TEXCOORD0; float4 uv1 : TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float2 at : TEXCOORD0; nointerpolation float4 look : TEXCOORD1; UNITY_VERTEX_OUTPUT_STEREO };

            float Lit(float3 p)
            {
                float3 q = p - _MapCentre.xyz;
                float2 uv = float2(dot(q, _MapRight.xyz) / _MapRight.w + 0.5, dot(q, _MapUp.xyz) / _MapUp.w + 0.5);
                if (any(abs(uv - 0.5) > 0.498)) return 0;
                float z = (_MapRange.x - dot(q, _SunDir.xyz) - 0.25 - _MapRange.y) / (_MapRange.z - _MapRange.y);
                float2 x = uv * _SunMap_TexelSize.zw - 0.5, f = frac(x);
                float4 s = step(z.xxxx, _SunMap.GatherRed(sampler_point_clamp, (floor(x) + 1) * _SunMap_TexelSize.xy));
                return lerp(lerp(s.w, s.z, f.x), lerp(s.x, s.y, f.x), f.y);
            }
            float4 Zone(float2 xz) { return _Zone.SampleLevel(sampler_linear_clamp, (xz - _ZoneRect.xy) / _ZoneRect.zw, 0); }
            float Hash(float2 p) { p = frac(p * float2(0.1031, 0.1030)); p += dot(p, p.yx + 33.33); return frac((p.x + p.y) * p.x); }

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = float4(0, 0, 0, 1);
                if (_VRChatMirrorMode != 0) return o;
                float3 eye = _WorldSpaceCameraPos, r = v.uv0.xyz, box = _Box.xyz, p; float t = _Time.y, size, seen = 1;
                if (v.uv0.w < 0.5)
                {   // fluff drifts with the wind and swings; the box repeats without an end
                    float s = 6.2832 * v.uv1.x;
                    float3 q = r * box + _Wind.xyz * (0.6 + 0.8 * v.uv1.y) * t
                             + float3(sin(0.31 * t + s), 0.5 * sin(0.43 * t + 2 * s), sin(0.27 * t + 3 * s)) * (0.5 + 0.5 * v.uv1.z);
                    p = eye + (frac((q - eye) / box) - 0.5) * box;
                    size = _FluffSize * (0.55 + 0.9 * v.uv1.w * v.uv1.w);
                }
                else
                {   // midges dance in swarms of the size of an armful, one swarm in some of the cells of 13 m, only beside trees
                    float2 cell = floor(eye.xz / 13) + float2(floor(r.x * 3) - 1, floor(r.y * 3) - 1);
                    float2 h = float2(Hash(cell + 7.7), Hash(cell.yx + 31.1));
                    float2 xz = (cell + 0.15 + 0.7 * h) * 13;
                    float4 z = Zone(xz);
                    seen = smoothstep(0.45, 0.6, z.r) * step(0.35, Hash(cell + 91.3));
                    float s = 6.2832 * v.uv1.x, s2 = 6.2832 * v.uv1.y;
                    float3 c = float3(xz.x, z.g + 1.9 + 0.9 * h.x, xz.y) + float3(0.3 * sin(0.21 * t + h.x * 9), 0.15 * sin(0.33 * t), 0.3 * cos(0.17 * t + h.y * 9));
                    p = c + 0.45 * (v.uv1.zwx * 2 - 1) * float3(1, 0.8, 1)
                      + float3(0.16 * sin(3.1 * t + s) + 0.05 * sin(11.3 * t + s2), 0.22 * sin(4.3 * t + s2) + 0.05 * sin(13.7 * t + s), 0.16 * sin(3.7 * t + s2 + 1) + 0.05 * sin(9.7 * t + s + 2));
                    size = _MidgeSize;
                }
                float3 d = p - eye; float far = length(d);
                seen *= smoothstep(v.uv0.w < 0.5 ? 0.9 : 0.4, v.uv0.w < 0.5 ? 2.4 : 0.9, far) * (1 - smoothstep(0.32 * box.x, 0.48 * box.x, far));
                if (seen < 0.004 || dot(d, -UNITY_MATRIX_V[2].xyz) < 0.1) return o;
                float light = max(Lit(p), _Shade);
                // never smaller than a pixel: it would sparkle; it gets fainter instead
                float pixel = far * 1.3 / (_ScreenParams.y * abs(UNITY_MATRIX_P[1][1]) * 0.5), real = max(size, pixel);
                float mu = dot(d / far, _SunDir.xyz), g = 0.55, glow = min((1 - g * g) / pow(1 + g * g - 2 * g * mu, 1.5), 3);
                o.look = float4(light * (0.35 + 0.65 * glow), seen * (size / real) * (size / real), v.uv1.x, v.uv0.w);
                o.at = v.vertex.xy;
                float3 right = UNITY_MATRIX_V[0].xyz, up = UNITY_MATRIX_V[1].xyz;
                o.pos = mul(UNITY_MATRIX_VP, float4(p + (right * v.vertex.x + up * v.vertex.y) * real * 1.6, 1));
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float d = dot(i.at, i.at), a;
                if (i.look.w < 0.5)
                {   // a tuft: soft, a little lopsided, without rays
                    float2 q = i.at + 0.22 * float2(sin(i.look.z * 40), cos(i.look.z * 57));
                    a = exp(-3.2 * dot(q, q)) * 0.5 + exp(-9 * d) * 0.35;
                }
                else a = exp(-4 * d);
                a = saturate(a * (1 - d)) * i.look.y;
                float3 c = _SunColor.rgb * i.look.x * _Strength;
                return half4(c * a, a * saturate(0.25 + 0.5 * i.look.x) * 0.6);
            }
            ENDCG
        }
    }
}
