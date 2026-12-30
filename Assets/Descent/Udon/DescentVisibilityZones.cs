using UdonSharp;
using UnityEngine;
using UnityEngine.Rendering;
using VRC.SDK3.Rendering;
using VRC.SDKBase;

/// Draws only what can be seen from where the visitor stands. The street is long and full of things, and most of them
/// are behind a house, a wall or the stairs at any moment, yet the engine's own occlusion culling lets about two thirds
/// of the hidden ones through. DescentVisibilityBake (editor) has looked round from every place a visitor can reach and
/// written down, for each cell of a grid of `size` metres, which objects show at least one pixel from the cell or a
/// little beyond it. Here the objects are switched when the camera enters another cell:
///   state 2 = seen, 1 = not seen, but its shadow is: drawn into the shadow map only, 0 = off.
/// The visible set of a cell also covers a margin round it, so there is some way left to switch the changes over a few
/// frames; what has to appear goes first.
/// Far from a house its many parts are off and one copy of the whole house is on (unit farFrom and after).
/// Outside the grid, high above the floor, and while the photo camera flies away from the head, everything is on.
[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class DescentVisibilityZones : UdonSharpBehaviour
{
    public float x0, z0, size = 2.5f;
    public int nx, nz;
    public int[] cellOf;          // grid -> cell number, -1 = nobody can stand there
    public float[] cellLow, cellTop;   // lowest and highest eye the cell was looked at from
    public Renderer[] rends;      // the renderers of all units one after another
    public int[] unitStart;       // unit -> first renderer (one entry more than there are units)
    public byte[] unitCasts;      // ShadowCastingMode of the unit's renderers
    public int farFrom;           // units from this one on are far copies: one simple object for a whole house, seen from afar (DescentFarMap)
    public int[] cellPos;         // cell -> iz * nx + ix
    public TextAsset map;         // the two big tables as one binary file (in the scene they took 60 MB of text): _states, then _diffs
    public int statesLength;      // bytes of `map` that belong to _states
    public int rowBytes;          // bytes per cell in _states
    public int[] diffStart;       // cell * 4 + direction (+x, -x, +z, -z) -> first change; one entry more at the end
    public int perFrame = 120;    // calls to the engine per frame while walking, more when much is waiting
    public int perFrameAll = 250; // units looked at per frame when everything is compared (start, teleport, photo camera)

    private byte[] _states;       // cells x units, two bits each: 0, 1, 2
    private int[] _diffs;         // changes: unit * 4 + new state; those that appear come first
    private int _units;
    private byte[] _now;          // the state each unit has at the moment
    private int _cell = -2;       // the cell the changes are made for; -1 = everything on, -2 = not started
    // Steps to neighbours whose changes are not all made yet: places in _diffs. Whoever runs crosses the next border before the last
    // step is finished. Every change looks up what the present cell wants, so the order of the steps does not matter.
    private int[] _in = new int[STEPS], _out = new int[STEPS], _end = new int[STEPS];   // next one to look at for things that appear, for things that go, end
    private const int STEPS = 12;
    private int _steps, _left;    // steps in work; changes still to look at (each is looked at twice)
    private int _all = -1;        // next unit of a full comparison, -1 = none running
    private bool _allShow;        // first pass of a full comparison: only what has to appear
    private VRCCameraSettings _screen, _photo;
    private bool _hasPhoto;       // the simulator of the editor has no photo camera

    private void Start()
    {
        byte[] all = map.bytes;
        _states = new byte[statesLength];
        System.Buffer.BlockCopy(all, 0, _states, 0, statesLength);
        _diffs = new int[(all.Length - statesLength) / 4];
        System.Buffer.BlockCopy(all, statesLength, _diffs, 0, all.Length - statesLength);
        _units = unitCasts.Length;
        _now = new byte[_units];
        for (int i = 0; i < _units; i++) _now[i] = (byte)(i < farFrom ? 2 : 0);
        _screen = VRCCameraSettings.ScreenCamera;
        _screen.DepthTextureMode = DepthTextureMode.Depth;   // the sun shafts read it; shadows and AO switch it on too, but a visitor may turn those off
        _photo = VRCCameraSettings.PhotoCamera;
        _hasPhoto = _photo != null;
    }

    private int _CellAt(Vector3 p)
    {
        int ix = Mathf.FloorToInt((p.x - x0) / size), iz = Mathf.FloorToInt((p.z - z0) / size);
        if (ix < 0 || iz < 0 || ix >= nx || iz >= nz) return -1;
        int c = cellOf[iz * nx + ix];
        if (c < 0 || p.y > cellTop[c] || p.y < cellLow[c]) return -1;
        return c;
    }

    private void LateUpdate()
    {
        Vector3 p = _screen.Position;
        int c = _CellAt(p);
        if (_hasPhoto && c >= 0 && _photo.Active)
        {
            // the photo camera sees the same as the head while it is near it; flown away it needs everything
            Vector3 q = _photo.Position - p;
            if (q.x * q.x + q.z * q.z > size * size) c = -1;
        }
        if (c != _cell) _Enter(c);
        if (_all >= 0) _StepAll(perFrameAll);
        else if (_steps > 0) _StepDiffs(perFrame + (_left >> 4));
    }

    private void _Enter(int c)
    {
        bool full = _all >= 0 || _cell < 0 || c < 0;
        if (!full)
        {
            int dir = _Dir(_cell, c);
            if (dir < 0 || _steps == STEPS) full = true;
            else
            {
                int k = _cell * 4 + dir;
                _in[_steps] = diffStart[k];
                _out[_steps] = diffStart[k];
                _end[_steps] = diffStart[k + 1];
                _left += 2 * (diffStart[k + 1] - diffStart[k]);
                _steps++;
            }
        }
        _cell = c;
        if (full) { _steps = 0; _left = 0; _all = 0; _allShow = true; }
    }

    // direction from cell a to its neighbour b, -1 if they do not touch along a side
    private int _Dir(int a, int b)
    {
        int d = cellPos[b] - cellPos[a];
        if (d == 1) return 0;
        if (d == -1) return 1;
        if (d == nx) return 2;
        if (d == -nx) return 3;
        return -1;
    }

    // n = how much to do: one for every change looked at and one for every renderer switched
    private void _StepDiffs(int n)
    {
        int row = _cell * rowBytes;
        // first what appears, the newest step before the older ones
        for (int i = _steps - 1; i >= 0; i--)
        {
            int at = _in[i], end = _end[i], from = at;
            while (at < end && n > 0)
            {
                int u = _diffs[at] >> 2;
                byte want = (byte)((_states[row + (u >> 2)] >> ((u & 3) * 2)) & 3);
                n--;
                if (want > _now[u]) { _Set(u, want); n -= unitStart[u + 1] - unitStart[u]; }
                at++;
            }
            _in[i] = at;
            _left -= at - from;
            if (n <= 0) return;
        }
        for (int i = 0; i < _steps; i++)
        {
            int at = _out[i], end = _end[i], from = at;
            while (at < end && n > 0)
            {
                int u = _diffs[at] >> 2;
                byte want = (byte)((_states[row + (u >> 2)] >> ((u & 3) * 2)) & 3);
                n--;
                if (want != _now[u]) { _Set(u, want); n -= unitStart[u + 1] - unitStart[u]; }
                at++;
            }
            _out[i] = at;
            _left -= at - from;
            if (n <= 0) return;
        }
        _steps = 0;
        _left = 0;
    }

    private void _StepAll(int n)
    {
        int end = Mathf.Min(_units, _all + n);
        int row = _cell * rowBytes;
        for (int u = _all; u < end; u++)
        {
            byte want = (byte)(u < farFrom ? 2 : 0);
            if (_cell >= 0) want = (byte)((_states[row + (u >> 2)] >> ((u & 3) * 2)) & 3);
            byte now = _now[u];
            if (want == now) continue;
            if (_allShow && want < now) continue;
            _Set(u, want);
        }
        _all = end;
        if (end < _units) return;
        if (_allShow) { _allShow = false; _all = 0; }
        else _all = -1;
    }

    private void _Set(int u, byte state)
    {
        if (_now[u] == state) return;
        _now[u] = state;
        int end = unitStart[u + 1];
        if (state == 0)
        {
            for (int i = unitStart[u]; i < end; i++) rends[i].enabled = false;
            return;
        }
        byte casts = unitCasts[u];
        ShadowCastingMode mode = ShadowCastingMode.On;
        if (state == 1) mode = ShadowCastingMode.ShadowsOnly;
        else if (casts == 2) mode = ShadowCastingMode.TwoSided;
        for (int i = unitStart[u]; i < end; i++)
        {
            Renderer r = rends[i];
            if (casts != 0) r.shadowCastingMode = mode;
            r.enabled = true;
        }
    }

    /// For tests: how many units are on, shadow only, off.
    public string _Report()
    {
        int a = 0, b = 0, c = 0;
        for (int i = 0; i < _units; i++) { if (_now[i] == 2) a++; else if (_now[i] == 1) b++; else c++; }
        return "cell " + _cell + ": seen " + a + ", shadow only " + b + ", off " + c + ", pending " + _left + "/" + _all;
    }
}
