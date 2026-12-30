// The third step of Descent/DepthFirst: the marked pixels get the depth of the near plane. The leaves that follow can be seen only in the others.
Shader "Descent/DepthShut"
{
    SubShader
    {
        Tags { "Queue"="Background-880" "RenderType"="Opaque" "IgnoreProjector"="True" "DisableBatching"="True" "ForceNoShadowCasting"="True" }
        Pass
        {
            ColorMask 0
            ZWrite On ZTest Always Cull Off
            Stencil { Ref 128 ReadMask 128 Comp Equal }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            #include "DescentDepthLaid.cginc"
            v2f vert(appdata v) { v2f o = Whole(v); o.pos.z = o.pos.w; return o; }    // 1 = near plane
            void frag(v2f i) { }
            ENDCG
        }
    }
    Fallback Off
}
