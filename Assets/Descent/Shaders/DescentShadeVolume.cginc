// Light in the shade of a wood, for leaves, bark and grass.
// The light probes of a plant stand above its crown or outside the wood and know nothing of the plants around, so a whole grove was
// lit as if each tree stood alone in a field. A 3D texture (shade_volume.png, tools/shade_volume.sh) holds the brightness that comes
// through the leaves of all other plants, past houses and from the lit ground and walls. The colour stays that of the probe.
#ifndef DESCENT_SHADE_VOLUME
#define DESCENT_SHADE_VOLUME

sampler3D _ShadeVol;        // x = east, y = north, slices upwards; R mean / 0.75, GBA (east, up, north) where the light comes from, 0.5 = none
float4 _VolMin, _VolSize;   // corner, 1 = volume is set; size, brightness of the open sky from above
half _Neighbours;           // 0 = off, below 1 softer than computed

// for the vertex shader; x < 0: outside
float4 ShadeAt(float3 wpos)
{
    float3 u = (wpos - _VolMin.xyz) / _VolSize.xyz;
    if (_VolMin.w < 0.5 || any(u <= 0) || any(u >= 1)) return float4(-1, 0, 0, 0);
    float4 t = tex3Dlod(_ShadeVol, float4(u.xzy, 0));
    if (t.r <= 0) return float4(-1, 0, 0, 0);   // no texture in the material: better the old light than black
    return float4(t.r * 0.75, t.gba * 2.0 - 1.0);
}

// what is left of the probe's light on a face turned to n
half3 Neighbours(half3 probe, half4 vol, half3 n)
{
    if (vol.x < 0) return 1;
    half r = max(vol.x * (1.0 + dot(vol.yzw, n)), 0.004) * _VolSize.w / max(dot(probe, half3(0.2126, 0.7152, 0.0722)), 0.01);
    r = pow(min(r, 1.3), 0.94 * _Neighbours);
    return half3(r, r, r * (0.96 + 0.04 * r));
}
#endif
