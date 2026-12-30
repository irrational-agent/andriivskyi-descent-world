// Editor audit only (tools/unity/cs/check_zfight.cs): paints every triangle of every opaque object with a colour made
// from the triangle's number and the object's position. The check renders a view twice, once with this depth test
// and once with the other one and a different near plane; where two surfaces lie in one plane the winner changes
// between the two renders, anywhere else the picture stays the same.
Shader "Descent/Audit/PrimIdLess"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "DisableBatching" = "True" }
        Pass
        {
            Cull Back
            ZTest Less
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            struct v2f { float4 pos : SV_POSITION; };
            v2f vert(appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }
            float4 frag(v2f i, uint pid : SV_PrimitiveID) : SV_Target
            {
                float3 t = float3(unity_ObjectToWorld[0].w, unity_ObjectToWorld[1].w, unity_ObjectToWorld[2].w);
                float3 s = float3(unity_ObjectToWorld[0].x, unity_ObjectToWorld[1].y, unity_ObjectToWorld[2].z);
                uint h = (pid + 1u) * 2654435761u;
                h ^= asuint(t.x) * 0x9E3779B1u; h ^= asuint(t.y) * 0x85EBCA77u; h ^= asuint(t.z) * 0xC2B2AE3Du; h ^= asuint(s.x + s.y * 3.0 + s.z * 7.0) * 0x27D4EB2Fu;
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12;
                return float4((h & 255u) / 255.0, ((h >> 8) & 255u) / 255.0, ((h >> 16) & 255u) / 255.0, 1.0);
            }
            ENDCG
        }
    }
}
