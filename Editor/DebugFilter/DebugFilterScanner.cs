#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor.PackageManager;
using UnityEngine;

[assembly: InternalsVisibleTo("GameCore.Debug.Tests.EditMode")]

namespace GameCore.DebugTools.Editor
{
    internal sealed class DebugFilterLogSite
    {
        public string Id;               // normalizedPath|startLine
        public string DriftSignature;   // normalizedPath::methodName::snippet (survives minor line edits!)
        public string AssetPath;        // Assets/... or Packages/com.foo/...
        public string FullFilePath;     // Absolute OS path (supports local file: packages cleanly)
        public string ScriptName;
        public string MethodName;
        public int LineNumber;          // 1-based start line
        public int EndLineNumber;       // 1-based end line (supports multi-line statements!)
        public DebugFilterLogKind Kind;
        public string RawCallText;
        public string DisplayMessage;   // Message preview (preserves rich-text <color=...> + context)
        public string MessageSnippet;   // Stripped key substring for runtime line-drift matching
        public string CallExpression;
    }

    internal sealed class DebugFilterMethodNode
    {
        public string Id;
        public string AssetPath;
        public string FullFilePath;
        public string MethodName;
        public int DeclarationLine;
        public bool IsLikelyUnused;
        public readonly List<DebugFilterLogSite> Logs = new(8);
        public int LogCount;
        public int WarnCount;
        public int ErrorCount;
        public int AssertCount;
    }

    internal sealed class DebugFilterScriptNode
    {
        public string AssetPath;
        public string FullFilePath;
        public string FileName;
        public string ScriptName;
        public readonly List<DebugFilterMethodNode> Methods = new(8);
        public int LogCount;
        public int WarnCount;
        public int ErrorCount;
        public int AssertCount;
        public int TotalLogs => LogCount + WarnCount + ErrorCount + AssertCount;
    }

    internal sealed class DebugFilterFolderNode
    {
        public string FolderPath;
        public string Name;
        public readonly SortedDictionary<string, DebugFilterFolderNode> SubFolders = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<DebugFilterScriptNode> Scripts = new(8);
        public int LogCount;
        public int WarnCount;
        public int ErrorCount;
        public int AssertCount;
        public int TotalLogs => LogCount + WarnCount + ErrorCount + AssertCount;
    }

    internal sealed class DebugFilterScanResult
    {
        public DebugFilterFolderNode Root = new() { FolderPath = "Project", Name = "Project" };
        public readonly List<DebugFilterScriptNode> AllScripts = new(64);
        public readonly List<DebugFilterLogSite> AllLogs = new(256);
        public readonly HashSet<string> CustomWrapperTypeMethods = new(StringComparer.Ordinal);
        public int TotalScriptsWithLogs => AllScripts.Count;
        public int TotalLogCount;
        public int TotalWarnCount;
        public int TotalErrorCount;
        public int TotalAssertCount;
    }

    /// <summary>
    /// PRO C# Source Scanner for Debug Filter:
    /// - Full multi-line statement span detection (StartLine..EndLine) for safe viewing & Undoable deletion
    /// - Supports Debug.Log / LogWarning / LogError / LogException / Assert / AssertFormat / LogAssertion,
    ///   Core.Log.*, and ANY custom wrapper marked with [DebugFilter]
    /// - Optional Local UPM Package scanning (Packages/com.gamecore.* alongside Assets/)
    /// - Smart dead-method detection + drift-resistant signatures.
    /// </summary>
    internal static class DebugFilterScanner
    {
        private static readonly HashSet<string> s_UnityLifecycleMethods = new(StringComparer.Ordinal)
        {
            "Awake", "Start", "Update", "FixedUpdate", "LateUpdate", "OnEnable", "OnDisable", "OnDestroy",
            "OnGUI", "OnValidate", "Reset", "OnApplicationQuit", "OnApplicationPause", "OnApplicationFocus",
            "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit", "OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D",
            "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D",
            "OnPointerDown", "OnPointerUp", "OnPointerClick", "OnPointerEnter", "OnPointerExit",
            "OnBeginDrag", "OnDrag", "OnEndDrag", "OnDrop", "OnScroll", "OnSelect", "OnDeselect",
            "OnDrawGizmos", "OnDrawGizmosSelected", "OnBecameVisible", "OnBecameInvisible",
            "OnRenderObject", "OnPostRender", "OnPreRender", "OnWillRenderObject", "OnAnimatorMove", "OnAnimatorIK",
            "Main", "ConfigureRoot", "OnBootCompletedAsync", "OnOpenAsync", "OnCloseAsync", "OnEnterAsync", "OnExitAsync",
            "Tick", "FixedTick", "LateTick", "UnscaledTick", "Initialize", "InitializeAsync", "Dispose", "Install"
        };

