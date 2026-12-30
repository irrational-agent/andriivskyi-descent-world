// The panes and the lamp glasses of a parked car in one draw. It is Unity's Standard, mode Transparent, with a map for metal and
// smoothness, pass by pass out of Unity's own files; only the switches that Standard takes from the material are fixed here, so
// that the world file is sure to hold them. What differs between the glasses stands in two tiny pictures with a point for
// each glass, and the corners of the mesh carry the place of their point as texture coordinates (DescentCars.cs).
Shader "Descent/CarGlass"
{
    Properties
    {
        _Color ("Tint of all", Color) = (1,1,1,1)
        [NoScaleOffset] _MainTex ("Tint (RGB, linear), opacity (A)", 2D) = "white" {}
        [NoScaleOffset] _MetallicGlossMap ("Metal (R), smoothness (A)", 2D) = "black" {}
        _GlossMapScale ("Smoothness scale", Range(0,1)) = 1
        // read by Unity's code whether we want it or not; a value nobody declares is nobody's to rely on
        [HideInInspector] _OcclusionMap ("Occlusion", 2D) = "white" {}
        [HideInInspector] _OcclusionStrength ("Occlusion strength", Float) = 1
    }
    CGINCLUDE
        #define UNITY_SETUP_BRDF_INPUT MetallicSetup
        #define _ALPHAPREMULTIPLY_ON 1
        #define _METALLICGLOSSMAP 1
    ENDCG
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-10" }
        LOD 300

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode"="ForwardBase" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            CGPROGRAM
            #pragma target 3.0
            #pragma only_renderers d3d11
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma skip_variants FOG_LINEAR FOG_EXP2 DYNAMICLIGHTMAP_ON
            #pragma vertex vertBase
            #pragma fragment fragBase
            #include "UnityStandardCoreForward.cginc"
            ENDCG
        }

        Pass
        {
            Name "FORWARD_DELTA"
            Tags { "LightMode"="ForwardAdd" }
            Blend One One
            ZWrite Off
            CGPROGRAM
            #pragma target 3.0
            #pragma only_renderers d3d11
            #pragma multi_compile_fwdadd_fullshadows
            #pragma multi_compile_fog
            #pragma skip_variants FOG_LINEAR FOG_EXP2
            #pragma vertex vertAdd
            #pragma fragment fragAdd
            #include "UnityStandardCoreForward.cginc"
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            CGPROGRAM
            #pragma target 3.0
            #pragma only_renderers d3d11
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing
            #pragma vertex vertShadowCaster
            #pragma fragment fragShadowCaster
            #include "UnityStandardShadow.cginc"
            ENDCG
        }
    }
}
