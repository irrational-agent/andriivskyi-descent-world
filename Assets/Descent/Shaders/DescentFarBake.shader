// Editor only (DescentFar). 0: depth; 1: marks the triangles that show; 2: light of the matt surfaces, drawn in the layout of the
// picture; 3: smaller by half, empty texels do not count; 4: the edge of every piece grows by one texel.
Shader "Hidden/Descent/FarBake"
{
    Properties
    {
        _BumpMap ("Normal", 2D) = "bump" {}
        _OcclusionMap ("Occlusion", 2D) = "white" {}
        _MetallicGlossMap ("MS", 2D) = "white" {}
        _EmissionMap ("Emission", 2D) = "white" {}
        _FarTex ("Holes", 2D) = "white" {}
        _FarCull ("Cull", Float) = 2
    }
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "UnityStandardUtils.cginc"
    ENDCG
    SubShader
    {
        Pass
        {
            Cull Back ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            half4 frag() : SV_Target { return 0; }
            ENDCG
        }
        Pass
        {
            Cull Back ZWrite Off ZTest LEqual Offset -1, -1
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            RWStructuredBuffer<uint> _Seen : register(u1);
            uint _Bit;
            float4 vert(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            [earlydepthstencil] half4 frag(float4 p : SV_POSITION, uint id : SV_PrimitiveID) : SV_Target { InterlockedOr(_Seen[id], _Bit); return 0; }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            sampler2D _BumpMap, _OcclusionMap, _MetallicGlossMap, _EmissionMap, _LmColor, _LmDir;
            Texture2D _FarAlbedo; Texture2D _SunDepth; SamplerComparisonState sampler_LinearClampCompare; SamplerState sampler_PointClamp;
            float4 _FarST, _FarEmission; uniform float4 _SunColor, _SunDir, _SunC, _SunR, _SunU, _SunF;   // centre + half width, right + texels, up, forward + depth range
            float _FarBump, _FarOcc, _FarMetal, _FarHasMS, _FarLm, _FarMeta, _FarRough, _FarSmooth, _FarGold, _FarPaint;

            struct appdata { float4 v : POSITION; float3 n : NORMAL; float4 t : TANGENT; float2 uv : TEXCOORD0; float2 at : TEXCOORD1; float2 lm : TEXCOORD2; float4 ar : TEXCOORD3; float4 ag : TEXCOORD4; float4 ab : TEXCOORD5; float3 l2 : TEXCOORD6; };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 lm : TEXCOORD1; float3 w : TEXCOORD2; float3 n : TEXCOORD3; float4 t : TEXCOORD4; float4 ar : TEXCOORD5; float4 ag : TEXCOORD6; float4 ab : TEXCOORD7; float3 l2 : TEXCOORD8; };
            struct Out { float4 light : SV_Target0; float4 more : SV_Target1; float4 gloss : SV_Target2; };

            v2f vert(appdata i)
            {
                v2f o; o.pos = mul(UNITY_MATRIX_VP, float4(i.at, 0, 1)); o.uv = i.uv * _FarST.xy + _FarST.zw; o.lm = i.lm; o.w = i.v.xyz; o.n = i.n; o.t = i.t; o.ar = i.ar; o.ag = i.ag; o.ab = i.ab; o.l2 = i.l2; return o;
            }

            float Sun(float3 w, float3 n)
            {
                float slope = 1.0 - saturate(dot(n, _SunDir.xyz));
                float3 q = w + n * (0.03 + 0.05 * slope) - _SunC.xyz; float2 uv = float2(dot(q, _SunR.xyz), dot(q, _SunU.xyz)) / (2.0 * _SunC.w) + 0.5;
                float z = 1.0 - (dot(q, _SunF.xyz) / _SunF.w + 0.5) + 0.05 / _SunF.w, s = 0;   // reversed depth
                [loop] for (int y = -2; y <= 2; y++) [loop] for (int x = -2; x <= 2; x++) s += _SunDepth.SampleCmpLevelZero(sampler_LinearClampCompare, uv + float2(x, y) * 1.3 / _SunR.w, z);
                return s / 25.0;
            }

            Out frag(v2f i)
            {
                Out o; float3 n0 = normalize(i.n), t = normalize(i.t.xyz), b = cross(n0, t) * i.t.w; float3 m = UnpackScaleNormal(tex2D(_BumpMap, i.uv), _FarBump);
                float3 n = normalize(t * m.x + b * m.y + n0 * m.z);
                float3 base = _FarAlbedo.Load(int3(i.pos.xy, 0)).rgb; if (_FarMeta > 0.5) base = max(0, base - unity_ColorSpaceDielectricSpec.r * _FarRough * 0.5) / unity_ColorSpaceDielectricSpec.a;
                float4 ms = _FarHasMS > 0.5 ? tex2D(_MetallicGlossMap, i.uv) * float4(1, 1, 1, _FarSmooth) : float4(_FarMetal, 0, 0, _FarSmooth); float metal = ms.r, occ = lerp(1.0, tex2D(_OcclusionMap, i.uv).g, _FarOcc);
                float3 around;
                if (_FarLm > 0.5) { float4 d = tex2D(_LmDir, i.lm); around = tex2D(_LmColor, i.lm).rgb * (dot(n, d.xyz - 0.5) + 0.5) / max(1e-4, d.w); }
                else { float4 h = float4(n, 1); around = max(0, float3(dot(i.ar, h), dot(i.ag, h), dot(i.ab, h)) + i.l2); }
                float sun = dot(n0, _SunDir.xyz) > 0 ? Sun(i.w, n0) : 0;
                // metal flakes in car paint: they mirror the sun to one side only, so a silver car in the sun is far from white
                float3 light = around * occ + _SunColor.rgb * saturate(dot(n, _SunDir.xyz)) * sun * lerp(1.0, 0.15, _FarPaint);
                float3 diff = base * light * (OneMinusReflectivityFromMetallic(metal)) + tex2D(_EmissionMap, i.uv).rgb * _FarEmission.rgb;
                // alpha of the light: 0 = empty, 1 to 2 = share of the sun, less where the relief turns away. Gold: the picture gets its colour.
                o.light = float4(diff, 1.0 + sun * saturate(dot(n, _SunDir.xyz) / max(0.05, dot(n0, _SunDir.xyz)))); o.more = float4(base, _FarGold); o.gloss = float4(ms.a, metal, dot(base, float3(0.22, 0.71, 0.07)), 1);
                return o;
            }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            Texture2D _MainTex, _FarMore; float _Range;
            struct Out { float4 a : SV_Target0; float4 b : SV_Target1; };
            Out frag(v2f_img i)
            {
                Out o; int2 p = int2(i.pos.xy) * 2; float4 a = 0, b = 0; float k = 0;
                for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++) { float4 l = _MainTex.Load(int3(p + int2(x, y), 0)), m = _FarMore.Load(int3(p + int2(x, y), 0)); if (l.a < 0.5) continue; a += float4(m.a > 0.5 ? saturate(m.rgb) : saturate(l.rgb / _Range), l.a - 1.0); b += float4(l.a - 1.0, 1, max(l.r, max(l.g, l.b)), 0); k += 1; }
                o.a = k > 0 ? a / k : 0; o.b = k > 0 ? b / k : 0; return o;
            }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            Texture2D _MainTex, _FarMore;
            struct Out { float4 a : SV_Target0; float4 b : SV_Target1; };
            Out frag(v2f_img i)
            {
                Out o; int2 p = int2(i.pos.xy); o.a = _MainTex.Load(int3(p, 0)); o.b = _FarMore.Load(int3(p, 0)); if (o.b.g > 0.5) return o;
                float4 a = 0, b = 0; float k = 0;
                for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { float4 q = _FarMore.Load(int3(p + int2(x, y), 0)); if (q.g < 0.5) continue; a += _MainTex.Load(int3(p + int2(x, y), 0)); b += q; k += 1; }
                if (k > 0) { o.a = a / k; o.b = b / k; o.b.g = 1; } return o;
            }
            ENDCG
        }
        Pass   // shadow of the sun; the leaves' own pass draws nothing outside a camera (alpha to mask)
        {
            Cull [_FarCull] ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            sampler2D _FarTex; float4 _FarST; float _FarCut, _FarAlpha;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(float4 v : POSITION, float2 uv : TEXCOORD0) { v2f o; o.pos = mul(UNITY_MATRIX_VP, mul(unity_ObjectToWorld, float4(v.xyz, 1))); o.uv = uv * _FarST.xy + _FarST.zw; return o; }
            void frag(v2f i) { if (_FarCut > 0) clip(tex2D(_FarTex, i.uv).a * _FarAlpha - _FarCut); }
            ENDCG
        }
    }
}
