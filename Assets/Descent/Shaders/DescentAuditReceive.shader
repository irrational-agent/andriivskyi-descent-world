// Editor only (DescentVisibilityBake), a full-screen pass over the picture of DescentAuditDepth: writes every surface the
// eye sees into a map seen from the sun: per cell of the map the depth (cm) of the farthest visible surface. What lies
// between the sun and that surface throws a shadow the visitor can see (DescentAuditCast looks for it).
Shader "Hidden/Descent/AuditReceive"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            RWStructuredBuffer<uint> _AuditSun : register(u1);
            Texture2D<float4> _AuditDepth;
            float4 _AuditCamPos, _AuditCamRight, _AuditCamUp, _AuditCamFwd;   // w of pos: farthest receiver (m)
            uint _AuditEpoch;   // number of the cell being looked at: values of earlier cells are smaller, so the map needs no clearing
            float4 _AuditSunC, _AuditSunR, _AuditSunU, _AuditSunF;            // centre and axes; w of C: half size (m), w of R: cells per side
            fixed4 frag(v2f_img i) : SV_Target
            {
                uint w, h; _AuditDepth.GetDimensions(w, h);
                float eye = _AuditDepth.Load(int3(i.pos.xy, 0)).x;
                if (eye <= 0 || eye > _AuditCamPos.w) return 0;
                float2 n = (i.pos.xy / float2(w, h)) * 2 - 1;   // 90 degrees, square
            #if UNITY_UV_STARTS_AT_TOP
                n.y = -n.y;
            #endif
                float3 p = _AuditCamPos.xyz + (_AuditCamFwd.xyz + _AuditCamRight.xyz * n.x + _AuditCamUp.xyz * n.y) * eye - _AuditSunC.xyz;
                float N = _AuditSunR.w;
                float2 c = float2(dot(p, _AuditSunR.xyz), dot(p, _AuditSunU.xyz)) / _AuditSunC.w * 0.5 + 0.5;
                if (any(c < 0) || any(c >= 1)) return 0;
                uint d = (uint)max(1.0, (dot(p, _AuditSunF.xyz) + 2000.0) * 100.0);
                uint2 q = (uint2)(c * N);
                InterlockedMax(_AuditSun[q.y * (uint)N + q.x], (_AuditEpoch << 19) | min(d, 524287u));
                return 0;
            }
            ENDCG
        }
    }
}
