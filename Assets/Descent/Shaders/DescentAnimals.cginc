// Birds that stand, walk, peck, fly up and come back, all in the vertex shader (Descent/Birds, Descent/BirdShade).
// One mesh holds a group. What each bird does is written in a table (_Motion, half floats, made by
// _Descent/blender/assets/life_animals/motion.py): 1024 columns, 7 rows per bird,
//   0 x y z yaw | 1 head ahead, up, yaw, pitch | 2 pitch, hop, slope ahead, slope to the right | 3 left foot ahead, lift, right foot ahead, lift
//       20 columns per second, the loop of 51.2 s on the ground
//   4 x y z yaw | 5 pitch, bank, wing beat minus its usual rate (turns), beat angle | 6 wings open, wings raised, legs drawn in, tail spread
//       40 columns per second, columns 0-511 the way up to a roof, 512-1023 the way back
// _Fly (from the U# script DescentBirds, in seconds of BirdTime): start of the ground loop, take-off, start of the way back, 10 + heading away from the visitor or 0.
// BirdTime is the time of the server, the same for all visitors, so that everybody sees the same step at the same moment.
// _FlyLag: how late this visitor heard of the take-off and when, the same for the way back. The birds make up for it within 4 s.
// pose.py and clip.py hold the same formulas in Python: change both.
// Mesh: POSITION metres in the frame of a standing bird (x to its right, y up, z ahead; a stretched wing lies flat, measured from the shoulder);
// uv0 = atlas, part (0 body to head, 1 folded wing, 2 stretched wing, 3 leg), weight; uv1 = extra per part; uv2 = place, first row; uv3 = delay, seed, scale, tint.
#ifndef DESCENT_ANIMALS
#define DESCENT_ANIMALS

sampler2D_float _Motion; float4 _Motion_TexelSize;
float4 _Fly;
float4 _FlyLag; float _UdonBirdTime;   // 0 outside play mode
float4 _Neck, _Handle;   // neck base y z, head pivot y z; the two handles of the neck curve
float4 _Hip;             // pivot of the body y z, height of the ankle, tilt of the wing to the standing body (rad)
float4 _Shoulder;        // x y z, length of the arm to the wrist
float4 _Wing;            // span, usual beats per second, size against a pigeon, 0

#define BIRD_COLUMNS 1024.0
#define BIRD_WAY 512.0
#define BIRD_WAY_SECONDS 12.8

float4 BirdRow(float row, float col) { return tex2Dlod(_Motion, float4((col + 0.5) * _Motion_TexelSize.x, (row + 0.5) * _Motion_TexelSize.y, 0, 0)); }

struct BirdState
{
    float3 pos; float yaw;                          // in the space of the object
    float3 head; float headYaw, headPitch;          // head.yz = moved up, ahead
    float pitch, roll, hop, slopeF, slopeS;
    float4 feet;                                    // left ahead, lift, right ahead, lift
    float beat, amp, open, bias, legs, fan;
    float air;                                      // height above the place on the ground
};

float2 BirdRot(float2 yz, float a) { float s, c; sincos(a, s, c); return float2(yz.x * c - yz.y * s, yz.x * s + yz.y * c); }   // + = nose down
float BirdStep(float a, float b, float x) { float t = saturate((x - a) / (b - a)); return t * t * (3 - 2 * t); }

float BirdTime() { return _UdonBirdTime > 0 ? _UdonBirdTime : _Time.y; }
float BirdLag(float2 lag, float t) { return lag.x * (1 - saturate((t - lag.y) / 4.0)); }

