// The fifth step of Descent/DepthFirst, after all leaves: in the marked pixels the depth of the picture comes back, a little farther, and the marks go.
Shader "Descent/DepthLoose"
{
    SubShader
    {
        Tags { "Queue"="Background-870" "RenderType"="Opaque" "IgnoreProjector"="True" "DisableBatching"="True" "ForceNoShadowCasting"="True" }
        Pass
        {
            ColorMask 0
            ZWrite On ZTest Always Cull Off
            Stencil { Ref 128 ReadMask 128 WriteMask 128 Comp Equal Pass Zero }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            #include "DescentDepthLaid.cginc"
            v2f vert(appdata v) { return Whole(v); }
            float frag(v2f i) : SV_Depth { UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i); int2 p = int2(i.pos.xy); return AT(0, 0) * LOOSE; }
            ENDCG
        }
    }
    Fallback Off
}
