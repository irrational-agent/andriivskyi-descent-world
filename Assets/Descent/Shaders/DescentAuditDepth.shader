// Editor only (occ_waste.cs, DescentVisibilityBake): distance along the view of the nearest opaque surface and the number
// of its object, for DescentAuditVisible. Replacement by RenderType: leaves are left out, one can see through them.
Shader "Hidden/Descent/AuditDepth"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            uint _AuditId;
            struct v2f { float4 pos : SV_POSITION; float eye : TEXCOORD0; };
            v2f vert(float4 v : POSITION) { v2f o; o.pos = UnityObjectToClipPos(v); o.eye = -UnityObjectToViewPos(v.xyz).z; return o; }
            float4 frag(v2f i) : SV_Target { return float4(i.eye, _AuditId, 0, 0); }
            ENDCG
        }
    }
}
