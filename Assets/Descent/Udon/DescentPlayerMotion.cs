using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

/// How fast the visitor moves. VRChat's own speeds (walk 2 m/s, run 4 m/s) are too slow for a street of this length,
/// so the full speeds are about three times higher. The visitor does not get them at once: the first step is taken at
/// `startFactor` of the full speed, and while they keep moving the speed grows smoothly to the full one in `accelTime`
/// seconds. A short step near a bench or a railing therefore stays slow and exact. After a stop the speed falls back in
/// `decelTime` seconds, so a brief pause does not start the run-up again from zero.
/// "Moving" is read from the visitor's own horizontal velocity, which works the same for a keyboard, a gamepad and a
/// VR thumbstick. On a keyboard VRChat uses the walk speed (Shift switches to the run speed); a VR thumbstick uses
/// the run speed only.
/// The values come from _Descent/scene.json "player" (DescentPlayer.Apply).
[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class DescentPlayerMotion : UdonSharpBehaviour
{
    public float walkSpeed = 6f;
    public float runSpeed = 10f;
    public float strafeSpeed = 6f;
    public float jumpImpulse = 3f;
    public float startFactor = 0.33f;
    public float accelTime = 1.2f;
    public float decelTime = 0.35f;

    private VRCPlayerApi _player;
    private bool _ready;
    private float _ramp;            // 0 = standing, 1 = full speed
    private float _applied = -1f;   // the factor the speeds were last set with

    public override void OnPlayerJoined(VRCPlayerApi player)
    {
        if (!Utilities.IsValid(player) || !player.isLocal) return;
        _player = player;
        _ready = true;
        _applied = -1f;
        _Apply();
        // another object of the scene may set speeds in its own Start: set ours once more when all have run
        SendCustomEventDelayedSeconds(nameof(_Again), 2f);
    }

    /// Underscore prefix: Udon refuses this event from the network.
    public void _Again()
    {
        _applied = -1f;
        _Apply();
    }

    private void Update()
    {
        if (!_ready || !Utilities.IsValid(_player)) return;
        Vector3 v = _player.GetVelocity();
        bool moving = v.x * v.x + v.z * v.z > 0.0225f;   // faster than 0.15 m/s over the ground
        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        if (moving) _ramp = Mathf.Min(1f, _ramp + dt / Mathf.Max(0.05f, accelTime));
        else _ramp = Mathf.Max(0f, _ramp - dt / Mathf.Max(0.05f, decelTime));
        _Apply();
    }

    public void _Apply()
    {
        if (!Utilities.IsValid(_player)) return;
        float s = _ramp * _ramp * (3f - 2f * _ramp);   // ease in and out
        float k = startFactor + (1f - startFactor) * s;
        if (Mathf.Abs(k - _applied) < 0.004f) return;
        _applied = k;
        _player.SetWalkSpeed(walkSpeed * k);
        _player.SetRunSpeed(runSpeed * k);
        _player.SetStrafeSpeed(strafeSpeed * k);
        _player.SetJumpImpulse(jumpImpulse);
    }
}
