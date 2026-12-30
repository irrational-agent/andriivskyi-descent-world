# Writes Assets/Descent/Shaders/DescentGoods.shader: a palette (make_shader.py) whose parts may also move in the wind, be cut out and
# glow. Readers of the pictures, macro variation, grime and the last lines of the surface are taken from make_shader.py as they stand
# there. The number of slots stands here and in DescentGoods.cs (Slots); 52 is the most the engine bears, fewer are quicker to bind.
#   python _Descent/tools/palette/make_goods.py [where to write]
import os, sys
src = open('_Descent/tools/palette/make_shader.py', encoding='utf-8').read(); P = {}
exec(src[:src.rindex("open('Assets/")], P)      # everything but the writing
SLOTS = [(k, t, {'A': 24, 'N': 12, 'M': 8, 'O': 2}[k], d, f) for k, t, n, d, f in P['SLOTS']]
P['SHARP'] = 0                                  # all goods have 8 steps of anisotropy: one filter
props = '\n'.join(f'        [NoScaleOffset] {f}_{k}{i:02d} ("{t} {i}", 2D) = "{d}" {{}}' for k, t, n, d, f in SLOTS for i in range(n))
decl = '\n'.join('        Texture2D ' + ', '.join(f'_{k}{i:02d}' for i in range(n)) + ';' for k, t, n, d, f in SLOTS)
readers = ''.join(P['reader'](k, n) for k, t, n, d, f in SLOTS).replace('sampler_A03', 'sampler_A00')
rest = P['text']; rest = rest[rest.index('            UNITY_BRANCH\n            if (slots & 0x800000)'):rest.index('        }\n    #endif')]
assert rest.count('{') == rest.count('}') and rest.endswith('o.Alpha = 1;\n')

