#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    [Serializable]
    internal sealed class DebugFilterPreset
    {
        public string Name;
        public List<string> MutedLogIds = new();
    }

    [Serializable]
    internal sealed class DebugFilterSerializedState
    {
        public bool AutoRefresh = true;
        public List<string> MutedLogIds = new();
        public List<string> HiddenScripts = new();
        public List<DebugFilterPreset> Presets = new();
    }

    /// <summary>
    /// Project-local persistence & rule store for Debug Filter (stored under Library/GameCoreDebugFilter.json
    /// so toggling checkboxes NEVER dirties Git or triggers C# recompilation!).
    /// </summary>
    internal sealed class DebugFilterState
    {
        public const string DefaultStateFilePath = "Library/GameCoreDebugFilter.json";

        private static DebugFilterState s_Instance;
        public static DebugFilterState Instance => s_Instance ?? (s_Instance = Load(DefaultStateFilePath));

        private readonly string _storagePath;
        private readonly HashSet<string> _mutedLogIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _hiddenScripts = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<DebugFilterPreset> _presets = new();

        public bool AutoRefresh { get; set; } = true;
        public bool HasAnyMutedRule => _mutedLogIds.Count > 0;
        public int MutedCount => _mutedLogIds.Count;
        public IReadOnlyList<DebugFilterPreset> Presets => _presets;
        public int HiddenScriptCount => _hiddenScripts.Count;

        public DebugFilterState(string storagePath = DefaultStateFilePath)
        {
            _storagePath = string.IsNullOrEmpty(storagePath) ? DefaultStateFilePath : storagePath;
        }

        public static DebugFilterState Load(string path = DefaultStateFilePath)
        {
            var state = new DebugFilterState(path);
            if (!File.Exists(path)) return state;

            try
            {
                string json = File.ReadAllText(path);
                var data = JsonUtility.FromJson<DebugFilterSerializedState>(json);
                if (data != null)
                {
                    state.AutoRefresh = data.AutoRefresh;
                    if (data.MutedLogIds != null)
                    {
                        for (int i = 0; i < data.MutedLogIds.Count; i++)
                            if (!string.IsNullOrEmpty(data.MutedLogIds[i])) state._mutedLogIds.Add(data.MutedLogIds[i]);
                    }
                    if (data.HiddenScripts != null)
                    {
                        for (int i = 0; i < data.HiddenScripts.Count; i++)
                            if (!string.IsNullOrEmpty(data.HiddenScripts[i])) state._hiddenScripts.Add(data.HiddenScripts[i]);
                    }
                    if (data.Presets != null)
                        state._presets.AddRange(data.Presets);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GameCore.DebugFilter] Could not read '{path}': {ex.Message}");
            }

            return state;
        }

        public void Save()
        {
            try
            {
                string dir = Path.GetDirectoryName(_storagePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var data = new DebugFilterSerializedState
                {
                    AutoRefresh = AutoRefresh,
                    MutedLogIds = _mutedLogIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    HiddenScripts = _hiddenScripts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    Presets = _presets
                };
                File.WriteAllText(_storagePath, JsonUtility.ToJson(data, prettyPrint: true), new UTF8Encoding(false));
            }
            catch { /* ignore transient IO lock */ }
        }

        public static string MakeLogId(string assetPath, int lineNumber)
            => $"{NormalizeAssetPath(assetPath)}|{lineNumber}";

        public bool IsLogEnabled(DebugFilterLogSite site) => site != null && !_mutedLogIds.Contains(site.Id);

        public bool ShouldSuppress(string assetPath, int lineNumber)
        {
            if (_mutedLogIds.Count == 0 || string.IsNullOrEmpty(assetPath)) return false;
            return _mutedLogIds.Contains(MakeLogId(assetPath, lineNumber));
        }

        public void SetLogEnabled(DebugFilterLogSite site, bool enabled, bool save = true)
        {
            if (site == null) return;
            if (enabled) _mutedLogIds.Remove(site.Id);
            else _mutedLogIds.Add(site.Id);
            if (save) Save();
        }

        public void SetMethodEnabled(DebugFilterMethodNode method, bool enabled, bool save = true)
        {
            if (method == null) return;
            for (int i = 0; i < method.Logs.Count; i++)
                SetLogEnabled(method.Logs[i], enabled, save: false);
            if (save) Save();
        }

        public void SetScriptEnabled(DebugFilterScriptNode script, bool enabled, bool save = true)
        {
            if (script == null) return;
            for (int m = 0; m < script.Methods.Count; m++)
                SetMethodEnabled(script.Methods[m], enabled, save: false);
            if (save) Save();
        }

        public void SetFolderEnabled(DebugFilterFolderNode folder, bool enabled, bool save = true)
        {
            if (folder == null) return;
            for (int i = 0; i < folder.Scripts.Count; i++)
                SetScriptEnabled(folder.Scripts[i], enabled, save: false);
            foreach (var sub in folder.SubFolders.Values)
                SetFolderEnabled(sub, enabled, save: false);
            if (save) Save();
        }

        public void SoloLogs(IEnumerable<DebugFilterLogSite> keepEnabled, DebugFilterScanResult fullScan)
        {
            if (fullScan == null) return;
            var keep = new HashSet<string>(keepEnabled.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < fullScan.AllLogs.Count; i++)
            {
                var log = fullScan.AllLogs[i];
                if (keep.Contains(log.Id)) _mutedLogIds.Remove(log.Id);
                else _mutedLogIds.Add(log.Id);
            }
            Save();
        }

        public void ResetAll()
        {
            _mutedLogIds.Clear();
            Save();
        }

        // Script Visibility Filter (Image 4 popup!)
        public bool IsScriptVisibleInWindow(string assetPath) => !_hiddenScripts.Contains(NormalizeAssetPath(assetPath));

        public void SetScriptVisibleInWindow(string assetPath, bool visible, bool save = true)
        {
            string norm = NormalizeAssetPath(assetPath);
            if (visible) _hiddenScripts.Remove(norm);
            else _hiddenScripts.Add(norm);
            if (save) Save();
        }

        public void SetAllScriptsVisible(DebugFilterScanResult scan, bool visible)
        {
            _hiddenScripts.Clear();
            if (!visible && scan != null)
            {
                for (int i = 0; i < scan.AllScripts.Count; i++)
                    _hiddenScripts.Add(NormalizeAssetPath(scan.AllScripts[i].AssetPath));
            }
            Save();
        }

        // Presets
        public void SavePreset(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string clean = name.Trim();
            _presets.RemoveAll(p => string.Equals(p.Name, clean, StringComparison.OrdinalIgnoreCase));
            _presets.Add(new DebugFilterPreset
            {
                Name = clean,
                MutedLogIds = _mutedLogIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList()
            });
            Save();
        }

        public bool ApplyPreset(string name)
        {
            var found = _presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (found == null) return false;
            _mutedLogIds.Clear();
            if (found.MutedLogIds != null)
            {
                for (int i = 0; i < found.MutedLogIds.Count; i++)
                    _mutedLogIds.Add(found.MutedLogIds[i]);
            }
            Save();
            return true;
        }

        public void DeletePreset(string name)
        {
            _presets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            Save();
        }

        // Counts active vs total for tri-state checkboxes
        public (int active, int total) CountActive(DebugFilterMethodNode method)
        {
            int active = 0;
            for (int i = 0; i < method.Logs.Count; i++)
                if (IsLogEnabled(method.Logs[i])) active++;
            return (active, method.Logs.Count);
        }

        public (int active, int total) CountActive(DebugFilterScriptNode script)
        {
            int active = 0, total = 0;
            for (int m = 0; m < script.Methods.Count; m++)
            {
                var (a, t) = CountActive(script.Methods[m]);
                active += a; total += t;
            }
            return (active, total);
        }

        public (int active, int total) CountActive(DebugFilterFolderNode folder, bool onlyVisibleScripts = true)
        {
            int active = 0, total = 0;
            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                if (onlyVisibleScripts && !IsScriptVisibleInWindow(folder.Scripts[i].AssetPath)) continue;
                var (a, t) = CountActive(folder.Scripts[i]);
                active += a; total += t;
            }
            foreach (var sub in folder.SubFolders.Values)
            {
                var (a, t) = CountActive(sub, onlyVisibleScripts);
                active += a; total += t;
            }
            return (active, total);
        }

        /// <summary>
        /// Permanently deletes the selected log call lines from their C# source files (used by "Delete All Debugs").
        /// Removes single-line statements cleanly without corrupting surrounding braces.
        /// </summary>
        public static int DeleteLogLinesFromSource(IEnumerable<DebugFilterLogSite> sites)
        {
            var byFile = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sites)
            {
                if (s == null || string.IsNullOrEmpty(s.AssetPath)) continue;
                if (!byFile.TryGetValue(s.AssetPath, out var set))
                    byFile[s.AssetPath] = set = new HashSet<int>();
                set.Add(s.LineNumber);
            }

            int removed = 0;
            foreach (var kv in byFile)
            {
                string fullPath = Path.GetFullPath(kv.Key);
                if (!File.Exists(fullPath)) continue;

                var lines = File.ReadAllLines(fullPath).ToList();
                bool modified = false;
                for (int i = lines.Count - 1; i >= 0; i--)
                {
                    int lineNum = i + 1;
                    if (!kv.Value.Contains(lineNum)) continue;

                    string trimmed = lines[i].Trim();
                    // Only auto-delete complete single-line statements ending with ';' to guarantee valid C# syntax
                    if (trimmed.EndsWith(";", StringComparison.Ordinal))
                    {
                        lines.RemoveAt(i);
                        removed++;
                        modified = true;
                    }
                }

                if (modified)
                    File.WriteAllLines(fullPath, lines, new UTF8Encoding(false));
            }

            if (removed > 0)
                AssetDatabase.Refresh();

            return removed;
        }

        public static string NormalizeAssetPath(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return string.Empty;
            string norm = filePath.Replace('\\', '/');
            int idx = norm.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? norm.Substring(idx) : norm;
        }
    }
}
#endif
