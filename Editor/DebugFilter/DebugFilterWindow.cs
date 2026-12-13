#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Full Commercial PRO Debug Filter Window (matching & extending Asset Store Debug Filter 319186):
    /// - Integrated "Filter ▾" button on Unity Console Toolbar + Dockable Window + Hotkey (Ctrl+Shift+L)
    /// - 4-Level Folder -> Script -> Method (active/total + dead-method warning) -> Line (multi-line spans!)
    /// - 4 Grouping Modes (FolderTree / ByScript / ByMethod / ByLogType) + Optional Local Packages scan
    /// - 4 Log Types (Log / Warning / Error / Assert) with 1-click toolbar toggle chips
    /// - Tri-state checkboxes with ZERO-RECOMPILE live Console suppression + Line-Drift tolerance
    /// - Live PlayMode Hit Counters (×N spam indicator), Search Match Highlighting + Smart Auto-Expand
    /// - Rich-Text & Interpolated {var} preview, Source Context 5-line code preview drawer
    /// - Presets, Script Visibility Filter popup, Close Other, Solo, and Undoable Multi-Line Delete!
    /// </summary>
    public sealed class DebugFilterWindow : EditorWindow
    {
        private enum SearchMode : byte { All = 0, Message = 1, Script = 2, Method = 3, Folder = 4 }
        private enum ActiveFilter : byte { All = 0, ActiveOnly = 1, DisabledOnly = 2 }

        private static readonly Regex s_InterpVarRegex = new(@"(\{[A-Za-z_][\w\.\(\)]*\})", RegexOptions.Compiled);

        private DebugFilterScanResult _scan;
        private Vector2 _scroll;
        private string _searchQuery = string.Empty;
        private SearchMode _searchMode = SearchMode.All;
        private ActiveFilter _activeFilter = ActiveFilter.All;
        private bool _showLog = true;
        private bool _showWarn = true;
        private bool _showErr = true;
        private bool _showAssert = true;
        private bool _savingPreset;
        private string _newPresetName = string.Empty;
        private bool _showPreviewDrawer = true;
        private DebugFilterLogSite _selectedLog;
        private string[] _selectedPreviewLines;
        private int _selectedPreviewStartLine;
        private double _nextLiveRepaint;

        private readonly HashSet<string> _collapsedKeys = new(StringComparer.OrdinalIgnoreCase);

        private GUIContent _folderIcon;
        private GUIContent _scriptIcon;
        private GUIContent _infoIcon;
        private GUIContent _warnIcon;
        private GUIContent _errIcon;
        private GUIStyle _richMsgStyle;
        private GUIStyle _mutedMsgStyle;
        private GUIStyle _methodStyle;
        private GUIStyle _mutedMethodStyle;
        private GUIStyle _countStyle;
        private GUIStyle _warnBoxStyle;
        private GUIStyle _hitBadgeStyle;
        private GUIStyle _codeLineStyle;

        [MenuItem("GameCore/Debug/Debug Filter (Source Tree) %#l", false, 5)]
        public static void Open()
        {
            var win = GetWindow<DebugFilterWindow>("Debug Filter");
            win.minSize = new Vector2(450f, 400f);
            win.Show();
        }

        public static void OpenAsPopupOrFocus(Rect anchorRect)
        {
            if (HasOpenInstances<DebugFilterWindow>())
            {
                var existing = GetWindow<DebugFilterWindow>("Debug Filter");
                existing.Focus();
                return;
            }
            var win = GetWindow<DebugFilterWindow>("Debug Filter");
            win.minSize = new Vector2(450f, 420f);
            win.position = new Rect(Mathf.Max(40f, anchorRect.x - 160f), Mathf.Max(40f, anchorRect.y + 4f), 500f, 520f);
            win.Show();
        }

        private void OnEnable()
        {
            DebugFilterRuntimeInterceptor.Install();
            AssemblyReloadEvents.afterAssemblyReload += HandleAfterAssemblyReload;
            DebugFilterState.Instance.OnLiveHitsChanged += HandleLiveHitsChanged;
            ConsoleSync.Cleared += Repaint;
            RefreshScan();
        }

        private void OnDisable()
        {
            AssemblyReloadEvents.afterAssemblyReload -= HandleAfterAssemblyReload;
            DebugFilterState.Instance.OnLiveHitsChanged -= HandleLiveHitsChanged;
            ConsoleSync.Cleared -= Repaint;
        }

        private void HandleAfterAssemblyReload()
        {
            if (DebugFilterState.Instance.AutoRefresh)
                RefreshScan();
        }

        private void HandleLiveHitsChanged()
        {
            if (EditorApplication.timeSinceStartup >= _nextLiveRepaint)
            {
                _nextLiveRepaint = EditorApplication.timeSinceStartup + 0.25;
                Repaint();
            }
        }

        public void RefreshScan()
        {
            _scan = DebugFilterScanner.ScanProject("Assets", DebugFilterState.Instance.IncludeLocalPackages);
            if (_selectedLog != null)
                _selectedLog = _scan.AllLogs.FirstOrDefault(l => l.Id == _selectedLog.Id);
            LoadPreviewLines(_selectedLog);
            Repaint();
        }

        private void EnsureStyles()
        {
            if (_folderIcon == null) _folderIcon = EditorGUIUtility.IconContent("d_Folder Icon");
            if (_scriptIcon == null) _scriptIcon = EditorGUIUtility.IconContent("cs Script Icon");
            if (_infoIcon == null) _infoIcon = EditorGUIUtility.IconContent("console.infoicon.sml");
            if (_warnIcon == null) _warnIcon = EditorGUIUtility.IconContent("console.warnicon.sml");
            if (_errIcon == null) _errIcon = EditorGUIUtility.IconContent("console.erroricon.sml");

            if (_richMsgStyle == null)
            {
                _richMsgStyle = new GUIStyle(EditorStyles.label)
                {
                    richText = true,
                    clipping = TextClipping.Clip,
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 11
                };
            }
            if (_mutedMsgStyle == null)
            {
                _mutedMsgStyle = new GUIStyle(_richMsgStyle);
                _mutedMsgStyle.normal.textColor = new Color(0.48f, 0.50f, 0.55f, 0.78f);
            }
            if (_methodStyle == null)
            {
                _methodStyle = new GUIStyle(EditorStyles.label)
                {
                    richText = true,
                    fontStyle = FontStyle.Italic,
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 11
                };
                _methodStyle.normal.textColor = new Color(0.86f, 0.89f, 0.94f, 1f);
            }
            if (_mutedMethodStyle == null)
            {
                _mutedMethodStyle = new GUIStyle(_methodStyle);
                _mutedMethodStyle.normal.textColor = new Color(0.48f, 0.51f, 0.57f, 0.85f);
            }
            if (_countStyle == null)
            {
                _countStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleRight,
                    fontSize = 10
                };
                _countStyle.normal.textColor = new Color(0.68f, 0.72f, 0.78f, 1f);
            }
            if (_warnBoxStyle == null)
            {
                _warnBoxStyle = new GUIStyle(EditorStyles.helpBox)
                {
                    fontSize = 10,
                    wordWrap = true,
                    padding = new RectOffset(6, 6, 4, 4)
                };
            }
            if (_hitBadgeStyle == null)
            {
                _hitBadgeStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontStyle = FontStyle.Bold,
                    fontSize = 9
                };
            }
            if (_codeLineStyle == null)
            {
                _codeLineStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    fontSize = 10,
                    clipping = TextClipping.Clip
                };
            }
        }

        private void OnGUI()
        {
            EnsureStyles();
            if (_scan == null) RefreshScan();

            DrawTopToolbar();
            DrawQuickFilterStrip();

            if (_savingPreset)
                DrawSavePresetInlineBar();

            if (_scan.TotalScriptsWithLogs == 0)
            {
                EditorGUILayout.HelpBox(
                    "No Debug.Log*, Debug.Assert*, Core.Log.*, or [DebugFilter] calls found.\nTip: Enable 'Include Local Packages' in ⋮ Settings to also scan Packages/com.gamecore.*!",
                    MessageType.Info);
                DrawFooterBar();
                return;
            }

            if (DebugFilterState.Instance.ShowLoggedOnly && !AnyLogged())
            {
                GUILayout.FlexibleSpace();
                EditorGUILayout.LabelField(
                    DebugFilterState.Instance.SyncWithConsole
                        ? "Nothing logged since the Console was last cleared.\nLog lines appear here as they print. Click \"Logged\" to see every log line in code."
                        : "Nothing logged yet.\nTurn on \"Sync with Console\" in ⋮ to count editor logs too, or click \"Logged\" to see every log line in code.",
                    new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true, fontSize = 12 }, GUILayout.ExpandWidth(true), GUILayout.MinHeight(60f));
                GUILayout.FlexibleSpace();
                DrawFooterBar();
                return;
            }

            bool isSearching = !string.IsNullOrWhiteSpace(_searchQuery);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            switch (DebugFilterState.Instance.GroupMode)
            {
                case DebugFilterGroupMode.FolderTree:
                    DrawFolderTreeRoot(isSearching);
                    break;
                case DebugFilterGroupMode.ByScript:
                    DrawFlatByScript(isSearching);
                    break;
                case DebugFilterGroupMode.ByMethod:
                    DrawFlatByMethod(isSearching);
                    break;
                case DebugFilterGroupMode.ByLogType:
                    DrawGroupedByLogType(isSearching);
                    break;
            }
            EditorGUILayout.EndScrollView();

            if (_showPreviewDrawer && _selectedLog != null)
                DrawSourcePreviewDrawer();

            DrawFooterBar();
        }

        private bool AnyLogged()
        {
            var state = DebugFilterState.Instance;
            var all = _scan.AllLogs;
            for (int i = 0; i < all.Count; i++)
                if (state.GetHitCount(all[i]) > 0) return true;
            return false;
        }

        private void DrawTopToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button(new GUIContent("Clear", "Clear Unity's Console and these hit counts (like the Console's Clear button)."), EditorStyles.toolbarButton, GUILayout.Width(44f)))
                {
                    ConsoleSync.ClearConsoleAndCounts();
                    Repaint();
                }

                if (GUILayout.Button(new GUIContent($"Search ({_searchMode}) ▾", "Search Mode, Group By, Log Type & Filter Options"), EditorStyles.toolbarButton, GUILayout.Width(104f)))
                    ShowSearchFilterMenu();

                _searchQuery = EditorGUILayout.TextField(_searchQuery, EditorStyles.toolbarSearchField);
                if (!string.IsNullOrEmpty(_searchQuery) && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20f)))
                {
                    _searchQuery = string.Empty;
                    GUI.FocusControl(null);
                }

                if (GUILayout.Button(new GUIContent("?", "Debug Filter Reference & [DebugFilter] Guide"), EditorStyles.toolbarButton, GUILayout.Width(22f)))
                {
                    EditorUtility.DisplayDialog(
                        "GameCore Debug Filter PRO — Quick Guide",
                        "• Check / Uncheck any Folder, Script, Method, or Log Line to hide/show logs in Unity Console INSTANTLY (zero C# edits, zero recompile, line-drift tolerant!).\n\n" +
                        "• Single-click any Log Line to inspect 5 lines of surrounding source code below; Double-click to open IDE at exact line.\n\n" +
                        "• Right-click any node: Open IDE, Close Other, Solo, Enable/Disable All, Copy Message, Copy Path:Line, Reset, or Undoable Delete.\n\n" +
                        "• Tag custom logger wrappers with [DebugFilter] (or [DebugFilter(DebugFilterLogKind.Warning/Error/Assert)]). Built-in Debug.Log/Assert & Core.Log.* work automatically.\n\n" +
                        "• Shortcut: Ctrl+Shift+L (or click 'Filter ▾' right on Unity Console toolbar!).",
                        "Got it");
                }

                if (GUILayout.Button(new GUIContent("Presets", "Save / Load Debug Filter Presets"), EditorStyles.toolbarDropDown, GUILayout.Width(62f)))
                    ShowPresetsMenu();

                if (GUILayout.Button(new GUIContent("⋮", "Settings, Local Packages, Script Filter, Undo Delete & Cleanup"), EditorStyles.toolbarButton, GUILayout.Width(24f)))
                    ShowSettingsMenu();
            }
        }

        private void DrawQuickFilterStrip()
        {
            var state = DebugFilterState.Instance;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                // 1-click Group By switcher
                if (GUILayout.Button(new GUIContent($"Group: {state.GroupMode} ▾", "Change grouping layout"), EditorStyles.toolbarButton, GUILayout.Width(112f)))
                {
                    var gm = new GenericMenu();
                    foreach (DebugFilterGroupMode m in Enum.GetValues(typeof(DebugFilterGroupMode)))
                    {
                        var captured = m;
                        gm.AddItem(new GUIContent(m.ToString()), state.GroupMode == captured, () => { state.GroupMode = captured; state.Save(); Repaint(); });
                    }
                    gm.ShowAsContext();
                }

                // 1-click Active / Muted filter toggle
                string actLbl = _activeFilter == ActiveFilter.All ? "All" : (_activeFilter == ActiveFilter.ActiveOnly ? "Active" : "Muted");
                if (GUILayout.Button(new GUIContent(actLbl, "Cycle All / Active Only / Muted Only"), EditorStyles.toolbarButton, GUILayout.Width(50f)))
                    _activeFilter = (ActiveFilter)(((int)_activeFilter + 1) % 3);

                // Logged (mirrors the Console) / In code (every log line found in the project)
                bool loggedOnly = state.ShowLoggedOnly;
                string viewLbl = loggedOnly ? "Logged" : "In code";
                if (GUILayout.Button(new GUIContent(viewLbl, loggedOnly
                        ? "Showing only lines that printed since the Console was last cleared (counts match the Console). Click to show every log line in code."
                        : "Showing every log line found in code. Click to show only lines that printed since the Console was last cleared."),
                        EditorStyles.toolbarButton, GUILayout.Width(58f)))
                {
                    state.ShowLoggedOnly = !loggedOnly;
                    state.Save();
                }

                GUILayout.FlexibleSpace();

                // 1-click Severity Toggle Chips: Info | Warn | Error | Assert — message counts in Logged view, line counts in code view.
                CountForChips(out int logs, out int warns, out int errs, out int asserts);
                string unit = state.ShowLoggedOnly ? "messages since the Console was cleared" : "log lines in code";
                _showLog = DrawSeverityChip(_infoIcon, logs, _showLog, "Toggle Info logs (" + unit + ")");
                _showWarn = DrawSeverityChip(_warnIcon, warns, _showWarn, "Toggle Warning logs (" + unit + ")");
                _showErr = DrawSeverityChip(_errIcon, errs, _showErr, "Toggle Error & Exception logs (" + unit + ")");
                _showAssert = DrawSeverityChip(_errIcon, asserts, _showAssert, "Toggle Debug.Assert logs (" + unit + ")", "A:");
            }
        }

        private void CountForChips(out int logs, out int warns, out int errs, out int asserts)
        {
            var state = DebugFilterState.Instance;
            if (!state.ShowLoggedOnly)
            {
                logs = _scan.TotalLogCount;
                warns = _scan.TotalWarnCount;
                errs = _scan.TotalErrorCount;
                asserts = _scan.TotalAssertCount;
                return;
            }

            // Messages printed since the last Console clear; muted lines are left out because the Console never showed them.
            logs = warns = errs = asserts = 0;
            var all = _scan.AllLogs;
            for (int i = 0; i < all.Count; i++)
            {
                var log = all[i];
                int hits = state.GetHitCount(log);
                if (hits == 0 || !state.IsLogEnabled(log)) continue;
                switch (log.Kind)
                {
                    case DebugFilterLogKind.Warning: warns += hits; break;
                    case DebugFilterLogKind.Error: errs += hits; break;
                    case DebugFilterLogKind.Assert: asserts += hits; break;
                    default: logs += hits; break;
                }
            }
        }

        private bool DrawSeverityChip(GUIContent icon, int count, bool active, string tooltip, string prefix = "")
        {
            var prevBg = GUI.backgroundColor;
            var prevCol = GUI.contentColor;
            GUI.backgroundColor = active ? new Color(0.55f, 0.72f, 1f, 1f) : new Color(0.55f, 0.55f, 0.55f, 0.6f);
            GUI.contentColor = active ? Color.white : new Color(0.60f, 0.62f, 0.66f, 0.7f);
            var content = new GUIContent($" {prefix}{count}", icon.image, tooltip);
            bool clicked = GUILayout.Button(content, EditorStyles.toolbarButton, GUILayout.MinWidth(44f));
            GUI.backgroundColor = prevBg;
            GUI.contentColor = prevCol;
            return clicked ? !active : active;
        }

        private void DrawSavePresetInlineBar()
        {
            using (new EditorGUILayout.HorizontalScope("box"))
            {
                EditorGUILayout.LabelField("Preset Name:", GUILayout.Width(82f));
                _newPresetName = EditorGUILayout.TextField(_newPresetName);
                if (GUILayout.Button("Save", GUILayout.Width(54f)) && !string.IsNullOrWhiteSpace(_newPresetName))
                {
                    DebugFilterState.Instance.SavePreset(_newPresetName);
                    _newPresetName = string.Empty;
                    _savingPreset = false;
                }
                if (GUILayout.Button("Cancel", GUILayout.Width(56f)))
                {
                    _newPresetName = string.Empty;
                    _savingPreset = false;
                }
            }
        }

        private void DrawSourcePreviewDrawer()
        {
            var state = DebugFilterState.Instance;
            bool enabled = state.IsLogEnabled(_selectedLog);

            EditorGUILayout.Space(2f);
            using (new EditorGUILayout.VerticalScope("box"))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string span = _selectedLog.EndLineNumber > _selectedLog.LineNumber
                        ? $"L{_selectedLog.LineNumber}-{_selectedLog.EndLineNumber}"
                        : $"L{_selectedLog.LineNumber}";
                    EditorGUILayout.LabelField($"{_selectedLog.AssetPath} ({span}) — {_selectedLog.MethodName}()", EditorStyles.boldLabel);

                    if (GUILayout.Button(enabled ? "Mute" : "Unmute", GUILayout.Width(56f)))
                    {
                        state.SetLogEnabled(_selectedLog, !enabled);
                        Repaint();
                    }
                    if (GUILayout.Button("Open IDE", GUILayout.Width(68f)))
                        OpenInIde(_selectedLog.FullFilePath, _selectedLog.AssetPath, _selectedLog.LineNumber);
                    if (GUILayout.Button("×", GUILayout.Width(22f)))
                        _selectedLog = null;
                }

                if (_selectedPreviewLines != null)
                {
                    for (int i = 0; i < _selectedPreviewLines.Length; i++)
                    {
                        int lineNo = _selectedPreviewStartLine + i;
                        bool inSpan = lineNo >= _selectedLog.LineNumber && lineNo <= _selectedLog.EndLineNumber;
                        Rect r = GUILayoutUtility.GetRect(0f, 15f, GUILayout.ExpandWidth(true));
                        if (inSpan) EditorGUI.DrawRect(r, new Color(0.22f, 0.44f, 0.85f, 0.28f));
                        GUI.Label(r, $"{lineNo,4} │ {_selectedPreviewLines[i]}", _codeLineStyle);
                    }
                }
            }
        }

        private void DrawFooterBar()
        {
            var state = DebugFilterState.Instance;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                string pkgTag = state.IncludeLocalPackages ? " +Pkgs" : "";
                string hidInfo = state.HiddenScriptCount > 0 ? $" | {state.HiddenScriptCount} hid" : "";
                GUILayout.Label($"Scripts:{_scan.TotalScriptsWithLogs}{pkgTag} | Logs:{_scan.AllLogs.Count} | Muted:{state.MutedCount}{hidInfo}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();

                if (state.CanUndoLastDelete && GUILayout.Button("Undo Delete", EditorStyles.toolbarButton, GUILayout.Width(80f)))
                {
                    int restored = state.UndoLastDelete();
                    Debug.Log($"[GameCore.DebugFilter] Restored {restored} file(s) from Undo snapshot.");
                    RefreshScan();
                }

                if (state.MutedCount > 0 && GUILayout.Button("Unmute All", EditorStyles.toolbarButton, GUILayout.Width(72f)))
                {
                    state.ResetAll();
                    Repaint();
                }

                if (GUILayout.Button("Script Filter", EditorStyles.toolbarButton, GUILayout.Width(80f)))
                    ScriptVisibilityFilterWindow.Open(_scan, () => Repaint());
            }
        }

        private void ShowSearchFilterMenu()
        {
            var state = DebugFilterState.Instance;
            var menu = new GenericMenu();
            foreach (SearchMode mode in Enum.GetValues(typeof(SearchMode)))
            {
                var captured = mode;
                menu.AddItem(new GUIContent($"Search Mode/{mode}"), _searchMode == captured, () => { _searchMode = captured; Repaint(); });
            }

            menu.AddSeparator("");
            foreach (DebugFilterGroupMode gm in Enum.GetValues(typeof(DebugFilterGroupMode)))
            {
                var captured = gm;
                menu.AddItem(new GUIContent($"Group By/{gm}"), state.GroupMode == captured, () => { state.GroupMode = captured; state.Save(); Repaint(); });
            }

            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Log Type/Info (Log)"), _showLog, () => { _showLog = !_showLog; Repaint(); });
            menu.AddItem(new GUIContent("Log Type/Warning"), _showWarn, () => { _showWarn = !_showWarn; Repaint(); });
            menu.AddItem(new GUIContent("Log Type/Error & Exception"), _showErr, () => { _showErr = !_showErr; Repaint(); });
            menu.AddItem(new GUIContent("Log Type/Assert"), _showAssert, () => { _showAssert = !_showAssert; Repaint(); });

            menu.AddSeparator("");
            foreach (ActiveFilter af in Enum.GetValues(typeof(ActiveFilter)))
            {
                var captured = af;
                menu.AddItem(new GUIContent($"Filter Options/{af}"), _activeFilter == captured, () => { _activeFilter = captured; Repaint(); });
            }
            menu.ShowAsContext();
        }

        private void ShowPresetsMenu()
        {
            var state = DebugFilterState.Instance;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Save Current State as Preset..."), false, () => { _savingPreset = true; Repaint(); });
            menu.AddSeparator("");

            if (state.Presets.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent("(No saved presets)"));
            }
            else
            {
                for (int i = 0; i < state.Presets.Count; i++)
                {
                    string name = state.Presets[i].Name;
                    menu.AddItem(new GUIContent($"Load/{name}"), false, () => { state.ApplyPreset(name); Repaint(); });
                    menu.AddItem(new GUIContent($"Delete/{name}"), false, () => { state.DeletePreset(name); Repaint(); });
                }
            }
            menu.ShowAsContext();
        }

        private void ShowSettingsMenu()
        {
            var state = DebugFilterState.Instance;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Refresh"), false, RefreshScan);
            menu.AddItem(new GUIContent("Auto Refresh"), state.AutoRefresh, () => { state.AutoRefresh = !state.AutoRefresh; state.Save(); });
            menu.AddItem(new GUIContent("Include Local Packages (Packages/)"), state.IncludeLocalPackages, () =>
            {
                state.IncludeLocalPackages = !state.IncludeLocalPackages;
                state.Save();
                RefreshScan();
            });
            menu.AddItem(new GUIContent("Show Live Hit Counts (×N)"), state.ShowLiveHitCounts, () => { state.ShowLiveHitCounts = !state.ShowLiveHitCounts; state.Save(); Repaint(); });
            menu.AddItem(new GUIContent("Sync with Console (count editor logs, clear with the Console)"), state.SyncWithConsole, () =>
            {
                state.SyncWithConsole = !state.SyncWithConsole;
                state.Save();
                Repaint();
            });
            menu.AddItem(new GUIContent("Show Source Preview Drawer"), _showPreviewDrawer, () => { _showPreviewDrawer = !_showPreviewDrawer; Repaint(); });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Script Filter..."), false, () => ScriptVisibilityFilterWindow.Open(_scan, () => Repaint()));
            menu.AddItem(new GUIContent("Clear Live Hit Counters"), false, () => { state.ClearHitCounts(); Repaint(); });
            menu.AddItem(new GUIContent("Expand All"), false, () => { _collapsedKeys.Clear(); Repaint(); });
            menu.AddItem(new GUIContent("Collapse All Methods"), false, () =>
            {
                for (int s = 0; s < _scan.AllScripts.Count; s++)
                    for (int m = 0; m < _scan.AllScripts[s].Methods.Count; m++)
                        _collapsedKeys.Add("M:" + _scan.AllScripts[s].Methods[m].Id);
                Repaint();
            });
            menu.AddSeparator("");
            if (state.CanUndoLastDelete)
                menu.AddItem(new GUIContent("Undo Last Delete (Restore Files)"), false, () => { state.UndoLastDelete(); RefreshScan(); });
            menu.AddItem(new GUIContent("Reset Changes (Enable All)"), false, () => { state.ResetAll(); Repaint(); });
            menu.AddItem(new GUIContent("Delete All Debugs in Project (Undoable)..."), false, () => ConfirmAndDeleteLogs(_scan.AllLogs, "the entire project"));
            menu.ShowAsContext();
        }

        // ===========================
        // GROUPING VIEWS
        // ===========================
        private void DrawFolderTreeRoot(bool autoExpand)
        {
            foreach (var top in _scan.Root.SubFolders.Values)
                DrawFolderRecursive(top, 0, autoExpand);
            for (int i = 0; i < _scan.Root.Scripts.Count; i++)
                if (DebugFilterState.Instance.IsScriptVisibleInWindow(_scan.Root.Scripts[i].AssetPath) && ScriptHasVisibleLogs(_scan.Root.Scripts[i]))
                    DrawScriptNode(_scan.Root.Scripts[i], 0, autoExpand, null);
        }

        private void DrawFlatByScript(bool autoExpand)
        {
            var state = DebugFilterState.Instance;
            for (int i = 0; i < _scan.AllScripts.Count; i++)
            {
                var sc = _scan.AllScripts[i];
                if (!state.IsScriptVisibleInWindow(sc.AssetPath) || !ScriptHasVisibleLogs(sc)) continue;
                DrawScriptNode(sc, 0, autoExpand, _scan.AllScripts);
            }
        }

        private void DrawFlatByMethod(bool autoExpand)
        {
            var state = DebugFilterState.Instance;
            for (int s = 0; s < _scan.AllScripts.Count; s++)
            {
                var sc = _scan.AllScripts[s];
                if (!state.IsScriptVisibleInWindow(sc.AssetPath)) continue;
                for (int m = 0; m < sc.Methods.Count; m++)
                {
                    var meth = sc.Methods[m];
                    if (!MethodHasVisibleLogs(sc, meth)) continue;
                    DrawMethodNode(sc, meth, 0, autoExpand, showScriptPrefix: true);
                }
            }
        }

        private void DrawGroupedByLogType(bool autoExpand)
        {
            DrawLogTypeBucket(DebugFilterLogKind.Error, "Errors & Exceptions", _errIcon, autoExpand);
            DrawLogTypeBucket(DebugFilterLogKind.Warning, "Warnings", _warnIcon, autoExpand);
            DrawLogTypeBucket(DebugFilterLogKind.Assert, "Assertions", _errIcon, autoExpand);
            DrawLogTypeBucket(DebugFilterLogKind.Log, "Info Logs", _infoIcon, autoExpand);
        }

        private void DrawLogTypeBucket(DebugFilterLogKind kind, string title, GUIContent icon, bool autoExpand)
        {
            var state = DebugFilterState.Instance;
            var matched = new List<DebugFilterLogSite>();
            for (int s = 0; s < _scan.AllScripts.Count; s++)
            {
                var sc = _scan.AllScripts[s];
                if (!state.IsScriptVisibleInWindow(sc.AssetPath)) continue;
                for (int m = 0; m < sc.Methods.Count; m++)
                {
                    var meth = sc.Methods[m];
                    for (int l = 0; l < meth.Logs.Count; l++)
                    {
                        var log = meth.Logs[l];
                        if (log.Kind == kind && MatchesFilters(sc, meth, log))
                            matched.Add(log);
                    }
                }
            }
            if (matched.Count == 0) return;

            string key = "T:" + kind;
            bool expanded = autoExpand || !_collapsedKeys.Contains(key);
            int active = matched.Count(l => state.IsLogEnabled(l));

            Rect r = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            DrawTriStateRow(r, 0, active, matched.Count, expanded, icon, $"{title} ({active}/{matched.Count})",
                kind == DebugFilterLogKind.Log ? matched.Count : 0,
                kind == DebugFilterLogKind.Warning ? matched.Count : 0,
                kind == DebugFilterLogKind.Error ? matched.Count : 0,
                kind == DebugFilterLogKind.Assert ? matched.Count : 0,
                next => { for (int i = 0; i < matched.Count; i++) state.SetLogEnabled(matched[i], next, false); state.Save(); Repaint(); },
                () => ToggleFold(key), null,
                () => ShowNodeContextMenu(title, matched, null, null, 0, null));

            if (!expanded) return;
            for (int i = 0; i < matched.Count; i++)
                DrawLogLineNode(matched[i], 1, showScriptLabel: true);
        }

        // ===========================
        // TREE NODES + INDENT GUIDES
        // ===========================
        private bool FolderHasVisibleContent(DebugFilterFolderNode folder)
        {
            var state = DebugFilterState.Instance;
            for (int i = 0; i < folder.Scripts.Count; i++)
                if (state.IsScriptVisibleInWindow(folder.Scripts[i].AssetPath) && ScriptHasVisibleLogs(folder.Scripts[i]))
                    return true;
            foreach (var sub in folder.SubFolders.Values)
                if (FolderHasVisibleContent(sub)) return true;
            return false;
        }

        private bool ScriptHasVisibleLogs(DebugFilterScriptNode script)
        {
            for (int m = 0; m < script.Methods.Count; m++)
                if (MethodHasVisibleLogs(script, script.Methods[m])) return true;
            return false;
        }

        private bool MethodHasVisibleLogs(DebugFilterScriptNode script, DebugFilterMethodNode method)
        {
            for (int i = 0; i < method.Logs.Count; i++)
                if (MatchesFilters(script, method, method.Logs[i])) return true;
            return false;
        }

        private bool MatchesFilters(DebugFilterScriptNode script, DebugFilterMethodNode method, DebugFilterLogSite log)
        {
            var filterState = DebugFilterState.Instance;
            if (filterState.ShowLoggedOnly && filterState.GetHitCount(log) == 0) return false;

            if (log.Kind == DebugFilterLogKind.Log && !_showLog) return false;
            if (log.Kind == DebugFilterLogKind.Warning && !_showWarn) return false;
            if (log.Kind == DebugFilterLogKind.Error && !_showErr) return false;
            if (log.Kind == DebugFilterLogKind.Assert && !_showAssert) return false;

            bool isActive = DebugFilterState.Instance.IsLogEnabled(log);
            if (_activeFilter == ActiveFilter.ActiveOnly && !isActive) return false;
            if (_activeFilter == ActiveFilter.DisabledOnly && isActive) return false;

            if (string.IsNullOrWhiteSpace(_searchQuery)) return true;
            string q = _searchQuery.Trim();

            return _searchMode switch
            {
                SearchMode.Message => log.DisplayMessage.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0,
                SearchMode.Script => script.ScriptName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0,
                SearchMode.Method => method.MethodName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0,
                SearchMode.Folder => script.AssetPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0,
                _ => log.DisplayMessage.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     script.ScriptName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     method.MethodName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     script.AssetPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
            };
        }

        // Logged view: badges count messages printed since the last Console clear (muted lines never reached the Console).
        private static (int logs, int warns, int errs, int asserts) LoggedCounts(IEnumerable<DebugFilterLogSite> sites)
        {
            var state = DebugFilterState.Instance;
            int l = 0, w = 0, e = 0, a = 0;
            foreach (var log in sites)
            {
                int hits = state.GetHitCount(log);
                if (hits == 0 || !state.IsLogEnabled(log)) continue;
                switch (log.Kind)
                {
                    case DebugFilterLogKind.Warning: w += hits; break;
                    case DebugFilterLogKind.Error: e += hits; break;
                    case DebugFilterLogKind.Assert: a += hits; break;
                    default: l += hits; break;
                }
            }
            return (l, w, e, a);
        }

        private void DrawFolderRecursive(DebugFilterFolderNode folder, int depth, bool autoExpand)
        {
            if (!FolderHasVisibleContent(folder)) return;

            var state = DebugFilterState.Instance;
            string foldKey = "F:" + folder.FolderPath;
            bool expanded = autoExpand || !_collapsedKeys.Contains(foldKey);

            var (active, total) = state.CountActive(folder, onlyVisibleScripts: true);
            var (fl, fw, fe, fa) = state.ShowLoggedOnly
                ? LoggedCounts(CollectFolderLogs(folder))
                : (folder.LogCount, folder.WarnCount, folder.ErrorCount, folder.AssertCount);
            Rect rowRect = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            DrawTriStateRow(
                rowRect, depth, active, total, expanded, _folderIcon, HighlightMatch(folder.Name),
                fl, fw, fe, fa,
                onToggleCheck: next => { state.SetFolderEnabled(folder, next); Repaint(); },
                onToggleFold: () => ToggleFold(foldKey),
                onDoubleClick: null,
                onRightClick: () => ShowNodeContextMenu(folder.Name, CollectFolderLogs(folder), null, null, 0, null));

            if (!expanded) return;

            foreach (var sub in folder.SubFolders.Values)
                DrawFolderRecursive(sub, depth + 1, autoExpand);

            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                var script = folder.Scripts[i];
                if (!state.IsScriptVisibleInWindow(script.AssetPath) || !ScriptHasVisibleLogs(script)) continue;
                DrawScriptNode(script, depth + 1, autoExpand, folder.Scripts);
            }
        }

        private void DrawScriptNode(DebugFilterScriptNode script, int depth, bool autoExpand, List<DebugFilterScriptNode> siblingScripts)
        {
            var state = DebugFilterState.Instance;
            string foldKey = "S:" + script.AssetPath;
            bool expanded = autoExpand || !_collapsedKeys.Contains(foldKey);

            var (active, total) = state.CountActive(script);
            var (sl, sw, se, sa) = state.ShowLoggedOnly
                ? LoggedCounts(CollectScriptLogs(script))
                : (script.LogCount, script.WarnCount, script.ErrorCount, script.AssertCount);
            Rect rowRect = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            DrawTriStateRow(
                rowRect, depth, active, total, expanded, _scriptIcon, HighlightMatch(script.ScriptName),
                sl, sw, se, sa,
                onToggleCheck: next => { state.SetScriptEnabled(script, next); Repaint(); },
                onToggleFold: () => ToggleFold(foldKey),
                onDoubleClick: () => OpenInIde(script.FullFilePath, script.AssetPath, 1),
                onRightClick: () => ShowNodeContextMenu(script.ScriptName, CollectScriptLogs(script), script.FullFilePath, script.AssetPath, 1,
                    closeOthers: siblingScripts == null ? null : () =>
                    {
                        for (int k = 0; k < siblingScripts.Count; k++)
                            if (siblingScripts[k] != script) _collapsedKeys.Add("S:" + siblingScripts[k].AssetPath);
                        _collapsedKeys.Remove(foldKey);
                        Repaint();
                    }));

            if (!expanded) return;

            for (int m = 0; m < script.Methods.Count; m++)
            {
                var method = script.Methods[m];
                if (!MethodHasVisibleLogs(script, method)) continue;
                DrawMethodNode(script, method, depth + 1, autoExpand, showScriptPrefix: false);
            }
        }

        private void DrawMethodNode(DebugFilterScriptNode script, DebugFilterMethodNode method, int depth, bool autoExpand, bool showScriptPrefix)
        {
            var state = DebugFilterState.Instance;
            string foldKey = "M:" + method.Id;
            bool expanded = autoExpand || !_collapsedKeys.Contains(foldKey);

            var (active, total) = state.CountActive(method);
            Rect rowRect = GUILayoutUtility.GetRect(0f, 19f, GUILayout.ExpandWidth(true));
            DrawIndentGuides(rowRect, depth);

            HandleRowClicks(rowRect,
                onSingleClick: null,
                onDoubleClick: () => OpenInIde(script.FullFilePath, script.AssetPath, method.DeclarationLine),
                onRightClick: () => ShowNodeContextMenu(method.MethodName, method.Logs, script.FullFilePath, script.AssetPath, method.DeclarationLine,
                    closeOthers: () =>
                    {
                        for (int k = 0; k < script.Methods.Count; k++)
                            if (script.Methods[k] != method) _collapsedKeys.Add("M:" + script.Methods[k].Id);
                        _collapsedKeys.Remove(foldKey);
                        Repaint();
                    }));

            float indent = depth * 16f + 4f;
            DrawTriStateCheckbox(new Rect(indent, rowRect.y + 2f, 16f, 16f), active, total, next => { state.SetMethodEnabled(method, next); Repaint(); });

            if (GUI.Button(new Rect(indent + 18f, rowRect.y + 1f, 14f, 18f), expanded ? "▼" : "▶", EditorStyles.miniLabel))
                ToggleFold(foldKey);

            string title = showScriptPrefix ? $"{script.ScriptName}.{method.MethodName}" : method.MethodName;
            Rect lblRect = new Rect(indent + 34f, rowRect.y, rowRect.width - indent - 40f, rowRect.height);
            GUI.Label(lblRect, new GUIContent($"{HighlightMatch(title)} ({active}/{total})", $"{title} — Active {active} / Total {total}"), active > 0 ? _methodStyle : _mutedMethodStyle);

            if (!expanded) return;

            if (method.IsLikelyUnused)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space((depth + 1) * 16f + 6f);
                    EditorGUILayout.LabelField(
                        new GUIContent($" '{method.MethodName}' method is never called anywhere in the project.", _warnIcon.image),
                        _warnBoxStyle);
                    GUILayout.Space(8f);
                }
            }

            for (int i = 0; i < method.Logs.Count; i++)
            {
                var log = method.Logs[i];
                if (!MatchesFilters(script, method, log)) continue;
                DrawLogLineNode(log, depth + 1, showScriptLabel: false);
            }
        }

        private void DrawLogLineNode(DebugFilterLogSite log, int depth, bool showScriptLabel)
        {
            var state = DebugFilterState.Instance;
            bool enabled = state.IsLogEnabled(log);
            bool selected = _selectedLog == log;

            Rect rowRect = GUILayoutUtility.GetRect(0f, 19f, GUILayout.ExpandWidth(true));
            if (selected)
                EditorGUI.DrawRect(rowRect, new Color(0.22f, 0.44f, 0.85f, 0.30f));
            else if (rowRect.Contains(Event.current.mousePosition))
                EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.045f));

            DrawIndentGuides(rowRect, depth);

            HandleRowClicks(rowRect,
                onSingleClick: () => { _selectedLog = log; LoadPreviewLines(log); Repaint(); },
                onDoubleClick: () => OpenInIde(log.FullFilePath, log.AssetPath, log.LineNumber),
                onRightClick: () => ShowNodeContextMenu($"Line {log.LineNumber}", new[] { log }, log.FullFilePath, log.AssetPath, log.LineNumber, null, log));

            float indent = depth * 16f + 4f;
            bool next = EditorGUI.Toggle(new Rect(indent, rowRect.y + 2f, 16f, 16f), enabled);
            if (next != enabled)
            {
                state.SetLogEnabled(log, next);
                Repaint();
            }

            GUIContent icon = (log.Kind == DebugFilterLogKind.Error || log.Kind == DebugFilterLogKind.Assert)
                ? _errIcon
                : (log.Kind == DebugFilterLogKind.Warning ? _warnIcon : _infoIcon);

            var prevCol = GUI.color;
            if (!enabled) GUI.color = new Color(1f, 1f, 1f, 0.38f);
            GUI.Label(new Rect(indent + 19f, rowRect.y + 2f, 16f, 16f), icon);
            GUI.color = prevCol;

            int hits = state.ShowLiveHitCounts ? state.GetHitCount(log) : 0;
            float rightReserve = hits > 0 ? 48f : 6f;

            string linePrefix = log.EndLineNumber > log.LineNumber ? $"{log.LineNumber}-{log.EndLineNumber}" : log.LineNumber.ToString();
            string scriptPrefix = showScriptLabel ? $"<color=#8F97A5>[{log.ScriptName}.{log.MethodName}]</color> " : string.Empty;
            string assertPrefix = log.Kind == DebugFilterLogKind.Assert ? "<color=#E06C75>[ASSERT]</color> " : string.Empty;
            string styledMsg = FormatPreviewMessage(log.DisplayMessage);
            string fullLabel = $"{scriptPrefix}{assertPrefix}{linePrefix}: {styledMsg}";

            Rect msgRect = new Rect(indent + 37f, rowRect.y, Mathf.Max(30f, rowRect.width - indent - 37f - rightReserve), rowRect.height);
            GUI.Label(msgRect, new GUIContent(fullLabel, $"{log.AssetPath}:{log.LineNumber}\n{log.RawCallText}"), enabled ? _richMsgStyle : _mutedMsgStyle);

            if (hits > 0)
            {
                Rect hitRect = new Rect(rowRect.xMax - 44f, rowRect.y + 2f, 38f, 15f);
                Color badgeBg = hits >= 50 ? new Color(0.82f, 0.24f, 0.24f, 0.9f) : (hits >= 10 ? new Color(0.82f, 0.56f, 0.14f, 0.9f) : new Color(0.24f, 0.36f, 0.58f, 0.9f));
                EditorGUI.DrawRect(hitRect, badgeBg);
                GUI.Label(hitRect, hits > 999 ? "999+" : $"×{hits}", _hitBadgeStyle);
            }
        }

        private void DrawTriStateRow(
            Rect rowRect, int depth, int active, int total, bool expanded,
            GUIContent icon, string richTitle, int logCount, int warnCount, int errCount, int assertCount,
            Action<bool> onToggleCheck, Action onToggleFold, Action onDoubleClick, Action onRightClick)
        {
            if (rowRect.Contains(Event.current.mousePosition))
                EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.045f));

            DrawIndentGuides(rowRect, depth);
            HandleRowClicks(rowRect, null, onDoubleClick, onRightClick);

            float indent = depth * 16f + 4f;
            DrawTriStateCheckbox(new Rect(indent, rowRect.y + 2f, 16f, 16f), active, total, onToggleCheck);

            if (GUI.Button(new Rect(indent + 18f, rowRect.y + 1f, 14f, 18f), expanded ? "▼" : "▶", EditorStyles.miniLabel))
                onToggleFold?.Invoke();

            if (icon != null) GUI.Label(new Rect(indent + 33f, rowRect.y + 2f, 16f, 16f), icon);

            float rightBlockW = 148f;
            Rect lblRect = new Rect(indent + 52f, rowRect.y, Mathf.Max(40f, rowRect.width - indent - 52f - rightBlockW), rowRect.height);
            GUI.Label(lblRect, richTitle, _richMsgStyle);

            DrawRightSeverityBadges(new Rect(rowRect.xMax - rightBlockW, rowRect.y, rightBlockW - 6f, rowRect.height), logCount, warnCount, errCount + assertCount);
        }

        private static void DrawIndentGuides(Rect rowRect, int depth)
        {
            Color rail = new Color(1f, 1f, 1f, 0.07f);
            for (int d = 0; d < depth; d++)
            {
                float x = d * 16f + 11f;
                EditorGUI.DrawRect(new Rect(x, rowRect.y, 1f, rowRect.height), rail);
            }
        }

        private void DrawRightSeverityBadges(Rect area, int logs, int warns, int errs)
        {
            float x = area.xMax;
            if (errs > 0) x = DrawSingleBadge(x, area.y, errs, _errIcon);
            if (warns > 0) x = DrawSingleBadge(x, area.y, warns, _warnIcon);
            if (logs > 0) DrawSingleBadge(x, area.y, logs, _infoIcon);
        }

        private float DrawSingleBadge(float rightEdge, float y, int count, GUIContent icon)
        {
            const float iconW = 15f;
            const float numW = 26f;
            GUI.Label(new Rect(rightEdge - iconW, y + 2f, iconW, 16f), icon);
            GUI.Label(new Rect(rightEdge - iconW - numW, y, numW, 18f), count.ToString(), _countStyle);
            return rightEdge - iconW - numW - 4f;
        }

        private static void DrawTriStateCheckbox(Rect rect, int active, int total, Action<bool> onChanged)
        {
            bool allOn = total > 0 && active == total;
            bool mixed = active > 0 && active < total;

            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            bool next = EditorGUI.Toggle(rect, allOn);
            EditorGUI.showMixedValue = false;

            if (EditorGUI.EndChangeCheck())
                onChanged?.Invoke(mixed || !allOn);
        }

        private static void HandleRowClicks(Rect rowRect, Action onSingleClick, Action onDoubleClick, Action onRightClick)
        {
            var e = Event.current;
            if (e == null || !rowRect.Contains(e.mousePosition)) return;

            if (e.type == EventType.ContextClick && onRightClick != null)
            {
                onRightClick();
                e.Use();
            }
            else if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (e.clickCount == 2 && onDoubleClick != null)
                {
                    onDoubleClick();
                    e.Use();
                }
                else if (e.clickCount == 1 && onSingleClick != null && e.mousePosition.x > rowRect.x + 24f)
                {
                    onSingleClick();
                }
            }
        }

        private void ShowNodeContextMenu(string nodeName, IEnumerable<DebugFilterLogSite> logs, string fullPath, string assetPath, int openLine, Action closeOthers, DebugFilterLogSite singleLog = null)
        {
            var list = logs.ToList();
            var state = DebugFilterState.Instance;
            var menu = new GenericMenu();

            if (!string.IsNullOrEmpty(fullPath) || !string.IsNullOrEmpty(assetPath))
                menu.AddItem(new GUIContent($"Open '{nodeName}' in IDE"), false, () => OpenInIde(fullPath, assetPath, openLine));

            if (closeOthers != null)
                menu.AddItem(new GUIContent("Close Other"), false, () => closeOthers());

            menu.AddItem(new GUIContent("Solo (Mute All Other Logs)"), false, () => { state.SoloLogs(list, _scan); Repaint(); });
            menu.AddItem(new GUIContent("Enable All in Selection"), false, () =>
            {
                for (int i = 0; i < list.Count; i++) state.SetLogEnabled(list[i], true, save: false);
                state.Save();
                Repaint();
            });
            menu.AddItem(new GUIContent("Disable All in Selection"), false, () =>
            {
                for (int i = 0; i < list.Count; i++) state.SetLogEnabled(list[i], false, save: false);
                state.Save();
                Repaint();
            });

            if (singleLog != null)
            {
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("Copy Log Message"), false, () => GUIUtility.systemCopyBuffer = singleLog.DisplayMessage);
                menu.AddItem(new GUIContent("Copy File:Line"), false, () => GUIUtility.systemCopyBuffer = $"{singleLog.AssetPath}:{singleLog.LineNumber}");
            }

            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Reset Changes (Enable All Project Logs)"), false, () => { state.ResetAll(); Repaint(); });
            menu.AddItem(new GUIContent($"Delete Debugs in '{nodeName}' (Undoable)..."), false, () => ConfirmAndDeleteLogs(list, $"'{nodeName}'"));
            menu.ShowAsContext();
        }

        private void ConfirmAndDeleteLogs(IReadOnlyList<DebugFilterLogSite> sites, string scopeLabel)
        {
            if (sites == null || sites.Count == 0) return;
            if (!EditorUtility.DisplayDialog(
                "Delete Debug Logs (Undoable)",
                $"Delete {sites.Count} debug statement(s) (including multi-line calls) in {scopeLabel}?\n\nA full backup snapshot will be saved so you can click 'Undo Delete' to restore all files cleanly.",
                "Delete", "Cancel"))
                return;

            int removed = DebugFilterState.Instance.DeleteLogLinesWithUndo(sites);
            Debug.Log($"[GameCore.DebugFilter] Deleted {removed} log statement(s) (Undo snapshot saved — click 'Undo Delete' in footer to restore).");
            RefreshScan();
        }

        private void LoadPreviewLines(DebugFilterLogSite site)
        {
            _selectedPreviewLines = null;
            if (site == null) return;
            string path = !string.IsNullOrEmpty(site.FullFilePath) ? site.FullFilePath : Path.GetFullPath(site.AssetPath);
            if (!File.Exists(path)) return;

            try
            {
                string[] all = File.ReadAllLines(path);
                int start = Mathf.Max(0, site.LineNumber - 3);
                int end = Mathf.Min(all.Length - 1, Math.Max(site.LineNumber, site.EndLineNumber) + 1);
                int len = end - start + 1;
                _selectedPreviewStartLine = start + 1;
                _selectedPreviewLines = new string[len];
                for (int i = 0; i < len; i++)
                    _selectedPreviewLines[i] = all[start + i];
            }
            catch { _selectedPreviewLines = null; }
        }

        private static List<DebugFilterLogSite> CollectScriptLogs(DebugFilterScriptNode script)
        {
            var list = new List<DebugFilterLogSite>(script.TotalLogs);
            for (int m = 0; m < script.Methods.Count; m++) list.AddRange(script.Methods[m].Logs);
            return list;
        }

        private static List<DebugFilterLogSite> CollectFolderLogs(DebugFilterFolderNode folder)
        {
            var list = new List<DebugFilterLogSite>(folder.TotalLogs);
            for (int i = 0; i < folder.Scripts.Count; i++) list.AddRange(CollectScriptLogs(folder.Scripts[i]));
            foreach (var sub in folder.SubFolders.Values) list.AddRange(CollectFolderLogs(sub));
            return list;
        }

        private void ToggleFold(string key)
        {
            if (!_collapsedKeys.Add(key)) _collapsedKeys.Remove(key);
            Repaint();
        }

        private static void OpenInIde(string fullPath, string assetPath, int line)
        {
            if (!string.IsNullOrEmpty(assetPath))
            {
                var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
                if (asset != null) { AssetDatabase.OpenAsset(asset, Mathf.Max(1, line)); return; }
            }
            string target = !string.IsNullOrEmpty(fullPath) ? fullPath : Path.GetFullPath(assetPath);
            if (!string.IsNullOrEmpty(target))
                UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(target, Mathf.Max(1, line));
        }

        private string FormatPreviewMessage(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string s = SanitizeRichTextForPreview(raw);
            // Highlight interpolated {variable} tokens in cyan (matching Debug Filter Images 1 & 2!)
            if (s.Contains("$\""))
                s = s_InterpVarRegex.Replace(s, "<color=#56B6C2>$1</color>");
            return HighlightMatch(s);
        }

        private string HighlightMatch(string text)
        {
            if (string.IsNullOrWhiteSpace(_searchQuery) || string.IsNullOrEmpty(text)) return text;
            // Avoid corrupting existing <color=...> tags during highlight
            if (text.Contains("<color")) return text;
            string q = _searchQuery.Trim();
            int idx = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return text;
            string hit = text.Substring(idx, q.Length);
            return text.Substring(0, idx) + $"<color=#FFD166><b>{hit}</b></color>" + text.Substring(idx + q.Length);
        }

        private static string SanitizeRichTextForPreview(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            int openColor = CountOccurrences(raw, "<color");
            int closeColor = CountOccurrences(raw, "</color>");
            if (openColor > closeColor) raw += string.Concat(Enumerable.Repeat("</color>", openColor - closeColor));
            int openB = CountOccurrences(raw, "<b>");
            int closeB = CountOccurrences(raw, "</b>");
            if (openB > closeB) raw += string.Concat(Enumerable.Repeat("</b>", openB - closeB));
            int openI = CountOccurrences(raw, "<i>");
            int closeI = CountOccurrences(raw, "</i>");
            if (openI > closeI) raw += string.Concat(Enumerable.Repeat("</i>", openI - closeI));
            return raw;
        }

        private static int CountOccurrences(string text, string token)
        {
            int c = 0, idx = 0;
            while ((idx = text.IndexOf(token, idx, StringComparison.OrdinalIgnoreCase)) >= 0) { c++; idx += token.Length; }
            return c;
        }
    }

    /// <summary>
    /// Secondary Script Visibility Filter Popup Window (Debug Filter Image 4):
    /// Lets developers focus the main Debug Filter window on only the relevant Folders / Scripts in large projects.
    /// </summary>
    internal sealed class ScriptVisibilityFilterWindow : EditorWindow
    {
        private DebugFilterScanResult _scan;
        private Action _onChanged;
        private Vector2 _scroll;
        private string _search = string.Empty;
        private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);

        private GUIContent _folderIcon;
        private GUIContent _scriptIcon;
        private GUIContent _infoIcon;
        private GUIContent _warnIcon;
        private GUIContent _errIcon;
        private GUIStyle _countStyle;

        public static void Open(DebugFilterScanResult scan, Action onChanged)
        {
            var win = GetWindow<ScriptVisibilityFilterWindow>(utility: true, title: "Script Visibility Filter");
            win._scan = scan;
            win._onChanged = onChanged;
            win.minSize = new Vector2(360f, 400f);
            win.Show();
        }

        private void OnGUI()
        {
            if (_folderIcon == null) _folderIcon = EditorGUIUtility.IconContent("d_Folder Icon");
            if (_scriptIcon == null) _scriptIcon = EditorGUIUtility.IconContent("cs Script Icon");
            if (_infoIcon == null) _infoIcon = EditorGUIUtility.IconContent("console.infoicon.sml");
            if (_warnIcon == null) _warnIcon = EditorGUIUtility.IconContent("console.warnicon.sml");
            if (_errIcon == null) _errIcon = EditorGUIUtility.IconContent("console.erroricon.sml");
            if (_countStyle == null) _countStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight, fontSize = 10 };

            var state = DebugFilterState.Instance;
            if (_scan == null) _scan = DebugFilterScanner.ScanProject("Assets", state.IncludeLocalPackages);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("Show All", EditorStyles.toolbarButton, GUILayout.Width(64f)))
                {
                    state.SetAllScriptsVisible(_scan, true);
                    _onChanged?.Invoke();
                }
                if (GUILayout.Button("Hide All", EditorStyles.toolbarButton, GUILayout.Width(60f)))
                {
                    state.SetAllScriptsVisible(_scan, false);
                    _onChanged?.Invoke();
                }
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var top in _scan.Root.SubFolders.Values) DrawFolder(top, 0);
            EditorGUILayout.EndScrollView();
        }

        private void DrawFolder(DebugFilterFolderNode folder, int depth)
        {
            if (folder.TotalLogs == 0) return;
            var state = DebugFilterState.Instance;
            bool expanded = !string.IsNullOrWhiteSpace(_search) || !_collapsed.Contains(folder.FolderPath);

            var (vis, tot) = CountVisibleScripts(folder);
            Rect row = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            float indent = depth * 16f + 4f;

            bool allOn = tot > 0 && vis == tot;
            bool mixed = vis > 0 && vis < tot;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            EditorGUI.Toggle(new Rect(indent, row.y + 2f, 16f, 16f), allOn);
            EditorGUI.showMixedValue = false;
            if (EditorGUI.EndChangeCheck())
            {
                SetFolderVisibleRecursive(folder, mixed || !allOn);
                state.Save();
                _onChanged?.Invoke();
            }

            if (GUI.Button(new Rect(indent + 18f, row.y + 1f, 14f, 18f), expanded ? "▼" : "▶", EditorStyles.miniLabel))
            {
                if (!_collapsed.Add(folder.FolderPath)) _collapsed.Remove(folder.FolderPath);
            }

            GUI.Label(new Rect(indent + 33f, row.y + 2f, 16f, 16f), _folderIcon);
            GUI.Label(new Rect(indent + 52f, row.y, row.width - indent - 180f, row.height), folder.Name);
            DrawCounts(row.xMax - 6f, row.y, folder.LogCount, folder.WarnCount, folder.ErrorCount + folder.AssertCount);

            if (!expanded) return;

            foreach (var sub in folder.SubFolders.Values) DrawFolder(sub, depth + 1);
            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                var sc = folder.Scripts[i];
                if (!string.IsNullOrWhiteSpace(_search) && sc.ScriptName.IndexOf(_search.Trim(), StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                Rect sRow = GUILayoutUtility.GetRect(0f, 19f, GUILayout.ExpandWidth(true));
                float sInd = (depth + 1) * 16f + 4f;
                bool cur = state.IsScriptVisibleInWindow(sc.AssetPath);
                bool nxt = EditorGUI.Toggle(new Rect(sInd, sRow.y + 2f, 16f, 16f), cur);
                if (nxt != cur)
                {
                    state.SetScriptVisibleInWindow(sc.AssetPath, nxt);
                    _onChanged?.Invoke();
                }
                GUI.Label(new Rect(sInd + 19f, sRow.y + 2f, 16f, 16f), _scriptIcon);
                GUI.Label(new Rect(sInd + 38f, sRow.y, sRow.width - sInd - 166f, sRow.height), sc.ScriptName);
                DrawCounts(sRow.xMax - 6f, sRow.y, sc.LogCount, sc.WarnCount, sc.ErrorCount + sc.AssertCount);
            }
        }

        private void DrawCounts(float rightEdge, float y, int l, int w, int e)
        {
            float x = rightEdge;
            if (e > 0) { GUI.Label(new Rect(x - 15f, y + 2f, 15f, 16f), _errIcon); GUI.Label(new Rect(x - 39f, y, 24f, 18f), e.ToString(), _countStyle); x -= 43f; }
            if (w > 0) { GUI.Label(new Rect(x - 15f, y + 2f, 15f, 16f), _warnIcon); GUI.Label(new Rect(x - 39f, y, 24f, 18f), w.ToString(), _countStyle); x -= 43f; }
            if (l > 0) { GUI.Label(new Rect(x - 15f, y + 2f, 15f, 16f), _infoIcon); GUI.Label(new Rect(x - 39f, y, 24f, 18f), l.ToString(), _countStyle); }
        }

        private static (int vis, int tot) CountVisibleScripts(DebugFilterFolderNode folder)
        {
            var state = DebugFilterState.Instance;
            int vis = 0, tot = 0;
            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                tot++;
                if (state.IsScriptVisibleInWindow(folder.Scripts[i].AssetPath)) vis++;
            }
            foreach (var sub in folder.SubFolders.Values)
            {
                var (v, t) = CountVisibleScripts(sub);
                vis += v; tot += t;
            }
            return (vis, tot);
        }

        private static void SetFolderVisibleRecursive(DebugFilterFolderNode folder, bool visible)
        {
            var state = DebugFilterState.Instance;
            for (int i = 0; i < folder.Scripts.Count; i++)
                state.SetScriptVisibleInWindow(folder.Scripts[i].AssetPath, visible, save: false);
            foreach (var sub in folder.SubFolders.Values)
                SetFolderVisibleRecursive(sub, visible);
        }
    }
}
#endif