text = '''// Written by _Descent/tools/palette/make_goods.py: change it there.
//
// Everything a stall, a tent or a table of goods is made of in one draw: fabric that moves (Descent/Cloth), wood and metal
// (Standard, Descent/StandardPlus) and cards with holes. As in Descent/Palette every corner knows the row of its material in _Rows:
// tangent.w = +-(1 + row). DescentGoods.cs builds materials and meshes on the copy of the scene that is played or goes into the
// world; nobody paints with this shader by hand.
//
// _ALPHATEST_ON is for things that have a part with holes: clip() costs the card its early depth writing, so the others do without.
// Both variants are always built (multi_compile): the materials are born during the build, no asset asks for one.
Shader "Descent/Goods"
{
    Properties
    {
        [NoScaleOffset] _Rows ("Numbers of the materials", 2D) = "black" {}
        [NoScaleOffset] _MacroTex ("Macro Noise (R lum, G hue)", 2D) = "gray" {}
        [NoScaleOffset] _GroundHeightTex ("Ground Height (R, metres)", 2D) = "black" {}
        _GroundRect ("Ground Rect (minX, minZ, sizeX, sizeZ)", Vector) = (-200,-260,460,460)
        _GrimeColor ("Grime Color", Color) = (0.32,0.29,0.24,1)
@PROPS@
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        // no dithercrossfade: Descent/Cloth has none, so all these things change their level at once (DescentSceneBuilder)
        #pragma surface surf Standard vertex:vert addshadow fullforwardshadows nodynlightmap nometa
        #pragma multi_compile_instancing
        #pragma multi_compile_local _ _ALPHATEST_ON
        #pragma skip_variants FOG_LINEAR FOG_EXP2
        #pragma only_renderers d3d11
        #pragma target 5.0
        #include "DescentCloth.cginc"

        sampler2D _MacroTex, _GroundHeightTex;
        float4 _GroundRect;
        fixed4 _GrimeColor;

        struct appdata_goods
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

        struct Input
        {
            float3 tile;    // xy = uv, z = row
            float3 worldPos;
            float3 worldNormal; INTERNAL_DATA
        };

    #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
        // the first look of the surface compiler only asks what is written and read
        sampler2D _A00;
        void vert(inout appdata_goods v, out Input o) { UNITY_INITIALIZE_OUTPUT(Input, o); o.tile = float3(v.texcoord.xy, abs(v.tangent.w) - 1.0); }
        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            float4 c = tex2D(_A00, IN.tile.xy); float3 wn = WorldNormalVector(IN, float3(0, 0, 1));
        #if defined(_ALPHATEST_ON)
            clip(c.a - IN.tile.z);  // the depth pass must be handed uv and row too
        #endif
            o.Albedo = c.rgb * wn * IN.worldPos * IN.tile.z; o.Normal = c.xyz; o.Metallic = c.r; o.Smoothness = c.a; o.Occlusion = c.g; o.Emission = c.rgb; o.Alpha = 1;
        }
    #else
        Texture2D<float4> _Rows;
@DECL@
        SamplerState sampler_A00;

@READERS@
        void vert(inout appdata_goods v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float row = abs(v.tangent.w) - 1.0;
            o.tile = float3(v.texcoord.xy, row);
            v.tangent.w = v.tangent.w < 0 ? -1.0 : 1.0;
            // Only corners with this mark move (DescentCloth.cginc), and only for them the table is read: a mesh without the channel gives
            // its first UV here, and a plank whose picture repeats would swing. Its row says 0.
            UNITY_BRANCH
            if (v.cloth1.y < -0.999)
            {
                float wind = _Rows.Load(int3(4, (int)(row + 0.5), 0)).z;
                UNITY_BRANCH
                if (wind > 0) DESCENT_CLOTH_VERTEX(v, wind)
            }
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
            int row = (int)(IN.tile.z + 0.5);
            float4 st = _Rows.Load(int3(0, row, 0));    // tile of the material
            float2 uv = IN.tile.xy * st.xy + st.zw, dx = ddx(IN.tile.xy) * st.xy, dy = ddy(IN.tile.xy) * st.xy;
            float4 r2 = _Rows.Load(int3(2, row, 0));    // normal scale, smoothness or its scale, occlusion strength, slots
            uint slots = (uint)r2.w;                    // a whole number up to 2^24; adding 0.5 would round the odd ones up
            uint a = slots & 63, n = (slots >> 6) & 63, m = (slots >> 12) & 63, q = (slots >> 18) & 31;
        #if defined(_ALPHATEST_ON)
            float edge = _Rows.Load(int3(4, row, 0)).w; // cut-off; -1 = no holes in this part
        #endif
        #if defined(UNITY_PASS_SHADOWCASTER)
          #if defined(_ALPHATEST_ON)
            UNITY_BRANCH
            if (edge > 0) clip(ReadA(a, uv, dx, dy).a - edge);
          #endif
        #else
            float3 wx = ddx(IN.worldPos), wy = ddy(IN.worldPos);
            float4 r1 = _Rows.Load(int3(1, row, 0));    // colour (linear), metallic
            half4 t0 = ReadA(a, uv, dx, dy);
          #if defined(_ALPHATEST_ON)
            clip(t0.a - edge);
          #endif
            half3 c = t0.rgb * r1.rgb;
            half grime = 0;

@REST@            o.Emission = _Rows.Load(int3(5, row, 0)).rgb;
        #endif
        }
    #endif
        ENDCG
    }
    FallBack "Standard"
}
'''.replace('@PROPS@', props).replace('@DECL@', decl).replace('@READERS@', readers).replace('@REST@', rest)
# next to itself while it is a draft, into the project once it lies in the project
here = os.path.dirname(os.path.abspath(__file__)); home = 'Assets/Descent/Shaders' if here == os.path.abspath('_Descent/tools/palette') else here
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(home, 'DescentGoods.shader')
open(out, 'w', encoding='utf-8', newline='\n').write(text)
print(len(text), 'characters,', sum(s[2] for s in SLOTS), 'slots,', out)
