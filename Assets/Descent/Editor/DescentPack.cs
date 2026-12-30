using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Descent.EditorTools
{
    /// <summary>
    /// Smaller corners for the meshes of the world file. Unity joins the static things into large meshes and keeps every number of them as a whole
    /// float: 56 bytes for a corner, 350 MB of the memory of the visitor's card. A direction needs a byte for each number, a place in the light
    /// map two bytes. The triangles, the places and the picture coordinates stay as they are, and no shader sees a difference.
    /// Runs after Unity has joined the meshes, on the copy of the scene that goes into the world file. In play mode only if _Descent/frame.txt has
    /// the word "pack" (to compare). The meshes that DescentFrame makes itself wait in Later until then: Unity cannot join meshes that are packed
    /// already, it took the places in the light map for floats and gave black houses.
    /// </summary>
    public class DescentPack : IProcessSceneWithReport
    {
        public int callbackOrder => 100000;   // the static batches exist from 0 on
        public static string Last = "";
        public static readonly Dictionary<Mesh, bool> Later = new Dictionary<Mesh, bool>();   // copies made for the world file; true: a mesh of DescentLeaves

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            var root = scene.GetRootGameObjects().FirstOrDefault(g => g.name == DescentSceneBuilder.RootName); Last = ""; if (root == null) return;
            string wish = File.Exists("_Descent/frame.txt") ? File.ReadAllText("_Descent/frame.txt") : "";
            if (EditorApplication.isPlayingOrWillChangePlaymode ? !wish.Contains("pack") : wish.Trim().Split(' ')[0] == "none") return;
            var sw = System.Diagnostics.Stopwatch.StartNew(); long before = 0, after = 0; int n = 0;
            foreach (var m in new HashSet<Mesh>(root.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.isPartOfStaticBatch).Select(r => r.GetComponent<MeshFilter>().sharedMesh)))
            {
                if (m == null || AssetDatabase.Contains(m)) continue; long old = Size(m); if (!Squeeze(m)) continue;
                before += old; after += Size(m); n++;
            }
            Last = $"{n} joined meshes have {after / 1048576f:F0} MB of corners, {before / 1048576f:F0} before"; before = after = 0; n = 0;
            foreach (var m in new HashSet<Mesh>(root.GetComponentsInChildren<MeshFilter>(true).Select(f => f.sharedMesh)))
            {
                bool leaves; if (m == null || !Later.TryGetValue(m, out leaves)) continue; long old = Size(m); if (!Squeeze(m, leaves)) continue;
                before += old; after += Size(m); n++;
            }
            Later.Clear(); Last += $", {n} single ones {after / 1048576f:F0} MB, {before / 1048576f:F0} before, in {sw.Elapsed.TotalSeconds:F1} s"; Debug.Log("[Pack] " + Last);
        }

        public static long Size(Mesh m) { long s = 0; for (int i = 0; i < m.vertexBufferCount; i++) s += (long)m.GetVertexBufferStride(i) * m.vertexCount; return s; }

        static readonly int[] Bytes = { 4, 2, 1, 1, 2, 2, 1, 1, 2, 2, 4, 4 };

        /// Writes the corners of a mesh of whole floats anew. False: there was nothing to win. Every attribute fills whole words of four bytes.
        /// bytesForRows: a mesh of DescentLeaves. The number of the row in tangent.w goes into a byte too, as (1 + row) / 127; the leaf shaders know it.
        public static bool Squeeze(Mesh m, bool bytesForRows = false)
        {
            var at = m.GetVertexAttributes(); int n = m.vertexCount; if (n == 0 || at.Any(q => Bytes[(int)q.format] * q.dimension % 4 != 0)) return false;
            bool was = m.isReadable; if (!was) Readable(m, true);
            var to = new VertexAttributeDescriptor[at.Length]; int stride = 0; uint[] data = null;
            using (var all = Mesh.AcquireReadOnlyMeshData(m))
            {
                var d = all[0]; var from = new int[at.Length]; var step = new int[at.Length]; var place = new int[at.Length];
                for (int a = 0; a < at.Length; a++)
                {
                    var q = at[a]; from[a] = m.GetVertexAttributeOffset(q.attribute) / 4; step[a] = m.GetVertexBufferStride(q.stream) / 4; var f = q.format; int dim = q.dimension;
                    if (f == VertexAttributeFormat.Float32)   // rounded and turned directions may be a little longer than 1
                    {
                        var v = d.GetVertexData<float>(q.stream);
                        if (q.attribute == VertexAttribute.Normal && dim == 3 && Within(v, from[a], step[a], n, 3, -1.02f, 1.02f)) { f = VertexAttributeFormat.SNorm8; dim = 4; }
                        else if (q.attribute == VertexAttribute.Tangent && dim == 4 && Within(v, from[a], step[a], n, 3, -1.02f, 1.02f))
                            f = Within(v, from[a] + 3, step[a], n, 1, bytesForRows ? -121 : -1.0001f, bytesForRows ? 121 : 1.0001f) ? VertexAttributeFormat.SNorm8 : VertexAttributeFormat.Float16;   // the number of a row stands in w (DescentPalette)
                        else if (q.attribute == VertexAttribute.TexCoord1 && dim == 2 && Within(v, from[a], step[a], n, 2, 0f, 1f)) f = VertexAttributeFormat.UNorm16;
                    }
                    to[a] = new VertexAttributeDescriptor(q.attribute, f, dim, 0); place[a] = stride; stride += Bytes[(int)f] * dim / 4;
                }
                if (stride * 4L * n < Size(m))
                {
                    data = new uint[(long)stride * n];
                    for (int a = 0; a < at.Length; a++)
                    {
                        int old = at[a].dimension, words = Bytes[(int)at[a].format] * old / 4; var f = to[a].format;
                        if (f == at[a].format)
                        {
                            var w = d.GetVertexData<uint>(at[a].stream);
                            for (int i = 0, x = from[a], y = place[a]; i < n; i++, x += step[a], y += stride) for (int k = 0; k < words; k++) data[y + k] = w[x + k];
                            continue;
                        }
                        var v = d.GetVertexData<float>(at[a].stream);
                        for (int i = 0, x = from[a], y = place[a]; i < n; i++, x += step[a], y += stride)
                            for (int k = 0; k < old; k++)
                                if (f == VertexAttributeFormat.SNorm8) data[y] |= (uint)(byte)(sbyte)Mathf.RoundToInt(k == 3 && Mathf.Abs(v[x + k]) > 1.5f ? v[x + k] : Mathf.Clamp(v[x + k], -1f, 1f) * 127f) << 8 * k;
                                else data[y + k / 2] |= (f == VertexAttributeFormat.UNorm16 ? (uint)Mathf.RoundToInt(v[x + k] * 65535f) : Mathf.FloatToHalf(v[x + k])) << 16 * (k % 2);
                    }
                }
            }
            if (data != null)
            {
                m.SetVertexBufferParams(n, to);
                m.SetVertexBufferData(data, 0, 0, data.Length, 0, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds);
            }
            if (!was) Readable(m, false); return data != null;
        }

        static bool Within(NativeArray<float> v, int from, int step, int n, int dim, float lo, float hi)
        {
            for (int i = 0, x = from; i < n; i++, x += step) for (int k = 0; k < dim; k++) if (!(v[x + k] >= lo && v[x + k] <= hi)) return false;
            return true;
        }

        public static void Readable(Mesh m, bool on) { var so = new SerializedObject(m); so.FindProperty("m_IsReadable").boolValue = on; so.ApplyModifiedPropertiesWithoutUndo(); }
    }
}
