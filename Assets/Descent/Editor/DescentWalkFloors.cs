using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Where can a visitor get to? A flood fill over the colliders of the scene, started at the first spawn point: a capsule
    /// of the player's size (radius 0.2 m, height 1.65 m) moves in steps of STEP metres in eight directions; a move is
    /// taken when nothing blocks the capsule above CLIMB metres from the floor, there is ground at the far end no higher
    /// than CLIMB above the near end, and the capsule can stand there. Drops are allowed (a visitor can step off a wall),
    /// so the fill also shows what lies below. Reported:
    ///   - how much of each walk area of _Descent/walk_area.json was reached (a low share = something blocks the way);
    ///   - reached places more than MARGIN metres outside every walk area, as clusters (escapes through a gap in the
    ///     barriers, or places the areas should include); the fill goes on for BEYOND metres outside and stops there, so
    ///     every gap shows as its own cluster; "the ways out" lists the cells inside a walk area where the shortest paths
    ///     to those places leave it;
    ///   - moves that drop more than DROP metres (a fall the visitor did not expect), as clusters;
    ///   - places with no ground at all under the next step (a hole to the respawn height).
    /// A map is written to _Descent/review/audit/walk_barrier.png (1 px = STEP): green = reached inside an area, red =
    /// reached outside, yellow = start of a deep drop, blue outline = the walk areas, black = not reached.
    /// CLIMB 1.0: the VRCWorld prefab of the scene sets the usual jump impulse 3 (a jump of about 0.46 m), and the player
    /// controller steps over low edges on top of that; 1.0 m covers both with a margin. A barrier must be 2 m high.
    /// The floors it reaches go to _Descent/review/audit/walk_floors.txt, which the visibility map and the ground underlay are made from.
    public static class DescentWalkFloors
    {
        [MenuItem("Descent/Bake/2. Walkable Floors")]
        static void Menu() => Debug.Log("[Descent] " + Run());

        public static string Run()
        {
            float STEP = 0.5f, CLIMB = 1.0f, MARGIN = 2.0f, BEYOND = 6.0f, DROP = 2.5f, R = 0.2f, H = 1.65f;
            float X0 = -290f, X1 = 140f, Z0 = -235f, Z1 = 170f;
            var wa = Descent.EditorTools.WalkArea.Load();
            var desc = UnityEngine.Object.FindObjectOfType<VRC.SDKBase.VRC_SceneDescriptor>();
            if (desc == null || desc.spawns == null || desc.spawns.Length == 0) return "no scene descriptor with spawns";
            int mask = ~(LayerMask.GetMask("Ignore Raycast", "UI", "Water", "TransparentFX") | (1 << 17) | (1 << 9) | (1 << 10) | (1 << 18));   // Walkthrough, Player, PlayerLocal, MirrorReflection
            Physics.SyncTransforms();
            int nx = Mathf.CeilToInt((X1 - X0) / STEP), nz = Mathf.CeilToInt((Z1 - Z0) / STEP);
            // up to three floors per cell (the gallery lies under the terrace)
            var floors = new System.Collections.Generic.List<float>[nx * nz];
            var queue = new System.Collections.Generic.Queue<(int, int, float)>();
            System.Func<float, float, bool> inAny = null;
            var polys = new System.Collections.Generic.List<float[]>();
            var polyNames = new System.Collections.Generic.List<string>();
            foreach (var a in wa.areas) { polys.Add(a.xz); polyNames.Add(a.name); }
            System.Func<float[], float, float, bool> inPoly = (p, x, z) =>
            {
                bool c = false; int n = p.Length / 2;
                for (int i = 0, j = n - 1; i < n; j = i++)
                    if (((p[2 * i + 1] > z) != (p[2 * j + 1] > z)) && (x < (p[2 * j] - p[2 * i]) * (z - p[2 * i + 1]) / (p[2 * j + 1] - p[2 * i + 1]) + p[2 * i])) c = !c;
                return c;
            };
            System.Func<float[], float, float, float> distPoly = (p, x, z) =>
            {
                float best = float.MaxValue; int n = p.Length / 2;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    var a = new Vector2(p[2 * j], p[2 * j + 1]); var b = new Vector2(p[2 * i], p[2 * i + 1]); var q = new Vector2(x, z);
                    float t = Mathf.Clamp01(Vector2.Dot(q - a, b - a) / Mathf.Max((b - a).sqrMagnitude, 1e-6f));
                    best = Mathf.Min(best, (q - (a + t * (b - a))).magnitude);
                }
                return best;
            };
            var sp = desc.spawns[0].position;
            RaycastHit hit;
            if (!Physics.Raycast(sp + Vector3.up * 1.0f, Vector3.down, out hit, 20f, mask, QueryTriggerInteraction.Ignore)) return "no ground under the spawn point " + sp;
            int sx = Mathf.FloorToInt((sp.x - X0) / STEP), sz = Mathf.FloorToInt((sp.z - Z0) / STEP);
            floors[sz * nx + sx] = new System.Collections.Generic.List<float> { hit.point.y };
            queue.Enqueue((sx, sz, hit.point.y));
            var dropCells = new System.Collections.Generic.List<Vector3>();
            var voidCells = new System.Collections.Generic.List<Vector3>();
            var origin = new int[nx * nz];      // 0 = not set, -1 = inside a walk area, else the index of the inside cell the path left from
            var exitHits = new int[nx * nz];
            int[] dx = { 1, -1, 0, 0, 1, 1, -1, -1 }, dz = { 0, 0, 1, -1, 1, -1, 1, -1 };
            int moves = 0;
            while (queue.Count > 0 && moves < 4000000)
            {
                var (ix, iz, ha) = queue.Dequeue();
                float ax = X0 + (ix + 0.5f) * STEP, az = Z0 + (iz + 0.5f) * STEP;
                for (int d = 0; d < 8; d++)
                {
                    int bx = ix + dx[d], bz = iz + dz[d];
                    if (bx < 0 || bz < 0 || bx >= nx || bz >= nz) continue;
                    moves++;
                    float wx = X0 + (bx + 0.5f) * STEP, wz = Z0 + (bz + 0.5f) * STEP;
                    var dir = new Vector3(wx - ax, 0f, wz - az); float dist = dir.magnitude; dir /= dist;
                    var p1 = new Vector3(ax, ha + CLIMB + R, az); var p2 = new Vector3(ax, ha + H - R, az);
                    if (Physics.CapsuleCast(p1, p2, R, dir, dist, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (!Physics.Raycast(new Vector3(wx, ha + CLIMB + 0.05f, wz), Vector3.down, out hit, 80f, mask, QueryTriggerInteraction.Ignore))
                    { voidCells.Add(new Vector3(ax, ha, az)); continue; }
                    float hb = hit.point.y;
                    if (Physics.CheckCapsule(new Vector3(wx, hb + R + 0.08f, wz), new Vector3(wx, hb + H - R, wz), R * 0.9f, mask, QueryTriggerInteraction.Ignore)) continue;
                    var list = floors[bz * nx + bx];
                    if (list == null) list = floors[bz * nx + bx] = new System.Collections.Generic.List<float>();
                    bool known = false; foreach (float f in list) if (Mathf.Abs(f - hb) < 0.6f) { known = true; break; }
                    if (known || list.Count >= 3) continue;
                    list.Add(hb);
                    if (ha - hb > DROP) dropCells.Add(new Vector3(ax, ha, az));
                    // the fill stops BEYOND metres outside the walk areas: one gap would otherwise flood the whole outside and
                    // hide every other gap behind it
                    bool insideB = false; float dOut = float.MaxValue;
                    for (int k = 0; k < polys.Count; k++) if (inPoly(polys[k], wx, wz)) { insideB = true; break; }
                    // where did the path to this cell leave the walk areas? Cells outside inherit the cell of their parent.
                    if (insideB) origin[bz * nx + bx] = -1;
                    else
                    {
                        bool insideA = false;
                        for (int k = 0; k < polys.Count; k++) if (inPoly(polys[k], ax, az)) { insideA = true; break; }
                        int from = insideA ? iz * nx + ix : origin[iz * nx + ix];
                        if (origin[bz * nx + bx] == 0) origin[bz * nx + bx] = from;
                        for (int k = 0; k < polys.Count; k++) dOut = Mathf.Min(dOut, distPoly(polys[k], wx, wz));
                        if (dOut > MARGIN && from > 0) exitHits[from]++;
                        if (dOut > BEYOND) continue;
                    }
                    queue.Enqueue((bx, bz, hb));
                }
            }
            // --- report
            var sb = new System.Text.StringBuilder();
            int reached = 0; foreach (var l in floors) if (l != null) reached++;
            sb.AppendLine("reached " + reached + " cells of " + STEP + " m (" + (reached * STEP * STEP).ToString("F0") + " m2) from the spawn at " + sp.ToString("F1") + "; climb " + CLIMB + " m; moves tested " + moves);
            for (int k = 0; k < polys.Count; k++)
            {
                int inside = 0, got = 0;
                for (int iz = 0; iz < nz; iz++) for (int ix = 0; ix < nx; ix++)
                {
                    float x = X0 + (ix + 0.5f) * STEP, z = Z0 + (iz + 0.5f) * STEP;
                    if (!inPoly(polys[k], x, z)) continue;
                    inside++; if (floors[iz * nx + ix] != null) got++;
                }
                sb.AppendLine("  area " + polyNames[k] + ": reached " + got + " of " + inside + " cells (" + (inside > 0 ? 100f * got / inside : 0f).ToString("F0") + " %)");
            }
            // outside cells and their clusters
            var outside = new bool[nx * nz];
            var tex = new Texture2D(nx, nz, TextureFormat.RGB24, false);
            var pix = new Color32[nx * nz];
            for (int iz = 0; iz < nz; iz++) for (int ix = 0; ix < nx; ix++)
            {
                float x = X0 + (ix + 0.5f) * STEP, z = Z0 + (iz + 0.5f) * STEP;
                bool inside = false; float dmin = float.MaxValue;
                for (int k = 0; k < polys.Count; k++) { if (inPoly(polys[k], x, z)) { inside = true; break; } }
                if (!inside) for (int k = 0; k < polys.Count; k++) dmin = Mathf.Min(dmin, distPoly(polys[k], x, z));
                bool got = floors[iz * nx + ix] != null;
                if (got && !inside && dmin > MARGIN) outside[iz * nx + ix] = true;
                pix[iz * nx + ix] = got ? (inside || dmin <= MARGIN ? new Color32(40, 170, 60, 255) : new Color32(220, 40, 40, 255)) : (inside ? new Color32(40, 50, 90, 255) : new Color32(0, 0, 0, 255));
                if (!inside && dmin < STEP * 0.75f) pix[iz * nx + ix] = new Color32(80, 140, 255, 255);
            }
            foreach (var c in dropCells)
            {
                int ix = Mathf.FloorToInt((c.x - X0) / STEP), iz = Mathf.FloorToInt((c.z - Z0) / STEP);
                pix[iz * nx + ix] = new Color32(255, 230, 0, 255);
            }
            System.Func<bool[], string, int> clusters = (flag, title) =>
            {
                var seen = new bool[nx * nz]; var found = new System.Collections.Generic.List<(int, string)>(); int total = 0;
                for (int i = 0; i < flag.Length; i++)
                {
                    if (!flag[i] || seen[i]) continue;
                    var st = new System.Collections.Generic.Stack<int>(); st.Push(i); seen[i] = true;
                    int n = 0; float cx = 0, cz = 0, cy = 0, far = 0; float fx = 0, fz = 0;
                    while (st.Count > 0)
                    {
                        int c = st.Pop(); int ix = c % nx, iz = c / nx; n++;
                        float x = X0 + (ix + 0.5f) * STEP, z = Z0 + (iz + 0.5f) * STEP; cx += x; cz += z; cy += floors[c] != null ? floors[c][0] : 0f;
                        float dm = float.MaxValue; for (int k = 0; k < polys.Count; k++) dm = Mathf.Min(dm, distPoly(polys[k], x, z));
                        if (dm > far) { far = dm; fx = x; fz = z; }
                        for (int d = 0; d < 8; d++)
                        {
                            int bx = ix + dx[d], bz = iz + dz[d];
                            if (bx < 0 || bz < 0 || bx >= nx || bz >= nz) continue;
                            int b = bz * nx + bx; if (flag[b] && !seen[b]) { seen[b] = true; st.Push(b); }
                        }
                    }
                    total += n;
                    found.Add((n, "    " + (n * STEP * STEP).ToString("F1") + " m2 round (" + (cx / n).ToString("F1") + ", " + (cy / n).ToString("F1") + ", " + (cz / n).ToString("F1") + "), farthest " + far.ToString("F1") + " m outside at (" + fx.ToString("F1") + ", " + fz.ToString("F1") + ")"));
                }
                found.Sort((a, b) => b.Item1.CompareTo(a.Item1));
                sb.AppendLine(title + ": " + found.Count + " places, " + (total * STEP * STEP).ToString("F0") + " m2");
                for (int i = 0; i < found.Count && i < 25; i++) sb.AppendLine(found[i].Item2);
                return found.Count;
            };
            clusters(outside, "reached more than " + MARGIN + " m outside the walk areas");
            var crossFlag = new bool[nx * nz];
            for (int i = 0; i < exitHits.Length; i++) crossFlag[i] = exitHits[i] > 0;
            clusters(crossFlag, "the ways out (cells inside a walk area from which the shortest path leads more than " + MARGIN + " m outside)");
            var dropFlag = new bool[nx * nz];
            foreach (var c in dropCells) dropFlag[Mathf.FloorToInt((c.z - Z0) / STEP) * nx + Mathf.FloorToInt((c.x - X0) / STEP)] = true;
            clusters(dropFlag, "edges with a drop of more than " + DROP + " m");
            var voidFlag = new bool[nx * nz];
            foreach (var c in voidCells) voidFlag[Mathf.FloorToInt((c.z - Z0) / STEP) * nx + Mathf.FloorToInt((c.x - X0) / STEP)] = true;
            clusters(voidFlag, "edges with no ground beyond them");
            tex.SetPixels32(pix); tex.Apply();
            System.IO.Directory.CreateDirectory("_Descent/review/audit");
            System.IO.File.WriteAllBytes("_Descent/review/audit/walk_barrier.png", tex.EncodeToPNG());
            // every floor reached inside the areas, "x z y" per line in metres: DescentVisibilityBake samples the visibility from here
            var fl = new System.Text.StringBuilder(); var fci = System.Globalization.CultureInfo.InvariantCulture;
            for (int iz = 0; iz < nz; iz++) for (int ix = 0; ix < nx; ix++) if (floors[iz * nx + ix] != null && !outside[iz * nx + ix]) foreach (float f in floors[iz * nx + ix]) fl.Append((X0 + (ix + 0.5f) * STEP).ToString("F2", fci)).Append(' ').Append((Z0 + (iz + 0.5f) * STEP).ToString("F2", fci)).Append(' ').Append(f.ToString("F2", fci)).Append('\n');
            System.IO.File.WriteAllText("_Descent/review/audit/walk_floors.txt", fl.ToString());
            UnityEngine.Object.DestroyImmediate(tex);
            sb.AppendLine("map: _Descent/review/audit/walk_barrier.png (x east to the right, z north up, " + nx + " x " + nz + " px, origin " + X0 + ", " + Z0 + ")");
            return sb.ToString();
        }
    }
}
