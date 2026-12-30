// Written by _Descent/tools/palette/make_shader.py: change it there.
//
// Many materials in one. Every change of material costs the processor about a microsecond, and a house has up to 27 of
// them, so the solid things of a view took 450 changes. A palette holds the pictures of some twenty to fifty materials, and the
// mesh says for every corner which of them it is made of: tangent.w = +-(1 + row). The row leads to the numbers of the
// material in _Rows (colour, tile, smoothness, the slots of its pictures). DescentPalette.cs builds palettes and
// meshes on the copy of the scene that is played or goes into the world; nobody paints with this shader by hand.
//
// The light is that of Standard, the rest is Descent/StandardPlus without relief, lawn mask and setts, line by line: keep
// the two alike. Rows made from Standard have no macro variation and no grime.
Shader "Descent/Palette"
{
    Properties
    {
        [NoScaleOffset] _Rows ("Numbers of the materials", 2D) = "black" {}
        [NoScaleOffset] _MacroTex ("Macro Noise (R lum, G hue)", 2D) = "gray" {}
        [NoScaleOffset] _GroundHeightTex ("Ground Height (R, metres)", 2D) = "black" {}
        _GroundRect ("Ground Rect (minX, minZ, sizeX, sizeZ)", Vector) = (-200,-260,460,460)
        _GrimeColor ("Grime Color", Color) = (0.32,0.29,0.24,1)
        [NoScaleOffset] _A00 ("Albedo 0", 2D) = "white" {}
        [NoScaleOffset] _A01 ("Albedo 1", 2D) = "white" {}
        [NoScaleOffset] _A02 ("Albedo 2", 2D) = "white" {}
        [NoScaleOffset] _A03 ("Albedo 3", 2D) = "white" {}
        [NoScaleOffset] _A04 ("Albedo 4", 2D) = "white" {}
        [NoScaleOffset] _A05 ("Albedo 5", 2D) = "white" {}
        [NoScaleOffset] _A06 ("Albedo 6", 2D) = "white" {}
        [NoScaleOffset] _A07 ("Albedo 7", 2D) = "white" {}
        [NoScaleOffset] _A08 ("Albedo 8", 2D) = "white" {}
        [NoScaleOffset] _A09 ("Albedo 9", 2D) = "white" {}
        [NoScaleOffset] _A10 ("Albedo 10", 2D) = "white" {}
        [NoScaleOffset] _A11 ("Albedo 11", 2D) = "white" {}
        [NoScaleOffset] _A12 ("Albedo 12", 2D) = "white" {}
        [NoScaleOffset] _A13 ("Albedo 13", 2D) = "white" {}
        [NoScaleOffset] _A14 ("Albedo 14", 2D) = "white" {}
        [NoScaleOffset] _A15 ("Albedo 15", 2D) = "white" {}
        [NoScaleOffset] _A16 ("Albedo 16", 2D) = "white" {}
        [NoScaleOffset] _A17 ("Albedo 17", 2D) = "white" {}
        [NoScaleOffset] _A18 ("Albedo 18", 2D) = "white" {}
        [NoScaleOffset] _A19 ("Albedo 19", 2D) = "white" {}
        [NoScaleOffset] _A20 ("Albedo 20", 2D) = "white" {}
        [NoScaleOffset] _A21 ("Albedo 21", 2D) = "white" {}
        [NoScaleOffset] [Normal] _N00 ("Normal 0", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N01 ("Normal 1", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N02 ("Normal 2", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N03 ("Normal 3", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N04 ("Normal 4", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N05 ("Normal 5", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N06 ("Normal 6", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N07 ("Normal 7", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N08 ("Normal 8", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N09 ("Normal 9", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N10 ("Normal 10", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N11 ("Normal 11", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N12 ("Normal 12", 2D) = "bump" {}
        [NoScaleOffset] [Normal] _N13 ("Normal 13", 2D) = "bump" {}
        [NoScaleOffset] _M00 ("Metal and smoothness 0", 2D) = "white" {}
        [NoScaleOffset] _M01 ("Metal and smoothness 1", 2D) = "white" {}
        [NoScaleOffset] _M02 ("Metal and smoothness 2", 2D) = "white" {}
        [NoScaleOffset] _M03 ("Metal and smoothness 3", 2D) = "white" {}
        [NoScaleOffset] _M04 ("Metal and smoothness 4", 2D) = "white" {}
        [NoScaleOffset] _M05 ("Metal and smoothness 5", 2D) = "white" {}
        [NoScaleOffset] _M06 ("Metal and smoothness 6", 2D) = "white" {}
        [NoScaleOffset] _M07 ("Metal and smoothness 7", 2D) = "white" {}
        [NoScaleOffset] _M08 ("Metal and smoothness 8", 2D) = "white" {}
        [NoScaleOffset] _M09 ("Metal and smoothness 9", 2D) = "white" {}
        [NoScaleOffset] _M10 ("Metal and smoothness 10", 2D) = "white" {}
        [NoScaleOffset] _O00 ("Occlusion 0", 2D) = "white" {}
        [NoScaleOffset] _O01 ("Occlusion 1", 2D) = "white" {}
        [NoScaleOffset] _O02 ("Occlusion 2", 2D) = "white" {}
        [NoScaleOffset] _O03 ("Occlusion 3", 2D) = "white" {}
        [NoScaleOffset] _O04 ("Occlusion 4", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf Standard vertex:vert fullforwardshadows dithercrossfade nometa
        #pragma multi_compile_instancing
        #pragma skip_variants FOG_LINEAR FOG_EXP2 DYNAMICLIGHTMAP_ON
        #pragma only_renderers d3d11
        #pragma target 5.0

        sampler2D _MacroTex, _GroundHeightTex;
        float4 _GroundRect;
        fixed4 _GrimeColor;

        struct Input
        {
            float3 tile;    // xy = uv, z = row
            float3 worldPos;
            float3 worldNormal; INTERNAL_DATA
        };

    #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
        // the first look of the surface compiler only asks what is written and read
        sampler2D _A00;
        void vert(inout appdata_full v, out Input o) { UNITY_INITIALIZE_OUTPUT(Input, o); o.tile = float3(v.texcoord.xy, abs(v.tangent.w) - 1.0); }
        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float4 c = tex2D(_A00, IN.tile.xy); float3 wn = WorldNormalVector(IN, float3(0, 0, 1));
            o.Albedo = c.rgb * wn * IN.worldPos * IN.tile.z; o.Normal = c.xyz; o.Metallic = c.r; o.Smoothness = c.a; o.Occlusion = c.g; o.Alpha = 1;
        }
    #else
        Texture2D<float4> _Rows;
        Texture2D _A00, _A01, _A02, _A03, _A04, _A05, _A06, _A07, _A08, _A09, _A10, _A11, _A12, _A13, _A14, _A15, _A16, _A17, _A18, _A19, _A20, _A21;
        Texture2D _N00, _N01, _N02, _N03, _N04, _N05, _N06, _N07, _N08, _N09, _N10, _N11, _N12, _N13;
        Texture2D _M00, _M01, _M02, _M03, _M04, _M05, _M06, _M07, _M08, _M09, _M10;
        Texture2D _O00, _O01, _O02, _O03, _O04;
        SamplerState sampler_A00, sampler_A03;

        half4 ReadA(uint slot, float2 uv, float2 dx, float2 dy)
        {
            half4 c = half4(1, 1, 1, 1);
            UNITY_BRANCH if (slot < 22)
            {
                UNITY_BRANCH if (slot < 11)
                {
                  UNITY_BRANCH if (slot < 5)
                  {
                    UNITY_BRANCH if (slot < 2)
                    {
                      UNITY_BRANCH if (slot < 1)
                      {
                        c = _A00.SampleGrad(sampler_A00, uv, dx, dy);
                      }
                      else
                      {
                        c = _A01.SampleGrad(sampler_A00, uv, dx, dy);
                      }
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 3)
                      {
                        c = _A02.SampleGrad(sampler_A00, uv, dx, dy);
                      }
                      else
                      {
                        UNITY_BRANCH if (slot < 4)
                        {
                          c = _A03.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                        else
                        {
                          c = _A04.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                      }
                    }
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 8)
                    {
                      UNITY_BRANCH if (slot < 6)
                      {
                        c = _A05.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        UNITY_BRANCH if (slot < 7)
                        {
                          c = _A06.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                        else
                        {
                          c = _A07.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                      }
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 9)
                      {
                        c = _A08.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        UNITY_BRANCH if (slot < 10)
                        {
                          c = _A09.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                        else
                        {
                          c = _A10.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                      }
                    }
                  }
                }
                else
                {
                  UNITY_BRANCH if (slot < 16)
                  {
                    UNITY_BRANCH if (slot < 13)
                    {
                      UNITY_BRANCH if (slot < 12)
                      {
                        c = _A11.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _A12.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 14)
                      {
                        c = _A13.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        UNITY_BRANCH if (slot < 15)
                        {
                          c = _A14.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                        else
                        {
                          c = _A15.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                      }
                    }
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 19)
                    {
                      UNITY_BRANCH if (slot < 17)
                      {
                        c = _A16.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        UNITY_BRANCH if (slot < 18)
                        {
                          c = _A17.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                        else
                        {
                          c = _A18.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                      }
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 20)
                      {
                        c = _A19.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        UNITY_BRANCH if (slot < 21)
                        {
                          c = _A20.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                        else
                        {
                          c = _A21.SampleGrad(sampler_A03, uv, dx, dy);
                        }
                      }
                    }
                  }
                }
            }
            return c;
        }
        half4 ReadN(uint slot, float2 uv, float2 dx, float2 dy)
        {
            half4 c = half4(1, 0.5, 1, 0.5);
            UNITY_BRANCH if (slot < 14)
            {
                UNITY_BRANCH if (slot < 7)
                {
                  UNITY_BRANCH if (slot < 3)
                  {
                    UNITY_BRANCH if (slot < 1)
                    {
                      c = _N00.SampleGrad(sampler_A00, uv, dx, dy);
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 2)
                      {
                        c = _N01.SampleGrad(sampler_A00, uv, dx, dy);
                      }
                      else
                      {
                        c = _N02.SampleGrad(sampler_A00, uv, dx, dy);
                      }
                    }
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 5)
                    {
                      UNITY_BRANCH if (slot < 4)
                      {
                        c = _N03.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _N04.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 6)
                      {
                        c = _N05.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _N06.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                  }
                }
                else
                {
                  UNITY_BRANCH if (slot < 10)
                  {
                    UNITY_BRANCH if (slot < 8)
                    {
                      c = _N07.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 9)
                      {
                        c = _N08.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _N09.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 12)
                    {
                      UNITY_BRANCH if (slot < 11)
                      {
                        c = _N10.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _N11.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 13)
                      {
                        c = _N12.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _N13.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                  }
                }
            }
            return c;
        }
        half4 ReadM(uint slot, float2 uv, float2 dx, float2 dy)
        {
            half4 c = half4(1, 1, 1, 1);
            UNITY_BRANCH if (slot < 11)
            {
                UNITY_BRANCH if (slot < 5)
                {
                  UNITY_BRANCH if (slot < 2)
                  {
                    UNITY_BRANCH if (slot < 1)
                    {
                      c = _M00.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                    else
                    {
                      c = _M01.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 3)
                    {
                      c = _M02.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 4)
                      {
                        c = _M03.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _M04.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                  }
                }
                else
                {
                  UNITY_BRANCH if (slot < 8)
                  {
                    UNITY_BRANCH if (slot < 6)
                    {
                      c = _M05.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 7)
                      {
                        c = _M06.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _M07.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 9)
                    {
                      c = _M08.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                    else
                    {
                      UNITY_BRANCH if (slot < 10)
                      {
                        c = _M09.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                      else
                      {
                        c = _M10.SampleGrad(sampler_A03, uv, dx, dy);
                      }
                    }
                  }
                }
            }
            return c;
        }
        half4 ReadO(uint slot, float2 uv, float2 dx, float2 dy)
        {
            half4 c = half4(1, 1, 1, 1);
            UNITY_BRANCH if (slot < 5)
            {
                UNITY_BRANCH if (slot < 2)
                {
                  UNITY_BRANCH if (slot < 1)
                  {
                    c = _O00.SampleGrad(sampler_A03, uv, dx, dy);
                  }
                  else
                  {
                    c = _O01.SampleGrad(sampler_A03, uv, dx, dy);
                  }
                }
                else
                {
                  UNITY_BRANCH if (slot < 3)
                  {
                    c = _O02.SampleGrad(sampler_A03, uv, dx, dy);
                  }
                  else
                  {
                    UNITY_BRANCH if (slot < 4)
                    {
                      c = _O03.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                    else
                    {
                      c = _O04.SampleGrad(sampler_A03, uv, dx, dy);
                    }
                  }
                }
            }
            return c;
        }

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.tile = float3(v.texcoord.xy, abs(v.tangent.w) - 1.0);   // the table is not read here: at three million corners that took 0.5 ms
            v.tangent.w = v.tangent.w < 0 ? -1.0 : 1.0;
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            int row = (int)(IN.tile.z + 0.5);
            float4 st = _Rows.Load(int3(0, row, 0));    // tile of the material
            float2 uv = IN.tile.xy * st.xy + st.zw, dx = ddx(IN.tile.xy) * st.xy, dy = ddy(IN.tile.xy) * st.xy;
            float3 wx = ddx(IN.worldPos), wy = ddy(IN.worldPos);
            float4 r1 = _Rows.Load(int3(1, row, 0));    // colour (linear), metallic
            float4 r2 = _Rows.Load(int3(2, row, 0));    // normal scale, smoothness or its scale, occlusion strength, slots
            uint slots = (uint)r2.w;                    // a whole number up to 2^24; adding 0.5 would round the odd ones up
            uint a = slots & 63, n = (slots >> 6) & 63, m = (slots >> 12) & 63, q = (slots >> 18) & 31;
            half3 c = ReadA(a, uv, dx, dy).rgb * r1.rgb;
            half grime = 0;

            UNITY_BRANCH
            if (slots & 0x800000)
            {
                float4 r3 = _Rows.Load(int3(3, row, 0));    // macro scale, strength, hue; grime strength
                float2 r4 = _Rows.Load(int3(4, row, 0)).xy; // grime height, streaks
                float3 wp = IN.worldPos;
                float3 wn = WorldNormalVector(IN, float3(0, 0, 1));
                // --- macro variation (two octaves, projected on the dominant plane)
                float2 mp = abs(wn.y) > 0.6 ? wp.xz : (abs(wn.x) > abs(wn.z) ? wp.zy : wp.xy);
                float2 mdx = abs(wn.y) > 0.6 ? wx.xz : (abs(wn.x) > abs(wn.z) ? wx.zy : wx.xy);
                float2 mdy = abs(wn.y) > 0.6 ? wy.xz : (abs(wn.x) > abs(wn.z) ? wy.zy : wy.xy);
                float s1 = 1.0 / r3.x, s2 = 1.0 / (r3.x * 0.23);
                half2 m1 = tex2Dgrad(_MacroTex, mp * s1, mdx * s1, mdy * s1).rg;
                half2 m2 = tex2Dgrad(_MacroTex, mp * s2 + 0.37, mdx * s2, mdy * s2).rg;
                half lum = (m1.r * 0.65 + m2.r * 0.35) - 0.5;
                half hue = (m1.g - 0.5);
                c *= 1.0 + lum * 2.0 * r3.y;
                c *= lerp(1.0, float3(1.0 + hue * 0.35, 1.0 + hue * 0.12, 1.0 - hue * 0.45), r3.z * r3.y * 2.0);

                // --- grime near the ground on walls
                UNITY_BRANCH
                if (r3.w > 0.001 || r4.y > 0.001)
                {
                    float wall = saturate(1.0 - abs(wn.y) * 1.5);
                    if (r3.w > 0.001)
                    {
                        float2 guv = (wp.xz - _GroundRect.xy) / _GroundRect.zw;
                        float ground = tex2Dlod(_GroundHeightTex, float4(guv, 0, 0)).r;
                        float above = wp.y - ground;
                        half splash = 1.0 - smoothstep(0.0, r4.x, above + (m2.r - 0.5) * 0.35);
                        grime = splash * wall * r3.w;
                    }
                    if (r4.y > 0.001)
                    {
                        float2 kz = float2(0.9, 0.02);
                        half sAlongZ = saturate((tex2Dgrad(_MacroTex, wp.zy * kz, wx.zy * kz, wy.zy * kz).r - 0.55) * 3.0);
                        half sAlongX = saturate((tex2Dgrad(_MacroTex, wp.xy * kz + float2(0.37, 0.5), wx.xy * kz, wy.xy * kz).r - 0.55) * 3.0);
                        float2 n2 = wn.xz * wn.xz;
                        half streak = lerp(sAlongX, sAlongZ, n2.x / (n2.x + n2.y + 1e-4));
                        grime = max(grime, wall * r4.y * streak * 0.5);
                    }
                    half3 lumc = dot(c, half3(0.299, 0.587, 0.114));
                    c = lerp(c, lerp(lumc, c, 0.6) * _GrimeColor.rgb * 1.6, grime);
                }
            }

            o.Albedo = c;
            o.Normal = n == 63 ? half3(0, 0, 1) : UnpackScaleNormal(ReadN(n, uv, dx, dy), r2.x);
            half2 ms = half2(r1.w, r2.y);
            UNITY_BRANCH
            if (m != 63) { half4 t = ReadM(m, uv, dx, dy); ms = half2(t.r, t.a * r2.y); }
            o.Metallic = ms.x;
            o.Smoothness = ms.y * (1.0 - grime * 0.5);
            o.Occlusion = lerp(1.0, ReadO(q, uv, dx, dy).g, r2.z);
            o.Alpha = 1;
        }
    #endif
        ENDCG
    }
    FallBack "Standard"
}
