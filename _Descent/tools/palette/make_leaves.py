# Writes Assets/Descent/Shaders/DescentLeaves.shader out of DescentTree.shader: the same leaves, but many materials in one
# (DescentLeaves.cs). Run it after every change of DescentTree.shader; it stops if a line it needs is not there.
#   python _Descent/tools/palette/make_leaves.py
import re
s = open('Assets/Descent/Shaders/DescentTree.shader', encoding='utf-8').read().replace('\r', '')
def rep(a, b, n=1):
    global s
    assert s.count(a) == n, (s.count(a), a)
    s = s.replace(a, b)
rep('Shader "Descent/Tree"', '''// Written by _Descent/tools/palette/make_leaves.py out of DescentTree.shader: change it there.
// The leaves of all trees and bushes in one material. A view of the hill changed the material some 200 times for them, and each
// change costs the processor about a microsecond. The pictures lie in an array, what differs between the materials in DescentLeafRows.cginc
// (DescentLeaves.cs writes it; constants, because reading them from a texture took 2 % of the frame), and tangent.w = +-(1 + row) says which row a corner belongs to. The strength of the wind is in the vertex colours already.
Shader "Descent/Leaves"''')
own = ['_Color', '_MainTex', '_BumpMap', '_Cutoff', '_Saturation', '_Gain', '_HueVariation', '_ClusterVariation', '_Wrap', '_Through', '_Scatter', '_OpenFloor']
for n in own:
    s, k = re.subn(r'\n        (\[Normal\] )?' + n + r' \("[^\n]*', '', s); assert k == 1, n
rep('    Properties\n    {\n', '''    Properties
    {
        [NoScaleOffset] _Leaves ("Albedo (RGB) Alpha (A)", 2DArray) = "white" {}
        [NoScaleOffset] _Normals ("Normals", 2DArray) = "bump" {}
''')
rep('        sampler2D _MainTex, _BumpMap;\n', '''    #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
        // the first look of the surface compiler only asks what is written and read
        sampler2D _MainTex, _BumpMap;
        #define precise
        #define ROW(i, row) tex2D(_MainTex, float2(i, row))
        #define LEAF(uv) tex2D(_MainTex, uv)
        #define LEAFS(uv) tex2D(_MainTex, uv)
        #define LEAFN(uv) tex2D(_BumpMap, uv)
        #define LEAFNG(uv, ddu, ddv) tex2D(_BumpMap, uv)
    #else
        #include "DescentLeafRows.cginc"
        Texture2DArray _Leaves, _Normals;
        SamplerState sampler_Leaves, sampler_Normals, descent_trilinear_repeat_sampler;
        #define ROW(i, row) LEAF_ROWS[(row) * 4 + (i)]
        #define LEAF(uv) _Leaves.Sample(sampler_Leaves, float3(uv, _Slice.x))
        // for the shadow of the sun: without the slanting filter, which took a fifth of the time of the shadow map and changes no shadow one could see
        #define LEAFS(uv) _Leaves.Sample(descent_trilinear_repeat_sampler, float3(uv, _Slice.x))
        #define LEAFN(uv) _Normals.Sample(sampler_Normals, float3(uv, _Slice.y))
        #define LEAFNG(uv, ddu, ddv) _Normals.SampleGrad(sampler_Normals, float3(uv, _Slice.y), ddu, ddv)
    #endif
''')
rep('        fixed4 _Color;\n', '''        // the numbers of the row, read at the start of surf; the rest of the shader does not know that they are no uniforms
        static half4 _Color, _Through;
        static half _Cutoff, _Saturation, _HueVariation, _ClusterVariation, _Wrap, _Scatter, _OpenFloor;
        static float2 _Slice;
        void ReadRow(float tile, bool all)
        {
            int row = (int)(tile + 0.5);
            float4 r = ROW(0, row); _Cutoff = r.x; _Slice = r.yz; _HueVariation = r.w;
            _Color = 1; _Through = 0; _Saturation = _ClusterVariation = _Wrap = _Scatter = _OpenFloor = 0;
            if (!all) return;
            r = ROW(1, row); _Color = half4(r.rgb, 1); _Saturation = r.w;   // colour times gain
            r = ROW(2, row); _Through = half4(r.rgb, 0); _Scatter = r.w;
            r = ROW(3, row); _ClusterVariation = r.x; _Wrap = r.y; _OpenFloor = r.z;
        }
''')
i = s.index('        half _Cutoff,'); j = s.index('\n', i); line = s[i:j]
names = [x.strip() for x in line.strip()[5:].rstrip(';').split(',')]; keep = [x for x in names if x not in own]; s = s[:i] + '        half ' + ', '.join(keep) + ';' + s[j:]
rep('        half4 _Through, _SkyTint;\n', '        half4 _SkyTint;\n')
rep('            float2 uv_MainTex;\n', '            float3 tile;    // xy = uv, z = row\n')
rep('            UNITY_INITIALIZE_OUTPUT(Input, o);\n', '            UNITY_INITIALIZE_OUTPUT(Input, o);\n            float w = abs(v.tangent.w); o.tile = float3(v.texcoord.xy, (w < 0.99 ? w * 127.0 : w) - 1.0); v.tangent.w = v.tangent.w < 0 ? -1.0 : 1.0;   // in the world file w is a byte (DescentPack): (1 + row) / 127\n')
rep('            bool wood = IN.bark.r > 0;\n', '''        #if defined(UNITY_PASS_SHADOWCASTER)
            ReadRow(IN.tile.z, false);
        #else
            ReadRow(IN.tile.z, true);
        #endif
            bool wood = IN.bark.r > 0;
''')
rep('tex2D(_MainTex, IN.uv_MainTex).a - _Cutoff', 'LEAFS(IN.tile.xy).a - _Cutoff'); rep('            fixed4 c = tex2D(_MainTex, IN.uv_MainTex) * _Color;\n', '            half4 c = LEAF(IN.tile.xy) * _Color;\n')
rep('tex2Dgrad(_BumpMap, IN.uv_MainTex, gx, gy)', 'LEAFNG(IN.tile.xy, gx, gy)'); rep('tex2D(_BumpMap, IN.uv_MainTex)', 'LEAFN(IN.tile.xy)'); s = s.replace('IN.uv_MainTex', 'IN.tile.xy')
rep('c.rgb *= _Gain * (1.0', 'c.rgb *= (1.0'); rep('#pragma target 3.5', '#pragma target 5.0\n        #pragma only_renderers d3d11')
rep('    FallBack "Legacy Shaders/Transparent/Cutout/VertexLit"', '    FallBack Off')

