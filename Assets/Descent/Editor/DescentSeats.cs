using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Seats (VRCStation) from data: every _Descent/seats.d/*.json lists seat points, usually on benches, steps or
    /// low walls made in Blender. Each seat is an instance of the SDK's VRCChair3 (a VRCStation with its Udon program),
    /// made invisible: the bench model is the seat. Its trigger box is where the player clicks, its "Seat" child is the
    /// enter point (where the player sits), its "Exit" child where the player stands up.
    ///
    ///   {"seats": [{"name": "Bench_A_1", "pos": [x, y, z], "yaw": 90},
    ///              {"pos": [x, y, z], "yaw": 0, "enter": [0, 0, 0.05], "exit": [0, 0, 0.7]}]}
    ///
    /// pos: Unity metres of the seat surface centre (x east, y up, z north); yaw: the direction the sitter faces
    /// (0 = north, 90 = east); name optional (default Seat_<file>_<n>). enter / exit: optional local offsets of the
    /// enter and exit points (default: enter SitDrop below the seat surface, exit = the first free place of Exits, normally 0.7 m in front).
    ///
    /// Where the visitor ends up: VRChat puts the avatar's ROOT at the enter point, and the root is where the soles
    /// are. The sitting pose holds the hips above the root by the avatar's knee height. With the enter point on the
    /// seat surface a visitor sat with the feet on the seat and the hips at the top of the backrest
    /// (seen on the bench on the square). The SDK's own chair has its enter point on the floor, 0.64 m
    /// under its seat. So the enter point goes SitDrop below the surface. The exact result depends on the avatar:
    /// a taller one sits a little above the seat, a shorter one a little into it.
    /// All seats live under the root "Seats" and are rebuilt on every run (DescentBuild.BuildAll calls this).
    public static class DescentSeats
    {
        public const string SeatsDir = "_Descent/seats.d";
        public const string RootName = "Seats";
        /// Enter point below the seat surface, metres: the knee height of an avatar about 1.5 m tall (measured in
        /// the client: hips 0.40 m above a 0.47 m seat).
        public const float SitDrop = 0.40f;
        const string ChairPrefab = "Packages/com.vrchat.worlds/Samples/UdonExampleScene/Prefabs/VRCChair/VRCChair3.prefab";

        [Serializable]
        public class Seat
        {
            public string name = "";
            public float[] pos = new float[0];
            public float yaw = 0f;
            public float[] enter = new float[0];
            public float[] exit = new float[0];
        }

        [Serializable] class SeatFile { public Seat[] seats = new Seat[0]; }

        // where a visitor can stand up: in front of the seat, else beside or behind it (x, z in metres)
        static readonly Vector2[] Exits =
        {
            new Vector2(0f, .7f), new Vector2(0f, .55f), new Vector2(.6f, .1f), new Vector2(-.6f, .1f), new Vector2(.5f, .45f), new Vector2(-.5f, .45f),
            new Vector2(.55f, -.35f), new Vector2(-.55f, -.35f), new Vector2(.75f, 0f), new Vector2(-.75f, 0f), new Vector2(0f, -.65f), new Vector2(0f, -.85f),
            new Vector2(.45f, -.65f), new Vector2(-.45f, -.65f), new Vector2(.9f, .3f), new Vector2(-.9f, .3f), new Vector2(.7f, -.7f), new Vector2(-.7f, -.7f), new Vector2(0f, .95f)
        };

        /// <summary>The first of Exits with a floor and room for a player; a chair at a table must not put him into the table.</summary>
        static bool FindExit(Transform seat, out Vector3 local)
        {
            int mask = ~(LayerMask.GetMask("Ignore Raycast", "UI", "Water", "TransparentFX") | (1 << 17) | (1 << 9) | (1 << 10) | (1 << 18));
            foreach (var c in Exits)
            {
                local = new Vector3(c.x, 0f, c.y);
                var w = seat.TransformPoint(local);
                if (!Physics.Raycast(w + Vector3.up * .35f, Vector3.down, out var h, 2.5f, mask, QueryTriggerInteraction.Ignore)) continue;
                float y = h.point.y;
                if (w.y - y > 1.1f || w.y - y < .2f) continue;                                       // a drop, or the top of a table
                if (Physics.CheckCapsule(new Vector3(w.x, y + .3f, w.z), new Vector3(w.x, y + 1.4f, w.z), .18f, mask, QueryTriggerInteraction.Ignore)) continue;
                if (Physics.Linecast(seat.position + Vector3.up * .55f, w + Vector3.up * .55f, mask, QueryTriggerInteraction.Ignore)) continue;   // behind a wall or railing
                return true;
            }
            local = new Vector3(0f, 0f, .7f);
            return false;
        }

        [MenuItem("Descent/Build Seats")]
        public static void BuildMenu() => Debug.Log(Build());

        public static string Build()
        {
            var old = GameObject.Find("/" + RootName);
            if (old != null) UnityEngine.Object.DestroyImmediate(old);
            string dir = Path.Combine(Directory.GetCurrentDirectory(), SeatsDir);
            if (!Directory.Exists(dir)) return "[Descent] seats: no " + SeatsDir;
            var files = Directory.GetFiles(dir, "*.json");
            Array.Sort(files, StringComparer.Ordinal);
            var chair = AssetDatabase.LoadAssetAtPath<GameObject>(ChairPrefab);
            if (chair == null) return "[Descent] seats: no VRCChair3 prefab at " + ChairPrefab;
            GameObject root = null;
            int added = 0, bad = 0, moved = 0, shut = 0;
            Physics.SyncTransforms();
            var sb = new System.Text.StringBuilder();
            foreach (var f in files)
            {
                SeatFile sf;
                try { sf = JsonUtility.FromJson<SeatFile>(File.ReadAllText(f)); }
                catch (Exception e) { sb.Append($"; {Path.GetFileName(f)}: {e.Message}"); continue; }
                if (sf?.seats == null) continue;
                string stem = Path.GetFileNameWithoutExtension(f);
                for (int i = 0; i < sf.seats.Length; i++)
                {
                    var s = sf.seats[i];
                    if (s.pos == null || s.pos.Length != 3) { bad++; continue; }
                    if (root == null) root = new GameObject(RootName);
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(chair, root.transform);
                    go.name = string.IsNullOrEmpty(s.name) ? $"Seat_{stem}_{i + 1}" : s.name;
                    go.transform.SetPositionAndRotation(new Vector3(s.pos[0], s.pos[1], s.pos[2]), Quaternion.Euler(0f, s.yaw, 0f));
                    // invisible: the bench itself is the seat
                    foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true)) r.gameObject.SetActive(false);
                    var bc = go.GetComponent<BoxCollider>();
                    if (bc) { bc.isTrigger = true; bc.center = new Vector3(0f, 0.1f, 0.05f); bc.size = new Vector3(0.6f, 0.35f, 0.45f); }
                    var seat = go.transform.Find("Seat");
                    if (seat) seat.localPosition = s.enter != null && s.enter.Length == 3 ? new Vector3(s.enter[0], s.enter[1], s.enter[2]) : new Vector3(0f, -SitDrop, 0f);
                    var exit = go.transform.Find("Exit");
                    if (exit)
                    {
                        if (s.exit != null && s.exit.Length == 3) exit.localPosition = new Vector3(s.exit[0], s.exit[1], s.exit[2]);
                        else
                        {
                            if (!FindExit(go.transform, out var free)) { shut++; sb.Append("; no free exit: " + go.name); }
                            else if (free.z != .7f) moved++;
                            exit.localPosition = free;
                        }
                    }
                    foreach (var t in go.GetComponentsInChildren<Transform>(true)) GameObjectUtility.SetStaticEditorFlags(t.gameObject, 0);
                    added++;
                }
            }
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            return $"[Descent] seats: {added} VRCStations from {files.Length} files, {moved} with the exit beside the seat, {shut} without a free exit" + (bad > 0 ? $", {bad} without pos[3]" : "") + sb;
        }
    }
}
