using UdonSharp;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Descent.EditorTools
{
    /// The visitor's movement: the scene object /PlayerMotion with the U# behaviour DescentPlayerMotion, whose values
    /// come from _Descent/scene.json "player". Idempotent. The U# program asset lies next to the script and is created
    /// and compiled here the first time (a program that was never compiled cannot be attached to an object).
    public static class DescentPlayer
    {
        const string ScriptDir = "Assets/Descent/Udon/";

        [MenuItem("Descent/Apply Player Motion (scene.json)")]
        public static void ApplyMenu() => Debug.Log(Apply());

        static string EnsureProgram()
        {
            string name = nameof(DescentPlayerMotion);
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(ScriptDir + name + ".cs");
            if (script == null) return "ERROR script not imported: " + ScriptDir + name + ".cs";
            string path = ScriptDir + name + ".asset";
            var program = AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path);
            bool changed = false;
            if (program == null)
            {
                program = ScriptableObject.CreateInstance<UdonSharpProgramAsset>();
                program.sourceCsScript = script;
                program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion;
                AssetDatabase.CreateAsset(program, path);
                AssetDatabase.SaveAssets();
                changed = true;
            }
            else if (program.sourceCsScript == null || program.ScriptVersion < UdonSharpProgramVersion.CurrentVersion)
            {
                program.sourceCsScript = script;
                program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion;
                EditorUtility.SetDirty(program);
                AssetDatabase.SaveAssets();
                changed = true;
            }
            bool compile = changed || UdonSharpProgramAsset.IsAnyProgramAssetSourceDirty()
                           || program.CompiledVersion < UdonSharpProgramVersion.CurrentVersion;
            if (!compile) return "program ok";
            UdonSharp.Compiler.UdonSharpCompilerV1.CompileSync();
            if (program.CompiledVersion < UdonSharpProgramVersion.CurrentVersion) return "ERROR U# program " + name + " is not compiled (see the console)";
            if (UdonSharpProgramAsset.AnyUdonSharpScriptHasError()) return "ERROR U# compile errors (see the console)";
            return changed ? "program created and compiled" : "program recompiled";
        }

        public static string Apply()
        {
            string prog = EnsureProgram();
            if (prog.StartsWith("ERROR")) return "[Descent] player motion: " + prog;
            var p = SceneConfig.Load().player;
            var go = GameObject.Find("/PlayerMotion") ?? new GameObject("PlayerMotion");
            var pm = go.GetComponent<DescentPlayerMotion>();
            if (pm == null) pm = UdonSharpComponentExtensions.AddUdonSharpComponent<DescentPlayerMotion>(go);
            pm.walkSpeed = p.walk; pm.runSpeed = p.run; pm.strafeSpeed = p.strafe; pm.jumpImpulse = p.jump;
            pm.startFactor = Mathf.Clamp01(p.start_factor); pm.accelTime = p.accel_time; pm.decelTime = p.decel_time;
            UdonSharpEditorUtility.CopyProxyToUdon(pm);
            EditorUtility.SetDirty(pm);
            var ub = UdonSharpEditorUtility.GetBackingUdonBehaviour(pm);
            if (ub != null) EditorUtility.SetDirty(ub);
            EditorSceneManager.MarkSceneDirty(go.scene);
            return $"[Descent] player motion: walk {p.walk}, run {p.run}, strafe {p.strafe} m/s, jump {p.jump}, starts at {p.start_factor:0.##} of the " +
                   $"speed and reaches it in {p.accel_time} s; {prog}; Udon behaviour {(ub != null ? "ok" : "MISSING")}";
        }
    }
}