BirdState BirdAt(float4 place, float4 own)
{
    BirdState b; float t = BirdTime(), start = _Fly.y + BirdLag(_FlyLag.xy, t) + own.x, home = _Fly.z + BirdLag(_FlyLag.zw, t), land = home + BIRD_WAY_SECONDS, row = place.w;
    float cycle = (t >= land ? t - land : min(t, start) - _Fly.x) * 20.0; cycle = min(cycle - floor(cycle / BIRD_COLUMNS) * BIRD_COLUMNS, BIRD_COLUMNS - 1);   // the last column is not blended with the first
    float4 a0 = BirdRow(row, cycle), a1 = BirdRow(row + 1, cycle), a2 = BirdRow(row + 2, cycle), a3 = BirdRow(row + 3, cycle);
    b.pos = a0.xyz; b.yaw = a0.w; b.head = float3(0, a1.y, a1.x); b.headYaw = a1.z; b.headPitch = a1.w; b.pitch = a2.x; b.hop = a2.y; b.slopeF = a2.z; b.slopeS = a2.w; b.feet = a3;
    b.roll = b.beat = b.amp = b.open = b.bias = b.legs = b.fan = b.air = 0;
    if (t >= start && t < land)
    {
        bool back = t >= home; float u = back ? t - home : t - start, col = clamp(u * 40.0, 0, BIRD_WAY - 1) + (back ? BIRD_WAY : 0);
        float4 f0 = BirdRow(row + 4, col), f1 = BirdRow(row + 5, col), f2 = BirdRow(row + 6, col);
        float w = back ? 0 : 1 - BirdStep(0, 0.2, u), far = back ? 0 : 1 - BirdStep(0, 2.5, u);
        float turn = a0.w - f0.w; turn -= 6.2831853 * floor(turn / 6.2831853 + 0.5);
        b.pos = f0.xyz + a0.xyz * far; b.yaw = f0.w + (back ? 0 : turn * (1 - BirdStep(0, 0.35, u)));
        if (_Fly.w > 0 && !back) { float s, c; sincos(_Fly.w - 10, s, c); b.pos += float3(s, 0, c) * (1.2 * BirdStep(0, 0.8, u) * (1 - BirdStep(1.3, 3.2, u))); }
        float q = (t - start) * 0.7 + own.y * 50, i = floor(q), look = lerp(sin((i - 1) * 12.9898), sin(i * 12.9898), BirdStep(0, 0.08, q - i)) * 0.8 * (1 - f2.x);   // on the roof it looks about
        b.head = lerp(float3(0, -0.119, 0.107) * (f1.x * _Wing.z), b.head, w); b.headYaw = lerp(look, b.headYaw, w); b.headPitch *= w;
        b.pitch = lerp(f1.x, b.pitch, w); b.hop *= w; b.slopeF *= w; b.slopeS *= w;
        float ahead = 0.02 * f2.x * (1 - f2.z) * _Wing.z; b.feet = lerp(float4(ahead, 0, ahead, 0), b.feet, w);
        b.roll = f1.y; b.beat = 6.2832 * (f1.z + _Wing.y * u); b.amp = f1.w; b.open = f2.x; b.bias = f2.y; b.legs = f2.z; b.fan = f2.w; b.air = max(b.pos.y, 0);
    }
    b.pos += place.xyz; return b;
}

float2 BirdBez(float2 p0, float2 h0, float2 h1, float2 p1, float w) { float u = 1 - w; return u * u * u * p0 + 3 * u * u * w * (p0 + h0) + 3 * u * w * w * (p1 - h1) + w * w * w * p1; }

void BirdBody(BirdState b, inout float3 p, inout float3 n) { p.yz = BirdRot(p.yz - _Hip.xy, b.pitch) + _Hip.xy; p.y += b.hop; n.yz = BirdRot(n.yz, b.pitch); }

