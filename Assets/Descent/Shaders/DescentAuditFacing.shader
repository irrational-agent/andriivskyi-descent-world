// Editor audit only (tools/unity/cs/check_outside.cs): draws every surface with both sides, a back face in red.
// A red patch seen from outside the building is a wall or roof without an outer face: in the game, where back
// faces are not drawn, it is a hole into the room behind.
Shader "Descent/Audit/Facing"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            v2f vert(appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.n = UnityObjectToWorldNormal(v.normal); return o; }
            fixed4 frag(v2f i, fixed facing : VFACE) : SV_Target
            {
                float s = 0.55 + 0.4 * abs(normalize(i.n).y) + 0.05 * normalize(i.n).x;
                return facing > 0 ? fixed4(s, s, s, 1) : fixed4(1, 0, 0, 1);
            }
            ENDCG
        }
    }
}
