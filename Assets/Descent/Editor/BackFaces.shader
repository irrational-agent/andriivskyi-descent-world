// Editor tool only (check_back_faces.cs): draws the back sides of one-sided surfaces with their place in the world, everything else as 0.
// Where a back side is the nearest thing, a player looks through the surface into an open shell. A sheet made of two layers back to back is all right:
// the front sides are drawn first and the back sides lie a little behind them. Back sides nearer than .6 m are left out (the eye is inside the thing).
Shader "Hidden/Descent/BackFaces"
{
    CGINCLUDE
    #include "UnityCG.cginc"
    struct v2f { float4 pos : SV_POSITION; float3 wp : TEXCOORD0; float2 uv : TEXCOORD1; };
    sampler2D _MainTex; float4 _MainTex_ST; fixed4 _Color; float _Cutoff;
    v2f vert(appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.wp = mul(unity_ObjectToWorld, v.vertex).xyz; o.uv = TRANSFORM_TEX(v.texcoord, _MainTex); return o; }
    float4 front(v2f i) : SV_Target { return 0; }
    float4 frontCut(v2f i) : SV_Target { clip(tex2D(_MainTex, i.uv).a * _Color.a - _Cutoff); return 0; }
    float4 back(v2f i) : SV_Target { return distance(i.wp, _WorldSpaceCameraPos) < .6 ? 0 : float4(i.wp, 1); }
    float4 backCut(v2f i) : SV_Target { clip(tex2D(_MainTex, i.uv).a * _Color.a - _Cutoff); return distance(i.wp, _WorldSpaceCameraPos) < .6 ? 0 : float4(i.wp, 2); }
    ENDCG
    SubShader { Tags { "RenderType" = "Opaque" }
        Pass { Cull Back CGPROGRAM
        #pragma vertex vert
        #pragma fragment front
        ENDCG }
        Pass { Cull Front Offset 2, 8 CGPROGRAM
        #pragma vertex vert
        #pragma fragment back
        ENDCG } }
    SubShader { Tags { "RenderType" = "TransparentCutout" }
        Pass { Cull Back CGPROGRAM
        #pragma vertex vert
        #pragma fragment frontCut
        ENDCG }
        Pass { Cull Front Offset 2, 8 CGPROGRAM
        #pragma vertex vert
        #pragma fragment backCut
        ENDCG } }
}