void BirdPose(BirdState b, inout float3 p, inout float3 n, float part, float w, float4 aux, float scale)
{
    float s, c;
    if (part < 0.5)          // body, neck, head, bill
    {
        p.x *= 1 + 1.9 * b.fan * aux.w; p.y -= 0.15 * b.fan * aux.w * aux.w * _Neck.z;
        float2 rest = BirdBez(_Neck.xy, _Handle.xy, _Handle.zw, _Neck.zw, w), p0 = BirdRot(_Neck.xy - _Hip.xy, b.pitch) + _Hip.xy + float2(b.hop, 0);
        float2 p1 = _Neck.zw + b.head.yz; p1.x += b.slopeF * p1.y * saturate(2 * b.pitch);
        float len = clamp(length(p1 - p0) / length(_Neck.zw - _Neck.xy), 0.6, 1.6), a = lerp(b.pitch, b.headPitch, w);
        float2 way = BirdBez(p0, BirdRot(_Handle.xy, b.pitch) * len, BirdRot(_Handle.zw, b.headPitch) * len, p1, w);
        sincos(b.headYaw * w * w, s, c);
        p.yz = BirdRot(p.yz - rest, a); p.xz = float2(p.x * c + p.z * s, p.z * c - p.x * s); p.yz += way;
        n.yz = BirdRot(n.yz, a); n.xz = float2(n.x * c + n.z * s, n.z * c - n.x * s);
    }
    else if (part < 1.5)     // the folded wings slip into the body when the others open
    {
        p = lerp(p, aux.xyz, BirdStep(0, 0.5, b.open)); BirdBody(b, p, n);
    }
    else if (part < 2.5)     // stretched wings
    {
        float side = sign(aux.x), x = p.x * side, y = p.y, z = p.z, wrist = _Shoulder.w, sb, cb; sincos(b.beat, sb, cb); float up = saturate(cb) * min(b.amp, 1);
        sincos(BirdStep(0.7 * wrist, 1.25 * wrist, x) * (2.1 * (1 - b.open) + 0.85 * up), s, c);      // the hand folds back on the way up
        if (x > 0.7 * wrist) { float dx = x - wrist, dz = z - 0.25 * wrist; x = wrist + dx * c + dz * s; z = 0.25 * wrist + dz * c - dx * s; }
        sincos(0.9 * (1 - b.open) + 0.22 * up, s, c); float2 xz = float2(x * c + z * s, z * c - x * s); x = xz.x; z = xz.y;
        float f1 = b.bias + b.amp * sb, f2 = f1 + 0.5 * b.amp * (sin(b.beat - 1) - 0.3 * sb), s1 = min(x, wrist), s2 = max(x - wrist, 0), twist = 0.45 * cb * b.amp * x / _Wing.x;
        y += z * twist; float f = lerp(f1, f2, BirdStep(0.8 * wrist, 1.2 * wrist, x)), sf, cf, sa, ca, sh, ch; sincos(f, sf, cf); sincos(f1, sa, ca); sincos(f2, sh, ch);
        float3 q = float3(s1 * ca + s2 * ch - y * sf, s1 * sa + s2 * sh + y * cf, z - x * 0.28 * sb * b.amp), m = float3(n.x * side, n.y, n.z - twist);
        m.xy = float2(m.x * cf - m.y * sf, m.y * cf + m.x * sf); q.yz = BirdRot(q.yz, -_Hip.w); m.yz = BirdRot(m.yz, -_Hip.w);
        q = _Shoulder.xyz + q * BirdStep(0, 0.45, b.open); p = float3(q.x * side, q.yz); n = float3(m.x * side, m.yz); BirdBody(b, p, n);
    }
    else                     // legs: the foot belongs to the ground, the top to the body
    {
        float2 foot = p.x > 0 ? b.feet.zw : b.feet.xy; float3 g = p, top = p, nt = n;
        g.yz = BirdRot(p.yz - aux.yz, min(foot.y / (_Hip.z * 3), 1) * 0.7 * (1 - BirdStep(0, 0.5, w))) + aux.yz; g.z += foot.x; g.y += foot.y + b.hop + b.slopeF * g.z + b.slopeS * g.x;
        float3 tuck = float3(0.7 * p.x, 0.3 * p.y + _Hip.x - 0.1 * _Neck.x, 0.3 * p.z + _Hip.y - 0.22 * _Neck.x), nu = n;
        BirdBody(b, top, nt); BirdBody(b, tuck, nu); w = BirdStep(0, 1, w); p = lerp(lerp(g, top, w), tuck, b.legs); n = lerp(n, nt, w);
    }
    sincos(b.roll, s, c); p.y -= _Hip.x; p.xy = float2(p.x * c + p.y * s, p.y * c - p.x * s); p.y += _Hip.x; n.xy = float2(n.x * c + n.y * s, n.y * c - n.x * s);
    sincos(b.yaw, s, c); p.xz = float2(p.x * c + p.z * s, p.z * c - p.x * s); n.xz = float2(n.x * c + n.z * s, n.z * c - n.x * s);
    p = p * scale + b.pos; n = normalize(n);
}
#endif
