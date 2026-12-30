// Shafts of sunlight in light mist between the trees.
//
// The sun and the trees never move, so DescentSunShafts (editor) looks at the world once from the side of the sun and
// keeps the distances in _SunMap. The mesh is a net of directions round the sun, not a thing in the world. For every
// direction the vertex shader walks away from the eye, asks the map which points are lit and adds their light up; it
// keeps the sum at KN distances. The pixel shader takes the sum for the distance of what is behind the pixel.
// There is no noise in it: the picture depends only on where the eye is.
// Most of the cost is the time each group of vertices takes on the card, because only few groups run at once. So the walk
// reads the map only where _Bounds does not know the answer, takes three steps together and hands few numbers on.
Shader "Descent/SunShafts"
{
    Properties
    {
        _Strength ("Strength", Float) = 8
        [NoScaleOffset] _SunMap ("Distances from the sun", 2D) = "white" {}
        [NoScaleOffset] _Bounds ("Bounds of these distances round each point", 2D) = "black" {}
        _BoundsGap ("Bounds: room for rounding, 2 = do not use them", Float) = 2
        [NoScaleOffset] _Zone ("Amount of mist, height of the ground", 2D) = "black" {}
        [NoScaleOffset] _Noise ("Random numbers of the uneven mist", 3D) = "" {}
        _ZoneRect ("Zone: min x, min z, size x, size z", Vector) = (0,0,1,1)
        _SunDir ("Towards the sun", Vector) = (0,1,0,0)
        _MapCentre ("Map: centre", Vector) = (0,0,0,0)
        _MapRight ("Map: right, width", Vector) = (1,0,0,1)
        _MapUp ("Map: up, height", Vector) = (0,0,1,1)
        _MapRange ("Map: way to the centre, nearest, farthest", Vector) = (0,0,1,0)
        [HDR] _SunColor ("Light", Color) = (1,0.85,0.62,1)
        [HDR] _ShadeColor ("Shaded mist", Color) = (0.62,0.78,1,1)
        _Shade ("Shaded mist: strength", Float) = 0.04
        _Reach ("How far the walk goes", Float) = 110
        _Density ("Mist per metre", Float) = 0.016
        _Near ("No mist before, all of it from", Vector) = (2,18,0,0)
        _Height ("All mist up to, none above", Vector) = (6,25,0,0)
        _Uneven ("Unevenness of the mist", Range(0,1)) = 0.3
        _Forward ("Light goes on towards the eye: g, share", Vector) = (0.5,0.8,0,0)
        _Gaps ("Small gaps between leaves: strength, size", Vector) = (0.85,1.1,0,0)
        _Open ("Open air: radius, share of light left", Vector) = (2.6,0.27,0,0)
        _Sky ("Open sky: strength, evenness", Vector) = (0.9,0.4,0,0)
        _Veil ("How much the mist hides what is behind", Range(0,1)) = 0.12
        _Bias ("Map: bias", Float) = 0.25
        _Soft ("Softness of the shadows in texels", Float) = 0.8
        _Far ("Light between trees counts as open air: from, to", Vector) = (50,85,0,0)
        _Wide ("Wide open air: radius, share of light left", Vector) = (10,0.12,0,0)
    }
    SubShader
    {
        // Before everything blended that avatars bring (3000): their hair or glasses hide nothing in the depth texture and
        // would get the light of the whole way behind them. The world's own blended materials stand at 2990 for the same reason.
        Tags { "Queue"="Transparent-1" "RenderType"="Transparent" "IgnoreProjector"="True" "DisableBatching"="True" "ForceNoShadowCasting"="True" }
        Pass
        {
            Blend One SrcAlpha
            ColorMask RGB
            ZWrite Off ZTest Always Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            // The places where Lit, OpenAir and WideOpen read the map, the length of a step and _Soft, _Open.x, _Wide.x and
            // _Reach decide what _Bounds must cover. Whoever changes one of them has to change the same numbers in
            // DescentSunShafts.cs (LitAt, OpenAt, WideAt, Steps) and to call BuildBounds there. Until then _BoundsGap = 2 in
            // the material gives the right picture.
            #define STEPS 96
            #define KN 8
            #define SIDE 3      // steps taken together, a divisor of STEPS / KN; an RTX 3070 Ti was slower with 1, 2 or 4 and no faster with 6

            #ifdef UNITY_STEREO_INSTANCING_ENABLED
                UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
                #define FOUR_DEPTHS(uv) _CameraDepthTexture.GatherRed(sampler_point_clamp, float3(uv, unity_StereoEyeIndex))
            #else
                Texture2D<float> _CameraDepthTexture;    // the macro would make a sampler2D, which cannot gather
                #define FOUR_DEPTHS(uv) _CameraDepthTexture.GatherRed(sampler_point_clamp, uv)
            #endif
            Texture2D<float> _SunMap; SamplerState sampler_point_clamp;
            Texture2D<float4> _Bounds;
            Texture2D<float4> _Zone; SamplerState sampler_linear_clamp;
            Texture3D<float> _Noise; SamplerState sampler_linear_repeat;
            float4 _CameraDepthTexture_TexelSize, _SunMap_TexelSize, _ZoneRect, _SunDir, _MapCentre, _MapRight, _MapUp, _MapRange;
            float4 _Far, _Wide, _SunColor, _ShadeColor, _Near, _Height, _Forward, _Gaps, _Open, _Sky;
            float _Soft, _Strength, _Shade, _Reach, _Density, _Uneven, _Veil, _Bias, _BoundsGap;
            float _VRChatMirrorMode;    // set by the client, 0 = no mirror

            struct appdata { float4 vertex : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 dir : TEXCOORD0;      // direction; w = light of the whole way without the small gaps
                float4 light0 : TEXCOORD1;   // light of the 1st..4th stretch of the way
                float4 light1 : TEXCOORD2;   // 5th..8th
                float4 mist0 : TEXCOORD3;    // optical depth of the mist on the same stretches
                float4 mist1 : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // uv in the map and the distance of p, as the map keeps it (0..1)
            float3 ToMap(float3 p)
            {
                float3 q = p - _MapCentre.xyz;
                return float3(dot(q, _MapRight.xyz) / _MapRight.w + 0.5, dot(q, _MapUp.xyz) / _MapUp.w + 0.5,
                              (_MapRange.x - dot(q, _SunDir.xyz) - _Bias - _MapRange.y) / (_MapRange.z - _MapRange.y));
            }

            // Four texels with weights that move with the point: the light changes evenly when the eye moves, not in jumps.
            float Lit4(float2 uv, float z)
            {
                float2 x = uv * _SunMap_TexelSize.zw - 0.5, f = frac(x);
                float4 s = step(z.xxxx, _SunMap.GatherRed(sampler_point_clamp, (floor(x) + 1) * _SunMap_TexelSize.xy));
                return lerp(lerp(s.w, s.z, f.x), lerp(s.x, s.y, f.x), f.y);
            }

            // Four places along the step dm (it is up to 1.7 m long and would jump over branches), a little to the sides of the
            // way as well: the disc of the sun softens a shadow by 1 cm per metre of way.
            float Lit(float3 m, float3 dm)
            {
                float2 o = _SunMap_TexelSize.xy * _Soft;
                return 0.25 * (Lit4(m.xy - 0.375 * dm.xy + o * float2( 1, -1), m.z - 0.375 * dm.z) + Lit4(m.xy - 0.125 * dm.xy + o * float2(-1,  1), m.z - 0.125 * dm.z)
                             + Lit4(m.xy + 0.125 * dm.xy + o * float2( 1,  1), m.z + 0.125 * dm.z) + Lit4(m.xy + 0.375 * dm.xy + o * float2(-1, -1), m.z + 0.375 * dm.z));
            }

            // A shaft is seen where lit air stands next to shaded air. Air that is lit all round (1) would only make the
            // picture milky, so it gets the share _Open.y of its light.
            // The ground is no shade: h, the height over it, limits how far down the places may lie. Without that the lowest
            // metre over an open square would count as half shaded and shine as a strip in front of everything far.
            float OpenAir(float3 m, float3 dm, float h)
            {
                float low = -max(h - 0.3, 0) / (_MapUp.y * _MapUp.w);
                float2 o = _Open.x / float2(_MapRight.w, _MapUp.w); float s = 0;
                static const float3 A[8] = { float3(1, 0.3, -0.4375), float3(-0.3, 1, 0.1875), float3(-1, -0.3, -0.1875), float3(0.3, -1, 0.4375),
                                             float3(0.45, 0.5, 0.0625), float3(-0.5, 0.4, -0.3125), float3(-0.4, -0.5, 0.3125), float3(0.5, -0.45, -0.0625) };
                [unroll] for (int i = 0; i < 8; i++) s += Lit4(m.xy + float2(o.x * A[i].x, max(o.y * A[i].y, low)) + dm.xy * A[i].z, m.z + dm.z * A[i].z);
                return smoothstep(0.5, 1, s / 8);
            }

            // 1 where nothing stands in the light within _Wide.x metres: a square or a meadow. No shaft can be seen there, and
            // over a long way such air would lie as a veil on everything dark behind it.
            float WideOpen(float3 m, float3 dm)
            {
                float2 o = _Wide.x / float2(_MapRight.w, _MapUp.w);
                float s = Lit4(m.xy + o * float2(1, 0.1) - 0.375 * dm.xy, m.z - 0.375 * dm.z) + Lit4(m.xy + o * float2(0.5, 0.9) - 0.125 * dm.xy, m.z - 0.125 * dm.z)
                        + Lit4(m.xy + o * float2(-0.5, 0.9) + 0.125 * dm.xy, m.z + 0.125 * dm.z) + Lit4(m.xy + o * float2(-1, 0.1) + 0.375 * dm.xy, m.z + 0.375 * dm.z);
                return smoothstep(0.5, 1, s / 4);
            }

            float Hash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
            // _Noise keeps Hash at the corners of the cells (WriteNoise in DescentSunShafts.cs), and the sampler blends the eight
            // corners. That is the same noise as Noise2 has in the plane, there computed: a picture for it was not faster.
            float Noise3(float3 p)
            {
                float3 i = floor(p), f = p - i; f = f * f * (3 - 2 * f);
                return _Noise.SampleLevel(sampler_linear_repeat, (i + f + 0.5) / float3(64, 32, 64), 0);
            }
            float Noise2(float2 p)
            {
                float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f);
                return lerp(lerp(Hash(i.xyy), Hash((i + float2(1,0)).xyy), f.x), lerp(Hash((i + float2(0,1)).xyy), Hash((i + 1).xyy), f.x), f.y);
            }

            // The crowns in the map are denser than real ones, so small gaps are added: a pattern across the light that
            // stays the same along it and slowly moves, as leaves do. In open air (open = 1) nothing stands in the light and
            // there is no pattern. Where one step crosses more than a gap (cross, in gaps) it fades to its mean.
            float SmallGaps(float3 p, float open, float cross)
            {
                float gaps = 0.823, share = saturate(1.6 - cross) * (1 - open);
                [branch] if (share > 0)
                {
                    float2 q = float2(dot(p, _MapRight.xyz), dot(p, _MapUp.xyz)) / _Gaps.y;
                    q += 0.12 * sin(_Time.y * float2(0.5, 0.37) + q.yx * 0.7);
                    float n = 0.6 * Noise2(q) + 0.4 * lerp(0.5, Noise2(q * 2.7 + 17), saturate(1.6 - 2.7 * cross));
                    gaps = lerp(gaps, smoothstep(0.38, 0.68, n) * 1.9, share);
                }
                return lerp(1, gaps, _Gaps.x);
            }

            // mist lies under the trees (_Zone.r) and low over the ground (_Zone.g = its height)
            float Mist(float3 p, out float h)
            {
                float4 z = _Zone.SampleLevel(sampler_linear_clamp, (p.xz - _ZoneRect.xy) / _ZoneRect.zw, 0);
                h = p.y - z.g;
                return z.r * (1 - smoothstep(_Height.x, _Height.y, h));
            }
            float Uneven(float3 p) { return 1 - _Uneven + 2 * _Uneven * Noise3(p * float3(0.13, 0.22, 0.13)); }

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                if (_VRChatMirrorMode != 0) { o.pos = float4(0, 0, 0, 1); return o; }   // all in one point: nothing is drawn

                float3 S = _SunDir.xyz, T = normalize(cross(float3(0,1,0), S)), B = cross(S, T);
                float s, c, sp, cp; sincos(v.vertex.y * UNITY_PI, s, c); sincos(v.vertex.x * UNITY_TWO_PI, sp, cp);
                float3 eye = _WorldSpaceCameraPos, d = S * c + (T * cp + B * sp) * s;
                o.dir = float4(d, 0);
                o.pos = mul(UNITY_MATRIX_VP, float4(eye + d * 20, 1));

                // Nothing is computed outside the picture. The margin of 0.06 rad is more than the longest edge of the net
                // (180 / 64 degrees), 20 is the distance of the net from the eye.
                float2 over = abs(o.pos.xy) - o.pos.w - 20 * 0.06 * (1 + abs(float2(UNITY_MATRIX_P[0][0], UNITY_MATRIX_P[1][1])) + abs(float2(UNITY_MATRIX_P[0][2], UNITY_MATRIX_P[1][2])));
                if (max(over.x, over.y) > 0) return o;

                float light = 0, even = 0, mist = 0, kl[KN], km[KN], t0 = 0;
                float3 metre = float3(dot(d, _MapRight.xyz) / _MapRight.w, dot(d, _MapUp.xyz) / _MapUp.w, -dot(d, S) / (_MapRange.z - _MapRange.y));   // of the way, in the map
                [loop] for (uint k = 0; k < KN; k++)
                {
                    [loop] for (uint j = 0; j < STEPS / KN; j += SIDE)
                    {
                        float t[SIDE], dt[SIDE], h[SIDE], m[SIDE], most = 0; float3 p[SIDE], q[SIDE]; float4 b[SIDE]; uint i;
                        [unroll] for (i = 0; i < SIDE; i++)
                        {
                            float x = (k * (STEPS / KN) + j + i + 1) / (float)STEPS, t1 = _Reach * x * sqrt(x);
                            t[i] = 0.5 * (t0 + t1); dt[i] = t1 - t0; t0 = t1;
                            p[i] = eye + d * t[i]; q[i] = ToMap(p[i]);
                            m[i] = Mist(p[i], h[i]);
                            b[i] = _Bounds.SampleLevel(sampler_point_clamp, q[i].xy, 0);
                            most = max(most, m[i]);
                        }
                        [branch] if (most >= 1e-4)
                        {
                            [unroll] for (i = 0; i < SIDE; i++) m[i] = m[i] < 1e-4 ? 0 : m[i] * Uneven(p[i]) * dt[i] * _Density * smoothstep(_Near.x, _Near.y, t[i]);
                            [unroll] for (i = 0; i < SIDE; i++)
                            {
                                // Most air is in deep shade or in the open: all that the tests would read there says the same.
                                // _Bounds holds the nearest distance that Lit can read from here, 1 - the farthest one, and the
                                // nearest ones for OpenAir and WideOpen. Only at the edges of the shade the map has to be read.
                                // The places lie up to 0.4375 of a step before and behind the point.
                                float3 dq = metre * dt[i];
                                float room = 0.4375 * abs(dq.z) + _BoundsGap, near = q[i].z - room, far = q[i].z + room;
                                [branch] if (m[i] > 1e-6 && 1 - b[i].y >= near)
                                {
                                    float lit = 1;
                                    [branch] if (b[i].x < far) lit = Lit(q[i], dq);
                                    [branch] if (lit > 0)
                                    {
                                        float open = 1, wide = 1;
                                        [branch] if (min(b[i].z, b[i].w) < far) { open = OpenAir(q[i], dq, h[i]); wide = WideOpen(q[i], dq); }
                                        // Far away single shafts can no longer be told apart. Many of them in a row would add up to a
                                        // bright cloud among far trees, so from _Far on this light counts as much as open air.
                                        float w = lit * m[i] * exp(-mist - 0.5 * m[i]) * lerp(lerp(1, _Open.y, smoothstep(_Far.x, _Far.y, t[i])), lerp(_Open.y, _Wide.y, wide), open);
                                        light += w * SmallGaps(p[i], open, dt[i] * s / _Gaps.y);
                                        even += w;
                                    }
                                }
                                mist += m[i] > 1e-6 ? m[i] : 0;
                            }
                        }
                    }
                    kl[k] = light; km[k] = mist;
                }
                // what each stretch adds, so that the pixel shader needs no indexed arrays
                o.light0 = float4(kl[0], kl[1] - kl[0], kl[2] - kl[1], kl[3] - kl[2]); o.light1 = float4(kl[4] - kl[3], kl[5] - kl[4], kl[6] - kl[5], kl[7] - kl[6]);
                o.mist0 = float4(km[0], km[1] - km[0], km[2] - km[1], km[3] - km[2]); o.mist1 = float4(km[4] - km[3], km[5] - km[4], km[6] - km[5], km[7] - km[6]);
                o.dir.w = even;
                return o;
            }

            float Phase(float g, float mu) { return (1 - g * g) / pow(1 + g * g - 2 * g * mu, 1.5); }

            float4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.dir.xyz);
                float along = max(dot(d, -UNITY_MATRIX_V[2].xyz), 0.05);
                float4 screen = ComputeScreenPos(mul(UNITY_MATRIX_VP, float4(_WorldSpaceCameraPos + i.dir.xyz * 20, 1)));   // o.pos of vert again: a number less to hand on
                float2 uv = screen.xy / screen.w;
                // The depth texture has no MSAA: four depths round the pixel keep the edges of trunks smooth: its own, the ones
                // to the left and below and the one between. One gather at their common corner brings them. A plain read there
                // would lie on the border of texels, and which side it takes would change every frame; the gather cannot slip.
                float4 raw = FOUR_DEPTHS(uv - 0.5 * _CameraDepthTexture_TexelSize.xy), l = 0, fog = 0;
                float4 x = pow(saturate(1 / (_ZBufferParams.z * raw + _ZBufferParams.w) / along / _Reach), 2.0 / 3) * KN;   // how many stretches lie before the thing behind the pixel
                [unroll] for (int k = 0; k < 4; k++)
                {
                    float4 a = saturate(x - k), b = saturate(x - k - 4);
                    l += a * i.light0[k] + b * i.light1[k];
                    fog += a * i.mist0[k] + b * i.mist1[k];
                }
                // on the open sky the shafts would spread from the sun like a drawn star: there they are mostly evened out
                float light = dot(raw <= 1e-9 ? lerp(l, i.dir.w, _Sky.y) * _Sky.x : l, 1);
                float through = dot(exp(-fog * _Veil), 1);
                light *= 0.25; through *= 0.25;
                float mu = dot(_SunDir.xyz, d);
                float phase = lerp(Phase(0.1, mu), Phase(_Forward.x, mu), _Forward.y) / (4 * UNITY_PI);
                return float4(_SunColor.rgb * (_Strength * phase * light) + _ShadeColor.rgb * (_Shade * (1 - through)), through);
            }
            ENDCG
        }
    }
}
