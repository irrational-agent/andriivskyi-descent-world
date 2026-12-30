// Double-sided foliage for leaf cards / grass: PBR (Standard) lighting + back-light translucency + light wind,
// alpha-to-coverage edges (soft with MSAA, plain cutout without it), fake inner-crown occlusion and per-cluster tint.
// Vertex colour from Blender: R = flutter weight (leaf tips 1, attachment 0), G = sway weight (0 at ground, 1 at crown top).
Shader "Descent/Foliage"
{
    Properties
    {
        _Color ("Tint", Color) = (1,1,1,1)
        _MainTex ("Albedo (RGB) Alpha (A)", 2D) = "white" {}
        [Normal] _BumpMap ("Normal", 2D) = "bump" {}
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.5
        _Glossiness ("Smoothness", Range(0,1)) = 0.25
        _Translucency ("Translucency", Range(0,2)) = 0.6
        _Wind ("Wind Strength", Range(0,1)) = 0.3
        _WindSpeed ("Wind Speed", Range(0,5)) = 1.2
        _HueVariation ("Per-instance Hue Variation", Range(0,0.5)) = 0.12
        _ClusterVariation ("Per-cluster Brightness Variation", Range(0,0.3)) = 0.1
        _CrownRadius ("Crown Radius (m, object space)", Float) = 4.5
        _InnerOcclusion ("Inner Crown Darkening", Range(0,1)) = 0.45
        _BackFlip ("Flip Normal On Back Faces", Range(0,1)) = 0
        _ShadeThrough ("Sun Light Through The Crown", Range(0,1)) = 0.35
        _GrazingFade ("Fade Cards Seen Edge-On", Range(0,1)) = 1
        _GrazingCos ("Edge-On Fade Starts At This Cosine", Range(0.05,0.8)) = 0.26
        _Saturation ("Leaf Colour Saturation", Range(0,1.5)) = 0.8
        [NoScaleOffset] _ShadeVol ("Light in the shade of neighbours", 3D) = "white" {}
        _VolMin ("Volume: corner, 1 = volume is set", Vector) = (0,0,0,0)
        _VolSize ("Volume: size, brightness of the open sky", Vector) = (1,1,1,0.873)
        _Neighbours ("Shade Of Neighbours (1 = as computed)", Range(0,1)) = 0.65
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" }
        LOD 300
        Cull Off
        AlphaToMask On

        CGPROGRAM
        #pragma surface surf Foliage vertex:vert addshadow fullforwardshadows dithercrossfade keepalpha
        #pragma multi_compile_instancing
        #pragma target 3.5
        #include "UnityPBSLighting.cginc"
        #include "DescentSoftMirror.cginc"
        #include "DescentShadeVolume.cginc"

        UNITY_DECLARE_TEX2D(_MainTex);
    #if !defined(SHADER_TARGET_SURFACE_ANALYSIS)
        SamplerState descent_trilinear_repeat_sampler;
    #endif
        sampler2D _BumpMap;
        fixed4 _Color;
        half _Cutoff, _Glossiness, _Translucency, _Wind, _WindSpeed, _HueVariation, _ClusterVariation, _CrownRadius, _InnerOcclusion, _BackFlip, _ShadeThrough, _GrazingFade, _GrazingCos, _Saturation;

        struct Input
        {
            float2 uv_MainTex;
            float facing : VFACE;
            float3 worldPos;
            float4 shade;   // x: per-tree hue seed, y: inner-crown occlusion, z: per-cluster brightness
            float3 dim;     // sky light left by the plants around
        };

        float hash13(float3 p)
        {
            p = frac(p * 0.1031);
            p += dot(p, p.zyx + 31.32);
            return frac((p.x + p.y) * p.z);
        }

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float3 wpos = mul(unity_ObjectToWorld, v.vertex).xyz;
            float3 opos = mul(unity_ObjectToWorld, float4(0,0,0,1)).xyz;
            float t = _Time.y * _WindSpeed;
            float flutter = v.color.r;
            float sway = v.color.g;
            float phase = dot(opos.xz, float2(0.37, 0.21));
            float2 swayDir = float2(sin(t * 0.6 + phase), cos(t * 0.47 + phase * 1.3));
            float3 offset = float3(swayDir.x, 0, swayDir.y) * sway * sway * 0.06;
            offset += sin(t * 3.7 + dot(wpos, float3(1.7, 2.3, 1.1))) * v.normal * flutter * 0.025;

            // inner crown: leaves close to the trunk axis and low in the crown are darker (light is blocked by the crown)
            float radial = length(v.vertex.xz) / max(_CrownRadius, 0.5);
            float inner = smoothstep(0.1, 0.85, radial);
            float top = smoothstep(0.7, 1.0, sway);
            float occl = lerp(1.0 - _InnerOcclusion, 1.0, saturate(max(inner, top)));
            occl *= lerp(0.8, 1.0, saturate(sway * 1.4));

            wpos += offset * _Wind * 3.0;
            v.vertex.xyz = mul(unity_WorldToObject, float4(wpos, 1)).xyz;
        #if !defined(UNITY_PASS_FORWARDADD) && !defined(UNITY_PASS_SHADOWCASTER)
            // grass stands in one kind of light over its height: the sky from above is enough
            o.dim = Neighbours(max(0, ShadeSH9(half4(0, 1, 0, 1))), ShadeAt(wpos + float3(0, 0.3, 0)), half3(0, 1, 0));
        #endif
            o.shade.x = frac(sin(dot(opos.xz, float2(12.9898, 78.233))) * 43758.5453);
            o.shade.y = occl;
            o.shade.z = hash13(floor(wpos * 1.6));   // ~0.6 m clusters
        }

        inline half4 LightingFoliage(SurfaceOutputStandard s, half3 viewDir, UnityGI gi)
        {
            half4 c = LightingStandard(s, viewDir, gi);
            half3 L = gi.light.dir;
            half back = pow(saturate(dot(viewDir, -L)), 3.0) * 0.8 + 0.2 * saturate(dot(-s.Normal, L));
            c.rgb += s.Albedo * gi.light.color * back * _Translucency * s.Occlusion;
            return c;
        }

        inline void LightingFoliage_GI(SurfaceOutputStandard s, UnityGIInput data, inout UnityGI gi)
        {
            SoftMirrorGI(s, data, gi);
            // A leaf in the shadow of the leaves above it is not black: part of the sun light comes down through
            // them (sun flecks, light let through and scattered by the leaves), yellow-green. Without this the
            // underside of a crown seen from the pavement was near black against the sky (the shadow map removes
            // all direct light there, and the ambient light from below is the dark ground).
            half through = (1.0 - data.atten) * _ShadeThrough;
            // The glow of leaves seen against the sun must survive the crown's own shadow as well: gi.light.color
            // already carries the shadow, so a backlit crown had the glow only on its topmost leaves and was
            // silver-grey below them. Half of the shadowed part comes back here.
            half back = pow(saturate(dot(data.worldViewDir, -data.light.dir)), 3.0) * 0.8;
            through += (1.0 - data.atten) * 0.5 * back * _Translucency;
            gi.indirect.diffuse += data.light.color * half3(0.92, 1.0, 0.72) * (through * s.Occlusion);
        }

        void surf(Input IN, inout SurfaceOutputStandard o)
        {
        #if defined(UNITY_PASS_SHADOWCASTER) && !defined(SHADER_TARGET_SURFACE_ANALYSIS)
            // The shadow of the sun needs the outline only, and reads it without the slanting filter: the shadows look the same.
            [branch] if (any(unity_LightShadowBias)) { clip(_MainTex.Sample(descent_trilinear_repeat_sampler, IN.uv_MainTex).a * _Color.a - _Cutoff); return; }
        #endif
            fixed4 c = UNITY_SAMPLE_TEX2D(_MainTex, IN.uv_MainTex) * _Color;
            // A card seen nearly edge-on shows its leaves squeezed into streaks (crown tops from the terrace, crown
            // undersides from the pavement). Fade it out over the last 15 degrees; the shadow of the sun keeps it.
            float3 gn = normalize(cross(ddy(IN.worldPos), ddx(IN.worldPos)));
            float3 vd = normalize(_WorldSpaceCameraPos - IN.worldPos);
            half edgeOn = lerp(1.0, saturate(abs(dot(gn, vd)) / max(_GrazingCos, 0.01)), _GrazingFade);
        #if defined(UNITY_PASS_SHADOWCASTER)
            // The same pass draws the depth picture of the camera, which the sun shafts and the ambient occlusion read.
            // There a card must fade as in the colour, else a faded card near the eye stays in the depth alone and cuts
            // a dark blade out of the light on the sky behind it. The camera has no shadow bias, the sun always has one.
            clip(c.a * edgeOn - _Cutoff);
        #else
            c.a *= edgeOn;
            // alpha-to-coverage: sharpen alpha around the cutoff so MSAA gives a 1-2 px soft edge
            c.a = saturate((c.a - _Cutoff) / max(fwidth(c.a), 0.0001) + 0.5);
            clip(c.a - 0.01);
        #endif
            float h = (IN.shade.x - 0.5) * 2.0 * _HueVariation;
            c.rgb *= float3(1.0 + h * 0.6, 1.0 + h * 0.2, 1.0 - h * 0.8);
            c.rgb *= 1.0 + (IN.shade.z - 0.5) * 2.0 * _ClusterVariation;
            // The leaf textures were painted when the grading still washed the shadows out; without that wash the crowns
            // came out a third more saturated than in the photos.
            c.rgb = max(0.0, lerp(dot(c.rgb, float3(0.2126, 0.7152, 0.0722)).xxx, c.rgb, _Saturation));
            o.Albedo = c.rgb;
            o.Alpha = c.a;
            float3 n = UnpackNormal(tex2D(_BumpMap, IN.uv_MainTex));
            // Card normals point out of the crown, not along the card, so a card seen from behind keeps its normal:
            // flipping it lit that card as if it sat on the far side of the crown and gave the crown dark and light
            // patches. _BackFlip 1 brings the physical two-sided behaviour back for flat leaves with true normals.
            n.z *= IN.facing > 0 ? 1.0 : lerp(1.0, -1.0, _BackFlip);
            o.Normal = n;
            o.Smoothness = _Glossiness;
            o.Metallic = 0;
            o.Occlusion = IN.shade.y;
        #if !defined(UNITY_PASS_FORWARDADD) && !defined(UNITY_PASS_SHADOWCASTER)
            o.Occlusion *= IN.dim.g;
        #endif
        }
        ENDCG
    }
    FallBack "Legacy Shaders/Transparent/Cutout/VertexLit"
}
