// Editor only (DescentVisibilityBake), a replacement shader for a camera that looks from the sun: counts for every object
// the cells of the map of DescentAuditReceive which it shades.
Shader "Hidden/Descent/AuditCast"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always ColorMask 0
            Conservative True
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            RWStructuredBuffer<uint> _AuditSeen : register(u1);
            StructuredBuffer<uint> _AuditSunIn;
            uint _AuditId, _AuditEpoch;
            float4 _AuditSunC, _AuditSunR, _AuditSunU, _AuditSunF;
            struct v2f { float4 pos : SV_POSITION; float3 p : TEXCOORD0; };
            v2f vert(float4 v : POSITION) { v2f o; o.pos = UnityObjectToClipPos(v); o.p = mul(unity_ObjectToWorld, v).xyz - _AuditSunC.xyz; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                float N = _AuditSunR.w;
                float2 c = float2(dot(i.p, _AuditSunR.xyz), dot(i.p, _AuditSunU.xyz)) / _AuditSunC.w * 0.5 + 0.5;
                if (any(c < 0) || any(c >= 1)) return 0;
                uint2 q = (uint2)(c * N);
                uint d = _AuditSunIn[q.y * (uint)N + q.x];
                if ((d >> 19) == _AuditEpoch && (dot(i.p, _AuditSunF.xyz) + 2000.0) * 100.0 < (float)(d & 524287u) - 5.0) InterlockedAdd(_AuditSeen[_AuditId * 2 + 1], 1);
                return 0;
            }
            ENDCG
        }
    }
}
