#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Commercial-grade Debug Filter Editor Window (inspired by Asset Store Debug Filter 319186):
    /// - 4-level Folder -> Script -> Method (active/total) -> Exact Line: "Rich-text message" tree
    /// - Tri-state checkboxes ([✓] / [-] / [ ]) hide/show individual log lines in Unity Console INSTANTLY
    ///   without commenting out C# files or triggering recompilation!
    /// - Automatic [DebugFilter] custom wrapper discovery + Core.Log.* + UnityEngine.Debug.Log*
    /// - Inline unused-method warning banners, rich-text preview, Search Modes, Log Type filters,
    ///   Presets, Right-Click Context Menu (Open, Solo, Reset, Delete), and Script Visibility Filter popup!
    /// </summary>
    public sealed class DebugFilterWindow : EditorWindow
    {
        private enum SearchMode : byte { All = 0, Message = 1, Script = 2, Method = 3, Folder = 4 }
        private enum ActiveFilter : byte { All = 0, ActiveOnly = 1, DisabledOnly = 2 }

        private DebugFilterScanResult _scan;
        private Vector2 _scroll;
        private string _searchQuery = string.Empty;
        private SearchMode _searchMode = SearchMode.All;
        private ActiveFilter _activeFilter = ActiveFilter.All;
        private bool _showLog = true;
        private bool _showWarn = true;
        private bool _showErr = true;
        private bool _savingPreset;
        private string _newPresetName = string.Empty;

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

        [MenuItem("GameCore/Debug/Debug Filter (Source Tree)", false, 5)]
        public static void Open()
        {
            var win = GetWindow<DebugFilterWindow>("Debug Filter");
            win.minSize = new Vector2(420f, 380f);
            win.Show();
        }

        private void OnEnable()
        {
            DebugFilterRuntimeInterceptor.Install();
            AssemblyReloadEvents.afterAssemblyReload += HandleAfterAssemblyReload;
            RefreshScan();
        }

        private void OnDisable()
        {
            AssemblyReloadEvents.afterAssemblyReload -= HandleAfterAssemblyReload;
        }

        private void HandleAfterAssemblyReload()
        {
            if (DebugFilterState.Instance.AutoRefresh)
                RefreshScan();
        }

        public void RefreshScan()
        {
            _scan = DebugFilterScanner.ScanProject("Assets");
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
                _mutedMsgStyle.normal.textColor = new Color(0.50f, 0.52f, 0.56f, 0.80f);
            }
            if (_methodStyle == null)
            {
                _methodStyle = new GUIStyle(EditorStyles.label)
                {
                    fontStyle = FontStyle.Italic,
                    alignment = TextAnchor.MiddleLeft,
                    fontSize = 11
                };
                _methodStyle.normal.textColor = new Color(0.84f, 0.87f, 0.92f, 1f);
            }
            if (_mutedMethodStyle == null)
            {
                _mutedMethodStyle = new GUIStyle(_methodStyle);
                _mutedMethodStyle.normal.textColor = new Color(0.50f, 0.53f, 0.58f, 0.85f);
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
        }

        private void OnGUI()
        {
            EnsureStyles();
            if (_scan == null) RefreshScan();

            DrawTopToolbar();

            if (_savingPreset)
                DrawSavePresetInlineBar();

            if (_scan.TotalScriptsWithLogs == 0)
            {
                EditorGUILayout.HelpBox(
                    "No Debug.Log*, Core.Log.*, or [DebugFilter] calls found under Assets/. Add logs or tag custom loggers with [DebugFilter] and click Refresh.",
                    MessageType.Info);
                return;
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawFolderRecursive(_scan.Root, 0);
            EditorGUILayout.EndScrollView();

            DrawFooterBar();
        }

        private void DrawTopToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                // Search Menu Dropdown button
                if (GUILayout.Button(new GUIContent($"Search ({_searchMode}) ▾", "Search Mode, Log Type & Filter Options"), EditorStyles.toolbarButton, GUILayout.Width(104f)))
                    ShowSearchFilterMenu();

                _searchQuery = EditorGUILayout.TextField(_searchQuery, EditorStyles.toolbarSearchField);
                if (!string.IsNullOrEmpty(_searchQuery) && GUILayout.Button("×", EditorStyles.toolbarButton, GUILayout.Width(20f)))
                {
                    _searchQuery = string.Empty;
                    GUI.FocusControl(null);
                }

                // Quick Help / Reference
                if (GUILayout.Button(new GUIContent("?", "Debug Filter Reference & [DebugFilter] Attribute Guide"), EditorStyles.toolbarButton, GUILayout.Width(22f)))
                {
                    EditorUtility.DisplayDialog(
                        "GameCore Debug Filter — Quick Guide",
                        "• Check / Uncheck any Folder, Script, Method, or individual Log Line to hide/show logs in Unity Console INSTANTLY (zero file edits, zero recompile!).\n\n" +
                        "• Right-click any row for Open in IDE, Solo, Enable/Disable All, Reset Changes, or Delete Debugs.\n\n" +
                        "• Custom Logger Wrappers: add [DebugFilter] (or [DebugFilter(DebugFilterLogKind.Warning)]) on your static/instance logger methods to show all call sites automatically.\n\n" +
                        "• Core.Log.* and UnityEngine.Debug.Log* are detected automatically.",
                        "Got it");
                }

                // Presets Menu
                if (GUILayout.Button(new GUIContent("Presets", "Save / Load Debug Filter Presets"), EditorStyles.toolbarDropDown, GUILayout.Width(64f)))
                    ShowPresetsMenu();

                // Settings Menu (⋮)
                if (GUILayout.Button(new GUIContent("⋮", "Settings, Script Filter, Refresh, Reset & Delete"), EditorStyles.toolbarButton, GUILayout.Width(24f)))
                    ShowSettingsMenu();
            }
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

        private void DrawFooterBar()
        {
            var state = DebugFilterState.Instance;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                string hiddenInfo = state.HiddenScriptCount > 0 ? $"  |  Script Filter: {state.HiddenScriptCount} hidden" : "";
                GUILayout.Label($"Scripts: {_scan.TotalScriptsWithLogs}  |  Logs: {_scan.AllLogs.Count}  |  Muted: {state.MutedCount}{hiddenInfo}", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (state.MutedCount > 0 && GUILayout.Button("Unmute All", EditorStyles.toolbarButton, GUILayout.Width(76f)))
                {
                    state.ResetAll();
                    Repaint();
                }
                if (GUILayout.Button("Script Filter", EditorStyles.toolbarButton, GUILayout.Width(84f)))
                    ScriptVisibilityFilterWindow.Open(_scan, () => Repaint());
            }
        }

        private void ShowSearchFilterMenu()
        {
            var menu = new GenericMenu();
            foreach (SearchMode mode in Enum.GetValues(typeof(SearchMode)))
            {
                var captured = mode;
                menu.AddItem(new GUIContent($"Search Mode/{mode}"), _searchMode == captured, () => { _searchMode = captured; Repaint(); });
            }

            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Log Type/Info (Log)"), _showLog, () => { _showLog = !_showLog; Repaint(); });
            menu.AddItem(new GUIContent("Log Type/Warning"), _showWarn, () => { _showWarn = !_showWarn; Repaint(); });
            menu.AddItem(new GUIContent("Log Type/Error & Exception"), _showErr, () => { _showErr = !_showErr; Repaint(); });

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
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Script Filter..."), false, () => ScriptVisibilityFilterWindow.Open(_scan, () => Repaint()));
            menu.AddItem(new GUIContent("Expand All"), false, () => { _collapsedKeys.Clear(); Repaint(); });
            menu.AddItem(new GUIContent("Collapse All Methods"), false, () =>
            {
                for (int s = 0; s < _scan.AllScripts.Count; s++)
                    for (int m = 0; m < _scan.AllScripts[s].Methods.Count; m++)
                        _collapsedKeys.Add("M:" + _scan.AllScripts[s].Methods[m].Id);
                Repaint();
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Reset Changes (Enable All)"), false, () => { state.ResetAll(); Repaint(); });
            menu.AddItem(new GUIContent("Delete All Debugs in Project..."), false, () => ConfirmAndDeleteLogs(_scan.AllLogs, "the entire project"));
            menu.ShowAsContext();
        }

        private bool FolderHasVisibleContent(DebugFilterFolderNode folder)
        {
            var state = DebugFilterState.Instance;
            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                if (state.IsScriptVisibleInWindow(folder.Scripts[i].AssetPath) && ScriptHasVisibleLogs(folder.Scripts[i]))
                    return true;
            }
            foreach (var sub in folder.SubFolders.Values)
            {
                if (FolderHasVisibleContent(sub)) return true;
            }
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
            if (log.Kind == DebugFilterLogKind.Log && !_showLog) return false;
            if (log.Kind == DebugFilterLogKind.Warning && !_showWarn) return false;
            if (log.Kind == DebugFilterLogKind.Error && !_showErr) return false;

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

        private void DrawFolderRecursive(DebugFilterFolderNode folder, int depth)
        {
            if (!FolderHasVisibleContent(folder)) return;

            var state = DebugFilterState.Instance;
            string foldKey = "F:" + folder.FolderPath;
            bool expanded = !_collapsedKeys.Contains(foldKey);

            var (active, total) = state.CountActive(folder, onlyVisibleScripts: true);
            Rect rowRect = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            DrawTriStateRow(
                rowRect, depth, active, total, expanded, _folderIcon, folder.Name,
                folder.LogCount, folder.WarnCount, folder.ErrorCount,
                onToggleCheck: next => { state.SetFolderEnabled(folder, next); Repaint(); },
                onToggleFold: () => ToggleFold(foldKey),
                onDoubleClick: null,
                onRightClick: () => ShowNodeContextMenu(folder.Name, CollectFolderLogs(folder), null, 0));

            if (!expanded) return;

            foreach (var sub in folder.SubFolders.Values)
                DrawFolderRecursive(sub, depth + 1);

            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                var script = folder.Scripts[i];
                if (!state.IsScriptVisibleInWindow(script.AssetPath) || !ScriptHasVisibleLogs(script)) continue;
                DrawScriptNode(script, depth + 1);
            }
        }

        private void DrawScriptNode(DebugFilterScriptNode script, int depth)
        {
            var state = DebugFilterState.Instance;
            string foldKey = "S:" + script.AssetPath;
            bool expanded = !_collapsedKeys.Contains(foldKey);

            var (active, total) = state.CountActive(script);
            Rect rowRect = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            DrawTriStateRow(
                rowRect, depth, active, total, expanded, _scriptIcon, script.ScriptName,
                script.LogCount, script.WarnCount, script.ErrorCount,
                onToggleCheck: next => { state.SetScriptEnabled(script, next); Repaint(); },
                onToggleFold: () => ToggleFold(foldKey),
                onDoubleClick: () => OpenInIde(script.AssetPath, 1),
                onRightClick: () => ShowNodeContextMenu(script.ScriptName, CollectScriptLogs(script), script.AssetPath, 1));

            if (!expanded) return;

            for (int m = 0; m < script.Methods.Count; m++)
            {
                var method = script.Methods[m];
                if (!MethodHasVisibleLogs(script, method)) continue;
                DrawMethodNode(script, method, depth + 1);
            }
        }

        private void DrawMethodNode(DebugFilterScriptNode script, DebugFilterMethodNode method, int depth)
        {
            var state = DebugFilterState.Instance;
            string foldKey = "M:" + method.Id;
            bool expanded = !_collapsedKeys.Contains(foldKey);

            var (active, total) = state.CountActive(method);
            Rect rowRect = GUILayoutUtility.GetRect(0f, 19f, GUILayout.ExpandWidth(true));
            float indent = depth * 16f + 4f;

            HandleRowClicks(rowRect,
                onDoubleClick: () => OpenInIde(script.AssetPath, method.DeclarationLine),
                onRightClick: () => ShowNodeContextMenu(method.MethodName, method.Logs, script.AssetPath, method.DeclarationLine));

            Rect checkRect = new Rect(indent, rowRect.y + 2f, 16f, 16f);
            DrawTriStateCheckbox(checkRect, active, total, next => { state.SetMethodEnabled(method, next); Repaint(); });

            Rect foldRect = new Rect(indent + 18f, rowRect.y + 1f, 14f, 18f);
            if (GUI.Button(foldRect, expanded ? "▼" : "▶", EditorStyles.miniLabel))
                ToggleFold(foldKey);

            Rect lblRect = new Rect(indent + 34f, rowRect.y, rowRect.width - indent - 40f, rowRect.height);
            GUI.Label(lblRect, $"{method.MethodName} ({active}/{total})", active > 0 ? _methodStyle : _mutedMethodStyle);

            if (!expanded) return;

            // Dead-method warning box (exact look from Debug Filter Image 2 & 3!)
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
                DrawLogLineNode(log, depth + 1);
            }
        }

        private void DrawLogLineNode(DebugFilterLogSite log, int depth)
        {
            var state = DebugFilterState.Instance;
            bool enabled = state.IsLogEnabled(log);

            Rect rowRect = GUILayoutUtility.GetRect(0f, 19f, GUILayout.ExpandWidth(true));
            if (rowRect.Contains(Event.current.mousePosition))
                EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.04f));

            HandleRowClicks(rowRect,
                onDoubleClick: () => OpenInIde(log.AssetPath, log.LineNumber),
                onRightClick: () => ShowNodeContextMenu($"Line {log.LineNumber}", new[] { log }, log.AssetPath, log.LineNumber));

            float indent = depth * 16f + 4f;
            Rect checkRect = new Rect(indent, rowRect.y + 2f, 16f, 16f);
            bool next = EditorGUI.Toggle(checkRect, enabled);
            if (next != enabled)
            {
                state.SetLogEnabled(log, next);
                Repaint();
            }

            GUIContent icon = log.Kind == DebugFilterLogKind.Error ? _errIcon : (log.Kind == DebugFilterLogKind.Warning ? _warnIcon : _infoIcon);
            Rect iconRect = new Rect(indent + 19f, rowRect.y + 2f, 16f, 16f);
            var prevCol = GUI.color;
            if (!enabled) GUI.color = new Color(1f, 1f, 1f, 0.40f);
            GUI.Label(iconRect, icon);
            GUI.color = prevCol;

            Rect msgRect = new Rect(indent + 37f, rowRect.y, rowRect.width - indent - 42f, rowRect.height);
            string label = $"{log.LineNumber}: {SanitizeRichTextForPreview(log.DisplayMessage)}";
            GUI.Label(msgRect, new GUIContent(label, $"{log.AssetPath}:{log.LineNumber}\n{log.RawCallText}"), enabled ? _richMsgStyle : _mutedMsgStyle);
        }

        private void DrawTriStateRow(
            Rect rowRect, int depth, int active, int total, bool expanded,
            GUIContent icon, string title, int logCount, int warnCount, int errCount,
            Action<bool> onToggleCheck, Action onToggleFold, Action onDoubleClick, Action onRightClick)
        {
            if (rowRect.Contains(Event.current.mousePosition))
                EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.045f));

            HandleRowClicks(rowRect, onDoubleClick, onRightClick);

            float indent = depth * 16f + 4f;
            Rect checkRect = new Rect(indent, rowRect.y + 2f, 16f, 16f);
            DrawTriStateCheckbox(checkRect, active, total, onToggleCheck);

            Rect foldRect = new Rect(indent + 18f, rowRect.y + 1f, 14f, 18f);
            if (GUI.Button(foldRect, expanded ? "▼" : "▶", EditorStyles.miniLabel))
                onToggleFold?.Invoke();

            Rect iconRect = new Rect(indent + 33f, rowRect.y + 2f, 16f, 16f);
            if (icon != null) GUI.Label(iconRect, icon);

            float rightBlockW = 132f;
            Rect lblRect = new Rect(indent + 52f, rowRect.y, Mathf.Max(40f, rowRect.width - indent - 52f - rightBlockW), rowRect.height);
            GUI.Label(lblRect, title, EditorStyles.label);

            DrawRightSeverityBadges(new Rect(rowRect.xMax - rightBlockW, rowRect.y, rightBlockW - 6f, rowRect.height), logCount, warnCount, errCount);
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
            const float numW = 24f;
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

        private static void HandleRowClicks(Rect rowRect, Action onDoubleClick, Action onRightClick)
        {
            var e = Event.current;
            if (e == null || !rowRect.Contains(e.mousePosition)) return;

            if (e.type == EventType.ContextClick && onRightClick != null)
            {
                onRightClick();
                e.Use();
            }
            else if (e.type == EventType.MouseDown && e.button == 0 && e.clickCount == 2 && onDoubleClick != null)
            {
                onDoubleClick();
                e.Use();
            }
        }

        private void ShowNodeContextMenu(string nodeName, IEnumerable<DebugFilterLogSite> logs, string openPath, int openLine)
        {
            var list = logs.ToList();
            var state = DebugFilterState.Instance;
            var menu = new GenericMenu();

            if (!string.IsNullOrEmpty(openPath))
                menu.AddItem(new GUIContent($"Open '{nodeName}' in IDE"), false, () => OpenInIde(openPath, openLine));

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
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Reset Changes (Enable All Project Logs)"), false, () => { state.ResetAll(); Repaint(); });
            menu.AddItem(new GUIContent($"Delete Debugs in '{nodeName}'..."), false, () => ConfirmAndDeleteLogs(list, $"'{nodeName}'"));
            menu.ShowAsContext();
        }

        private void ConfirmAndDeleteLogs(IReadOnlyList<DebugFilterLogSite> sites, string scopeLabel)
        {
            if (sites == null || sites.Count == 0) return;
            if (!EditorUtility.DisplayDialog(
                "Delete Debug Logs",
                $"Permanently delete {sites.Count} single-line debug log statement(s) in {scopeLabel}?\n\nMake sure your work is committed in Git first!",
                "Delete", "Cancel"))
                return;

            int removed = DebugFilterState.DeleteLogLinesFromSource(sites);
            Debug.Log($"[GameCore.DebugFilter] Deleted {removed} log line(s) from source files.");
            RefreshScan();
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

        private static void OpenInIde(string assetPath, int line)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
            if (asset != null) AssetDatabase.OpenAsset(asset, Mathf.Max(1, line));
            else UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(Path.GetFullPath(assetPath), Mathf.Max(1, line));
        }

        private static string SanitizeRichTextForPreview(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            // Ensure unclosed <color=...> / <b> / <i> tags in truncated previews don't bleed into the rest of the window
            int openColor = CountOccurrences(raw, "<color");
            int closeColor = CountOccurrences(raw, "</color>");
            if (openColor > closeColor) raw += new string(' ', 0) + string.Concat(Enumerable.Repeat("</color>", openColor - closeColor));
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
    /// Secondary Script Visibility Filter Popup Window (exact workflow from Debug Filter Image 4!):
    /// Lets developers in large projects pick only the relevant Folders / Scripts to show in the main Debug Filter window.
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

            if (_scan == null) _scan = DebugFilterScanner.ScanProject("Assets");
            var state = DebugFilterState.Instance;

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
            DrawFolder(_scan.Root, 0);
            EditorGUILayout.EndScrollView();
        }

        private void DrawFolder(DebugFilterFolderNode folder, int depth)
        {
            if (folder.TotalLogs == 0) return;
            var state = DebugFilterState.Instance;
            bool expanded = !_collapsed.Contains(folder.FolderPath);

            var (vis, tot) = CountVisibleScripts(folder);
            Rect row = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
            float indent = depth * 16f + 4f;

            bool allOn = tot > 0 && vis == tot;
            bool mixed = vis > 0 && vis < tot;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            bool next = EditorGUI.Toggle(new Rect(indent, row.y + 2f, 16f, 16f), allOn);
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
            DrawCounts(row.xMax - 6f, row.y, folder.LogCount, folder.WarnCount, folder.ErrorCount);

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
                DrawCounts(sRow.xMax - 6f, sRow.y, sc.LogCount, sc.WarnCount, sc.ErrorCount);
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
