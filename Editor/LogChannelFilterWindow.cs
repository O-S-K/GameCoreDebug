#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using GameCore.Kernel;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Editor Log Channel Filter Window (Menu: GameCore -> Debug -> Log Channel Filter (Editor)),
    /// inspired by Debug Filter — lets developers mute noisy Core/Gameplay log categories
    /// and override MinLogLevel live in both EditMode and PlayMode (persisted via EditorPrefs).
    /// </summary>
    public sealed class LogChannelFilterWindow : EditorWindow
    {
        private const string PrefMinLevel = "GameCore.Debug.LogFilter.MinLevel";
        private const string PrefMutedCategories = "GameCore.Debug.LogFilter.Muted";
        private const string PrefCustomCategories = "GameCore.Debug.LogFilter.Custom";

        private static readonly string[] s_DefaultCategories =
        {
            "Boot", "UI", "Audio", "Pooling", "Storage", "Assets", "Web", "Scene", "Gameplay", "Security"
        };

        private static readonly HashSet<string> s_Muted = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> s_Custom = new();
        private static int s_MinLevelPref = -1; // -1 = use default

        private string _newCategoryInput = string.Empty;
        private Vector2 _scroll;

        [InitializeOnLoadMethod]
        private static void InitializeFilterHooks()
        {
            LoadPrefs();
            ApplyHooks();
        }

        [MenuItem("GameCore/Debug/Log Channel Filter (Editor)", false, 33)]
        public static void Open()
        {
            LoadPrefs();
            var win = GetWindow<LogChannelFilterWindow>("Log Channel Filter");
            win.minSize = new Vector2(360f, 420f);
            win.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("GameCore Log Channel Filter", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Mute noisy categories emitted via Core.Log.* or override MinLogLevel live in Unity Editor.\nDoes NOT affect Release builds.",
                MessageType.Info);

            EditorGUILayout.Space(6f);

            // Global MinLevel override
            string[] levelLabels = { "Default (Info)", "Trace", "Info", "Warning", "Error", "None (Mute All)" };
            int currentIdx = s_MinLevelPref < 0 ? 0 : s_MinLevelPref + 1;
            int nextIdx = EditorGUILayout.Popup("Min Log Level", currentIdx, levelLabels);
            if (nextIdx != currentIdx)
            {
                s_MinLevelPref = nextIdx == 0 ? -1 : nextIdx - 1;
                SavePrefs();
                ApplyHooks();
            }

            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Enable All Channels", GUILayout.Height(24f)))
                {
                    s_Muted.Clear();
                    SavePrefs();
                    ApplyHooks();
                }
                if (GUILayout.Button("Mute All Channels", GUILayout.Height(24f)))
                {
                    foreach (var c in GetAllCategories()) s_Muted.Add(c);
                    SavePrefs();
                    ApplyHooks();
                }
            }

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("Categories (uncheck to mute):", EditorStyles.boldLabel);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            var all = GetAllCategories();
            for (int i = 0; i < all.Count; i++)
            {
                string cat = all[i];
                bool enabled = !s_Muted.Contains(cat);
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool next = EditorGUILayout.ToggleLeft(cat, enabled);
                    if (next != enabled)
                    {
                        if (next) s_Muted.Remove(cat);
                        else s_Muted.Add(cat);
                        SavePrefs();
                        ApplyHooks();
                    }
                    if (GUILayout.Button("Solo", GUILayout.Width(48f)))
                    {
                        s_Muted.Clear();
                        foreach (var other in all)
                            if (!string.Equals(other, cat, StringComparison.OrdinalIgnoreCase)) s_Muted.Add(other);
                        SavePrefs();
                        ApplyHooks();
                    }
                }
            }
            EditorGUILayout.EndScrollView();

            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                _newCategoryInput = EditorGUILayout.TextField("Add Category", _newCategoryInput);
                if (GUILayout.Button("Add", GUILayout.Width(56f)) && !string.IsNullOrWhiteSpace(_newCategoryInput))
                {
                    string c = _newCategoryInput.Trim();
                    if (!s_DefaultCategories.Contains(c, StringComparer.OrdinalIgnoreCase) &&
                        !s_Custom.Contains(c, StringComparer.OrdinalIgnoreCase))
                    {
                        s_Custom.Add(c);
                        SavePrefs();
                    }
                    _newCategoryInput = string.Empty;
                }
            }
        }

        private static List<string> GetAllCategories()
        {
            var list = new List<string>(s_DefaultCategories);
            for (int i = 0; i < s_Custom.Count; i++)
            {
                if (!list.Contains(s_Custom[i], StringComparer.OrdinalIgnoreCase))
                    list.Add(s_Custom[i]);
            }
            // Auto-discover any live [Channel] tags captured during PlayMode
            var live = DebugLogBuffer.Instance.GetDiscoveredChannels();
            for (int i = 0; i < live.Length; i++)
            {
                if (!list.Contains(live[i], StringComparer.OrdinalIgnoreCase))
                    list.Add(live[i]);
            }
            return list;
        }

        private static void LoadPrefs()
        {
            s_MinLevelPref = EditorPrefs.GetInt(PrefMinLevel, -1);

            s_Muted.Clear();
            string mutedCsv = EditorPrefs.GetString(PrefMutedCategories, string.Empty);
            if (!string.IsNullOrEmpty(mutedCsv))
            {
                foreach (var item in mutedCsv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    s_Muted.Add(item.Trim());
            }

            s_Custom.Clear();
            string customCsv = EditorPrefs.GetString(PrefCustomCategories, string.Empty);
            if (!string.IsNullOrEmpty(customCsv))
            {
                foreach (var item in customCsv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    s_Custom.Add(item.Trim());
            }
        }

        private static void SavePrefs()
        {
            EditorPrefs.SetInt(PrefMinLevel, s_MinLevelPref);
            EditorPrefs.SetString(PrefMutedCategories, string.Join(";", s_Muted));
            EditorPrefs.SetString(PrefCustomCategories, string.Join(";", s_Custom));
        }

        private static void ApplyHooks()
        {
            LogService.GlobalMinLevelOverride = s_MinLevelPref < 0 ? (LogLevel?)null : (LogLevel)s_MinLevelPref;
            LogService.GlobalCategoryFilter = s_Muted.Count == 0
                ? null
                : (Func<string, bool>)(category => !s_Muted.Contains(category));
        }
    }
}
#endif