        private static readonly Regex s_MethodDeclRegex = new(
            @"^\s*(?:\[[^\]]+\]\s*)*(?:public|private|protected|internal|static|virtual|override|sealed|async|extern|unsafe|new|partial|\s)+[\w<>\[\],\.\?\(\)\s]+\s+([A-Za-z_]\w*)\s*(?:<[^>]+>)?\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex s_BuiltInLogRegex = new(
            @"(?:UnityEngine\.)?Debug\.(LogErrorFormat|LogError|LogException|LogAssertionFormat|LogAssertion|AssertFormat|Assert|LogWarningFormat|LogWarning|LogFormat|Log)\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex s_CoreLogRegex = new(
            @"(?:Core\.Log|_log|logService|LogService)\.(Trace|Debug|Info|Warn|Warning|Error|Fatal|Exception)\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex s_AttrDebugFilterRegex = new(
            @"\[DebugFilter(?:\s*\(\s*(?:DebugFilterLogKind\.)?(\w+)\s*\))?\]",
            RegexOptions.Compiled);

        private static readonly Regex s_RichTagStripRegex = new(@"<[^>]+>", RegexOptions.Compiled);

        private static readonly HashSet<string> s_NonMethodKeywords = new(StringComparer.Ordinal)
        {
            "if", "for", "foreach", "while", "switch", "catch", "using", "lock", "return", "new", "typeof", "sizeof", "nameof", "else"
        };

        public static DebugFilterScanResult ScanProject(string rootDirectory = "Assets", bool includeLocalPackages = false)
        {
            var result = new DebugFilterScanResult();
            var roots = new List<(string prefix, string dirPath)>();

            if (!string.IsNullOrEmpty(rootDirectory) && Directory.Exists(rootDirectory))
                roots.Add(("Assets", Path.GetFullPath(rootDirectory)));

            if (includeLocalPackages)
            {
                foreach (var pkg in DiscoverLocalFilePackages())
                    roots.Add(($"Packages/{pkg.name}", pkg.resolvedPath));
            }

            if (roots.Count == 0) return result;

            var allFileEntries = new List<(string assetPath, string fullPath)>(256);
            for (int r = 0; r < roots.Count; r++)
            {
                string prefix = roots[r].prefix;
                string dir = roots[r].dirPath;
                if (!Directory.Exists(dir)) continue;

                string[] files;
                try { files = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories); }
                catch { continue; }

                for (int i = 0; i < files.Length; i++)
                {
                    string full = Path.GetFullPath(files[i]);
                    string rel = full.Substring(dir.Length).Replace('\\', '/').TrimStart('/');
                    string assetPath = $"{prefix}/{rel}";
                    if (IsIgnoredScriptPath(assetPath)) continue;
                    allFileEntries.Add((assetPath, full));
                }
            }

            // Pass 1: Discover custom [DebugFilter] methods & read source corpus
            var customWrappers = DiscoverCustomDebugFilterMethods(allFileEntries, result.CustomWrapperTypeMethods);
            Regex customRegex = BuildCustomWrapperRegex(customWrappers);

            var fileContents = new List<(string assetPath, string fullPath, string content)>(allFileEntries.Count);
            var corpus = new StringBuilder(128 * 1024);

            for (int i = 0; i < allFileEntries.Count; i++)
            {
                string content;
                try { content = File.ReadAllText(allFileEntries[i].fullPath); }
                catch { continue; }

                fileContents.Add((allFileEntries[i].assetPath, allFileEntries[i].fullPath, content));
                corpus.Append(content).Append('\n');
            }

            string allSourceText = corpus.ToString();

