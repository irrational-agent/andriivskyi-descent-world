// The solid parts of a parked car in one draw: rubber, chrome and lamps (trim), paint, number plate and, on the far levels of
// detail, the closed glass. They were four materials, each a draw in the picture and one more in the depth picture. A material
// holds the values of one car; the mesh, the same for all cars of a model, says for every corner what it is made of:
// tangent.w = +-(1 + part), part 0 trim, 1 paint, 2 plate, 3 far glass. Made by DescentCars.cs on the copy of the scene that is
// played or goes into the world; nobody paints with it by hand.
//
// Paint is Descent/CarPaint line by line (what the two layers mean is told there): keep the two alike. The other parts are
// Unity's Standard, whose light is the base coat's light without the clear coat over it.
// No dither for a cross-fade: Standard has none, so DescentSceneBuilder lets cars change their levels at once.
Shader "Descent/CarBody"
{
    Properties
    {
        _Color ("Paint", Color) = (0.5,0.5,0.5,1)
        _Metallic ("Flakes (share of metal in the base coat)", Range(0,1)) = 0.5
        _BaseSmoothness ("Base coat smoothness", Range(0,1)) = 0.5
        _Glossiness ("Clear coat smoothness", Range(0,1)) = 0.95
        _Coat ("Clear coat", Range(0,1)) = 1
        _DustColor ("Dust", Color) = (0.42,0.38,0.32,1)
        _Dust ("Dust strength", Range(0,1)) = 0.6
        _UnderShade ("Mirror of the ground beside the car", Range(0,1)) = 0.35
        _OcclusionStrength ("Occlusion strength", Range(0,1)) = 1
        // metal of plate and glass is [Gamma] as in Standard, that of the paint is not
        [NoScaleOffset] _TrimTex ("Trim", 2D) = "white" {}
        [NoScaleOffset] [Normal] _TrimNormal ("Trim normal", 2D) = "bump" {}
        [NoScaleOffset] _TrimMetal ("Trim metal (R), smoothness (A)", 2D) = "black" {}
        _TrimColor ("Trim tint", Color) = (1,1,1,1)
        _TrimBump ("Trim normal scale", Float) = 1
        _TrimGloss ("Trim smoothness scale", Range(0,1)) = 1
        [NoScaleOffset] _PlateTex ("Plate", 2D) = "white" {}
        _PlateColor ("Plate tint", Color) = (1,1,1,1)
        [Gamma] _PlateMetal ("Plate metal", Range(0,1)) = 0
        _PlateGloss ("Plate smoothness", Range(0,1)) = 0.5
        _FarColor ("Far glass", Color) = (0.2,0.25,0.3,1)
        [Gamma] _FarMetal ("Far glass metal", Range(0,1)) = 0.6
        _FarGloss ("Far glass smoothness", Range(0,1)) = 0.93
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf CarBody vertex:vert fullforwardshadows nometa
        #pragma multi_compile_instancing
        #pragma skip_variants FOG_LINEAR FOG_EXP2 DYNAMICLIGHTMAP_ON
        #pragma only_renderers d3d11
        #pragma target 3.0
        #include "UnityPBSLighting.cginc"

        fixed4 _Color, _DustColor, _TrimColor, _PlateColor, _FarColor;
        half _Metallic, _BaseSmoothness, _Glossiness, _Coat, _Dust, _UnderShade, _OcclusionStrength;
        half _TrimBump, _TrimGloss, _PlateMetal, _PlateGloss, _FarMetal, _FarGloss;
        sampler2D _TrimTex, _TrimNormal, _TrimMetal, _PlateTex;

        struct Input
        {
            float3 tile;    // xy = uv, z = part
            float3 worldPos;
            float4 color : COLOR;
        };

        struct SurfaceOutputCar
        {
            fixed3 Albedo;
            float3 Normal;
            half3 Emission;
            half Metallic;
            half Smoothness;     // base coat
            half Occlusion;
            fixed Alpha;
            half Paint;          // 1 = this is paint; the rest is for paint only
            half Coat;
            half CoatSmoothness;
            half Height;         // metres over the ground
            half3 CoatEnv;       // what the clear coat mirrors (filled in by the GI function)
        };

        half Pow5q(half x) { half y = x * x; return y * y * x; }

        // how much of the mirror picture is lit ground: a ray that goes down hits the ground at height / slope from here
        half GroundShade(float3 r, half height)
        {
            half reach = height * length(r.xz) / max(-r.y, 0.02);
            return r.y < 0 ? lerp(_UnderShade, 1.0, smoothstep(0.1, 1.5, reach)) : 1.0;
        }

        void LightingCarBody_GI(inout SurfaceOutputCar s, UnityGIInput data, inout UnityGI gi)
        {
            float3 n = normalize(s.Normal);
            Unity_GlossyEnvironmentData g = UnityGlossyEnvironmentSetup(s.Smoothness, data.worldViewDir, n, half3(0.04, 0.04, 0.04));
            gi = UnityGlobalIllumination(data, s.Occlusion, n, g);
            UNITY_BRANCH
            if (s.Paint > 0.5)
            {
                float3 r = reflect(-data.worldViewDir, n);
                half shade = GroundShade(r, s.Height);
                gi.indirect.specular *= lerp(1.0, shade, 0.7);
            #ifndef UNITY_PASS_FORWARDADD
                // occlusion of a mirror ray: open where the point itself is open, closed inside a shut line
                half so = saturate(s.Occlusion * 1.6 - 0.35);
                Unity_GlossyEnvironmentData gc = UnityGlossyEnvironmentSetup(s.CoatSmoothness, data.worldViewDir, n, half3(0.04, 0.04, 0.04));
                s.CoatEnv = UnityGI_IndirectSpecular(data, so, gc) * shade;
            #endif
            }
        }

        half4 LightingCarBody(SurfaceOutputCar s, float3 viewDir, UnityGI gi)
        {
            float3 n = normalize(s.Normal);
            float3 dnx = ddx(n), dny = ddy(n);    // a branch must not take them
            half oneMinusReflectivity;
            half3 spec;
            half3 diff = DiffuseAndSpecularFromMetallic(s.Albedo, s.Metallic, spec, oneMinusReflectivity);
            half4 c = UNITY_BRDF_PBS(diff, spec, oneMinusReflectivity, s.Smoothness, n, viewDir, gi.light, gi.indirect);

            UNITY_BRANCH
            if (s.Paint > 0.5)
            {
                // clear coat over it: takes its share of the light first, the base coat gets the rest
                half nv = abs(dot(n, viewDir));
                half fv = 0.04 + 0.96 * Pow5q(1 - nv);
                c.rgb *= 1 - fv * s.Coat;

                float3 h = Unity_SafeNormalize(gi.light.dir + viewDir);
                half nl = saturate(dot(n, gi.light.dir));
                float nh = saturate(dot(n, h));
                half lh = saturate(dot(gi.light.dir, h));
                half pr = 1 - s.CoatSmoothness;
                // the sun is a disc of half a degree and a panel is never perfectly even: no smaller highlight than this;
                // where the normal turns fast within one pixel the highlight spreads instead of sparkling
                float var = min(0.18, 0.5 * (dot(dnx, dnx) + dot(dny, dny)));
                float a = max(pr * pr, 0.0065);
                a = sqrt(saturate(a * a + var * var));
                half V = SmithJointGGXVisibilityTerm(nl, nv, a);
                float D = GGXTerm(nh, a);
                half F = 0.04 + 0.96 * Pow5q(1 - lh);
                c.rgb += gi.light.color * min(V * D * UNITY_PI * nl * F, 60.0) * s.Coat;

                half grazing = saturate(s.CoatSmoothness + 0.04);
                half red = 1.0 / (pr * pr * pr * pr + 1.0);
                c.rgb += s.CoatEnv * (red * lerp(0.04, grazing, Pow5q(1 - nv)) * s.Coat);
            }
            c.a = 1;
            return c;
        }

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            float part = abs(v.tangent.w) - 1.0;
            o.tile = float3(v.texcoord.xy, part);
            // only the trim has a normal map; paint has no picture and so perhaps no tangent either: any direction but zero will do,
            // zero would come back from normalize() as not a number
            v.tangent = float4(part > 0.5 ? v.normal.yzx : v.tangent.xyz, v.tangent.w < 0 ? -1.0 : 1.0);
        }

        void surf(Input IN, inout SurfaceOutputCar o)
        {
            int part = (int)(IN.tile.z + 0.5);
            float2 uv = IN.tile.xy, dx = ddx(uv), dy = ddy(uv);
            float pixel = length(fwidth(IN.worldPos));    // metres
            o.Normal = float3(0, 0, 1);
            o.Emission = 0;
            o.Occlusion = 1;
            o.Alpha = 1;
            o.Paint = 0;
            o.Coat = 0;
            o.CoatSmoothness = 0;
            o.Height = 0;
            o.CoatEnv = 0;

            UNITY_BRANCH
            if (part == 1)
            {
                half dust = saturate(IN.color.g * _Dust);
                o.Paint = 1;
                o.Albedo = lerp(_Color.rgb, _DustColor.rgb, dust);
                o.Metallic = _Metallic * (1 - dust);
                o.Smoothness = lerp(_BaseSmoothness, 0.15, dust);
                o.Coat = _Coat * (1 - 0.85 * dust);
                o.CoatSmoothness = lerp(_Glossiness, 0.45, dust);
                o.Occlusion = lerp(1.0, IN.color.r, _OcclusionStrength);
                o.Albedo *= lerp(1.0, saturate(IN.color.r * 1.5), _OcclusionStrength);   // the bottom of a gap is primer and dirt
                o.Height = IN.color.b * 2.0;
                half edge = (1 - IN.color.a) * smoothstep(0.0008, 0.0028, pixel);
                o.Coat *= 1 - edge;
                o.Smoothness = lerp(o.Smoothness, 0.15, edge);
                o.Metallic *= 1 - edge;
                o.Albedo *= 1 - 0.45 * edge;
                o.Occlusion *= 1 - 0.4 * edge;
            }
            else if (part == 0)
            {
                half4 ms = tex2Dgrad(_TrimMetal, uv, dx, dy);
                o.Albedo = _TrimColor.rgb * tex2Dgrad(_TrimTex, uv, dx, dy).rgb;
                o.Normal = UnpackScaleNormal(tex2Dgrad(_TrimNormal, uv, dx, dy), _TrimBump);
                o.Metallic = ms.r;
                o.Smoothness = ms.a * _TrimGloss;
            }
            else if (part == 2)
            {
                o.Albedo = _PlateColor.rgb * tex2Dgrad(_PlateTex, uv, dx, dy).rgb;
                o.Metallic = _PlateMetal;
                o.Smoothness = _PlateGloss;
            }
            else
            {
                o.Albedo = _FarColor.rgb;
                o.Metallic = _FarMetal;
                o.Smoothness = _FarGloss;
            }
        }
        ENDCG
    }
    FallBack "Standard"
}
