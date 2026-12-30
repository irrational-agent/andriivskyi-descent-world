// Far copy of a group of houses and things (DescentFar): one mesh, one picture. The picture holds the finished light of all matt
// surfaces, colour x (sun with its shadows + light from around), divided by _Range. What depends on the eye is added here
// with the formulas of the Standard shader: the mirrored surroundings and the glint of the sun.
// Alpha of the picture: share of the sun, for the glint.
// Vertex colour: R smoothness, G metal, B brightness of the colour, A occlusion. Gold (metal above 0.6): the picture holds its colour instead of the light.
Shader "Descent/Far"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Light (RGB), sun (A)", 2D) = "gray" {}
        _Range ("Light of a white texel", Float) = 2
        _SunColor ("Sun", Vector) = (1,1,1,0)
        _SunDir ("Towards the sun", Vector) = (0,1,0,0)
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "FORWARD"
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "UnityPBSLighting.cginc"

            sampler2D _MainTex; float _Range; float4 _SunColor, _SunDir;

            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; fixed4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 wpos : TEXCOORD1; float3 n : TEXCOORD2; fixed4 k : COLOR; UNITY_FOG_COORDS(3) UNITY_VERTEX_OUTPUT_STEREO };

            v2f vert(appdata v)
            {
                v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex); o.uv = v.uv; o.wpos = mul(unity_ObjectToWorld, v.vertex).xyz; o.n = UnityObjectToWorldNormal(v.normal); o.k = v.color;
                UNITY_TRANSFER_FOG(o, o.pos); return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 t = tex2D(_MainTex, i.uv);
                half metal = i.k.g, gold = step(0.6, metal);
                half3 n = normalize(i.n), view = normalize(_WorldSpaceCameraPos - i.wpos), spec = lerp(unity_ColorSpaceDielectricSpec.rgb, lerp(i.k.bbb, t.rgb, gold), metal);
                half rest = OneMinusReflectivityFromMetallic(metal);
                UnityLight sun; sun.color = _SunColor.rgb * t.a; sun.dir = _SunDir.xyz; sun.ndotl = 0;
                Unity_GlossyEnvironmentData g = UnityGlossyEnvironmentSetup(i.k.r, view, n, spec);
                UnityIndirect around; around.diffuse = 0; around.specular = Unity_GlossyEnvironment(UNITY_PASS_TEXCUBE(unity_SpecCube0), unity_SpecCube0_HDR, g) * i.k.a;
                half4 c = UNITY_BRDF_PBS(half3(0,0,0), spec, rest, i.k.r, n, view, sun, around);
                c.rgb += t.rgb * lerp(_Range, rest * (0.25 + _SunColor.g * 0.6 * t.a), gold);
                UNITY_APPLY_FOG(i.fogCoord, c);
                return half4(c.rgb, 1);
            }
            ENDCG
        }
        UsePass "Standard/ShadowCaster"
    }
}
