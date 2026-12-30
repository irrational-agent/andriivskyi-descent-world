// Car paint: two layers, as on a real car.
//  - base coat: the pigment with metal flakes. Rough (its reflection is a broad sheen, never a mirror) and partly
//    metallic, so the colour stays a colour in the shade and gets lighter where the panel faces sky or sun;
//  - clear coat: a thin layer of lacquer, sharp like glass but weak: it mirrors 4 % head-on and nearly everything at a
//    grazing angle. A single metallic layer with high smoothness mirrored 40 .. 90 % at every angle: that is chrome.
// The body has no texture. The vertex colour carries what the mesh knows of itself:
//    R  ambient occlusion (shut lines, wheel arches, under the sills)
//    G  dust (sills, behind the wheels): takes the gloss off and the colour towards the dust
//    B  height over the ground / 2 m. A reflected ray that goes down meets the ground close to the car, where the car's
//       own shadow lies; the reflection probe knows nothing of the car, so that part of the mirror picture is darkened.
//    A  0 on the rolled edges of the panels (about 2 mm wide). Thinner than a pixel they would catch the sun in single
//       pixels and sparkle along every gap; there they fade to a dull dark line, as the eye sees a gap from afar.
Shader "Descent/CarPaint"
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
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300

        CGPROGRAM
        #pragma surface surf CarPaint fullforwardshadows dithercrossfade
        #pragma multi_compile_instancing
        #pragma target 3.0
        #include "UnityPBSLighting.cginc"

        fixed4 _Color, _DustColor;
        half _Metallic, _BaseSmoothness, _Glossiness, _Coat, _Dust, _UnderShade, _OcclusionStrength;

        struct Input
        {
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

        void LightingCarPaint_GI(inout SurfaceOutputCar s, UnityGIInput data, inout UnityGI gi)
        {
            float3 n = normalize(s.Normal);
            float3 r = reflect(-data.worldViewDir, n);
            half shade = GroundShade(r, s.Height);
            Unity_GlossyEnvironmentData g = UnityGlossyEnvironmentSetup(s.Smoothness, data.worldViewDir, n, half3(0.04, 0.04, 0.04));
            gi = UnityGlobalIllumination(data, s.Occlusion, n, g);
            gi.indirect.specular *= lerp(1.0, shade, 0.7);
        #ifndef UNITY_PASS_FORWARDADD
            // occlusion of a mirror ray: open where the point itself is open, closed inside a shut line
            half so = saturate(s.Occlusion * 1.6 - 0.35);
            Unity_GlossyEnvironmentData gc = UnityGlossyEnvironmentSetup(s.CoatSmoothness, data.worldViewDir, n, half3(0.04, 0.04, 0.04));
            s.CoatEnv = UnityGI_IndirectSpecular(data, so, gc) * shade;
        #endif
        }

        half4 LightingCarPaint(SurfaceOutputCar s, float3 viewDir, UnityGI gi)
        {
            float3 n = normalize(s.Normal);
            half nv = abs(dot(n, viewDir));
            half oneMinusReflectivity;
            half3 spec;
            half3 diff = DiffuseAndSpecularFromMetallic(s.Albedo, s.Metallic, spec, oneMinusReflectivity);
            half4 c = UNITY_BRDF_PBS(diff, spec, oneMinusReflectivity, s.Smoothness, n, viewDir, gi.light, gi.indirect);

            // clear coat over it: takes its share of the light first, the base coat gets the rest
            half fv = 0.04 + 0.96 * Pow5q(1 - nv);
            c.rgb *= 1 - fv * s.Coat;

            float3 h = Unity_SafeNormalize(gi.light.dir + viewDir);
            half nl = saturate(dot(n, gi.light.dir));
            float nh = saturate(dot(n, h));
            half lh = saturate(dot(gi.light.dir, h));
            half pr = 1 - s.CoatSmoothness;
            // the sun is a disc of half a degree and a panel is never perfectly even: no smaller highlight than this;
            // where the normal turns fast within one pixel the highlight spreads instead of sparkling
            float3 dnx = ddx(n), dny = ddy(n);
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
            c.a = 1;
            return c;
        }

        void surf(Input IN, inout SurfaceOutputCar o)
        {
            half dust = saturate(IN.color.g * _Dust);
            o.Albedo = lerp(_Color.rgb, _DustColor.rgb, dust);
            o.Metallic = _Metallic * (1 - dust);
            o.Smoothness = lerp(_BaseSmoothness, 0.15, dust);
            o.Coat = _Coat * (1 - 0.85 * dust);
            o.CoatSmoothness = lerp(_Glossiness, 0.45, dust);
            o.Occlusion = lerp(1.0, IN.color.r, _OcclusionStrength);
            o.Albedo *= lerp(1.0, saturate(IN.color.r * 1.5), _OcclusionStrength);   // the bottom of a gap is primer and dirt
            o.Height = IN.color.b * 2.0;
            half edge = (1 - IN.color.a) * smoothstep(0.0008, 0.0028, length(fwidth(IN.worldPos)));   // metres per pixel
            o.Coat *= 1 - edge;
            o.Smoothness = lerp(o.Smoothness, 0.15, edge);
            o.Metallic *= 1 - edge;
            o.Albedo *= 1 - 0.45 * edge;
            o.Occlusion *= 1 - 0.4 * edge;
            o.CoatEnv = 0;
            o.Emission = 0;
            o.Alpha = 1;
        }
        ENDCG
    }
    FallBack "Standard"
}
