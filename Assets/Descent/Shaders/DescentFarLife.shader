// Things that move far away: the Ferris wheel of Podil, boats and sails on the Dnipro, cars on the bridges. One mesh, no script:
// the vertex shader puts every corner on its way. The vertex data is described in _Descent/life/far.py, which writes it.
// The same shader draws the wakes (material FarWake: blended, does not write depth).
Shader "Descent/FarLife"
{
    Properties
    {
        [NoScaleOffset] _Paths ("Ways (x, y, z in metres)", 2D) = "black" {}
        _Size ("Columns and rows of the ways", Vector) = (512,6,0,0)
        _Hub ("Hub of the wheel", Vector) = (0,0,0,0)
        _Axis ("Axis of the wheel", Vector) = (0,0,1,0)
        _WheelSeconds ("Seconds for one turn of the wheel", Float) = 170
        _SunDir ("Towards the sun (the builder sets it)", Vector) = (0,1,0,0)
        [HDR] _SunColor ("Sun light (the builder sets it)", Color) = (1,1,1,1)
        _Opacity ("Opacity of the wakes", Range(0,1)) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _Src ("Source", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _Dst ("Destination", Float) = 0
        [ToggleOff] _Z ("Writes depth", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Geometry+10" "RenderType"="Opaque" "DisableBatching"="True" "IgnoreProjector"="True" }
        CGINCLUDE
        #pragma target 3.5
        #pragma multi_compile_instancing
        #include "UnityCG.cginc"
        sampler2D_float _Paths; float4 _Size, _Hub, _Axis, _SunDir; half4 _SunColor; float _WheelSeconds; half _Opacity;

        struct appdata
        {
            float4 vertex : POSITION; float3 normal : NORMAL; float4 color : COLOR; float4 uv0 : TEXCOORD0; float4 uv1 : TEXCOORD1;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        float3 At(float row, float u) { return tex2Dlod(_Paths, float4((0.5 + u * (_Size.x - 1)) / _Size.x, (row + 0.5) / _Size.y, 0, 0)).xyz; }
        float3 Turn(float3 v, float a) { float s, c; sincos(a, s, c); return v * c + cross(_Axis.xyz, v) * s + _Axis.xyz * dot(_Axis.xyz, v) * (1 - c); }

        void Place(appdata v, out float3 wp, out float3 wn)
        {
            if (v.uv1.x > 0.5)
            {
                float a = 6.2831853 * frac(_Time.y / _WheelSeconds);
                wp = _Hub.xyz + Turn(v.vertex.xyz, a); wn = v.normal;
                if (v.uv1.x > 1.5) wp += v.uv1.yzw; else wn = Turn(v.normal, a);   // a cabin hangs upright
                return;
            }
            float len = abs(v.uv0.w), open = v.uv0.w < 0, u = frac(v.uv0.y + _Time.y * v.uv0.z), h = 1 / (_Size.x - 1);
            float grow = open ? saturate(min(u, 1 - u) * len / 15) : 1;      // at the ends of a bridge a car comes out of nothing
            u += v.vertex.z * grow / len; u = open ? saturate(u) : frac(u);
            float ua = u - h, ub = u + h; if (open) { ua = saturate(ua); ub = saturate(ub); } else { ua = frac(ua); ub = frac(ub); }
            float3 ahead = normalize(At(v.uv0.x, ub) - At(v.uv0.x, ua)), right = normalize(float3(ahead.z, 0, -ahead.x)), up = cross(ahead, right);
            wp = At(v.uv0.x, u) + right * v.vertex.x * grow + float3(0, v.vertex.y * grow, 0);
            wn = right * v.normal.x + up * v.normal.y + ahead * v.normal.z;
        }
        ENDCG
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Cull Off
            Blend [_Src] [_Dst]
            ZWrite [_Z]
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            struct v2f { float4 pos : SV_POSITION; half4 col : TEXCOORD0; UNITY_FOG_COORDS(1) UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert(appdata v)
            {
                v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 wp, wn; Place(v, wp, wn); wn = normalize(wn);
                if (dot(wn, _WorldSpaceCameraPos - wp) < 0) wn = -wn;
                half ndl = dot(wn, _SunDir.xyz), through = v.color.a < 0.99 ? v.color.a : 0;
                o.col.rgb = v.color.rgb * (_SunColor.rgb * (saturate(ndl) + through * saturate(-ndl)) + max(0, ShadeSH9(half4(wn, 1))));
                o.col.a = v.color.a * _Opacity; o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1));
                UNITY_TRANSFER_FOG(o, o.pos); return o;
            }
            half4 frag(v2f i) : SV_Target { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i); UNITY_APPLY_FOG(i.fogCoord, i.col); return i.col; }
            ENDCG
        }
        Pass   // the depth picture, which the mist reads
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            struct v2f { float4 pos : SV_POSITION; UNITY_VERTEX_OUTPUT_STEREO };
            v2f vert(appdata v)
            {
                v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 wp, wn; Place(v, wp, wn); o.pos = mul(UNITY_MATRIX_VP, float4(wp, 1)); return o;
            }
            half4 frag(v2f i) : SV_Target { return 0; }
            ENDCG
        }
    }
}
