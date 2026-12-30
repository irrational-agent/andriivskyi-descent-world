// Audit only (_Descent/tools/unity/cs/occ_waste.cs), used as a replacement shader: counts the pixels of every renderer in
// a buffer of two numbers per renderer: [2 id] every pixel the object covers, hidden or not (what the camera draws),
// [2 id + 1] only pixels in front of the opaque objects of an earlier pass with DescentAuditDepth (what one can see).
Shader "Hidden/Descent/AuditVisible"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always ColorMask 0
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            RWStructuredBuffer<uint> _AuditSeen : register(u1);
            Texture2D<float4> _AuditDepth;
            StructuredBuffer<uint> _AuditMask;   // second round (_AuditBy 1): only objects marked here, and the count goes to
            uint _AuditId, _AuditBy;             // the object that hides them

            struct v2f { float4 pos : SV_POSITION; float eye : TEXCOORD0; };
            v2f vert(float4 v : POSITION) { v2f o; o.pos = UnityObjectToClipPos(v); o.eye = -UnityObjectToViewPos(v.xyz).z; return o; }
            fixed4 frag(v2f i) : SV_Target
            {
                float2 t = _AuditDepth.Load(int3(i.pos.xy, 0)).xy; float d = t.x;
                if (_AuditBy == 1) { if (_AuditMask[_AuditId] == 1 && d > 0) InterlockedAdd(_AuditSeen[(uint)(t.y + 0.5) * 2], 1); return 0; }
                InterlockedAdd(_AuditSeen[_AuditId * 2], 1);
                if (d <= 0 || i.eye <= d * 1.0005 + 0.01) InterlockedAdd(_AuditSeen[_AuditId * 2 + 1], 1);
                return 0;
            }
            ENDCG
        }
    }
}
