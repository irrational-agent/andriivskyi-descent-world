// What Descent/DepthFirst, Descent/DepthShut and Descent/DepthLoose have in common.
#ifndef DESCENT_DEPTH_LAID
#define DESCENT_DEPTH_LAID
#include "UnityCG.cginc"
#define PLAYERS 64
#define LOOSE 0.9995    // the depth that is laid lies this much behind the true one

#if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
    Texture2DArray<float> _CameraDepthTexture;
    #define AT(x, y) _CameraDepthTexture.Load(int4(p + int2(x, y), unity_StereoEyeIndex, 0))
#else
    Texture2D<float> _CameraDepthTexture;
    #define AT(x, y) _CameraDepthTexture.Load(int3(p + int2(x, y), 0))
#endif
float4 _CameraDepthTexture_TexelSize, _UdonDepthFirst, _UdonDepthPlayers[PLAYERS];
float _VRChatMirrorMode, _VRChatCameraMode;    // set by the client, 0 = no mirror, no photo camera

struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
struct v2f
{
    float4 pos : SV_POSITION;
    float3 ray : TEXCOORD0;                      // from the eye to the side of the cube
    nointerpolation float4 ball : TEXCOORD1;     // centre from the eye, radius
    UNITY_VERTEX_OUTPUT_STEREO
};

// Only for the eyes of the visitor, and only with a depth texture of the same size as the picture. Another camera (of an avatar)
// may find the depth texture of the visitor's camera here.
bool Fits()
{
    float3 off = _WorldSpaceCameraPos - _UdonDepthFirst.xyz;
    return _UdonDepthFirst.w > 0 && dot(off, off) < 1 && _VRChatMirrorMode == 0 && _VRChatCameraMode == 0
        && all(abs(_CameraDepthTexture_TexelSize.zw - _ScreenParams.xy) < 1.5);
}

v2f Whole(appdata v)
{
    v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.pos = v.uv.x < 0 && Fits() ? float4(v.vertex.xy, 0.5, 1) : float4(2, 2, 2, 1);
    return o;
}

v2f Ball(appdata v)
{
    v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f, o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.pos = float4(2, 2, 2, 1);
    if (v.uv.x < 0 || !Fits()) return o;
    float4 b = _UdonDepthPlayers[(int)(v.uv.x + 0.5)];
    if (b.w <= 0) return o;
    float3 w = b.xyz + v.vertex.xyz * b.w;
    o.pos = mul(UNITY_MATRIX_VP, float4(w, 1)); o.ray = w - _WorldSpaceCameraPos; o.ball = float4(b.xyz - _WorldSpaceCameraPos, b.w);
    return o;
}
#endif
