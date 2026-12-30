using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Descent.EditorTools
{
    /// Ambient sound from data: _Descent/audio.json lists looping sound sources. Clips are files under Assets/Descent/.
    ///
    ///   {"sources": [
    ///     {"name": "Bed_City", "clip": "Audio/bed_city.ogg", "volume": 0.35, "spatial": 0},
    ///     {"name": "Leaves_Slope_N", "clip": "Audio/leaves_a.ogg", "pos": [12, 6, 40], "volume": 0.6,
    ///      "spatial": 1, "near": 4, "far": 45, "radius": 6}]}
    ///
    /// spatial 0: a bed heard everywhere at the same level (2D, stereo kept). spatial 1: a point in the world (the
    /// clip is imported as mono); near = distance in metres inside which the level stays full, far = where it has
    /// faded to silence, radius = size of the sounding body in metres (a tree crown, not a point).
    /// pos: Unity metres (x east, y up, z north); with "above_ground": true pos[1] is a height above the ground
    /// under the point. volume 0..1. gain: extra decibels of the VRChat spatialiser (default 0). All sources loop and
    /// play from the start of their clip on load: Unity does not store AudioSource.time in a scene, so a start offset
    /// cannot be set here. Two sources that play the same recording need two files, one rotated round the loop
    /// (_Descent/audio/build_audio.py, VARIANTS), or they sound in step. They live under the root "Audio", rebuilt
    /// on every run (DescentBuild.BuildAll calls this).
    public static class DescentAudio
    {
        public const string File_ = "_Descent/audio.json";
        public const string RootName = "Audio";

        [Serializable]
        public class Source
        {
            public string name = "";
            public string clip = "";
            public float[] pos = new float[0];
            public bool above_ground = false;
            public float volume = 0.5f;
            public float spatial = 0f;
            public float near = 2f;
            public float far = 40f;
            public float radius = 0f;
            public float gain = 0f;
            public int priority = 128;
        }

        [Serializable] class AudioFile { public Source[] sources = new Source[0]; }

        [MenuItem("Descent/Build Audio")]
        public static void BuildMenu() => Debug.Log(Build());

        public static string Build()
        {
            var old = GameObject.Find("/" + RootName);
            if (old != null) UnityEngine.Object.DestroyImmediate(old);
            string path = Path.Combine(Directory.GetCurrentDirectory(), File_);
            if (!File.Exists(path)) return "[Descent] audio: no " + File_;
            AudioFile af;
            try { af = JsonUtility.FromJson<AudioFile>(File.ReadAllText(path)); }
            catch (Exception e) { return "[Descent] audio: " + File_ + ": " + e.Message; }
            if (af?.sources == null || af.sources.Length == 0) return "[Descent] audio: no sources in " + File_;

            Type vrcType = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                vrcType = asm.GetType("VRC.SDK3.Components.VRCSpatialAudioSource");
                if (vrcType != null) break;
            }
            var root = new GameObject(RootName);
            int groundMask = LayerMask.GetMask("Environment", "Default");
            int added = 0, beds = 0, points = 0, i = 0;
            var sb = new System.Text.StringBuilder();
            foreach (var s in af.sources)
            {
                i++;
                string assetPath = "Assets/Descent/" + s.clip;
                bool is3d = s.spatial > 0.01f;
                var imp = AssetImporter.GetAtPath(assetPath) as AudioImporter;
                if (imp == null) { sb.Append($"; no clip {s.clip}"); continue; }
                var clip0 = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
                bool longClip = clip0 != null && clip0.length > 90f;   // a dozen short loops cost less decoded from memory than as disk streams
                var st = imp.defaultSampleSettings;
                var wantLoad = longClip ? AudioClipLoadType.Streaming : AudioClipLoadType.CompressedInMemory;
                bool dirty = false;
                if (st.loadType != wantLoad) { st.loadType = wantLoad; dirty = true; }
                if (st.compressionFormat != AudioCompressionFormat.Vorbis) { st.compressionFormat = AudioCompressionFormat.Vorbis; dirty = true; }
                if (Mathf.Abs(st.quality - 0.6f) > 0.01f) { st.quality = 0.6f; dirty = true; }
                if (imp.forceToMono != is3d) { imp.forceToMono = is3d; dirty = true; }
                if (!imp.loadInBackground) { imp.loadInBackground = true; dirty = true; }
                if (dirty) { imp.defaultSampleSettings = st; imp.SaveAndReimport(); }
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
                if (clip == null) { sb.Append($"; clip {s.clip} did not import"); continue; }

                var go = new GameObject(string.IsNullOrEmpty(s.name) ? "Audio_" + i : s.name);
                go.transform.SetParent(root.transform, false);
                var p = s.pos != null && s.pos.Length >= 3 ? new Vector3(s.pos[0], s.pos[1], s.pos[2]) : Vector3.zero;
                if (is3d && s.above_ground)
                {
                    if (Physics.Raycast(new Vector3(p.x, 1000f, p.z), Vector3.down, out var hit, 2000f, groundMask, QueryTriggerInteraction.Ignore))
                        p.y = hit.point.y + s.pos[1];
                    else sb.Append($"; {go.name}: no ground under it");
                }
                go.transform.position = p;

                var a = go.AddComponent<AudioSource>();
                a.clip = clip;
                a.loop = true;
                a.playOnAwake = true;
                a.volume = Mathf.Clamp01(s.volume);
                a.priority = Mathf.Clamp(s.priority, 0, 255);
                a.spatialBlend = is3d ? 1f : 0f;
                a.dopplerLevel = 0f;
                a.reverbZoneMix = 0f;
                a.rolloffMode = AudioRolloffMode.Linear;
                a.minDistance = Mathf.Max(0.1f, s.near);
                a.maxDistance = Mathf.Max(a.minDistance + 1f, s.far);
                a.spread = is3d ? Mathf.Clamp(s.radius * 12f, 0f, 180f) : 0f;

                if (vrcType != null)
                {
                    var c = go.AddComponent(vrcType);
                    Set(c, "EnableSpatialization", is3d, sb);
                    Set(c, "UseAudioSourceVolumeCurve", false, sb);
                    Set(c, "Gain", s.gain, sb);
                    Set(c, "Near", is3d ? s.near : 0f, sb);
                    Set(c, "Far", is3d ? s.far : 40f, sb);
                    Set(c, "VolumetricRadius", is3d ? s.radius : 0f, sb);
                }
                added++;
                if (is3d) points++; else beds++;
            }
            if (vrcType == null) sb.Append("; VRCSpatialAudioSource type not found, plain AudioSources only");
            if (added == 0) UnityEngine.Object.DestroyImmediate(root);
            return $"[Descent] audio: {added} sources ({beds} beds, {points} points) from {File_}" + sb;
        }

        /// A sound that a script starts (the wings of birds): one 3D source, silent until Play, decoded in memory so that it starts at once.
        public static AudioSource Shot(Transform parent, string name, Vector3 at, string clipPath, float volume, float near, float far, float radius)
        {
            var imp = AssetImporter.GetAtPath(clipPath) as AudioImporter; if (imp == null) return null;
            var st = imp.defaultSampleSettings;
            if (st.loadType != AudioClipLoadType.DecompressOnLoad || !imp.forceToMono || Mathf.Abs(st.quality - 0.6f) > 0.01f)
            {
                st.loadType = AudioClipLoadType.DecompressOnLoad; st.compressionFormat = AudioCompressionFormat.Vorbis; st.quality = 0.6f; st.preloadAudioData = true;
                imp.defaultSampleSettings = st; imp.forceToMono = true; imp.loadInBackground = true; imp.SaveAndReimport();
            }
            var go = new GameObject(name); go.transform.SetParent(parent, false); go.transform.position = at;
            var a = go.AddComponent<AudioSource>(); a.clip = AssetDatabase.LoadAssetAtPath<AudioClip>(clipPath);
            a.loop = false; a.playOnAwake = false; a.volume = volume; a.spatialBlend = 1f; a.dopplerLevel = 0f; a.reverbZoneMix = 0f;
            a.rolloffMode = AudioRolloffMode.Linear; a.minDistance = near; a.maxDistance = far; a.spread = Mathf.Clamp(radius * 12f, 0f, 180f);
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType("VRC.SDK3.Components.VRCSpatialAudioSource"); if (t == null) continue;
                var sb = new System.Text.StringBuilder(); var c = go.AddComponent(t);
                Set(c, "EnableSpatialization", true, sb); Set(c, "UseAudioSourceVolumeCurve", false, sb); Set(c, "Gain", 0f, sb);
                Set(c, "Near", near, sb); Set(c, "Far", far, sb); Set(c, "VolumetricRadius", radius, sb); break;
            }
            return a;
        }

        static void Set(Component c, string field, object value, System.Text.StringBuilder sb)
        {
            var t = c.GetType();
            var f = t.GetField(field, BindingFlags.Public | BindingFlags.Instance);
            if (f != null) { f.SetValue(c, Convert.ChangeType(value, f.FieldType)); return; }
            var p = t.GetProperty(field, BindingFlags.Public | BindingFlags.Instance);
            if (p != null && p.CanWrite) { p.SetValue(c, Convert.ChangeType(value, p.PropertyType)); return; }
            if (sb.ToString().IndexOf("no member " + field, StringComparison.Ordinal) < 0) sb.Append("; VRCSpatialAudioSource has no member " + field);
        }
    }
}
