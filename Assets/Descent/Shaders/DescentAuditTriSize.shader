// Editor audit only (tools/unity/cs/tri_heat.cs): every surface in the colour of the size of its triangles in the picture.
// red = under 4 pixels, orange 4-16, yellow 16-64, green 64-256, blue above. Red over a large area = more geometry than one can see.
Shader "Descent/Audit/TriSize"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma geometry geom
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct v2g { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            struct g2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; nointerpolation float area : TEXCOORD1; };
            struct app { float4 vertex : POSITION; float3 normal : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            v2g vert(app v) { UNITY_SETUP_INSTANCE_ID(v); v2g o; o.pos = UnityObjectToClipPos(v.vertex); o.n = UnityObjectToWorldNormal(v.normal); return o; }
            [maxvertexcount(3)] void geom(triangle v2g i[3], inout TriangleStream<g2f> s)
            {
                float2 a = i[0].pos.xy / max(1e-4, i[0].pos.w) * _ScreenParams.xy * .5, b = i[1].pos.xy / max(1e-4, i[1].pos.w) * _ScreenParams.xy * .5, c = i[2].pos.xy / max(1e-4, i[2].pos.w) * _ScreenParams.xy * .5;
                float ar = (min(i[0].pos.w, min(i[1].pos.w, i[2].pos.w)) < .01) ? 1e6 : abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * .5;
                for (int k = 0; k < 3; k++) { g2f o; o.pos = i[k].pos; o.n = i[k].n; o.area = ar; s.Append(o); }
            }
            fixed4 frag(g2f i) : SV_Target
            {
                float s = 0.55 + 0.4 * abs(normalize(i.n).y) + 0.05 * normalize(i.n).x;
                fixed3 c = i.area < 4 ? fixed3(1, .1, .1) : i.area < 16 ? fixed3(1, .5, .1) : i.area < 64 ? fixed3(.95, .9, .2) : i.area < 256 ? fixed3(.3, .8, .3) : fixed3(.35, .5, .9);
                return fixed4(c * s, 1);
            }
            ENDCG
        }
    }
}
