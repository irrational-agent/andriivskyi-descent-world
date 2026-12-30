// Wind in hanging fabric, for the vertex shader. What may move, and how far, is worked out beforehand from the shape of the
// models (_Descent/blender/assets/life_cloth/weights.py) and laid into the meshes at import (DescentCloth.cs):
//   TEXCOORD3.xy, TEXCOORD4.x = the way of this corner in a full gust, metres, along the tangent, the bitangent and the normal.
//     The direction is told by the axes of the surface, so it survives static batching and any turn of the object, and the
//     front, the back and the hem of a sheet, whose normals differ, still go the same way;
//   TEXCOORD4.y = -(1 + row of ClothKind + phase (0..0.99)). A flag keeps the wave itself in the phase (it must run from the pole to
//     the free end, whichever way the flag hangs), and its direction is the one whose left hand points away from the pole.
// Only corners with a value below -1 move: Unity hands a mesh without these channels its first UV instead of zeros, and a
// bicycle in the same material began to dance.
// The same formulas in Python, for the proof pictures: _Descent/blender/assets/life_cloth/wind.py. Change both.
#ifndef DESCENT_CLOTH
#define DESCENT_CLOTH

static const float2 ClothWindDir = float2(0.9345, 0.3560);   // the way the fluff of Descent/Motes drifts: from the west-south-west
static const float ClothWindSpeed = 2.6;                      // m/s, gusts wander over the street with it
// x swing (rad/s), y share of the travelling wave, z its length (m), w wind that is always there (0..1)
static const float4 ClothKind[6] =
{
    float4(3.5, 0.30, 0.62, 0.05),   // 0 shirts, towels, scarves: pendulums of some 0.8 m
    float4(4.7, 0.55, 0.58, 0.06),   // 1 free edges: valances, table cloths under the edge of the table
    float4(1.7, 0.40, 1.50, 0.05),   // 2 walls of tents, banners
    float4(8.0, 0.70, 0.80, 0.04),   // 3 taut roofs: a tremble of some millimetres
    float4(2.1, 0.75, 1.05, 0.30),   // 4 flags
    float4(1.9, 0.00, 1.00, 0.08)    // 5 cables with their lamps
};

// 0 = calm, 1 = full gust. Three waves of different length run down the wind, a slow one makes livelier and quieter
// minutes; most of the time their sum stays under the threshold and the street is still.
float ClothGust(float2 p, float t)
{
    float s = dot(p, ClothWindDir), c = dot(p, float2(-ClothWindDir.y, ClothWindDir.x)), a = t * ClothWindSpeed;
    float g = sin((s - a) * 0.170 + 0.7 * sin(c * 0.217 + 1.3)) + 0.7 * sin((s - 0.8 * a) * 0.103 + c * 0.07 + 2.1) + 0.35 * sin((s - 1.25 * a) * 0.370 - c * 0.11)
            + 0.6 * sin(0.051 * t - 0.009 * s + 0.4 * sin(0.0173 * t));
    return smoothstep(0.15, 1.85, g);
}

// wpos and n in the world; way = TEXCOORD3/4 turned into the world (metres), code = TEXCOORD4.y
void ClothMove(inout float3 wpos, inout float3 n, float3 way, float code, float strength, float t)
{
    if (code > -0.999) return;
    code = -code - 1.0;
    float w = length(way);
    if (w < 1e-5 || strength <= 0.0) return;
    float3 d = way / w; w *= strength;
    float4 k = ClothKind[(int)clamp(floor(code), 0.0, 5.0)];
    float k0 = floor(code), at = dot(wpos.xz, float2(0.31, 0.47)), wave = frac(code) * 6.2832;
    float ph = k0 == 4.0 ? at : wave + at * (k0 == 5.0 ? 0.15 : 1.0);   // a cable swings as one
    float g = max(ClothGust(wpos.xz, t), k.w);
    // the wind leans the sheet to its side and lets it swing back; two tones so that no swing is like the last one
    float swing = 0.45 * dot(d.xz, ClothWindDir) + 0.55 * (0.62 * sin(k.x * t + ph) + 0.38 * sin(1.37 * k.x * t + 2.1 * ph));
    // a wave runs along the sheet and down to the free edge
    float3 kv = (k0 == 4.0 ? cross(float3(0, 1, 0), d) * 0.97 - float3(0, 0.24, 0) : float3(0.86, -0.34, -0.38)) * (6.2832 / k.z);
    float arg = (k0 == 4.0 ? wave : dot(kv, wpos) + ph) - (1.0 + 0.9 * k.x) * t, sn, cs;
    sincos(arg, sn, cs);
    wpos += d * (w * g * ((1.0 - k.y) * swing + k.y * sn));
    // the normal of the bent surface; the swing itself tilts the sheet by a few degrees
    float3 grad = (kv - d * dot(kv, d)) * (w * g * k.y * cs);
    grad.y -= (1.0 - k.y) * g * swing * min(w * 2.2, 0.06) * (k0 < 3.0 ? 1.0 : 0.0);
    n = normalize(n - grad * dot(d, n));
}

// for surface shaders: moves vertex and normal of the object, in every pass but the one that bakes light
#define DESCENT_CLOTH_VERTEX(v, strength) \
{ \
    float3 cN = UnityObjectToWorldNormal(v.normal), cT = UnityObjectToWorldDir(v.tangent.xyz); \
    float3 cB = cross(cN, cT) * (v.tangent.w * unity_WorldTransformParams.w); \
    float3 cP = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1.0)).xyz; \
    ClothMove(cP, cN, cT * v.cloth0.x + cB * v.cloth0.y + cN * v.cloth1.x, v.cloth1.y, strength, _Time.y); \
    v.vertex.xyz = mul(unity_WorldToObject, float4(cP, 1.0)).xyz; \
    v.normal = normalize(mul(cN, (float3x3)unity_ObjectToWorld)); \
}
#endif
