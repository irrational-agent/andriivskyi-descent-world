using UdonSharp;
using UnityEngine;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

/// Lets the birds of a group fly up when a visitor comes near and calls them back when nobody has been near for a while.
/// The flight itself is drawn by the shader (DescentAnimals.cginc). All visitors see the same birds do the same thing:
///  - The clock of the shader is the time of the VRChat server (_UdonBirdTime, every frame), counted from a whole number of ground
///    loops, so the walking and pecking is the same everywhere without a word over the network. (The counter of the server overflows
///    every 49.7 days. Who joins after that sees birds that have not flown yet 4 s apart from the others; flights stay right.)
///  - What is sent is the number of the flight, the server time of the take-off, that of the way back and the direction.
/// Everybody looks after himself only: whoever comes near a group puts it up at once and tells the others (event Told, nobody needs to
/// own anything for that). For them the birds start when the news arrives and catch up within four seconds (_FlyLag). The owner of this
/// object calls the birds back; if he does not, the others do.
/// Two visitors may put up a group in the same moment, and somebody whose connection hangs may do so later. So there is one order for
/// everybody: the higher number wins, then the earlier take-off, then the earlier way back. Whoever was cut off sees his birds jump, nobody else.
/// Who joins later gets the synced copy, which only the owner writes. Whoever knows better than that copy says so.
/// Filled by DescentAnimals.Build (editor) from _Descent/life_animals.json.
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class DescentBirds : UdonSharpBehaviour
{
    public Renderer[] rends;       // renderers of all groups one after another
    public int[] rendStart;        // group -> first renderer; one entry more than there are groups
    public Vector3[] homes;        // where the birds stand, all groups one after another
    public int[] homeStart;        // group -> first home; one entry more
    public float[] scare;          // m: closer than this to a bird puts the group up
    public float[] calm;           // m: nobody closer than this lets it come back
    public float[] awayMin, awayMax;   // s on the roof
    public AudioSource[] wings;    // one per group: wing beats at take-off, softer at landing; may be empty
    public float wingsLoud = 0.5f;
    public float way = 12.8f;      // s, length of the way up and of the way back in the table
    public float loop = 51.2f;     // s, length of the loop on the ground in the table

    // number of the flight; server time in ms, 0 = never flown, or nobody has called them back yet
    [UdonSynced] private int[] _netNum = new int[0];
    [UdonSynced] private int[] _netOff = new int[0];
    [UdonSynced] private int[] _netBack = new int[0];
    [UdonSynced] private byte[] _netAway = new byte[0];     // direction away from the visitor, 256 steps

    private const int Lead = 700;          // ms between calling them back and the start, longer than the news travels
    private const int Patience = 12000;    // ms after which another visitor does what the owner has not done; a connection that hangs longer is gone
    private const int Repeat = 30000;      // ms after which the owner writes the copy again
    private const float Late = 3f;         // s: who hears of a take-off later than this sees the birds where they are by now

    private int _n, _zero, _wayMs, _timeId, _sent, _speak;
    private double _t;                     // s, what the shaders see
    private bool _ready, _stale;           // stale: the synced copy does not have the latest
    private bool[] _behind;                // somebody may know less than is known here: say it at _speak
    private bool _live;                    // the server has told the time at least once
    private int _wary;                     // who has just arrived scares nobody until he had time to hear what the birds are doing
    private int[] _num, _off, _back, _away, _until;
    private int[] _side;                   // direction shown here; differs from _away for two visitors at once, so that no bird jumps
    private float[] _clock;                // s: start of the ground loop the group is in or took off from
    private Vector4[] _lag;
    private Vector3[] _mid;
    private float[] _reach;                // m from _mid to the farthest home
    private VRCPlayerApi[] _all;
    private MaterialPropertyBlock _block;

    private void Start()
    {
        _n = scare.Length; _wayMs = Mathf.RoundToInt(way * 1000f);
        _num = new int[_n]; _side = new int[_n]; _off = new int[_n]; _back = new int[_n]; _away = new int[_n]; _until = new int[_n]; _behind = new bool[_n]; _clock = new float[_n]; _lag = new Vector4[_n]; _mid = new Vector3[_n]; _reach = new float[_n];
        _all = new VRCPlayerApi[100];
        _block = new MaterialPropertyBlock();
        _timeId = VRCShader.PropertyToID("_UdonBirdTime");
        for (int g = 0; g < _n; g++)
        {
            Vector3 sum = Vector3.zero;
            int a = homeStart[g], b = homeStart[g + 1];
            for (int i = a; i < b; i++) sum += homes[i];
            _mid[g] = sum / Mathf.Max(1, b - a);
            for (int i = a; i < b; i++) _reach[g] = Mathf.Max(_reach[g], Vector3.Distance(homes[i], _mid[g]));
        }
        SendCustomEventDelayedSeconds(nameof(_Look), 1f);
    }

    // ------------------------------------------------------------------ the common clock
    private int _Now()
    {
        int ms = Networking.GetServerTimeInMilliseconds();
        if (ms != 0) _live = true;
        return _live ? ms : Mathf.RoundToInt(Time.timeSinceLevelLoad * 1000f) + 1;      // no server yet
    }

    /// Server time to seconds of the shaders. The difference stays right when the counter of the server overflows.
    private float _T(int ms) { return (ms - _zero) * 0.001f; }

    private void Update()
    {
        if (!_ready) return;
        float dt = Time.unscaledDeltaTime;                 // deltaTime is cut short after a hitch
        _t += dt;
        double e = (_Now() - _zero) * 0.001 - _t;
        if (e > 3600.0 || e < -3600.0) { _ready = false; return; }      // the first time was not that of the server: begin again
        // the counter of the server moves in steps and is corrected now and then: follow it softly
        if (e > 1.0 || e < -1.0) _t += e; else _t += dt * Mathf.Clamp((float)e, -0.2f, 0.2f);
        VRCShader.SetGlobalFloat(_timeId, (float)_t);
    }

    // ------------------------------------------------------------------ four times a second
    /// Underscore prefix: Udon refuses this event from the network.
    public void _Look()
    {
        SendCustomEventDelayedSeconds(nameof(_Look), 0.25f);
        VRCPlayerApi me = Networking.LocalPlayer;
        if (!Utilities.IsValid(me) || (!_ready && !Networking.IsNetworkSettled && Time.timeSinceLevelLoad < 40f)) return;
        int now = _Now();
        if (!_ready)
        {
            int loopMs = Mathf.RoundToInt(loop * 1000f);
            _zero = now - ((now % loopMs) + loopMs) % loopMs - loopMs;      // so _t is never 0
            _t = _T(now); _ready = true;
            VRCShader.SetGlobalFloat(_timeId, (float)_t);
            for (int g = 0; g < _n; g++) _Forget(g);
            _sent = now - Repeat - 1; _speak = now;        // the time of the server may be negative
            _wary = now + (VRCPlayerApi.GetPlayerCount() > 1 ? 2500 : 0);
            _Merge(now);           // what arrived before; the others are asked for what this visitor has missed
            if (VRCPlayerApi.GetPlayerCount() > 1) SendCustomNetworkEvent(NetworkEventTarget.Others, nameof(Ask));
        }
        Vector3 at = me.GetPosition();
        Vector3 soon = at + me.GetVelocity() * 0.35f;      // somebody who runs is noticed earlier
        bool mine = Networking.IsOwner(gameObject), flown = false, speak = now - _speak >= 0;
        for (int g = 0; g < _n; g++)
        {
            if (_off[g] != 0 && _off[g] - now > 10000)     // the clock was wrong when this was written
                _Forget(g);
            int s = _State(g, now);
            if (s == 0)
            {
                if (now - _wary >= 0 && _Near(g, at, soon) <= scare[g])
                {
                    Vector3 d = _mid[g] - at;
                    int away = Mathf.RoundToInt((Mathf.Atan2(d.x, d.z) + Mathf.PI) / (2f * Mathf.PI) * 256f) & 255;
                    _Adopt(g, _num[g] + 1, _Not0(now), 0, away, now);
                    _Say(g, mine, now);
                }
            }
            else if (_back[g] == 0)
            {
                int over = now - _until[g];
                if (over >= (mine ? 0 : Patience))
                {
                    if (_Anybody(g) < calm[g]) _until[g] = now + 3000;
                    else { _Adopt(g, _num[g], _off[g], _Not0(now + Lead), _away[g], now); _Say(g, mine, now); }
                }
            }
            if (_behind[g] && speak) _Say(g, true, now);
            if (_off[g] != 0) flown = true;
        }
        if (mine && flown && now - _sent > (_stale ? 200 : Repeat) && VRCPlayerApi.GetPlayerCount() > 1)
        {
            _sent = now; _stale = false;
            _Pack();
            RequestSerialization();
        }
    }

    private void _Forget(int g)
    {
        _num[g] = 0; _off[g] = 0; _back[g] = 0; _behind[g] = false;
        _clock[g] = -17f;          // as in the materials: the loop starts in the middle
        _lag[g] = Vector4.zero;
        _Tell(g);
    }

    private int _Not0(int ms) { return ms == 0 ? 1 : ms; }

    /// 0 on the ground, 1 up on the roof or on the way there, 2 on the way back
    private int _State(int g, int now)
    {
        if (_off[g] == 0) return 0;
        if (_back[g] == 0 || now - _back[g] < 0) return 1;
        return now - _back[g] < _wayMs ? 2 : 0;
    }

    /// Takes over the times of a group, from here or from the network, and shows them.
    private void _Adopt(int g, int num, int off, int back, int away, int now)
    {
        _stale = true;
        if (num != _num[g] && _off[g] != 0 && _back[g] != 0) _clock[g] = _T(_back[g]) + way;      // where they walked until now
        if (off != _off[g])
        {
            float t = (float)_t, to = _T(off), behind = t - to;           // for these birds the flight begins now
            bool same = num == _num[g] && _State(g, now) == 1;             // up already: two visitors at once, the flight goes on
            if (same) behind = _T(_off[g]) + _lag[g].x * (1f - Mathf.Clamp01((t - _lag[g].y) / 4f)) - to;
            if (behind > Late || behind < -Late) behind = 0f;
            _lag[g] = new Vector4(behind, t, 0f, 0f);
            int dice = (off ^ (off >> 9)) & 1023;          // the same number for everybody
            _until[g] = off + _wayMs + Mathf.RoundToInt(Mathf.Lerp(awayMin[g], awayMax[g], dice / 1023f) * 1000f);
            if (!same) { _side[g] = away; if (now - off < 2500) _Beat(g, 0f, wingsLoud); }
            _off[g] = off; _back[g] = 0;
        }
        _num[g] = num; _away[g] = away;
        if (back != _back[g])
        {
            float behind = (float)_t - _T(back);
            Vector4 lag = _lag[g]; lag.z = behind > 0f && behind < Late ? behind : 0f; lag.w = (float)_t; _lag[g] = lag;
            float wait = way - 2.2f + (back - now) * 0.001f;
            if (wait > 0f) _Beat(g, wait, wingsLoud * 0.3f);
            _back[g] = back;
        }
        _Tell(g);
    }

    private void _Tell(int g)
    {
        bool flown = _off[g] != 0;
        _block.SetVector("_Fly", new Vector4(_clock[g], flown ? _T(_off[g]) : 1e9f, _back[g] != 0 ? _T(_back[g]) : 2e9f, 10f + _side[g] / 256f * 2f * Mathf.PI - Mathf.PI));
        _block.SetVector("_FlyLag", _lag[g]);
        for (int i = rendStart[g]; i < rendStart[g + 1]; i++)
            if (rends[i] != null) rends[i].SetPropertyBlock(_block);
    }

    // ------------------------------------------------------------------ network
    /// Tells the others about a group. Events get lost now and then: unless the copy of the owner shows that he has heard it, it is said again.
    private void _Say(int g, bool once, int now)
    {
        _behind[g] = !once;
        if (!once) _speak = now + Random.Range(2000, 3000);
        if (VRCPlayerApi.GetPlayerCount() > 1) SendCustomNetworkEvent(NetworkEventTarget.Others, nameof(Told), g, _num[g], _off[g], _back[g], _away[g]);
    }

    /// Another visitor put a group up or called it back.
    [NetworkCallable(20)]
    public void Told(int g, int num, int off, int back, int away)
    {
        if (_ready && g >= 0 && g < _n) _Hear(g, num, off, back, away & 255, _Now());
    }

    /// Somebody has just arrived; events sent while the world was loading there are lost. One answer is enough: who hears it keeps quiet.
    [NetworkCallable(20)]
    public void Ask()
    {
        if (!_ready) return;
        for (int g = 0; g < _n; g++) if (_off[g] != 0) _behind[g] = true;
        _speak = _Now() + Random.Range(100, 1500); _stale = true;
    }

    /// The one order for everybody, see above. Whoever tells less than is known here is corrected after a moment, unless somebody else does.
    private void _Hear(int g, int num, int off, int back, int away, int now)
    {
        if (off != 0 && off - now > 10000) return;         // from a clock that is wrong
        int d = num - _num[g];
        if (d == 0) d = _Earlier(off, _off[g]);
        if (d == 0) d = _Earlier(back, _back[g]);
        if (d >= 0) _behind[g] = false;
        if (d > 0) _Adopt(g, num, off, back, away, now);
        else if (d < 0 && !_behind[g]) { _behind[g] = true; _speak = now + Random.Range(500, 2000); }
    }

    /// 1: a is earlier than b, -1: later. 0 as a time means "not yet" and comes last.
    private int _Earlier(int a, int b)
    {
        if (a == b) return 0;
        if (b == 0) return 1;
        if (a == 0) return -1;
        return a - b < 0 ? 1 : -1;
    }

    private void _Pack()
    {
        if (_netNum.Length != _n || _netOff.Length != _n || _netBack.Length != _n || _netAway.Length != _n) { _netNum = new int[_n]; _netOff = new int[_n]; _netBack = new int[_n]; _netAway = new byte[_n]; }
        for (int g = 0; g < _n; g++) { _netNum[g] = _num[g]; _netOff[g] = _off[g]; _netBack[g] = _back[g]; _netAway[g] = (byte)_away[g]; }
    }

    public override void OnPreSerialization() { if (_ready) _Pack(); }

    public override void OnPostSerialization(SerializationResult result) { if (!result.success) _stale = true; }

    public override void OnDeserialization() { if (_ready) _Merge(_Now()); }

    /// The owner has left: the new one writes the copy from what he knows.
    public override void OnOwnershipTransferred(VRCPlayerApi player) { _stale = true; }

    private void _Merge(int now)
    {
        if (_netNum.Length != _n || _netOff.Length != _n || _netBack.Length != _n || _netAway.Length != _n) return;
        for (int g = 0; g < _n; g++) _Hear(g, _netNum[g], _netOff[g], _netBack[g], _netAway[g], now);
    }

    // ------------------------------------------------------------------ sound and distance
    private void _Beat(int g, float after, float loud)
    {
        if (wings == null || g >= wings.Length || wings[g] == null) return;
        wings[g].Stop();
        wings[g].volume = loud; wings[g].pitch = Random.Range(0.94f, 1.06f);
        if (after > 0f) wings[g].PlayDelayed(after); else wings[g].Play();
    }

    /// Distance from the nearest of all visitors to a group.
    private float _Anybody(int g)
    {
        float best = 1000f; int count = Mathf.Min(VRCPlayerApi.GetPlayerCount(), _all.Length);
        VRCPlayerApi.GetPlayers(_all);
        for (int i = 0; i < count; i++)
        {
            if (!Utilities.IsValid(_all[i])) continue;
            Vector3 at = _all[i].GetPosition();
            best = Mathf.Min(best, _Near(g, at, at));
        }
        return best;
    }

    /// Distance from the visitor to the nearest bird of a group on the ground.
    private float _Near(int g, Vector3 at, Vector3 soon)
    {
        float far = Vector3.Distance(at, _mid[g]) - _reach[g];
        if (far > 14f) return far;
        float best = 1000f;
        for (int i = homeStart[g]; i < homeStart[g + 1]; i++)
        {
            Vector3 h = homes[i];
            best = Mathf.Min(best, Mathf.Min(Vector3.Distance(h, at), Vector3.Distance(h, soon)));
        }
        return best;
    }
}
