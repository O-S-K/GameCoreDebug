#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// 1-Click Editor menu helpers to enable/strip the GAMECORE_DEBUG scripting define symbol
    /// on the active build target without digging into Player Settings.
    /// </summary>
    public static class GameCoreDebugMenu
    {
        public const string DefineSymbol = CoreDebug.EnableSymbol;

        [MenuItem("GameCore/Debug/Toggle GAMECORE_DEBUG Symbol (Enable | Strip)", false, 30)]
        public static void ToggleDebugSymbol()
        {
            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            bool currentlyEnabled = HasDefine(target, DefineSymbol);
            SetDefine(target, DefineSymbol, !currentlyEnabled);
            Debug.Log($"[GameCore.Debug] '{DefineSymbol}' is now {(!currentlyEnabled ? "ENABLED (QA Debug active in non-dev builds)" : "STRIPPED (Clean Release)")} for {target.TargetName}.");
        }

        [MenuItem("GameCore/Debug/Strip GAMECORE_DEBUG (Prepare Release)", false, 31)]
        public static void StripForRelease()
        {
            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            SetDefine(target, DefineSymbol, enabled: false);
            Debug.Log($"[GameCore.Debug] Stripped '{DefineSymbol}' for {target.TargetName}. Release builds will contain 0 Debug UI / Console / Cheat code.");
        }

        [MenuItem("GameCore/Debug/Check Debug Build Status", false, 32)]
        public static void CheckStatus()
        {
            var target = NamedBuildTarget.FromBuildTargetGroup(EditorUserBuildSettings.selectedBuildTargetGroup);
            bool has = HasDefine(target, DefineSymbol);
            Debug.Log($"[GameCore.Debug] Target={target.TargetName} | GAMECORE_DEBUG={(has ? "ENABLED (WARNING: strip before Store Release!)" : "OFF (Safe for Store Release)")} | Editor/DevBuild=Auto-Active");
        }

        public static bool HasDefine(NamedBuildTarget target, string symbol)
        {
            return GetDefines(target).Contains(symbol, StringComparer.Ordinal);
        }

        public static void SetDefine(NamedBuildTarget target, string symbol, bool enabled)
        {
            var list = GetDefines(target);
            bool changed = false;

            if (enabled)
            {
                if (!list.Contains(symbol, StringComparer.Ordinal))
                {
                    list.Add(symbol);
                    changed = true;
                }
            }
            else
            {
                changed = list.RemoveAll(s => string.Equals(s, symbol, StringComparison.Ordinal)) > 0;
            }

            if (changed)
                PlayerSettings.SetScriptingDefineSymbols(target, list.ToArray());
        }

        private static List<string> GetDefines(NamedBuildTarget target)
        {
            PlayerSettings.GetScriptingDefineSymbols(target, out string[] defines);
            return defines != null ? defines.Where(s => !string.IsNullOrWhiteSpace(s)).ToList() : new List<string>();
        }
    }
}
#endif