            // Pass 2: Parse each script into multi-line Method -> LogSite tree
            for (int i = 0; i < fileContents.Count; i++)
            {
                var (assetPath, fullPath, content) = fileContents[i];
                var scriptNode = ScanSingleScript(assetPath, fullPath, content, customWrappers, customRegex);
                if (scriptNode == null || scriptNode.TotalLogs == 0) continue;

                for (int m = 0; m < scriptNode.Methods.Count; m++)
                    scriptNode.Methods[m].IsLikelyUnused = IsMethodLikelyUnused(scriptNode.Methods[m], content, allSourceText);

                result.AllScripts.Add(scriptNode);
                result.TotalLogCount += scriptNode.LogCount;
                result.TotalWarnCount += scriptNode.WarnCount;
                result.TotalErrorCount += scriptNode.ErrorCount;
                result.TotalAssertCount += scriptNode.AssertCount;

                for (int m = 0; m < scriptNode.Methods.Count; m++)
                    result.AllLogs.AddRange(scriptNode.Methods[m].Logs);

                InsertIntoFolderTree(result.Root, scriptNode);
            }

            result.AllScripts.Sort((a, b) => string.Compare(a.AssetPath, b.AssetPath, StringComparison.OrdinalIgnoreCase));
            AggregateFolderCounts(result.Root);
            return result;
        }

        private static List<(string name, string resolvedPath)> DiscoverLocalFilePackages()
        {
            var list = new List<(string, string)>();
            try
            {
                var infos = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages();
                for (int i = 0; i < infos.Length; i++)
                {
                    var p = infos[i];
                    if (p == null) continue;
                    if (p.source == PackageSource.Local || p.source == PackageSource.Embedded)
                    {
                        if (!string.IsNullOrEmpty(p.resolvedPath) && Directory.Exists(p.resolvedPath))
                            list.Add((p.name, Path.GetFullPath(p.resolvedPath)));
                    }
                }
            }
            catch { /* ignore in headless contexts */ }
            return list;
        }

