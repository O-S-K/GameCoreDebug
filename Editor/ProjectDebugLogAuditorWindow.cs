#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Project Debug.Log Auditor (Menu: GameCore -> Debug -> Project Debug.Log Auditor (Editor)),
    /// inspired by Debug Filter (319186):
    /// Scans Assets/**/*.cs for raw Debug.Log / LogWarning / LogError / LogException / Assert calls
    /// that cause GC spikes in Release builds, groups them by file, and opens the exact line in your IDE in 1 click.
    /// </summary>
    public sealed class ProjectDebugLogAuditorWindow : EditorWindow
    {
        private sealed class AuditHit
        {
            public string RelativePath;
            public int LineNumber;
            public string Kind;
            public string CodeLine;
        }

        private static readonly Regex s_DebugCallRegex = new(
            @"\b(?:UnityEngine\.)?Debug\.(Log|LogWarning|LogError|LogException|LogFormat|LogWarningFormat|LogErrorFormat|Assert)\s*\(",
            RegexOptions.Compiled);

        private readonly List<AuditHit> _hits = new(128);
        private string _search = string.Empty;
        private bool _includeEditorScripts;
        private bool _showLog = true;
        private bool _showWarn = true;
        private bool _showErr = true;
        private Vector2 _scroll;
        private bool _hasScanned;

        [MenuItem("GameCore/Debug/Project Debug.Log Auditor (Editor)", false, 34)]
        public static void Open()
        {
            var win = GetWindow<ProjectDebugLogAuditorWindow>("Debug.Log Auditor");
            win.minSize = new Vector2(560f, 460f);
            win.ScanProject();
            win.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("GameCore Project Debug.Log Auditor", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Finds raw Debug.Log* calls across Assets/**/*.cs that allocate strings even in Release builds.\n" +
                "Replace hot-path logs with Core.Log.* (auto-filtered to Warning+ in Release) or wrap with #if UNITY_EDITOR.",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Scan Assets/**/*.cs", GUILayout.Height(26f), GUILayout.Width(150f)))
                    ScanProject();

                _includeEditorScripts = EditorGUILayout.ToggleLeft("Include Editor/Tests", _includeEditorScripts, GUILayout.Width(145f));

                if (_hits.Count > 0 && GUILayout.Button("Copy Report", GUILayout.Height(26f), GUILayout.Width(100f)))
                {
                    EditorGUIUtility.systemCopyBuffer = BuildReportText();
                    Debug.Log($"[GameCore.Debug] Copied {_hits.Count} Debug.Log audit entries to clipboard.");
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _search = EditorGUILayout.TextField("Filter", _search);
                _showLog = GUILayout.Toggle(_showLog, "Log", "Button", GUILayout.Width(48f));
                _showWarn = GUILayout.Toggle(_showWarn, "Warn", "Button", GUILayout.Width(52f));
                _showErr = GUILayout.Toggle(_showErr, "Err", "Button", GUILayout.Width(46f));
            }

            if (!_hasScanned)
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.LabelField("Click 'Scan Assets/**/*.cs' to audit your project.");
                return;
            }

            var visible = _hits.Where(MatchesFilter).ToList();
            EditorGUILayout.LabelField($"Matched: {visible.Count} / {_hits.Count} raw Debug calls across {visible.Select(h => h.RelativePath).Distinct().Count()} file(s)", EditorStyles.miniBoldLabel);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var group in visible.GroupBy(h => h.RelativePath))
            {
                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField($"{group.Key} ({group.Count()})", EditorStyles.boldLabel);
                foreach (var hit in group)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var oldC = GUI.contentColor;
                        GUI.contentColor = hit.Kind.Contains("Error") || hit.Kind.Contains("Exception")
                            ? new Color(1f, 0.45f, 0.45f)
                            : (hit.Kind.Contains("Warning") ? new Color(1f, 0.85f, 0.35f) : Color.white);

                        EditorGUILayout.LabelField($"L{hit.LineNumber} [{hit.Kind}]", GUILayout.Width(118f));
                        EditorGUILayout.LabelField(hit.CodeLine);
                        GUI.contentColor = oldC;

                        if (GUILayout.Button("Open", GUILayout.Width(52f)))
                            UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(hit.RelativePath, hit.LineNumber);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void ScanProject()
        {
            _hits.Clear();
            _hasScanned = true;
            if (!Directory.Exists("Assets")) return;

            var files = Directory.GetFiles("Assets", "*.cs", SearchOption.AllDirectories);
            for (int f = 0; f < files.Length; f++)
            {
                string path = files[f].Replace('\\', '/');
                if (!_includeEditorScripts &&
                    (path.IndexOf("/Editor/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     path.IndexOf("Test", StringComparison.OrdinalIgnoreCase) >= 0))
                    continue;

                string[] lines;
                try { lines = File.ReadAllLines(path); }
                catch { continue; }

                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    if (trimmed.StartsWith("//", StringComparison.Ordinal)) continue;
                    var match = s_DebugCallRegex.Match(trimmed);
                    if (!match.Success) continue;

                    _hits.Add(new AuditHit
                    {
                        RelativePath = path,
                        LineNumber = i + 1,
                        Kind = match.Groups[1].Value,
                        CodeLine = trimmed.Length > 120 ? trimmed.Substring(0, 120) + "..." : trimmed
                    });
                }
            }
        }

        private bool MatchesFilter(AuditHit h)
        {
            bool isWarn = h.Kind.Contains("Warning");
            bool isErr = h.Kind.Contains("Error") || h.Kind.Contains("Exception") || h.Kind.Contains("Assert");
            bool isLog = !isWarn && !isErr;
            if ((isLog && !_showLog) || (isWarn && !_showWarn) || (isErr && !_showErr))
                return false;

            if (string.IsNullOrWhiteSpace(_search)) return true;
            return h.RelativePath.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                   h.CodeLine.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private string BuildReportText()
        {
            var sb = new StringBuilder(2048);
            sb.AppendLine($"GameCore Debug.Log Audit ({_hits.Count} hits)");
            for (int i = 0; i < _hits.Count; i++)
                sb.AppendLine($"{_hits[i].RelativePath}:{_hits[i].LineNumber} [{_hits[i].Kind}] {_hits[i].CodeLine}");
            return sb.ToString();
        }
    }
}
#endif
