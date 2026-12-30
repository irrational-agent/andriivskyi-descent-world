// Editor audit only (tools/unity/cs/check_zfight.cs): writes the world position of every opaque surface, to a float target.
Shader "Descent/Audit/WorldPos"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "DisableBatching" = "True" }
        Pass
        {
            Cull Back
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; };
            v2f vert(appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz; return o; }
            float4 frag(v2f i) : SV_Target { return float4(i.wp, 1.0); }
            ENDCG
        }
    }
}