        private static Dictionary<string, DebugFilterLogKind> DiscoverCustomDebugFilterMethods(
            List<(string assetPath, string fullPath)> files,
            HashSet<string> typeMethodKeys)
        {
            var map = new Dictionary<string, DebugFilterLogKind>(StringComparer.Ordinal);

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int a = 0; a < assemblies.Length; a++)
            {
                string asmName = assemblies[a].GetName().Name;
                if (string.IsNullOrEmpty(asmName) ||
                    asmName.StartsWith("System", StringComparison.Ordinal) ||
                    asmName.StartsWith("Unity", StringComparison.Ordinal) ||
                    asmName.StartsWith("mscorlib", StringComparison.Ordinal) ||
                    asmName.StartsWith("Mono.", StringComparison.Ordinal))
                    continue;

                Type[] types;
                try { types = assemblies[a].GetTypes(); }
                catch { continue; }

                for (int t = 0; t < types.Length; t++)
                {
                    MethodInfo[] methods;
                    try { methods = types[t].GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly); }
                    catch { continue; }

                    for (int m = 0; m < methods.Length; m++)
                    {
                        var attr = methods[m].GetCustomAttribute<DebugFilterAttribute>(false);
                        if (attr == null) continue;
                        string key = $"{types[t].Name}.{methods[m].Name}";
                        map[key] = attr.LogKind;
                        typeMethodKeys.Add($"{types[t].FullName}.{methods[m].Name}");
                    }
                }
            }

            // Source fallback (works for uncompiled temp directories in unit tests too)
            for (int i = 0; i < files.Count; i++)
            {
                string text;
                try { text = File.ReadAllText(files[i].fullPath); }
                catch { continue; }
                if (!text.Contains("[DebugFilter")) continue;

                string[] lines = text.Split('\n');
                string curClass = Path.GetFileNameWithoutExtension(files[i].fullPath);
                DebugFilterLogKind? pendingKind = null;
                for (int l = 0; l < lines.Length; l++)
                {
                    string line = lines[l];
                    var clsM = Regex.Match(line, @"\b(?:class|struct)\s+([A-Za-z_]\w*)");
                    if (clsM.Success) curClass = clsM.Groups[1].Value;

                    var attrM = s_AttrDebugFilterRegex.Match(line);
                    if (attrM.Success)
                    {
                        pendingKind = ParseLogKind(attrM.Groups[1].Value);
                        continue;
                    }

                    if (pendingKind.HasValue)
                    {
                        var methM = s_MethodDeclRegex.Match(line);
                        if (methM.Success)
                        {
                            string mName = methM.Groups[1].Value;
                            if (!s_NonMethodKeywords.Contains(mName))
                            {
                                string key = $"{curClass}.{mName}";
                                if (!map.ContainsKey(key)) map[key] = pendingKind.Value;
                                typeMethodKeys.Add(key);
                            }
                            pendingKind = null;
                        }
                        else if (line.Contains("{") || line.Contains(";"))
                        {
                            pendingKind = null;
                        }
                    }
                }
            }

            return map;
        }

        private static DebugFilterLogKind ParseLogKind(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return DebugFilterLogKind.Log;
            if (raw.Equals("Warning", StringComparison.OrdinalIgnoreCase)) return DebugFilterLogKind.Warning;
            if (raw.Equals("Error", StringComparison.OrdinalIgnoreCase)) return DebugFilterLogKind.Error;
            if (raw.Equals("Assert", StringComparison.OrdinalIgnoreCase)) return DebugFilterLogKind.Assert;
            return DebugFilterLogKind.Log;
        }

        private static Regex BuildCustomWrapperRegex(Dictionary<string, DebugFilterLogKind> customWrappers)
        {
            if (customWrappers.Count == 0) return null;
            var patterns = new List<string>(customWrappers.Count);
            foreach (string key in customWrappers.Keys)
                patterns.Add(Regex.Escape(key));
            return new Regex(@"\b(" + string.Join("|", patterns) + @")\s*\(", RegexOptions.Compiled);
        }

        private static DebugFilterScriptNode ScanSingleScript(
            string assetPath,
            string fullPath,
            string content,
            Dictionary<string, DebugFilterLogKind> customWrappers,
            Regex customRegex)
        {
            bool maybeHasLog = content.Contains("Debug.Log") || content.Contains("Debug.Assert") ||
                               content.Contains("Core.Log") ||
                               content.Contains(".Info(") || content.Contains(".Warn(") || content.Contains(".Error(") ||
                               (customRegex != null && customRegex.IsMatch(content));
            if (!maybeHasLog) return null;

            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            var scriptNode = new DebugFilterScriptNode
            {
                AssetPath = assetPath,
                FullFilePath = fullPath,
                FileName = Path.GetFileName(assetPath),
                ScriptName = Path.GetFileNameWithoutExtension(assetPath)
            };

            var methodsByKey = new Dictionary<string, DebugFilterMethodNode>(StringComparer.Ordinal);
            string currentMethod = "(Class Scope)";
            int currentMethodLine = 1;
            int methodBraceDepth = -1;
            int braceDepth = 0;
            bool inBlockComment = false;

            for (int i = 0; i < lines.Length; i++)
            {
                int lineNum = i + 1;
                string rawLine = lines[i];
                string codeLine = StripCommentsFromLine(rawLine, ref inBlockComment);

                if (braceDepth <= 2 && !string.IsNullOrWhiteSpace(codeLine))
                {
                    var mm = s_MethodDeclRegex.Match(codeLine);
                    if (mm.Success)
                    {
                        string candidate = mm.Groups[1].Value;
                        if (!s_NonMethodKeywords.Contains(candidate) && !codeLine.TrimEnd().EndsWith(";"))
                        {
                            currentMethod = candidate;
                            currentMethodLine = lineNum;
                            methodBraceDepth = braceDepth;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(codeLine) && TryMatchLogCall(codeLine, customWrappers, customRegex, out string callExpr, out DebugFilterLogKind kind, out int openParenIdx))
                {
                    // Multi-line statement span extraction (handles Debug.Log(\n  "foo"\n); cleanly!)
                    int endLineIdx = FindStatementEndLine(lines, i, openParenIdx, out string joinedArgs);
                    string preview = FormatDisplayArgs(joinedArgs, rawLine);
                    string snippet = BuildDriftSnippet(preview);

                    string mKey = $"{currentMethod}@{currentMethodLine}";
                    if (!methodsByKey.TryGetValue(mKey, out var methodNode))
                    {
                        methodNode = new DebugFilterMethodNode
                        {
                            Id = $"{assetPath}::{currentMethod}",
                            AssetPath = assetPath,
                            FullFilePath = fullPath,
                            MethodName = currentMethod,
                            DeclarationLine = currentMethodLine
                        };
                        methodsByKey[mKey] = methodNode;
                        scriptNode.Methods.Add(methodNode);
                    }

                    var site = new DebugFilterLogSite
                    {
                        Id = $"{assetPath}|{lineNum}",
                        DriftSignature = $"{assetPath}::{currentMethod}::{snippet}",
                        AssetPath = assetPath,
                        FullFilePath = fullPath,
                        ScriptName = scriptNode.ScriptName,
                        MethodName = currentMethod,
                        LineNumber = lineNum,
                        EndLineNumber = endLineIdx + 1,
                        Kind = kind,
                        RawCallText = BuildRawSpanText(lines, i, endLineIdx),
                        DisplayMessage = preview,
                        MessageSnippet = snippet,
                        CallExpression = callExpr
                    };

                    methodNode.Logs.Add(site);
                    switch (kind)
                    {
                        case DebugFilterLogKind.Log: methodNode.LogCount++; scriptNode.LogCount++; break;
                        case DebugFilterLogKind.Warning: methodNode.WarnCount++; scriptNode.WarnCount++; break;
                        case DebugFilterLogKind.Error: methodNode.ErrorCount++; scriptNode.ErrorCount++; break;
                        case DebugFilterLogKind.Assert: methodNode.AssertCount++; scriptNode.AssertCount++; break;
                    }

                    // Advance brace depth across any skipped continuation lines
                    for (int k = i; k <= endLineIdx; k++)
                    {
                        string kCode = k == i ? codeLine : StripCommentsFromLine(lines[k], ref inBlockComment);
                        braceDepth += CountNetBraces(kCode);
                    }
                    i = endLineIdx;
                    if (braceDepth < 0) braceDepth = 0;
                    if (methodBraceDepth >= 0 && braceDepth <= methodBraceDepth && lines[endLineIdx].Contains("}"))
                    {
                        currentMethod = "(Class Scope)";
                        currentMethodLine = endLineIdx + 1;
                        methodBraceDepth = -1;
                    }
                    continue;
                }

                braceDepth += CountNetBraces(codeLine);
                if (braceDepth < 0) braceDepth = 0;
                if (methodBraceDepth >= 0 && braceDepth <= methodBraceDepth && codeLine.Contains("}"))
                {
                    currentMethod = "(Class Scope)";
                    currentMethodLine = lineNum;
                    methodBraceDepth = -1;
                }
            }

            return scriptNode;
        }

        private static int FindStatementEndLine(string[] lines, int startIdx, int approxOpenParen, out string argsText)
        {
            var sb = new StringBuilder(128);
            int depth = 0;
            bool started = false;
            bool inStr = false;
            bool inVerbatim = false;
            int maxLine = Mathf.Min(lines.Length - 1, startIdx + 12);

            for (int l = startIdx; l <= maxLine; l++)
            {
                string line = lines[l];
                int startCol = l == startIdx ? Mathf.Max(0, line.IndexOf('(', Mathf.Min(approxOpenParen, Mathf.Max(0, line.Length - 1)))) : 0;
                if (l == startIdx && startCol < 0) startCol = Mathf.Max(0, line.IndexOf('('));

                for (int c = startCol; c < line.Length; c++)
                {
                    char ch = line[c];
                    char prev = c > 0 ? line[c - 1] : '\0';
                    char next = c + 1 < line.Length ? line[c + 1] : '\0';

                    if (!inStr && ch == '/' && next == '/') break;

                    if (ch == '"')
                    {
                        if (!inStr)
                        {
                            inStr = true;
                            inVerbatim = prev == '@' || (prev == '$' && c > 1 && line[c - 2] == '@');
                        }
                        else if (inVerbatim && next == '"')
                        {
                            if (started) sb.Append("\"\"");
                            c++;
                            continue;
                        }
                        else if (inVerbatim || prev != '\\')
                        {
                            inStr = false;
                            inVerbatim = false;
                        }
                    }

                    if (!inStr)
                    {
                        if (ch == '(')
                        {
                            if (!started) { started = true; depth = 1; continue; }
                            depth++;
                        }
                        else if (ch == ')' && started)
                        {
                            depth--;
                            if (depth == 0)
                            {
                                argsText = sb.ToString().Trim();
                                return l;
                            }
                        }
                    }

                    if (started) sb.Append(ch);
                }
                if (started && l < maxLine) sb.Append(' ');
            }

            argsText = sb.ToString().Trim();
            return startIdx;
        }

        private static string FormatDisplayArgs(string joinedArgs, string fallbackLine)
        {
            if (string.IsNullOrWhiteSpace(joinedArgs)) return fallbackLine.Trim();
            string clean = Regex.Replace(joinedArgs, @"\s+", " ").Trim();
            if (clean.Length > 130) clean = clean.Substring(0, 127) + "...";
            return clean;
        }

        private static string BuildDriftSnippet(string displayMsg)
        {
            if (string.IsNullOrEmpty(displayMsg)) return string.Empty;
            string stripped = s_RichTagStripRegex.Replace(displayMsg, string.Empty);
            // Extract first quoted literal substring if present
            int q1 = stripped.IndexOf('"');
            if (q1 >= 0)
            {
                int q2 = stripped.IndexOf('"', q1 + 1);
                if (q2 > q1 + 1) stripped = stripped.Substring(q1 + 1, q2 - q1 - 1);
            }
            // Strip interpolated expressions {foo} so runtime formatted message still matches literal prefix!
            int brace = stripped.IndexOf('{');
            if (brace > 3) stripped = stripped.Substring(0, brace);
            stripped = stripped.Trim();
            return stripped.Length > 36 ? stripped.Substring(0, 36) : stripped;
        }

        private static string BuildRawSpanText(string[] lines, int startIdx, int endIdx)
        {
            if (startIdx == endIdx) return lines[startIdx].Trim();
            var sb = new StringBuilder();
            for (int i = startIdx; i <= endIdx; i++)
                sb.AppendLine(lines[i].TrimEnd());
            return sb.ToString().Trim();
        }

        private static bool TryMatchLogCall(
            string codeLine,
            Dictionary<string, DebugFilterLogKind> customWrappers,
            Regex customRegex,
            out string callExpr,
            out DebugFilterLogKind kind,
            out int openParenIdx)
        {
            var m = s_BuiltInLogRegex.Match(codeLine);
            if (m.Success)
            {
                string fn = m.Groups[1].Value;
                callExpr = "Debug." + fn;
                if (fn.Contains("Assert")) kind = DebugFilterLogKind.Assert;
                else if (fn.Contains("Warning")) kind = DebugFilterLogKind.Warning;
                else if (fn.Contains("Error") || fn.Contains("Exception")) kind = DebugFilterLogKind.Error;
                else kind = DebugFilterLogKind.Log;
                openParenIdx = m.Index + m.Length - 1;
                return true;
            }

            var cm = s_CoreLogRegex.Match(codeLine);
            if (cm.Success)
            {
                string fn = cm.Groups[1].Value;
                callExpr = "Core.Log." + fn;
                kind = fn.StartsWith("Warn", StringComparison.OrdinalIgnoreCase)
                    ? DebugFilterLogKind.Warning
                    : (fn.Equals("Error", StringComparison.OrdinalIgnoreCase) || fn.Equals("Fatal", StringComparison.OrdinalIgnoreCase) || fn.Equals("Exception", StringComparison.OrdinalIgnoreCase)
                        ? DebugFilterLogKind.Error
                        : DebugFilterLogKind.Log);
                openParenIdx = cm.Index + cm.Length - 1;
                return true;
            }

            if (customRegex != null)
            {
                var wm = customRegex.Match(codeLine);
                if (wm.Success)
                {
                    callExpr = wm.Groups[1].Value;
                    kind = customWrappers.TryGetValue(callExpr, out var k) ? k : DebugFilterLogKind.Log;
                    openParenIdx = wm.Index + wm.Length - 1;
                    return true;
                }
            }

            callExpr = null;
            kind = DebugFilterLogKind.Log;
            openParenIdx = -1;
            return false;
        }

        private static bool IsMethodLikelyUnused(DebugFilterMethodNode method, string ownerContent, string allSourceText)
        {
            string name = method.MethodName;
            if (string.IsNullOrEmpty(name) || name.StartsWith("(", StringComparison.Ordinal)) return false;
            if (s_UnityLifecycleMethods.Contains(name)) return false;

            string[] lines = ownerContent.Replace("\r\n", "\n").Split('\n');
            int declIdx = Mathf.Clamp(method.DeclarationLine - 1, 0, lines.Length - 1);
            string declLine = lines[declIdx];
            if (declLine.Contains("override ") || declLine.Contains("virtual ") || declLine.Contains("public static "))
                return false;

            for (int k = Mathf.Max(0, declIdx - 3); k <= declIdx; k++)
            {
                if (lines[k].Contains("[")) return false;
            }

            int count = 0;
            int idx = 0;
            while (count < 2 && (idx = allSourceText.IndexOf(name, idx, StringComparison.Ordinal)) >= 0)
            {
                bool leftOk = idx == 0 || !IsIdentChar(allSourceText[idx - 1]);
                int rightPos = idx + name.Length;
                bool rightOk = rightPos >= allSourceText.Length || !IsIdentChar(allSourceText[rightPos]);
                if (leftOk && rightOk) count++;
                idx += name.Length;
            }

            return count <= 1;
        }

        private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        private static string StripCommentsFromLine(string line, ref bool inBlockComment)
        {
            var sb = new StringBuilder(line.Length);
            bool inString = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';

                if (inBlockComment)
                {
                    if (c == '*' && next == '/') { inBlockComment = false; i++; }
                    continue;
                }

                if (inString)
                {
                    sb.Append(c);
                    if (c == '\\' && next != '\0') { sb.Append(next); i++; }
                    else if (c == '"') inString = false;
                    continue;
                }

                if (c == '"') { inString = true; sb.Append(c); continue; }
                if (c == '/' && next == '/') break;
                if (c == '/' && next == '*') { inBlockComment = true; i++; continue; }
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static int CountNetBraces(string codeLine)
        {
            int net = 0;
            bool inStr = false;
            for (int i = 0; i < codeLine.Length; i++)
            {
                char c = codeLine[i];
                if (c == '"' && (i == 0 || codeLine[i - 1] != '\\')) inStr = !inStr;
                if (inStr) continue;
                if (c == '{') net++;
                else if (c == '}') net--;
            }
            return net;
        }

        private static bool IsIgnoredScriptPath(string normPath)
        {
            return normPath.Contains("/Obfuz/") ||
                   normPath.Contains("GeneratedEncryptionVirtualMachine") ||
                   normPath.Contains("/Plugins/") ||
                   normPath.Contains("/Editor/DebugFilter/");
        }

        private static void InsertIntoFolderTree(DebugFilterFolderNode root, DebugFilterScriptNode script)
        {
            string dir = Path.GetDirectoryName(script.AssetPath)?.Replace('\\', '/') ?? "Assets";
            string[] parts = dir.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

            var cur = root;
            string acc = string.Empty;
            for (int i = 0; i < parts.Length; i++)
            {
                acc = string.IsNullOrEmpty(acc) ? parts[i] : $"{acc}/{parts[i]}";
                if (!cur.SubFolders.TryGetValue(parts[i], out var next))
                {
                    next = new DebugFilterFolderNode { FolderPath = acc, Name = parts[i] };
                    cur.SubFolders[parts[i]] = next;
                }
                cur = next;
            }
            cur.Scripts.Add(script);
        }

        private static void AggregateFolderCounts(DebugFilterFolderNode folder)
        {
            int l = 0, w = 0, e = 0, a = 0;
            folder.Scripts.Sort((x, y) => string.Compare(x.ScriptName, y.ScriptName, StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                l += folder.Scripts[i].LogCount;
                w += folder.Scripts[i].WarnCount;
                e += folder.Scripts[i].ErrorCount;
                a += folder.Scripts[i].AssertCount;
            }
            foreach (var sub in folder.SubFolders.Values)
            {
                AggregateFolderCounts(sub);
                l += sub.LogCount;
                w += sub.WarnCount;
                e += sub.ErrorCount;
                a += sub.AssertCount;
            }
            folder.LogCount = l;
            folder.WarnCount = w;
            folder.ErrorCount = e;
            folder.AssertCount = a;
        }
    }
}
#endif
