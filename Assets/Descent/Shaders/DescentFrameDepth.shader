// Depth picture and shadow map of every opaque object of the world, and nothing else: one material for all, so the engine can
// join the draws. The pass is the one all these materials used before (their own shaders fall back to Standard). Given to
// the objects by DescentFrame when the world is built or played.
Shader "Descent/FrameDepth"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        UsePass "Standard/ShadowCaster"
    }
}
