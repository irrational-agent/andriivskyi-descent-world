using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// A second, coarser copy of the houses whose far copy is heavy: a line of far_copies.txt with a second distance ("Church 45 110") has
    /// the first copy between the two distances and this one beyond.
    ///
    /// Why: the first copy (DescentFar) keeps the corners of the houses, for the textures and lightmaps are laid over them. So the edges of
    /// textures held its triangles, not the shape: 312 thousand for the church up to 250 m, where a quarter is enough from 110 m on. The second
    /// copy is made from the first one alone, by _Descent/tools/farsimp (src/second.rs): its surface as a shape, flat pieces laid out anew, and a
    /// new picture that asks the first copy for the finished light at every texel. No light is baked here, so it takes seconds.
    ///
    /// The copy is the object "second" beside "copy" under /FarCopies/<cluster>. Railings, glass and marks (rest0, rest1 ...) serve both. It uses the
    /// material constants of the first copy and the same shader.
    ///
    /// All of this has a file of its own: the text of DescentFar.cs belongs to the stamp of every copy, a change there would bake all of them anew.
    public static class DescentFarSecond
    {
        public const string Child = "second", Suffix = "_second";   // object in the scene; end of the file names
        const float PIXEL = 0.00075f, ERROR = 0.6f;                 // width of a pixel of a 1440p screen at 1 m; allowed error in pixels, as for the first copy
        const int EYES = 192, MAXSIDE = 4096;
        const string TOOL = "_Descent/tools/farsimp/";

        /// Which renderers of a cluster stand for it: beyond the second distance (second) or nearer by. t: the cluster's object under /FarCopies.
        public static IEnumerable<MeshRenderer> Shown(Transform t, bool second) => t.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name != (second && t.Find(Child) != null ? "copy" : Child));

        /// first: the stamp of the first copy, so that this one follows it.
        public static string Stamp(DescentFarPlan.Cluster k, string first)
        {
            var h = new Hash128(); h.Append(first); h.Append(k.from2); h.Append(File.ReadAllText("Assets/Descent/Editor/DescentFarSecond.cs")); foreach (var f in new[] { "second.rs", "chart.rs", "near.rs" }) h.Append(File.ReadAllText(TOOL + "src/" + f)); return h.ToString();
        }

        /// The places from which the second copy is seen, spread as evenly as the cells allow. near: the distance of the nearest ones.
        static List<Vector3> Eyes(DescentFarPlan p, DescentFarPlan.Cluster k, out float near)
        {
            var all = new List<Vector3>(); var ds = new List<float>();
            for (int c = 0; c < p.cells; c++)
            {
                float d = DescentFarPlan.Gap(p.cellBox[c], k.box); if (d < k.from2 || !k.things.Any(t => t.state[c] == 2)) continue; ds.Add(d);
                var b = p.cellBox[c]; all.Add(new Vector3(b.center.x, c % 2 == 0 ? b.min.y + 0.6f : b.max.y - 0.3f, b.center.z));
            }
            near = 0; if (all.Count == 0) return all; ds.Sort(); near = ds[(int)(ds.Count * 0.02f)];
            var took = new List<Vector3> { all.OrderBy(e => (e - k.box.center).sqrMagnitude).First() }; var gap = all.Select(e => (e - took[0]).sqrMagnitude).ToArray();
            while (took.Count < EYES && took.Count < all.Count) { int best = 0; for (int i = 1; i < gap.Length; i++) if (gap[i] > gap[best]) best = i; took.Add(all[best]); for (int i = 0; i < gap.Length; i++) gap[i] = Mathf.Min(gap[i], (all[i] - all[best]).sqrMagnitude); }
            return took;
        }

        public static string Bake(DescentFarPlan p, DescentFarPlan.Cluster k)
        {
            string name = k.name + Suffix, note = name + ": "; var clock = System.Diagnostics.Stopwatch.StartNew(); var top = GameObject.Find("/" + DescentFar.RootName); var holder = top == null ? null : top.transform.Find(k.name); if (holder == null) return note + "no first copy"; Remove(holder);
            var copy = holder.Find("copy"); if (copy == null) return note + "no first copy"; var mesh = copy.GetComponent<MeshFilter>().sharedMesh; var from = copy.GetComponent<MeshRenderer>().sharedMaterials[0]; float near; var eyes = Eyes(p, k, out near); if (eyes.Count == 0) return note + "never seen from there";

            // the first copy as the tool wants it: places in metres round the middle of the cluster, the picture as it lies in the file
            string exe = Path.GetFullPath(TOOL + "target/release/farsimp.exe"), a = Path.GetFullPath("Temp/second_in.bin"), b = Path.GetFullPath("Temp/second_out.bin"); if (!File.Exists(exe)) return note + "FAILED: no farsimp.exe (cargo build --release in " + TOOL + ")";
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false); if (!tex.LoadImage(File.ReadAllBytes(DescentFar.Dir + k.name + ".png"))) return note + "FAILED: no picture of the first copy";
            var px = tex.GetPixels32(); int N = tex.width, H = tex.height; UnityEngine.Object.DestroyImmediate(tex); float scale = copy.localScale.x;
            using (var data = MeshUtility.AcquireReadOnlyMeshData(mesh)) using (var w = new BinaryWriter(new BufferedStream(File.Create(a), 1 << 20)))
            {
                var m = data[0]; int V = m.vertexCount; var s0 = m.GetSubMesh(0); const int B = 20; if (m.vertexBufferCount != 1 || m.GetVertexBufferStride(0) != B) return note + "FAILED: the first copy has another vertex format";   // DescentFar.Pack
                var v = m.GetVertexData<byte>(0).ToArray(); Func<int, float> i16 = o => Mathf.Max(-1f, (short)(v[o] | v[o + 1] << 8) / 32767f), i8 = o => Mathf.Max(-1f, (sbyte)v[o] / 127f), u16 = o => (v[o] | v[o + 1] << 8) / 65535f;
                w.Write(V); w.Write(s0.indexCount); w.Write(eyes.Count); w.Write(N); w.Write(H); w.Write(PIXEL * near * ERROR); w.Write(PIXEL * near); w.Write(MAXSIDE);
                for (int i = 0; i < V; i++) for (int j = 0; j < 3; j++) w.Write(i16(i * B + 2 * j) * scale); for (int i = 0; i < V; i++) for (int j = 0; j < 3; j++) w.Write(i8(i * B + 8 + j)); for (int i = 0; i < V; i++) w.Write(v, i * B + 12, 4); for (int i = 0; i < V; i++) { w.Write(u16(i * B + 16)); w.Write(u16(i * B + 18)); }
                // only what shows: the second part of the mesh is what was there for the shadow alone
                using (var idx = new NativeArray<int>(s0.indexCount, Allocator.Temp)) { m.GetIndices(idx, 0); foreach (int i in idx) w.Write(i); }
                foreach (var e in eyes) { var q = e - holder.position; w.Write(q.x); w.Write(q.y); w.Write(q.z); } var raw = new byte[4 * px.Length]; for (int i = 0; i < px.Length; i++) { var c = px[i]; int o = 4 * i; raw[o] = c.r; raw[o + 1] = c.g; raw[o + 2] = c.b; raw[o + 3] = c.a; } w.Write(raw);
            }
            var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, $"second \"{a}\" \"{b}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }); string said = run.StandardOutput.ReadToEnd().Trim(), err = run.StandardError.ReadToEnd().Trim(); run.WaitForExit(); File.Delete(a);
            if (run.ExitCode == 3) return note + "nothing shows"; if (run.ExitCode != 0) return note + "FAILED: farsimp " + run.ExitCode + " (an old farsimp.exe? cargo build --release in " + TOOL + ") " + err;

            string file = DescentFar.Dir + name; int tris; Mesh res; float ext;
            using (var r = new BinaryReader(new BufferedStream(File.OpenRead(b), 1 << 20)))
            {
                int V = r.ReadInt32(), I = r.ReadInt32(), w = r.ReadInt32(), h = r.ReadInt32(); r.ReadSingle(); tris = I / 3; Func<Vector3> v3 = () => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var v = new Vector3[V]; var n = new Vector3[V]; var u = new Vector2[V]; for (int i = 0; i < V; i++) v[i] = v3(); for (int i = 0; i < V; i++) n[i] = v3(); var c = r.ReadBytes(4 * V); for (int i = 0; i < V; i++) u[i] = new Vector2(r.ReadSingle(), r.ReadSingle()); var tri = new int[I]; for (int i = 0; i < I; i++) tri[i] = r.ReadInt32();
                res = Pack(name, v, n, u, c, tri, out ext); var pic = new Texture2D(w, h, TextureFormat.RGBA32, false); pic.LoadRawTextureData(r.ReadBytes(4 * w * h)); DescentUtil.WriteBytes(file + ".png", pic.EncodeToPNG()); UnityEngine.Object.DestroyImmediate(pic);
            }
            File.Delete(b); if (AssetDatabase.LoadAssetAtPath<Mesh>(file + ".asset") != null) AssetDatabase.DeleteAsset(file + ".asset"); AssetDatabase.CreateAsset(res, file + ".asset"); var so = new SerializedObject(res); so.FindProperty("m_IsReadable").boolValue = false; so.ApplyModifiedPropertiesWithoutUndo();   // no copy for the processor in the build

            // picture and material like those of the first copy
            AssetDatabase.ImportAsset(file + ".png", ImportAssetOptions.ForceSynchronousImport); var ti = (TextureImporter)AssetImporter.GetAtPath(file + ".png");
            ti.textureType = TextureImporterType.Default; ti.sRGBTexture = true; ti.mipmapEnabled = true; ti.npotScale = TextureImporterNPOTScale.None; ti.wrapMode = TextureWrapMode.Clamp; ti.anisoLevel = 4; ti.filterMode = FilterMode.Trilinear; ti.maxTextureSize = 4096; ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.textureCompression = TextureImporterCompression.Compressed; ti.crunchedCompression = true; ti.compressionQuality = 80; ti.streamingMipmaps = false; ti.isReadable = false; ti.SaveAndReimport();
            var mat = AssetDatabase.LoadAssetAtPath<Material>(file + ".mat"); if (mat == null) { mat = new Material(from); AssetDatabase.CreateAsset(mat, file + ".mat"); } mat.shader = from.shader; mat.CopyPropertiesFromMaterial(from); mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(file + ".png")); EditorUtility.SetDirty(mat);

            var go = new GameObject(Child); go.transform.SetParent(holder, false); go.transform.localScale = Vector3.one * ext; go.AddComponent<MeshFilter>().sharedMesh = res; var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = mat;
            mr.lightProbeUsage = LightProbeUsage.Off; mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbes; mr.shadowCastingMode = ShadowCastingMode.Off; mr.enabled = false;   // the shadow comes from the shadow tiles
            return note + $"near {near:F0} m, {eyes.Count} places; {said}; {new FileInfo(file + ".png").Length / 1024} KB png; {clock.Elapsed.TotalSeconds:F1} s";
        }

        /// Takes the second copy of a cluster out of the scene. t: the cluster's object under /FarCopies.
        public static void Remove(Transform t) { var o = t == null ? null : t.Find(Child); if (o != null) UnityEngine.Object.DestroyImmediate(o.gameObject); }

        /// The same 20 bytes a vertex as the first copy (DescentFar.Pack): places in 16 bits of the box, the object is scaled by ext.
        static Mesh Pack(string name, Vector3[] v, Vector3[] n, Vector2[] u, byte[] c, int[] tri, out float ext)
        {
            const int B = 20; int V = v.Length; ext = 0; foreach (var q in v) ext = Mathf.Max(ext, Mathf.Abs(q.x), Mathf.Abs(q.y), Mathf.Abs(q.z)); var m = new Mesh { name = "far_" + name }; var data = new byte[V * B]; var box = new Bounds(v[0] / ext, Vector3.zero);
            Action<int, int> two = (o, x) => { data[o] = (byte)x; data[o + 1] = (byte)(x >> 8); };
            for (int i = 0; i < V; i++)
            {
                var p = v[i] / ext; box.Encapsulate(p); int o = i * B; for (int j = 0; j < 3; j++) { two(o + 2 * j, Mathf.RoundToInt(Mathf.Clamp(p[j], -1f, 1f) * 32767f)); data[o + 8 + j] = (byte)(sbyte)Mathf.RoundToInt(Mathf.Clamp(n[i][j], -1f, 1f) * 127f); } two(o + 6, 32767);
                Buffer.BlockCopy(c, 4 * i, data, o + 12, 4); two(o + 16, Mathf.RoundToInt(Mathf.Clamp01(u[i].x) * 65535f)); two(o + 18, Mathf.RoundToInt(Mathf.Clamp01(u[i].y) * 65535f));
            }
            m.SetVertexBufferParams(V, new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.SNorm16, 4), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4), new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.UNorm16, 2));
            m.SetVertexBufferData(data, 0, 0, data.Length); m.indexFormat = V > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16; m.SetTriangles(tri, 0, false); m.bounds = box; MeshUtility.Optimize(m); m.UploadMeshData(false); return m;
        }
    }
}
