using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Descent.EditorTools
{
    /// <summary>
    /// How long the graphics card works on each pass of the main camera, asked from the card itself (timestamps of Direct3D 11).
    /// The library is _Descent/tools/gputime (Rust, built with "cargo build --release" there). Used by perf_play.cs.
    /// The profiler of Unity has the same numbers, but reads 0 most of the time.
    /// </summary>
    public static class DescentGpuTime
    {
        public static readonly string[] Parts = { "depth", "shadowmap", "shadowmask", "opaque", "sky", "ao", "alpha", "effects" };
        const string Library = "_Descent/tools/gputime/target/release/gputime.dll";
        const int Marks = 33, End = 32, Numbers = 5;

        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int StartFn(IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void StopFn();
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int TakeFn(double[] to);

        static TakeFn take; static StopFn stop;
        static Camera camera; static Light sun; static RenderTexture heavyA, heavyB;
        static readonly List<KeyValuePair<CameraEvent, CommandBuffer>> onCamera = new List<KeyValuePair<CameraEvent, CommandBuffer>>();
        static readonly List<KeyValuePair<LightEvent, CommandBuffer>> onSun = new List<KeyValuePair<LightEvent, CommandBuffer>>();

        /// <summary>
        /// False when the library is not built or the editor does not draw with Direct3D 11.
        /// The card is faster than the processor sends the draws, so in an ordinary frame a part of these times is waiting. With
        /// ahead = true the card first gets some milliseconds of other work, meanwhile all draws arrive, and the times are pure work of the
        /// card: that is what counts where the card is the slow one. The processor's times of such a frame mean nothing.
        /// </summary>
        public static bool Start(Camera cam, Light light, bool ahead = false)
        {
            Stop();
            if (!File.Exists(Library) || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11) return false;
            // A copy is loaded, so that the library can be built again while the editor runs.
            string copy = Path.GetFullPath($"Temp/gputime_{File.GetLastWriteTimeUtc(Library).Ticks}.dll");
            if (!File.Exists(copy)) File.Copy(Library, copy);
            var module = LoadLibrary(copy);
            if (module == IntPtr.Zero) return false;
            var start = Marshal.GetDelegateForFunctionPointer<StartFn>(GetProcAddress(module, "gputime_start"));
            stop = Marshal.GetDelegateForFunctionPointer<StopFn>(GetProcAddress(module, "gputime_stop"));
            take = Marshal.GetDelegateForFunctionPointer<TakeFn>(GetProcAddress(module, "gputime_take"));
            var on = GetProcAddress(module, "gputime_event");
            if (start(Texture2D.whiteTexture.GetNativeTexturePtr()) != 1) { take = null; return false; }

            camera = cam; sun = light;
            void Cam(CameraEvent e, int id) { var b = new CommandBuffer { name = "gputime " + id }; b.IssuePluginEvent(on, id); cam.AddCommandBuffer(e, b); onCamera.Add(new KeyValuePair<CameraEvent, CommandBuffer>(e, b)); }
            void Sun(LightEvent e, int id) { var b = new CommandBuffer { name = "gputime " + id }; b.IssuePluginEvent(on, id); light.AddCommandBuffer(e, b); onSun.Add(new KeyValuePair<LightEvent, CommandBuffer>(e, b)); }
            if (ahead)
            {
                heavyA = new RenderTexture(4096, 4096, 0, RenderTextureFormat.ARGBHalf); heavyB = new RenderTexture(4096, 4096, 0, RenderTextureFormat.ARGBHalf); heavyA.Create(); heavyB.Create();
                var b = new CommandBuffer { name = "gputime ahead" }; for (int i = 0; i < 20; i++) b.Blit(i % 2 == 0 ? heavyA : heavyB, i % 2 == 0 ? heavyB : heavyA);
                cam.AddCommandBuffer(CameraEvent.BeforeDepthTexture, b); onCamera.Add(new KeyValuePair<CameraEvent, CommandBuffer>(CameraEvent.BeforeDepthTexture, b));
            }
            Cam(CameraEvent.BeforeDepthTexture, 0); Cam(CameraEvent.AfterDepthTexture, 1);
            Sun(LightEvent.AfterShadowMap, 2); Sun(LightEvent.AfterScreenspaceMask, 3);
            Cam(CameraEvent.AfterForwardOpaque, 4); Cam(CameraEvent.AfterSkybox, 5);
            Cam(CameraEvent.BeforeForwardAlpha, 6); Cam(CameraEvent.AfterForwardAlpha, 7); Cam(CameraEvent.AfterEverything, 999);
            return true;
        }

        /// <summary>
        /// One frame, or null when none is ready: [kind, part] in the order of <see cref="Parts"/>, the last part = the whole frame.
        /// Kinds: 0 milliseconds, 1 runs of the pixel shader, 2 runs of the vertex shader, 3 triangles sent, 4 triangles left after clipping.
        /// </summary>
        public static double[,] Take()
        {
            var at = new double[Marks * Numbers];
            if (take == null || take(at) != 1) return null;
            var r = new double[Numbers, Parts.Length + 1]; double before = 0;
            for (int i = 0; i < Parts.Length; i++)
            {
                int k = (i == Parts.Length - 1 ? End : i + 1) * Numbers;
                if (at[k] < 0) continue;   // this part does not happen (no shadows)
                r[0, i] = at[k] - before; before = at[k];
                for (int n = 1; n < Numbers; n++) { r[n, i] = at[k + n]; r[n, Parts.Length] += at[k + n]; }
            }
            r[0, Parts.Length] = at[End * Numbers];
            return r;
        }

        public static void Stop()
        {
            if (camera) foreach (var kv in onCamera) camera.RemoveCommandBuffer(kv.Key, kv.Value);
            if (sun) foreach (var kv in onSun) sun.RemoveCommandBuffer(kv.Key, kv.Value);
            onCamera.Clear(); onSun.Clear();
            if (heavyA) { heavyA.Release(); heavyB.Release(); UnityEngine.Object.DestroyImmediate(heavyA); UnityEngine.Object.DestroyImmediate(heavyB); }
            stop?.Invoke(); take = null; stop = null;   // the library stays loaded: the card may still call it for a frame on its way
        }
    }
}