# --- the known depth (see DescentDepthFirst.shader). Two shaders for the colours: where the depth of the picture is laid only the leaf that is seen gets
# through the depth test, neither the hidden ones nor the air of the cards in front (Descent/Leaves); everywhere else the leaves are drawn as ever
# (Descent/LeavesFree). A crown near by has both materials. From the fourth level of detail on and for the cards of far trees the second drawing would
# cost the processor more than the card saves, and one material does both (Descent/LeavesWhole). Two passes of one shader would do if the card threw the points of the second away by a mark in
# the stencil buffer before shading them; it does not (RTX 3070 Ti, December 2026), it does by the depth.
# The camera's depth and the colours come from different programs and must agree to the last bit: that is what "precise" is for.
rep('float3 wpos = mul(unity_ObjectToWorld, v.vertex).xyz;', 'precise float3 wpos = mul(unity_ObjectToWorld, v.vertex).xyz;')
rep('            float3 offset = float3(swayDir.x', '            precise float3 offset = float3(swayDir.x')
rep('        void vert(inout appdata_full v, out Input o)\n', '''        float4 SamePlace(float4 v)
        {
            precise float4 w = mul(unity_ObjectToWorld, float4(v.xyz, 1.0));
            precise float4 p = mul(UNITY_MATRIX_VP, w);
            return p;
        }
        #undef UnityObjectToClipPos
        #define UnityObjectToClipPos(v) SamePlace(v)
        #if defined(UNITY_PASS_SHADOWCASTER) && (!defined(SHADOWS_CUBE) || defined(SHADOWS_CUBE_IN_DEPTH_TEX))
            #undef TRANSFER_SHADOW_CASTER_NORMALOFFSET
            #define TRANSFER_SHADOW_CASTER_NORMALOFFSET(o) if (any(unity_LightShadowBias)) { o.pos = UnityApplyLinearShadowBias(UnityClipSpaceShadowCasterPos(v.vertex, v.normal)); } else o.pos = SamePlace(v.vertex);
        #endif

        void vert(inout appdata_full v, out Input o)
''')
def write(name, s):
    code = s[s.index('CGPROGRAM'):]
    for n in ('_MainTex', '_BumpMap', '_Gain'): print(name, n, len(re.findall(n + r'\b', code)))
    open('Assets/Descent/Shaders/Descent' + name + '.shader', 'w', encoding='utf-8', newline='\n').write(s); print(len(s), 'characters; uniforms', ' '.join(keep))
every = s
rep('Shader "Descent/Leaves"', '// This one draws where the depth of the picture is not laid: near the visitor and the other players, in mirrors and photo cameras, with several samples per pixel.\nShader "Descent/LeavesFree"')
rep('"Queue"="AlphaTest"', '"Queue"="Background-875"'); rep(' addshadow fullforwardshadows', ' fullforwardshadows')
i = s.index('        #if defined(UNITY_PASS_SHADOWCASTER)\n            // the shadow of the sun'); j = s.index('        #endif\n', i) + len('        #endif\n'); s = s[:i] + s[j:]
i = s.index('        #if defined(UNITY_PASS_SHADOWCASTER)\n            // The camera'); j = s.index('        #else\n', i) + len('        #else\n'); k = s.index('        #endif\n        }\n        ENDCG'); s = s[:i] + s[j:k] + s[k + len('        #endif\n'):]
write('LeavesFree', s)
s = every
rep('Shader "Descent/Leaves"', '// This one draws the plants farther away, everywhere and with one material.\nShader "Descent/LeavesWhole"'); rep('"Queue"="AlphaTest"', '"Queue"="Background-890"')
write('LeavesWhole', s)
s = every
rep('Shader "Descent/Leaves"', '// This one draws where the depth of the picture is laid. The camera\'s depth and the shadows of the plants are its work too.\nShader "Descent/Leaves"')
rep('"Queue"="AlphaTest"', '"Queue"="Background-890"'); rep('        AlphaToMask On\n', '        ZWrite Off ZTest Equal\n'); rep('fullforwardshadows dithercrossfade keepalpha', 'fullforwardshadows dithercrossfade keepalpha')
cut = s[s.index('            half last = _GrazingCos * saturate(0.72 + 0.4 * leaf.x'):s.index('            clip(c.a - 0.01);\n') + len('            clip(c.a - 0.01);\n')]
rep(cut, '''        #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
            // for the surface compiler: it hands the place in the world on to the pass of the shadows only if the outline depends on it
''' + cut + '''        #else
            c.a = 1;   // the camera's depth has cut the leaves out already
        #endif
''')
write('Leaves', s)
