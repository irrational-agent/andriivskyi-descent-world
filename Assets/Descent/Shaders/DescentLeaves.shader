// Leaves of trees (Descent/Foliage stays for grass and flowers). Light of a crown:
//   sun on a leaf          with the realtime shadow; beyond it the share of sun rays that miss all leaves before this one,
//                          exp(-layers), from a map drawn once from the sun (DescentSunShafts, leaf_map.png);
//   sun through a leaf     where the sun and the eye are on different sides of the card: green and a little red pass,
//                          hardly any blue;
//   sun scattered inside   what leaves hand on to each other: at most some 5 % of the sun in green. Nothing of it in the
//                          shade of a house (before, 45 % of the sun came through any shade and trees seemed to glow);
//   sky from both sides    a leaf shows what falls on its face and what passes through from behind;
//                          times the share of the sky a leaf sees through its own crown (vertex colour A from above, B from
//                          below, computed at import by DescentCrownOpenness): this makes the dark holes between boughs;
//   a weak sheen           of the sun only. The Standard shader mirrored the sky in every leaf: a milky veil on the green.
// Vertex colour: R flutter (0 at the twig, 1 at the tip), G sway (0 ground, 1 top), B and A openness.
// Farther away trunks and twigs are part of the leaf mesh, so that a tree is one draw (DescentLean.Joined): their corners carry the
// square root of the mean colour of the bark in the second UV set, 0 for leaves. They get the light of Descent/Bark, without grain.
// Written by _Descent/tools/palette/make_leaves.py out of DescentTree.shader: change it there.
// The leaves of all trees and bushes in one material. A view of the hill changed the material some 200 times for them, and each
// change costs the processor about a microsecond. The pictures lie in an array, what differs between the materials in DescentLeafRows.cginc
// (DescentLeaves.cs writes it; constants, because reading them from a texture took 2 % of the frame), and tangent.w = +-(1 + row) says which row a corner belongs to. The strength of the wind is in the vertex colours already.
// This one draws where the depth of the picture is laid. The camera's depth and the shadows of the plants are its work too.
Shader "Descent/Leaves"
{
    Properties
    {
        [NoScaleOffset] _Leaves ("Albedo (RGB) Alpha (A)", 2DArray) = "white" {}
        [NoScaleOffset] _Normals ("Normals", 2DArray) = "bump" {}
        _LeafTurn ("Sun By The Turn Of The Card (1) Or Of The Crown (0)", Range(0,1)) = 0.8
        _LeafSpread ("Leaves Of A Spray Turned Each Its Own Way", Range(0,3)) = 2.2
        _Against ("More Of It Seen Against The Sun", Range(0,4)) = 1.6
        _Flecks ("Sun Flecks Inside The Crown", Range(0,1)) = 0.7
        _FleckReach ("Flecks: How Deep (small = deep)", Range(0.1,1)) = 0.3
        _SkyTint ("Sky Light Among Leaves: colour (the frames show warm shade)", Vector) = (1.2,1,0.9,0)
        _OpenPower ("Darkness Of The Holes", Range(0.3,3)) = 0.55
        _Sheen ("Sheen", Range(0,1)) = 0.2
        _SkySheen ("Sky On The Wax Of The Leaves", Range(0,0.06)) = 0.014
        _FarOpen ("Far Card: Openness (0 = not a far card)", Range(0,1)) = 0
        _FarSun ("Far Card: Share Of The Sun", Range(0,1)) = 0.6
        _Wind ("Wind Strength", Range(0,1)) = 0.3
        _WindSpeed ("Wind Speed", Range(0,5)) = 1.2
        _GrazingFade ("Fade Cards Seen Edge-On", Range(0,1)) = 1
        _GrazingCos ("Edge-On Fade: The Last Leaves Go At This Cosine", Range(0.05,0.8)) = 0.5
        [NoScaleOffset] _LeafMap ("From the sun: first leaf, last leaf, layers / 32, first solid", 2D) = "black" {}
        _SunDir ("Towards the sun", Vector) = (0,1,0,0)
        _MapCentre ("Map: centre, 1 = map is set", Vector) = (0,0,0,0)
        _MapRight ("Map: right, width", Vector) = (1,0,0,1)
        _MapUp ("Map: up, height", Vector) = (0,0,1,1)
        _MapRange ("Map: way to the centre, nearest, farthest", Vector) = (0,0,1,0)
        [NoScaleOffset] _ShadeVol ("Light in the shade of neighbours: R mean / 0.75, GBA direction", 3D) = "white" {}
        _VolMin ("Volume: corner, 1 = volume is set", Vector) = (0,0,0,0)
        _VolSize ("Volume: size, brightness of the open sky", Vector) = (1,1,1,0.873)
        _Neighbours ("Shade Of Neighbours (1 = as computed)", Range(0,1)) = 0.65
    }
    SubShader
    {
        Tags { "Queue"="Background-890" "RenderType"="TransparentCutout" "IgnoreProjector"="True" }
        LOD 300
        Cull Off
        ZWrite Off ZTest Equal

        CGPROGRAM
        #pragma surface surf Leaf vertex:vert addshadow fullforwardshadows dithercrossfade keepalpha
        #pragma multi_compile_instancing
        #pragma target 5.0
        #pragma only_renderers d3d11
        #include "UnityPBSLighting.cginc"
        #include "DescentShadeVolume.cginc"

    #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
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
        sampler2D_float _LeafMap;
        // the numbers of the row, read at the start of surf; the rest of the shader does not know that they are no uniforms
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
        half _LeafTurn, _LeafSpread, _Against, _Flecks, _FleckReach, _OpenPower, _Sheen, _SkySheen, _FarOpen, _FarSun, _Wind, _WindSpeed, _GrazingFade, _GrazingCos;
        half4 _SkyTint;
        float4 _SunDir, _MapCentre, _MapRight, _MapUp, _MapRange;

        struct Input
        {
            float3 tile;    // xy = uv, z = row
            float3 worldPos;
            float3 worldNormal; INTERNAL_DATA
            float4 shade;   // hue seed of the tree, brightness of the cluster, openness to above and to below
            float4 vol;     // light in the shade here: mean (< 0 outside the volume), direction
            half3 bark;     // colour of wood, 0 = a leaf
            float3 sun;     // share of sun rays that miss the leaves before this one, 0 = in the shade of a house, 1 = no realtime shadows here
        };

        struct LeafOutput
        {
            fixed3 Albedo;
            float3 Normal;
            half3 Emission;
            half Alpha;
            half2 Open;
            half3 Sun;
            half4 Vol;
            half Cluster;   // random number of the leaves here, clusters of 0.6 m
            half Bark;      // 1 = wood
            half3 Wax;      // sky light on the face, for the weak grey sheen of leaves in the shade
            float3 Card;    // the way the leaf itself faces, no matter which side: the card turned by the normal map
        };

        float hash13(float3 p)
        {
            p = frac(p * 0.1031);
            p += dot(p, p.zyx + 31.32);
            return frac((p.x + p.y) * p.z);
        }

        // Neither the sun nor the trees move (a crown sways a few centimetres).
        float2 SunAt(float3 p)
        {
            float3 q = p - _MapCentre.xyz;
            float2 uv = float2(dot(q, _MapRight.xyz) / _MapRight.w, dot(q, _MapUp.xyz) / _MapUp.w) + 0.5;
            if (_MapCentre.w < 0.5 || any(uv < 0.002) || any(uv > 0.998)) return 1;
            float way = _MapRange.x - dot(q, _SunDir.xyz), range = _MapRange.z - _MapRange.y;
            float2 m = 1.0 / float2(_MapRight.w, _MapUp.w), sum = 0;
            const float2 o[5] = { float2(0,0), float2(0.36,0.14), float2(-0.14,0.36), float2(-0.36,-0.14), float2(0.14,-0.36) };
            for (int i = 0; i < 5; i++)
            {
                float4 s = tex2Dlod(_LeafMap, float4(uv + o[i] * m, 0, 0));
                float3 d = _MapRange.y + range * s.rga;   // first leaf, last leaf, first solid
                sum += float2(exp(-32.0 * s.b * saturate((way - 0.1 - d.x) / max(d.y - d.x, 0.4))), way - 0.5 < d.z ? 1.0 : 0.0);
            }
            return sum * 0.2;
        }

        float4 SamePlace(float4 v)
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
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float w = abs(v.tangent.w); o.tile = float3(v.texcoord.xy, (w < 0.99 ? w * 127.0 : w) - 1.0); v.tangent.w = v.tangent.w < 0 ? -1.0 : 1.0;   // in the world file w is a byte (DescentPack): (1 + row) / 127
            precise float3 wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
            float3 opos = float3(unity_ObjectToWorld[0].w, unity_ObjectToWorld[1].w, unity_ObjectToWorld[2].w);
            o.bark = v.texcoord1.z > 0 ? v.texcoord1.xyz * v.texcoord1.xyz : 0;   // a mesh without a second UV set gets the first one here: its z is 0
        #if !defined(UNITY_PASS_SHADOWCASTER)
            o.shade = float4(frac(sin(dot(opos.xz, float2(12.9898, 78.233))) * 43758.5453), hash13(floor(wpos * 1.6)), v.color.a, v.color.b);   // clusters of 0.6 m
            o.sun.xy = SunAt(wpos);
            if (_FarOpen > 0) { o.shade.zw = _FarOpen; o.sun.x = _FarSun; }
            if (o.bark.r > 0) o.sun.xy = 1;
            o.vol = ShadeAt(o.bark.r > 0 ? wpos + UnityObjectToWorldNormal(v.normal) * 0.4 : wpos);
            float z = dot(_WorldSpaceCameraPos - wpos, UNITY_MATRIX_V[2].xyz);
            o.sun.z = UnityComputeShadowFade(UnityComputeShadowFadeDistance(wpos, z));
        #endif
            float t = _Time.y * _WindSpeed;
            float flutter = v.color.r, sway = v.color.g;
            float phase = dot(opos.xz, float2(0.37, 0.21));
            float2 swayDir = float2(sin(t * 0.6 + phase), cos(t * 0.47 + phase * 1.3));
            precise float3 offset = float3(swayDir.x, 0, swayDir.y) * sway * sway * 0.06;
            offset += sin(t * 3.7 + dot(wpos, float3(1.7, 2.3, 1.1))) * v.normal * flutter * 0.025;
            wpos += offset * _Wind * 3.0;
            v.vertex.xyz = mul(unity_WorldToObject, float4(wpos, 1)).xyz;
        }

        inline void LightingLeaf_GI(inout LeafOutput s, UnityGIInput data, inout UnityGI gi)
        {
            gi = UnityGlobalIllumination(data, 1.0, s.Normal);
            half2 open = lerp(s.Open.yx, s.Open.xy, saturate(s.Normal.y * 0.5 + 0.5));   // on the face, behind the leaf
            open = lerp(_OpenFloor, 1.0, pow(saturate(open), _OpenPower));
            half3 back = max(0, ShadeSH9(half4(-s.Normal, 1.0)));
            gi.indirect.diffuse *= Neighbours(gi.indirect.diffuse, s.Vol, s.Normal);
            back *= Neighbours(back, s.Vol, -s.Normal);
            s.Wax = gi.indirect.diffuse * open.x;
            half3 onWood = gi.indirect.diffuse * open.x;
            gi.indirect.diffuse = _SkyTint.rgb * (gi.indirect.diffuse * pow(open.x, half3(0.95, 0.865, 0.98))   // from leaf to leaf light turns green
                                + back * _Through.rgb * pow(open.y, half3(0.95, 0.865, 0.98)));
            if (s.Bark > 0.5) { gi.indirect.diffuse = onWood; s.Wax = 0; }
        #if !defined(UNITY_PASS_FORWARDADD)
            half miss = max(s.Sun.x, 0.0001);
            gi.indirect.diffuse += data.light.color * (pow(miss, half3(0.95, 0.865, 0.96)) - miss) * (_Scatter * s.Sun.y);
            gi.light.color *= lerp(1.0, miss * s.Sun.y, _FarOpen > 0 ? 1.0 : s.Sun.z);
            // The cards are denser than real boughs and the shadow map closes the small gaps, so no ray came into a crown. A few
            // clusters are lit after all, fewer the deeper; at the sunny side the shadow map does it well.
            // 0.6: the sun is a disc, behind a small gap only a part of it shows.
            half fleck = 0.6 * s.Sun.y * smoothstep(0.0, 0.12, s.Cluster - 1.0 + _Flecks * pow(miss, _FleckReach) * (1.0 - miss));
            if (_FarOpen <= 0) gi.light.color = max(gi.light.color, data.light.color * fleck);
        #endif
        }

        inline half4 LightingLeaf(LeafOutput s, half3 viewDir, UnityGI gi)
        {
            half3 n = normalize(s.Normal), h = normalize(gi.light.dir + viewDir);
            half lit = saturate((dot(n, gi.light.dir) + _Wrap) / (1.0 + _Wrap));
            half cl = dot(s.Card, gi.light.dir), side = saturate(0.5 + 6.0 * cl * dot(s.Card, viewDir));
            if (_FarOpen > 0) side = 1; else lit = lerp(lit, 0.3 + 0.7 * abs(cl), _LeafTurn);
            half sheen = _Sheen;
            if (s.Bark > 0.5) { lit = saturate(dot(n, gi.light.dir)); side = 1; sheen = 0; }
            half3 through = _Through.rgb * (1.0 + _Against * pow(saturate(dot(viewDir, -gi.light.dir)), 4.0));
            half4 c;
            c.rgb = s.Albedo * (gi.light.color * lit * lerp(through, 1.0, side) + gi.indirect.diffuse);
            c.rgb += gi.light.color * (sheen * 0.4 * pow(saturate(dot(s.Card, h)), 20.0) * lit * side);
            c.rgb += s.Wax * _SkySheen;
            c.a = s.Alpha;
            return c;
        }

        void surf(Input IN, inout LeafOutput o)
        {
        #if defined(UNITY_PASS_SHADOWCASTER)
            ReadRow(IN.tile.z, false);
        #else
            ReadRow(IN.tile.z, true);
        #endif
            bool wood = IN.bark.r > 0;
        #if defined(UNITY_PASS_SHADOWCASTER)
            // the shadow of the sun needs the outline of the leaves only
            [branch] if (any(unity_LightShadowBias)) { clip(wood ? 1.0 : LEAFS(IN.tile.xy).a - _Cutoff); return; }
        #endif
            half4 c = LEAF(IN.tile.xy) * _Color;
        #if defined(UNITY_PASS_SHADOWCASTER)
            // The camera's depth: leaves lie many deep, so nothing is read for a pixel that is air or wood anyway, nor for a card
            // that is not near edge-on (1/24 above the last cosine the fade below is 1 whatever the normal map says). Same pixels as below.
            float2 gx = ddx(IN.tile.xy), gy = ddy(IN.tile.xy);
            float3 side = cross(ddy(IN.worldPos), ddx(IN.worldPos)), eye = _WorldSpaceCameraPos - IN.worldPos;
            float face = abs(dot(side, eye)), full = _GrazingCos + 0.042; full = full * full * dot(side, side) * dot(eye, eye);
            [branch] if (!wood)
            {
                clip(c.a - _Cutoff);
                [branch] if (c.a >= _Cutoff && face * face < full)
                {
                    float3 l = UnpackNormal(LEAFNG(IN.tile.xy, gx, gy));
                    half lastOne = _GrazingCos * saturate(0.72 + 0.4 * l.x + 0.3 * l.y);
                    clip(c.a * lerp(1.0, saturate((face / sqrt(dot(side, side) * dot(eye, eye)) - lastOne) * 12.0 + 0.5), _GrazingFade) - _Cutoff);
                }
            }
        #else
            // A card seen nearly edge-on shows its leaves squeezed into streaks. Its leaves go one by one (the normal map holds a
            // tilt for each), so a folded card is not cut along the fold. The camera's depth drops them too (else the sun shafts
            // see a dark blade); the shadow of the sun keeps them.
            float3 leaf = UnpackNormal(LEAFN(IN.tile.xy));
            float3 gn = normalize(cross(ddy(IN.worldPos), ddx(IN.worldPos)));
            float3 vd = normalize(_WorldSpaceCameraPos - IN.worldPos);
        #if defined(SHADER_TARGET_SURFACE_ANALYSIS)
            // for the surface compiler: it hands the place in the world on to the pass of the shadows only if the outline depends on it
            half last = _GrazingCos * saturate(0.72 + 0.4 * leaf.x + 0.3 * leaf.y);
            half edgeOn = lerp(1.0, saturate((abs(dot(gn, vd)) - last) * 12.0 + 0.5), _GrazingFade);
            c.a *= edgeOn;
            c.a = saturate((c.a - _Cutoff) / max(fwidth(c.a), 0.0001) + 0.5);   // 1-2 px soft edge with MSAA
            if (wood) c.a = 1;
            clip(c.a - 0.01);
        #else
            c.a = 1;   // the camera's depth has cut the leaves out already
        #endif
            float h = (IN.shade.x - 0.5) * 2.0 * _HueVariation;
            c.rgb *= float3(1.0 + h * 0.6, 1.0 + h * 0.2, 1.0 - h * 0.8);
            c.rgb *= (1.0 + (IN.shade.y - 0.5) * 2.0 * _ClusterVariation);
            c.rgb = max(0.0, lerp(dot(c.rgb, float3(0.2126, 0.7152, 0.0722)).xxx, c.rgb, _Saturation));
            if (wood) { c.rgb = IN.bark; leaf = float3(0, 0, 1); }
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            o.Normal = leaf;   // points out of the crown on both faces of a card
            o.Open = IN.shade.zw;
            o.Sun = IN.sun;
            o.Vol = IN.vol;
            o.Bark = wood ? 1 : 0;
            o.Cluster = IN.shade.y;
            // the normal map holds a tilt for each leaf of the spray; without it a card in the sun is one pale patch
            o.Card = normalize(gn + _LeafSpread * (WorldNormalVector(IN, o.Normal) - WorldNormalVector(IN, float3(0, 0, 1))));
        #endif
        }
        ENDCG
    }
    FallBack Off
}
