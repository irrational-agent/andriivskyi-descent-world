// The sleeping cat: a skin with the coat painted on it, and thousands of small cards with tufts of hair that lie on it like a real coat.
// A tuft takes its colour from the coat at its root and its light from the skin under it, so it melts into the coat; at the outline single
// pale hair ends stand against the background. The cards throw no shadow and are missing in the depth texture: both show the skin alone.
// With MSAA the hair is cut by alpha to coverage, without MSAA (Low) by a plain cut at one half; the tufts grow denser with distance, so
// they do not dissolve (whiskers do). The cat breathes, now and then the tip of the tail moves and an ear twitches: vertex shader only.
// Mesh: POSITION; NORMAL of the skin at the root; uv0 = u, v of the coat, tone of the tuft (-1 = skin), light left in the folds;
// uv1 = u, v of the tuft (skin: bareness, 0), kind (1 = whisker), breath; uv2 = way of the hair, tail tip; uv3.x = ear.
// Texture: v 0 .. 0.87 the coat, above it 32 tufts side by side, roots below: RGB tone (linear 0.5 = as the coat), A hair.
Shader "Descent/Fur"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Coat and tufts (RGB), hair (A)", 2D) = "white" {}
        _Gain ("Brightness", Range(0.5,1.5)) = 1
        _Deep ("Dark Between The Hairs", Range(0,0.8)) = 0.3
        _Ticks ("Contrast Of Single Hairs", Range(0,2)) = 0.75
        _Sheen ("Shine Along The Hair", Range(0,0.4)) = 0.1
        _Halo ("Sun Through The Hair At The Outline", Range(0,2)) = 0.8
        _Cover ("Denser With Distance", Range(0,1)) = 0.3
        _Breath ("Breath (m)", Range(0,0.01)) = 0.0032
        _Quiet ("Seconds Between Twitches", Range(4,40)) = 13
    }

    CGINCLUDE
    #include "UnityCG.cginc"
    half _Breath, _Quiet;

    struct appdata
    {
        float4 vertex : POSITION; float3 normal : NORMAL;
        float4 uv0 : TEXCOORD0; float4 uv1 : TEXCOORD1; float4 uv2 : TEXCOORD2; float4 uv3 : TEXCOORD3;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    float3 Alive(appdata v)
    {
        float3 p = v.vertex.xyz, n = v.normal; float t = _Time.y;
        // a quick breath in, a slower one out, a short rest: 22 a minute
        float b = frac(t / 2.7); b = b < 0.4 ? smoothstep(0, 0.4, b) : 1 - smoothstep(0.4, 0.92, b);
        p += (n * float3(1, 0.7, 1) + float3(0, 0.35, 0)) * (_Breath * v.uv1.w * b);
        // tail tip and ear: every _Quiet seconds or so, not together
        float k = t / _Quiet, w = floor(k), r = frac(sin(w * 12.9898) * 43758.5453), s = (k - w) * _Quiet - r * (_Quiet - 4);
        float curl = (s > 0 && s < 3.4) ? sin(s * 3.7) * sin(s / 3.4 * 3.14159) : 0, tail = v.uv2.w;
        p += float3(0.002, 0.004, -0.012) * (curl * tail * tail);
        float e = s - 1.1 - r, twitch = (e > 0 && e < 0.5) ? abs(sin(e * 12.566)) * (1 - e) : 0;
        p += float3(-0.004, -0.003, 0.003) * (twitch * v.uv3.x);
        return p;
    }
    ENDCG

    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "DisableBatching"="True" "IgnoreProjector"="True" }
        LOD 300

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            AlphaToMask On

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma multi_compile_fwdbase nolightmap nodynlightmap nodirlightmap novertexlight
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "Lighting.cginc"
            #include "AutoLight.cginc"

            sampler2D _MainTex; float4 _MainTex_TexelSize;
            half _Gain, _Deep, _Ticks, _Sheen, _Halo, _Cover;

            struct v2f
            {
                UNITY_POSITION(pos);
                float4 uv : TEXCOORD0;       // coat, tuft
                half4 own : TEXCOORD1;       // tone (-1 = skin), kind, light left in the folds, across the tuft
                half3 normal : TEXCOORD2;
                half3 grain : TEXCOORD3;
                float3 wpos : TEXCOORD4;
                UNITY_SHADOW_COORDS(5)
                UNITY_FOG_COORDS(6)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                v.vertex.xyz = Alive(v);
                o.pos = UnityObjectToClipPos(v.vertex); o.wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.uv = float4(v.uv0.xy, v.uv1.xy); o.own = half4(v.uv0.z, v.uv1.z, v.uv0.w, frac(v.uv1.x * 32) * 2 - 1);
                o.normal = UnityObjectToWorldNormal(v.normal); o.grain = UnityObjectToWorldDir(v.uv2.xyz);
                // hair ends lie outside the skin on the screen, and only the skin is in the depth texture: there the screen-space shadow is that of the background
                // (a dark rim in front of a shaded wall). So the shadow is looked up a few millimetres further in.
                float4 pos = o.pos; o.pos = UnityObjectToClipPos(v.vertex.xyz - v.normal * (v.uv0.z > 0 ? 0.006 : 0.003));
                UNITY_TRANSFER_SHADOW(o, float2(0, 0));
                o.pos = pos;
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                fixed4 tuft = tex2D(_MainTex, i.uv.zw);
                // a pixel whose middle lies outside a tiny triangle gets values from beyond its corners (MSAA): white and black points without these limits
                i.own = half4(clamp(i.own.x, -1, 2), i.own.y, saturate(i.own.z), clamp(i.own.w, -1, 1));
                bool hair = i.own.x > 0; half bare = saturate(i.uv.z), high = saturate((i.uv.w - 0.8701) / 0.1299);

                // coverage: mips thin the hair out, so it is made denser by the mip level; the edge is no softer than a pixel
                float2 d = i.uv.zw * _MainTex_TexelSize.zw, dx = ddx(d), dy = ddy(d); half mip = max(0, 0.5 * log2(max(dot(dx, dx), dot(dy, dy)) + 1e-6));
                // a tuft takes the mean colour of some millimetres of the coat, not one painted hair or one block of the compressed texture: else every tuft is a chip of its own colour
                fixed3 coat;
                if (hair)
                {
                    float2 e = 5 * _MainTex_TexelSize.xy; half lod = max(2.4, mip - 2);
                    coat = (tex2Dlod(_MainTex, float4(i.uv.xy + e * float2(1, 0.4), 0, lod)).rgb + tex2Dlod(_MainTex, float4(i.uv.xy + e * float2(-0.4, 1), 0, lod)).rgb
                          + tex2Dlod(_MainTex, float4(i.uv.xy - e * float2(1, 0.4), 0, lod)).rgb + tex2Dlod(_MainTex, float4(i.uv.xy - e * float2(-0.4, 1), 0, lod)).rgb) * 0.25;
                }
                else coat = tex2D(_MainTex, i.uv.xy).rgb;
                half a = tuft.a * (1 + mip * _Cover); a = hair ? (i.own.y > 0.5 ? saturate(tuft.a * 3) * saturate((8 - mip) * 0.5) : saturate((a - 0.5) / clamp(fwidth(a), 0.3, 0.8) + 0.5)) : 1;
                // a card seen from its edge would be a hard straight line: it goes before that
                half3 view = normalize(_WorldSpaceCameraPos - i.wpos), flat_ = normalize(cross(ddx(i.wpos), ddy(i.wpos)));
                if (hair && i.own.y < 0.5) a *= smoothstep(0.03, 0.25, abs(dot(flat_, view)));
                #if defined(SHADER_API_D3D11)
                if (GetRenderTargetSampleCount() < 2) { clip(a - 0.5); a = 1; }
                #endif
                clip(a - 0.05);

                half tone = lerp(1, tuft.g * 2 * i.own.x, _Ticks);
                half3 c = hair ? coat * tone : coat * (1 - _Deep * (1 - bare));
                if (i.own.y > 0.5) c = half3(0.55, 0.53, 0.50);
                c *= _Gain;

                half3 l = _WorldSpaceLightPos0.xyz, g = normalize(i.grain), n = normalize(i.normal);
                if (hair) n = normalize(n + normalize(cross(n, g)) * (i.own.w * 0.18));
                UNITY_LIGHT_ATTENUATION(atten, i, i.wpos);
                half nl = dot(n, l), nv = saturate(dot(n, view)), open = i.own.z;
                half soft = saturate((nl + 0.25) / 1.25);
                half th = dot(g, normalize(l + view)), shine = pow(saturate(1 - th * th), 20) * saturate(nl * 2) * _Sheen * (hair ? 0.4 + 0.6 * high : 0.3) * (1 - bare);
                half rim = hair ? pow(1 - nv, 3) * saturate(0.35 - dot(view, l)) * _Halo * high : 0;
                half3 sun = _LightColor0.rgb * atten;
                half3 lit = c * (sun * (soft * (0.45 + 0.55 * open) + rim) + max(0, ShadeSH9(half4(n, 1))) * open) + sun * shine * (0.3 + 0.7 * c);
                UNITY_APPLY_FOG(i.fogCoord, lit);
                return half4(lit, a);
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Back

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing

            struct v2f { V2F_SHADOW_CASTER; UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata v)
            {
                v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                v.vertex.xyz = v.uv0.z > 0 ? float3(0, 0, 0) : Alive(v);      // no tufts here: all corners of a card in one point
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f i) : SV_Target { SHADOW_CASTER_FRAGMENT(i) }
            ENDCG
        }
    }
    FallBack Off
}
