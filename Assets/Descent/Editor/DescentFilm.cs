using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.PostProcessing;

namespace Descent.EditorTools
{
    /// The film curve: a tone curve laid over the tone-mapped picture (look.json grading.film_curve, a flat list
    /// x0, y0, x1, y1, ... of display values 0..1, and grading.film_chroma).
    ///
    /// Why: with ACES alone the frames had blacks about twice as high and sunlit whites lower than photos and video
    /// of the same street (2026-12-22: luma percentiles 1/5/50/95/99 of 27 frames 18/37/128/203/219, of the 2025
    /// video 8/23/117/211/230), so the picture sat in a narrow, slightly milky band. PPv2 has no curve after the tone
    /// mapper in HDR mode, and a custom effect needs a script, which a VRChat world may not have.
    ///
    /// How: every colour of the world still goes through the same grading and ACES as before. PPv2 keeps that whole
    /// chain as one 33x33x33 lookup table. This class lets PPv2 build the table, reads it back, passes every entry
    /// through the film curve and hands the result to PPv2 as an "external" table. So nothing that was tuned through
    /// ACES moves except by the curve itself, and _Descent/tools/film_lut.py can show the effect on existing frames
    /// (film_curve.py holds the same curve in Python: keep the two in step).
    /// Without grading.film_curve the profile stays in plain HDR mode with ACES.
    public static class DescentFilm
    {
        public const string LutPath = "Assets/Descent/Settings/FilmLut.asset";

        public static string Apply(PostProcessProfile profile, ColorGrading cg, LookConfig cfg)
        {
            var c = cfg.grading.film_curve;
            if (c == null || c.Length < 4) return "";
            int k = c.Length / 2;
            var xs = new float[k]; var ys = new float[k];
            for (int i = 0; i < k; i++) { xs[i] = c[2 * i]; ys[i] = c[2 * i + 1]; }
            var m = Slopes(xs, ys);

            var cam = Camera.main;
            var layer = cam != null ? cam.GetComponent<PostProcessLayer>() : null;
            if (layer == null) return ", film curve NOT applied (no main camera with a post-processing layer)";
            // one render with the settings just written: PPv2 builds its table for them
            var rt = RenderTexture.GetTemporary(256, 144, 24, RenderTextureFormat.DefaultHDR);
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            try { cam.Render(); } finally { cam.targetTexture = prev; RenderTexture.ReleaseTemporary(rt); }

            RenderTexture lut = null;
            try
            {
                var bundle = layer.GetBundle<ColorGrading>();
                const BindingFlags bf = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                object renderer = bundle.GetType().GetProperty("renderer", bf).GetValue(bundle);
                lut = (RenderTexture)renderer.GetType().GetField("m_InternalLogLut", bf).GetValue(renderer);
            }
            catch (System.Exception e) { return ", film curve NOT applied (" + e.GetType().Name + " while looking for the PPv2 table)"; }
            if (lut == null || !lut.IsCreated()) return ", film curve NOT applied (PPv2 has built no table)";
            int n = lut.width;
            var req = AsyncGPUReadback.Request(lut, 0, 0, n, 0, n, 0, n, TextureFormat.RGBAHalf);
            req.WaitForCompletion();
            if (req.hasError || req.layerCount != n) return $", film curve NOT applied (table readback failed, {req.layerCount} layers)";

            var px = new Color[n * n * n];
            Color midIn = Color.black, midOut = Color.black;
            for (int z = 0; z < n; z++)
            {
                var data = req.GetData<ushort>(z);
                for (int i = 0; i < n * n; i++)
                {
                    var a = new Color(Mathf.HalfToFloat(data[i * 4]), Mathf.HalfToFloat(data[i * 4 + 1]), Mathf.HalfToFloat(data[i * 4 + 2]), 1f);
                    var b = Curve(a, xs, ys, m, cfg.grading.film_chroma);
                    px[z * n * n + i] = b;
                    if (z == n / 2 && i == (n / 2) * n + n / 2) { midIn = a; midOut = b; }
                }
            }
            var tex = AssetDatabase.LoadAssetAtPath<Texture3D>(LutPath);
            if (tex == null || tex.width != n)
            {
                tex = new Texture3D(n, n, n, TextureFormat.RGBAHalf, false) { name = "FilmLut", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 0 };
                AssetDatabase.CreateAsset(tex, LutPath);
            }
            tex.SetPixels(px);
            tex.Apply(false, false);
            EditorUtility.SetDirty(tex);
            cg.gradingMode.Override(GradingMode.External);
            cg.externalLut.Override(tex);
            return $", film curve with {k} points (table {n}^3; its middle entry {midIn.r:F3} {midIn.g:F3} {midIn.b:F3} -> {midOut.r:F3} {midOut.g:F3} {midOut.b:F3})";
        }

