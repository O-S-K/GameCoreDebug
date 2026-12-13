#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    internal enum DebugFilterGroupMode : byte
    {
        FolderTree = 0,
        ByScript = 1,
        ByMethod = 2,
        ByLogType = 3
    }

    [Serializable]
    internal sealed class DebugFilterPreset
    {
        public string Name;
        public List<string> MutedLogIds = new();
        public List<string> MutedDriftSignatures = new();
    }

    [Serializable]
    internal sealed class DebugFilterUndoEntry
    {
        public string OriginalFullPath;
        public string BackupFileName;
    }

    [Serializable]
    internal sealed class DebugFilterUndoManifest
    {
        public string CreatedAt;
        public List<DebugFilterUndoEntry> Files = new();
    }

    [Serializable]
    internal sealed class DebugFilterSerializedState
    {
        public bool AutoRefresh = true;
        public bool IncludeLocalPackages = false;
        public bool ShowLiveHitCounts = true;
        public bool SyncWithConsole = true;
        public bool ShowLoggedOnly = true;
        public int GroupMode = 0;
        public string LastUndoBackupDir = string.Empty;
        public List<string> MutedLogIds = new();
        public List<string> MutedDriftSignatures = new();
        public List<string> HiddenScripts = new();
        public List<DebugFilterPreset> Presets = new();
    }

    /// <summary>
    /// PRO Project-Local State, Rule Engine, Undo Backup & Live Hit Counter for Debug Filter.
    /// Stored under Library/GameCoreDebugFilter.json (zero Git noise, zero recompile when toggling!).
    /// </summary>
    internal sealed class DebugFilterState
    {
        public const string DefaultStateFilePath = "Library/GameCoreDebugFilter.json";
        public const string DefaultUndoRoot = "Library/GameCoreDebugFilter_UndoBackup";

        private static DebugFilterState s_Instance;
        public static DebugFilterState Instance => s_Instance ?? (s_Instance = Load(DefaultStateFilePath));

        private readonly string _storagePath;
        private readonly HashSet<string> _mutedLogIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _mutedDriftSigs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _hiddenScripts = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<DebugFilterPreset> _presets = new();
        private readonly ConcurrentDictionary<string, int> _liveHits = new(StringComparer.OrdinalIgnoreCase);

        public bool AutoRefresh { get; set; } = true;
        public bool IncludeLocalPackages { get; set; } = false;
        public bool ShowLiveHitCounts { get; set; } = true;
        /// <summary>Count hits in Edit Mode too and reset them whenever Unity's Console is cleared.</summary>
        public bool SyncWithConsole { get; set; } = true;
        /// <summary>Window lists only log lines that printed since the Console was last cleared (otherwise every line found in code).</summary>
        public bool ShowLoggedOnly { get; set; } = true;
        public DebugFilterGroupMode GroupMode { get; set; } = DebugFilterGroupMode.FolderTree;
        public string LastUndoBackupDir { get; private set; } = string.Empty;

        public bool HasAnyMutedRule => _mutedLogIds.Count > 0 || _mutedDriftSigs.Count > 0;
        public int MutedCount => _mutedLogIds.Count;
        public bool CanUndoLastDelete => !string.IsNullOrEmpty(LastUndoBackupDir) && File.Exists(Path.Combine(LastUndoBackupDir, "manifest.json"));
        public IReadOnlyList<DebugFilterPreset> Presets => _presets;
        public int HiddenScriptCount => _hiddenScripts.Count;

        public event Action OnLiveHitsChanged;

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
                    state.IncludeLocalPackages = data.IncludeLocalPackages;
                    state.ShowLiveHitCounts = data.ShowLiveHitCounts;
                    state.SyncWithConsole = data.SyncWithConsole;
                    state.ShowLoggedOnly = data.ShowLoggedOnly;
                    state.GroupMode = (DebugFilterGroupMode)Mathf.Clamp(data.GroupMode, 0, 3);
                    state.LastUndoBackupDir = data.LastUndoBackupDir ?? string.Empty;

                    if (data.MutedLogIds != null)
                        for (int i = 0; i < data.MutedLogIds.Count; i++)
                            if (!string.IsNullOrEmpty(data.MutedLogIds[i])) state._mutedLogIds.Add(data.MutedLogIds[i]);

                    if (data.MutedDriftSignatures != null)
                        for (int i = 0; i < data.MutedDriftSignatures.Count; i++)
                            if (!string.IsNullOrEmpty(data.MutedDriftSignatures[i])) state._mutedDriftSigs.Add(data.MutedDriftSignatures[i]);

                    if (data.HiddenScripts != null)
                        for (int i = 0; i < data.HiddenScripts.Count; i++)
                            if (!string.IsNullOrEmpty(data.HiddenScripts[i])) state._hiddenScripts.Add(data.HiddenScripts[i]);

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
                    IncludeLocalPackages = IncludeLocalPackages,
                    ShowLiveHitCounts = ShowLiveHitCounts,
                    SyncWithConsole = SyncWithConsole,
                    ShowLoggedOnly = ShowLoggedOnly,
                    GroupMode = (int)GroupMode,
                    LastUndoBackupDir = LastUndoBackupDir,
                    MutedLogIds = _mutedLogIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    MutedDriftSignatures = _mutedDriftSigs.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    HiddenScripts = _hiddenScripts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                    Presets = _presets
                };
                File.WriteAllText(_storagePath, JsonUtility.ToJson(data, prettyPrint: true), new UTF8Encoding(false));
            }
            catch { /* ignore transient IO lock */ }
        }

        public static string MakeLogId(string assetPath, int lineNumber)
            => $"{NormalizePathForMatch(assetPath)}|{lineNumber}";

        public bool IsLogEnabled(DebugFilterLogSite site)
        {
            if (site == null) return true;
            if (_mutedLogIds.Contains(site.Id)) return false;
            if (!string.IsNullOrEmpty(site.DriftSignature) && _mutedDriftSigs.Contains(site.DriftSignature)) return false;
            return true;
        }

        /// <summary>
        /// Checks exact (path|line) first, then falls back to line-drift signature (path::method::snippet)
        /// so adding blank lines above a muted log without recompiling still keeps it suppressed!
        /// </summary>
        public bool ShouldSuppress(string filePath, int lineNumber, string methodName = null, string formattedMessage = null)
        {
            if (!HasAnyMutedRule || string.IsNullOrEmpty(filePath)) return false;
            string norm = NormalizePathForMatch(filePath);
            if (_mutedLogIds.Contains($"{norm}|{lineNumber}")) return true;

            if (_mutedDriftSigs.Count > 0 && !string.IsNullOrEmpty(methodName) && !string.IsNullOrEmpty(formattedMessage))
            {
                string prefix = $"{norm}::{methodName}::";
                foreach (string sig in _mutedDriftSigs)
                {
                    if (!sig.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string snippet = sig.Substring(prefix.Length);
                    if (snippet.Length >= 4 && formattedMessage.IndexOf(snippet, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            return false;
        }

        public void RecordHit(string filePath, int lineNumber)
        {
            if (string.IsNullOrEmpty(filePath) || lineNumber <= 0) return;
            string id = MakeLogId(filePath, lineNumber);
            _liveHits.AddOrUpdate(id, 1, (_, prev) => prev + 1);
            OnLiveHitsChanged?.Invoke();
        }

        public int GetHitCount(DebugFilterLogSite site)
        {
            if (site == null) return 0;
            return _liveHits.TryGetValue(site.Id, out int c) ? c : 0;
        }

        public void ClearHitCounts()
        {
            _liveHits.Clear();
            OnLiveHitsChanged?.Invoke();
        }

        public void SetLogEnabled(DebugFilterLogSite site, bool enabled, bool save = true)
        {
            if (site == null) return;
            if (enabled)
            {
                _mutedLogIds.Remove(site.Id);
                if (!string.IsNullOrEmpty(site.DriftSignature)) _mutedDriftSigs.Remove(site.DriftSignature);
            }
            else
            {
                _mutedLogIds.Add(site.Id);
                if (!string.IsNullOrEmpty(site.DriftSignature)) _mutedDriftSigs.Add(site.DriftSignature);
            }
            if (save) Save();
        }

        public void SetMethodEnabled(DebugFilterMethodNode method, bool enabled, bool save = true)
        {
            if (method == null) return;
            for (int i = 0; i < method.Logs.Count; i++) SetLogEnabled(method.Logs[i], enabled, save: false);
            if (save) Save();
        }

        public void SetScriptEnabled(DebugFilterScriptNode script, bool enabled, bool save = true)
        {
            if (script == null) return;
            for (int m = 0; m < script.Methods.Count; m++) SetMethodEnabled(script.Methods[m], enabled, save: false);
            if (save) Save();
        }

        public void SetFolderEnabled(DebugFilterFolderNode folder, bool enabled, bool save = true)
        {
            if (folder == null) return;
            for (int i = 0; i < folder.Scripts.Count; i++) SetScriptEnabled(folder.Scripts[i], enabled, save: false);
            foreach (var sub in folder.SubFolders.Values) SetFolderEnabled(sub, enabled, save: false);
            if (save) Save();
        }

        public void SoloLogs(IEnumerable<DebugFilterLogSite> keepEnabled, DebugFilterScanResult fullScan)
        {
            if (fullScan == null) return;
            var keep = new HashSet<string>(keepEnabled.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < fullScan.AllLogs.Count; i++)
                SetLogEnabled(fullScan.AllLogs[i], keep.Contains(fullScan.AllLogs[i].Id), save: false);
            Save();
        }

        public void ResetAll()
        {
            _mutedLogIds.Clear();
            _mutedDriftSigs.Clear();
            Save();
        }

        // Script Visibility Filter
        public bool IsScriptVisibleInWindow(string assetPath) => !_hiddenScripts.Contains(NormalizePathForMatch(assetPath));

        public void SetScriptVisibleInWindow(string assetPath, bool visible, bool save = true)
        {
            string norm = NormalizePathForMatch(assetPath);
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
                    _hiddenScripts.Add(NormalizePathForMatch(scan.AllScripts[i].AssetPath));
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
                MutedLogIds = _mutedLogIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                MutedDriftSignatures = _mutedDriftSigs.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList()
            });
            Save();
        }

        public bool ApplyPreset(string name)
        {
            var found = _presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (found == null) return false;
            _mutedLogIds.Clear();
            _mutedDriftSigs.Clear();
            if (found.MutedLogIds != null)
                for (int i = 0; i < found.MutedLogIds.Count; i++) _mutedLogIds.Add(found.MutedLogIds[i]);
            if (found.MutedDriftSignatures != null)
                for (int i = 0; i < found.MutedDriftSignatures.Count; i++) _mutedDriftSigs.Add(found.MutedDriftSignatures[i]);
            Save();
            return true;
        }

        public void DeletePreset(string name)
        {
            _presets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            Save();
        }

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
        /// Safely deletes single-line AND multi-line debug statements (StartLine..EndLine) from source files,
        /// automatically saving a full byte-for-byte Undo backup snapshot first so UndoLastDelete() can restore cleanly!
        /// </summary>
        public int DeleteLogLinesWithUndo(IEnumerable<DebugFilterLogSite> sites, string undoRoot = DefaultUndoRoot, bool refreshAssetDb = true)
        {
            var byFile = new Dictionary<string, List<(int start, int end)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in sites)
            {
                if (s == null) continue;
                string full = !string.IsNullOrEmpty(s.FullFilePath) ? s.FullFilePath : Path.GetFullPath(s.AssetPath);
                if (string.IsNullOrEmpty(full) || !File.Exists(full)) continue;
                if (!byFile.TryGetValue(full, out var list))
                    byFile[full] = list = new List<(int, int)>();
                list.Add((s.LineNumber, Math.Max(s.LineNumber, s.EndLineNumber)));
            }

            if (byFile.Count == 0) return 0;

            string backupDir = Path.Combine(undoRoot, $"Undo_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N").Substring(0, 6)}");
            Directory.CreateDirectory(backupDir);
            var manifest = new DebugFilterUndoManifest { CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };

            int removedStatements = 0;
            int fileIdx = 0;

            foreach (var kv in byFile)
            {
                string fullPath = kv.Key;
                var lines = File.ReadAllLines(fullPath).ToList();
                var spans = kv.Value.OrderByDescending(sp => sp.start).ToList();

                // Verify at least 1 removable statement before writing backup
                var removable = new List<(int start, int end)>();
                for (int i = 0; i < spans.Count; i++)
                {
                    int sIdx = spans[i].start - 1;
                    int eIdx = spans[i].end - 1;
                    if (sIdx < 0 || eIdx >= lines.Count || sIdx > eIdx) continue;
                    if (lines[eIdx].TrimEnd().EndsWith(";", StringComparison.Ordinal))
                        removable.Add((sIdx, eIdx));
                }

                if (removable.Count == 0) continue;

                // Backup original file byte-for-byte
                string backupName = $"file_{fileIdx++}_{Path.GetFileName(fullPath)}";
                File.Copy(fullPath, Path.Combine(backupDir, backupName), overwrite: true);
                manifest.Files.Add(new DebugFilterUndoEntry { OriginalFullPath = fullPath, BackupFileName = backupName });

                for (int i = 0; i < removable.Count; i++)
                {
                    int sIdx = removable[i].start;
                    int count = removable[i].end - sIdx + 1;
                    if (sIdx >= 0 && sIdx + count <= lines.Count)
                    {
                        lines.RemoveRange(sIdx, count);
                        removedStatements++;
                    }
                }

                File.WriteAllLines(fullPath, lines, new UTF8Encoding(false));
            }

            if (manifest.Files.Count > 0)
            {
                File.WriteAllText(Path.Combine(backupDir, "manifest.json"), JsonUtility.ToJson(manifest, true), new UTF8Encoding(false));
                LastUndoBackupDir = backupDir;
                Save();
                if (refreshAssetDb) AssetDatabase.Refresh();
            }
            else
            {
                try { Directory.Delete(backupDir, recursive: true); } catch { }
            }

            return removedStatements;
        }

        public int UndoLastDelete(bool refreshAssetDb = true)
        {
            if (!CanUndoLastDelete) return 0;
            string manifestPath = Path.Combine(LastUndoBackupDir, "manifest.json");
            var manifest = JsonUtility.FromJson<DebugFilterUndoManifest>(File.ReadAllText(manifestPath));
            if (manifest == null || manifest.Files == null) return 0;

            int restored = 0;
            for (int i = 0; i < manifest.Files.Count; i++)
            {
                var entry = manifest.Files[i];
                string src = Path.Combine(LastUndoBackupDir, entry.BackupFileName);
                if (File.Exists(src) && !string.IsNullOrEmpty(entry.OriginalFullPath))
                {
                    File.Copy(src, entry.OriginalFullPath, overwrite: true);
                    restored++;
                }
            }

            try { Directory.Delete(LastUndoBackupDir, recursive: true); } catch { }
            LastUndoBackupDir = string.Empty;
            Save();
            if (refreshAssetDb && restored > 0) AssetDatabase.Refresh();
            return restored;
        }

        public static string NormalizePathForMatch(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return string.Empty;
            string norm = filePath.Replace('\\', '/');
            int idx = norm.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return norm.Substring(idx);
            int pIdx = norm.IndexOf("Packages/", StringComparison.OrdinalIgnoreCase);
            if (pIdx >= 0) return norm.Substring(pIdx);
            return norm;
        }
    }
}
#endif
