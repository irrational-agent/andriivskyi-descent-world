# Writes Assets/Descent/Shaders/DescentPalette.shader. The number of texture slots stands here and in DescentPalette.cs
# (Slots). The engine takes at most 64 textures in a shader and crashes on more; 9 of them are its own light maps, shadows and
# probes and our three common ones.
#   python _Descent/tools/palette/make_shader.py
SLOTS = [('A', 'Albedo', 22, 'white', ''), ('N', 'Normal', 14, 'bump', '[Normal] '), ('M', 'Metal and smoothness', 11, 'white', ''), ('O', 'Occlusion', 5, 'white', '')]
SHARP = 3   # slots 0..2 of the first two maps: textures with 16 steps of anisotropy; the others have 8
props = '\n'.join(f'        [NoScaleOffset] {f}_{k}{i:02d} ("{t} {i}", 2D) = "{d}" {{}}' for k, t, n, d, f in SLOTS for i in range(n))
decl = '\n'.join('        Texture2D ' + ', '.join(f'_{k}{i:02d}' for i in range(n)) + ';' for k, t, n, d, f in SLOTS)
def reader(k, n):
    sh = SHARP if k in 'AN' else 0
    none = {'A': 'half4(1, 1, 1, 1)', 'N': 'half4(1, 0.5, 1, 0.5)', 'M': 'half4(1, 1, 1, 1)', 'O': 'half4(1, 1, 1, 1)'}[k]
    # halves instead of a switch: the driver walks a switch case by case
    def tree(lo, hi, deep):
        pad = ' ' * (12 + 2 * deep)
        if hi - lo == 1: return f'{pad}c = _{k}{lo:02d}.SampleGrad({"sampler_A00" if lo < sh else "sampler_A03"}, uv, dx, dy);\n'
        mid = (lo + hi) // 2
        return f'{pad}UNITY_BRANCH if (slot < {mid})\n{pad}{{\n{tree(lo, mid, deep + 1)}{pad}}}\n{pad}else\n{pad}{{\n{tree(mid, hi, deep + 1)}{pad}}}\n'
    return f'''        half4 Read{k}(uint slot, float2 uv, float2 dx, float2 dy)
        {{
            half4 c = {none};
            UNITY_BRANCH if (slot < {n})
            {{
{tree(0, n, 2)}            }}
            return c;
        }}
'''
readers = ''.join(reader(k, n) for k, t, n, d, f in SLOTS)
text = f'''// Written by _Descent/tools/palette/make_shader.py: change it there.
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
{{
    Properties
    {{
        [NoScaleOffset] _Rows ("Numbers of the materials", 2D) = "black" {{}}
        [NoScaleOffset] _MacroTex ("Macro Noise (R lum, G hue)", 2D) = "gray" {{}}
        [NoScaleOffset] _GroundHeightTex ("Ground Height (R, metres)", 2D) = "black" {{}}
        _GroundRect ("Ground Rect (minX, minZ, sizeX, sizeZ)", Vector) = (-200,-260,460,460)
        _GrimeColor ("Grime Color", Color) = (0.32,0.29,0.24,1)
{props}
    }}
    SubShader
    {{
        Tags {{ "RenderType"="Opaque" }}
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
        {{
            float3 tile;    // xy = uv, z = row
            float3 worldPos;
            float3 worldNormal; INTERNAL_DATA
        }};

    #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
        // the first look of the surface compiler only asks what is written and read
        sampler2D _A00;
        void vert(inout appdata_full v, out Input o) {{ UNITY_INITIALIZE_OUTPUT(Input, o); o.tile = float3(v.texcoord.xy, abs(v.tangent.w) - 1.0); }}
        void surf(Input IN, inout SurfaceOutputStandard o)
        {{
            float4 c = tex2D(_A00, IN.tile.xy); float3 wn = WorldNormalVector(IN, float3(0, 0, 1));
            o.Albedo = c.rgb * wn * IN.worldPos * IN.tile.z; o.Normal = c.xyz; o.Metallic = c.r; o.Smoothness = c.a; o.Occlusion = c.g; o.Alpha = 1;
        }}
    #else
        Texture2D<float4> _Rows;
{decl}
        SamplerState sampler_A00, sampler_A03;

{readers}
        void vert(inout appdata_full v, out Input o)
        {{
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.tile = float3(v.texcoord.xy, abs(v.tangent.w) - 1.0);   // the table is not read here: at three million corners that took 0.5 ms
            v.tangent.w = v.tangent.w < 0 ? -1.0 : 1.0;
        }}

        void surf(Input IN, inout SurfaceOutputStandard o)
        {{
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
            {{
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
                {{
                    float wall = saturate(1.0 - abs(wn.y) * 1.5);
                    if (r3.w > 0.001)
                    {{
                        float2 guv = (wp.xz - _GroundRect.xy) / _GroundRect.zw;
                        float ground = tex2Dlod(_GroundHeightTex, float4(guv, 0, 0)).r;
                        float above = wp.y - ground;
                        half splash = 1.0 - smoothstep(0.0, r4.x, above + (m2.r - 0.5) * 0.35);
                        grime = splash * wall * r3.w;
                    }}
                    if (r4.y > 0.001)
                    {{
                        float2 kz = float2(0.9, 0.02);
                        half sAlongZ = saturate((tex2Dgrad(_MacroTex, wp.zy * kz, wx.zy * kz, wy.zy * kz).r - 0.55) * 3.0);
                        half sAlongX = saturate((tex2Dgrad(_MacroTex, wp.xy * kz + float2(0.37, 0.5), wx.xy * kz, wy.xy * kz).r - 0.55) * 3.0);
                        float2 n2 = wn.xz * wn.xz;
                        half streak = lerp(sAlongX, sAlongZ, n2.x / (n2.x + n2.y + 1e-4));
                        grime = max(grime, wall * r4.y * streak * 0.5);
                    }}
                    half3 lumc = dot(c, half3(0.299, 0.587, 0.114));
                    c = lerp(c, lerp(lumc, c, 0.6) * _GrimeColor.rgb * 1.6, grime);
                }}
            }}

            o.Albedo = c;
            o.Normal = n == 63 ? half3(0, 0, 1) : UnpackScaleNormal(ReadN(n, uv, dx, dy), r2.x);
            half2 ms = half2(r1.w, r2.y);
            UNITY_BRANCH
            if (m != 63) {{ half4 t = ReadM(m, uv, dx, dy); ms = half2(t.r, t.a * r2.y); }}
            o.Metallic = ms.x;
            o.Smoothness = ms.y * (1.0 - grime * 0.5);
            o.Occlusion = lerp(1.0, ReadO(q, uv, dx, dy).g, r2.z);
            o.Alpha = 1;
        }}
    #endif
        ENDCG
    }}
    FallBack "Standard"
}}
'''
open('Assets/Descent/Shaders/DescentPalette.shader', 'w', encoding='utf-8', newline='\n').write(text)
print(len(text), 'characters,', sum(s[2] for s in SLOTS), 'slots')
