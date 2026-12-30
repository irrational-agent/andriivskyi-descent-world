// Lays the depth of the finished picture under the opaque things before they are drawn.
//
// The camera has a depth texture (the mist and the shadows need it), so the depth of every pixel is known before the
// first thing gets its colour. Unity still starts the colours with an empty depth buffer: a tree is shaded leaf by leaf, and most
// of it is covered again. With the known depth in place the card throws hidden pixels away before it shades them.
//
// Five steps, by queue:
//   100  this shader lays the exact depth and marks the pixel in the stencil buffer (bit 128);
//   110  Descent/Leaves draws the leaves that have exactly this depth. The air between the leaves, which lies nearer than what is seen,
//        is thrown away unshaded as well as what is hidden;
//   120  Descent/DepthShut puts the marked pixels right before the eye, so that nothing can be drawn there;
//   121  Descent/LeavesFree draws the leaves as ever, in the pixels that are left;
//   130  Descent/DepthLoose moves the known depth a little behind the true one and takes the marks away. For all other things the
//        usual depth test decides what is seen, as before; nobody else has to hit the depth to the last bit, and avatars find no marks.
// A picture with several samples per pixel gets the loose depth at once and no marks: its samples have depths of their own.
//
// Avatars are the exception. Many of their shaders write a depth where they show no colour, or let the eyes shine through the
// hair. Nothing is laid near the visitor (_UdonDepthFirst.w) and inside a ball round every other player (_UdonDepthPlayers: centre,
// radius), so avatars are drawn exactly as in a world without this. The numbers come from DescentDepthFirst (Udon); without it nothing is drawn.
//
// The mesh: four corners of the picture (uv.x = -1), then a cube of corners -1..1 for every player (uv.x = number).
Shader "Descent/DepthFirst"
{
    Properties
    {
        // Seen only where a sample of an anti-aliased pixel gets nothing at all: a gap between leaves thinner than a pixel.
        [HDR] _Fill ("Colour of what is left empty", Color) = (0.15,0.16,0.08,1)
    }
    SubShader
    {
        Tags { "Queue"="Background-900" "RenderType"="Opaque" "IgnoreProjector"="True" "DisableBatching"="True" "ForceNoShadowCasting"="True" }
        ColorMask RGB
        ZWrite On ZTest Always Cull Off

        CGINCLUDE
        #include "DescentDepthLaid.cginc"
        float4 _Fill;
        ENDCG

        // one sample per pixel: the exact depth, and the mark; no gaps, so no colour
        Pass
        {
            ColorMask 0
            Stencil { Ref 128 WriteMask 128 Comp Always Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            v2f vert(appdata v) { return Whole(v); }
            float frag(v2f i) : SV_Depth
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                int2 p = int2(i.pos.xy); float d = AT(0, 0);
                if (GetRenderTargetSampleCount() > 1 || LinearEyeDepth(d) < _UdonDepthFirst.w) discard;
                return d;
            }
            ENDCG
        }

        // Several samples per pixel. One may show something farther at the edge of the pixel than in its middle. Through the thin gaps of grass and
        // crowns shows what stands right behind them, so the depth is laid 1 % of the way farther back there.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            float _UdonDepthSamples;    // 1 = the script says that there is one sample: the pass is spared. Whatever it says, the picture itself decides.
            v2f vert(appdata v) { v2f o = Whole(v); if (_UdonDepthSamples == 1) o.pos = float4(2, 2, 2, 1); return o; }
            void frag(v2f i, out float4 colour : SV_Target, out float depth : SV_Depth)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                colour = _Fill; depth = 0;
                if (GetRenderTargetSampleCount() == 1) discard;
                int2 p = int2(i.pos.xy); float d = AT(0, 0);
                d = min(d, min(min(AT(-1, 0), AT(1, 0)), min(AT(0, -1), AT(0, 1))));
                d = min(d, min(min(AT(-1, -1), AT(1, -1)), min(AT(-1, 1), AT(1, 1)))) * 0.99;
                depth = LinearEyeDepth(d) < _UdonDepthFirst.w ? 0 : d * LOOSE;
            }
            ENDCG
        }

        // the players: what stands inside the ball gets neither depth nor mark
        Pass
        {
            Stencil { Ref 0 WriteMask 128 Comp Always Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma only_renderers d3d11
            #pragma multi_compile_instancing
            v2f vert(appdata v) { return Ball(v); }
            void frag(v2f i, out float4 colour : SV_Target, out float depth : SV_Depth)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                int2 p = int2(i.pos.xy); float d = AT(0, 0); colour = _Fill; depth = 0;
                float3 q = i.ray * (LinearEyeDepth(d) / dot(i.ray, -UNITY_MATRIX_V[2].xyz)) - i.ball.xyz;
                if (dot(q, q) > i.ball.w * i.ball.w) discard;
            }
            ENDCG
        }
    }
    Fallback Off
}
