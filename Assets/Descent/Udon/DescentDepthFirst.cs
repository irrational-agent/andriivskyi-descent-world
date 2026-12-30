using UdonSharp;
using UnityEngine;
using VRC.SDK3.Rendering;
using VRC.SDKBase;

/// Tells the shader Descent/DepthFirst where the visitor's eyes and the other players are. The shader lays the known depth of the
/// picture under everything before it is drawn, so that hidden leaves and walls cost nothing, but it keeps away from avatars.
[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class DescentDepthFirst : UdonSharpBehaviour
{
    private const int MAX = 64;   // PLAYERS in the shader
    public int perFrame = 6;      // players looked at in one frame; the balls are large enough for a few frames of running

    private VRCPlayerApi[] _others = new VRCPlayerApi[MAX];
    private Vector4[] _balls = new Vector4[MAX];
    private int _count, _next, _idEye, _idBalls;
    private float _near = 2.2f;
    private VRCPlayerApi _me;
    private VRCCameraSettings _screen;

    private void Start()
    {
        _idEye = VRCShader.PropertyToID("_UdonDepthFirst");
        _idBalls = VRCShader.PropertyToID("_UdonDepthPlayers");
        _me = Networking.LocalPlayer;
        _screen = VRCCameraSettings.ScreenCamera;
        VRCShader.SetGlobalVectorArray(_idBalls, _balls);
        OnVRCQualitySettingsChanged();
    }

    // Samples per pixel. The shader looks at the picture itself as well; this only spares it a look at every pixel.
    public override void OnVRCQualitySettingsChanged()
    {
        VRCShader.SetGlobalFloat(VRCShader.PropertyToID("_UdonDepthSamples"), Mathf.Max(1, VRCQualitySettings.AntiAliasing));
    }

    private void OnDisable()
    {
        VRCShader.SetGlobalVector(_idEye, Vector4.zero);
    }

    public override void OnPlayerJoined(VRCPlayerApi player) { _List(null); }
    public override void OnPlayerLeft(VRCPlayerApi player) { _List(player); }

    private void _List(VRCPlayerApi gone)
    {
        int n = VRCPlayerApi.GetPlayerCount();
        VRCPlayerApi[] all = new VRCPlayerApi[n];
        VRCPlayerApi.GetPlayers(all);
        _count = 0;
        for (int i = 0; i < n && _count < MAX; i++)
        {
            VRCPlayerApi p = all[i];
            if (!Utilities.IsValid(p) || p.isLocal || p == gone) continue;
            _others[_count] = p;
            _balls[_count] = _Ball(p);
            _count++;
        }
        for (int i = _count; i < MAX; i++) _balls[i] = Vector4.zero;
        _next = 0;
        VRCShader.SetGlobalVectorArray(_idBalls, _balls);
    }

    // A ball round the middle of the body: 2.9 m for an avatar with its eyes at 1.6 m, room for tails, wings and a few frames of running.
    private Vector4 _Ball(VRCPlayerApi p)
    {
        Vector3 at = p.GetPosition();
        float eye = Mathf.Clamp(p.GetAvatarEyeHeightAsMeters(), 0.2f, 30f);
        return new Vector4(at.x, at.y + 0.6f * eye, at.z, 1.3f + eye);
    }

    public override void PostLateUpdate()
    {
        Vector3 e = _screen.Position;
        VRCShader.SetGlobalVector(_idEye, new Vector4(e.x, e.y, e.z, _near));
        if (_count == 0) return;
        int n = Mathf.Min(perFrame, _count);
        for (int k = 0; k < n; k++)
        {
            if (_next >= _count) _next = 0;
            VRCPlayerApi p = _others[_next];
            if (Utilities.IsValid(p)) _balls[_next] = _Ball(p);
            _next++;
        }
        VRCShader.SetGlobalVectorArray(_idBalls, _balls);
    }

    public override void OnAvatarEyeHeightChanged(VRCPlayerApi player, float before)
    {
        if (Utilities.IsValid(player) && player.isLocal) _near = Mathf.Max(1.5f, 0.3f + 1.2f * player.GetAvatarEyeHeightAsMeters());
    }
}