        /// Monotone cubic slopes (Fritsch-Carlson), as pchip() of film_curve.py.
        static float[] Slopes(float[] xs, float[] ys)
        {
            int n = xs.Length;
            var d = new float[n - 1]; var m = new float[n];
            for (int i = 0; i < n - 1; i++) d[i] = (ys[i + 1] - ys[i]) / (xs[i + 1] - xs[i]);
            m[0] = d[0]; m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0f ? 0f : (d[i - 1] + d[i]) * 0.5f;
            for (int i = 0; i < n - 1; i++)
            {
                if (d[i] == 0f) { m[i] = 0f; m[i + 1] = 0f; continue; }
                float a = m[i] / d[i], b = m[i + 1] / d[i], s = a * a + b * b;
                if (s > 9f) { float t = 3f / Mathf.Sqrt(s); m[i] = t * a * d[i]; m[i + 1] = t * b * d[i]; }
            }
            return m;
        }

        static float Eval(float x, float[] xs, float[] ys, float[] m)
        {
            int n = xs.Length;
            x = Mathf.Clamp(x, xs[0], xs[n - 1]);
            int i = 0;
            while (i < n - 2 && x >= xs[i + 1]) i++;
            float h = xs[i + 1] - xs[i], t = (x - xs[i]) / h, t2 = t * t, t3 = t2 * t;
            return (2f * t3 - 3f * t2 + 1f) * ys[i] + (t3 - 2f * t2 + t) * h * m[i] + (-2f * t3 + 3f * t2) * ys[i + 1] + (t3 - t2) * h * m[i + 1];
        }

        /// display-linear in, display-linear out; the curve itself works on the sRGB-encoded value
        static Color Curve(Color lin, float[] xs, float[] ys, float[] m, float chroma)
        {
            float er = Mathf.LinearToGammaSpace(Mathf.Clamp01(lin.r)), eg = Mathf.LinearToGammaSpace(Mathf.Clamp01(lin.g)), eb = Mathf.LinearToGammaSpace(Mathf.Clamp01(lin.b));
            float pr = Eval(er, xs, ys, m), pg = Eval(eg, xs, ys, m), pb = Eval(eb, xs, ys, m);
            float y = 0.2126f * er + 0.7152f * eg + 0.0722f * eb;
            float yn = Eval(y, xs, ys, m);
            float k = yn / Mathf.Max(y, 1e-4f);
            float lr = er * k, lg = eg * k, lb = eb * k;
            float mx = Mathf.Max(lr, Mathf.Max(lg, lb));
            if (mx > 1f)
            {
                float s = (1f - yn) / Mathf.Max(mx - yn, 1e-6f);
                lr = yn + (lr - yn) * s; lg = yn + (lg - yn) * s; lb = yn + (lb - yn) * s;
            }
            float r = Mathf.Clamp01(chroma * pr + (1f - chroma) * lr), g = Mathf.Clamp01(chroma * pg + (1f - chroma) * lg), b = Mathf.Clamp01(chroma * pb + (1f - chroma) * lb);
            return new Color(Mathf.GammaToLinearSpace(r), Mathf.GammaToLinearSpace(g), Mathf.GammaToLinearSpace(b), 1f);
        }
    }
}
