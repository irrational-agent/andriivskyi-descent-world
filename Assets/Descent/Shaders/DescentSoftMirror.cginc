#ifndef DESCENT_SOFT_MIRROR
#define DESCENT_SOFT_MIRROR
// The mirror light of grass, small leaves and bark. All of them are rough, so what they mirror is a wide blur of the
// surroundings, and the ambient light of the place in the direction of the mirror ray is the same blur. It replaces the
// reflection probe: neighbouring plants lie in the boxes of different probes, and the engine cannot draw objects with
// different probes together, so a lawn took one draw for each tuft (161 of 733 in the view from the spawn). The plants are
// switched to "no reflection probe" by DescentFrame.
inline half3 SoftMirror(half3 n, half3 viewDir, float3 worldPos)
{
    half4 r = half4(reflect(-viewDir, n), 1.0);
#if UNITY_LIGHT_PROBE_PROXY_VOLUME
    if (unity_ProbeVolumeParams.x == 1.0) return max(0.0, SHEvalLinearL0L1_SampleProbeVolume(r, worldPos));
#endif
    return max(0.0, ShadeSH9(r));
}

inline void SoftMirrorGI(SurfaceOutputStandard s, UnityGIInput data, inout UnityGI gi)
{
    gi = UnityGlobalIllumination(data, s.Occlusion, s.Normal);
#if defined(UNITY_PASS_FORWARDBASE)
    gi.indirect.specular = SoftMirror(s.Normal, data.worldViewDir, data.worldPos) * s.Occlusion;
#endif
}
#endif
