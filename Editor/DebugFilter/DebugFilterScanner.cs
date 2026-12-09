#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

[assembly: InternalsVisibleTo("GameCore.Debug.Tests.EditMode")]

namespace GameCore.DebugTools.Editor
{
    internal sealed class DebugFilterLogSite
    {
        public string Id;              // normalizedPath|lineNumber
        public string AssetPath;       // Assets/.../Foo.cs
        public string ScriptName;
        public string MethodName;
        public int LineNumber;
        public DebugFilterLogKind Kind;
        public string RawCallText;     // Full line trimmed
        public string DisplayMessage;  // Extracted message argument (preserves rich-text <color=...>!)
        public string CallExpression;  // e.g. Debug.Log, Core.Log.Warn, Logger.Success
    }

    internal sealed class DebugFilterMethodNode
    {
        public string Id;              // assetPath::methodName
        public string AssetPath;
        public string MethodName;
        public int DeclarationLine;
        public bool IsLikelyUnused;
        public readonly List<DebugFilterLogSite> Logs = new(8);
        public int LogCount;
        public int WarnCount;
        public int ErrorCount;
    }

    internal sealed class DebugFilterScriptNode
    {
        public string AssetPath;
        public string FileName;
        public string ScriptName;
        public readonly List<DebugFilterMethodNode> Methods = new(8);
        public int LogCount;
        public int WarnCount;
        public int ErrorCount;
        public int TotalLogs => LogCount + WarnCount + ErrorCount;
    }

    internal sealed class DebugFilterFolderNode
    {
        public string FolderPath;      // e.g. Assets/Samples/Demo_MatchPuzzle
        public string Name;
        public readonly SortedDictionary<string, DebugFilterFolderNode> SubFolders = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<DebugFilterScriptNode> Scripts = new(8);
        public int LogCount;
        public int WarnCount;
        public int ErrorCount;
        public int TotalLogs => LogCount + WarnCount + ErrorCount;
    }

    internal sealed class DebugFilterScanResult
    {
        public DebugFilterFolderNode Root = new() { FolderPath = "Assets", Name = "Assets" };
        public readonly List<DebugFilterScriptNode> AllScripts = new(64);
        public readonly List<DebugFilterLogSite> AllLogs = new(256);
        public readonly HashSet<string> CustomWrapperTypeMethods = new(StringComparer.Ordinal);
        public int TotalScriptsWithLogs => AllScripts.Count;
    }

    /// <summary>
    /// Scans Assets/**/*.cs to build the exact Debug Filter 4-level hierarchy:
    /// Folder -> Script.cs -> Method (active/total + unused warning) -> Exact Line: "Rich-text message".
    /// Supports UnityEngine.Debug.Log*, Core.Log.*, and ANY custom wrapper method tagged with [DebugFilter].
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
            @"(?:UnityEngine\.)?Debug\.(LogErrorFormat|LogError|LogException|LogAssertionFormat|LogAssertion|LogWarningFormat|LogWarning|LogFormat|Log)\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex s_CoreLogRegex = new(
            @"(?:Core\.Log|_log|logService|LogService)\.(Trace|Debug|Info|Warn|Warning|Error|Fatal|Exception)\s*\(",
            RegexOptions.Compiled);

        private static readonly Regex s_AttrDebugFilterRegex = new(
            @"\[DebugFilter(?:\s*\(\s*(?:DebugFilterLogKind\.)?(\w+)\s*\))?\]",
            RegexOptions.Compiled);

        private static readonly HashSet<string> s_NonMethodKeywords = new(StringComparer.Ordinal)
        {
            "if", "for", "foreach", "while", "switch", "catch", "using", "lock", "return", "new", "typeof", "sizeof", "nameof", "else"
        };

        public static DebugFilterScanResult ScanProject(string rootDirectory = "Assets")
        {
            var result = new DebugFilterScanResult();
            if (string.IsNullOrEmpty(rootDirectory) || !Directory.Exists(rootDirectory))
                return result;

            var csFiles = Directory.GetFiles(rootDirectory, "*.cs", SearchOption.AllDirectories);

            // Pass 1: Discover custom [DebugFilter] methods (via reflection + source fallback) and cache file contents
            var customWrappers = DiscoverCustomDebugFilterMethods(csFiles, result.CustomWrapperTypeMethods);
            Regex customRegex = BuildCustomWrapperRegex(customWrappers);

            var fileTexts = new Dictionary<string, string>(csFiles.Length, StringComparer.OrdinalIgnoreCase);
            var combinedCorpus = new StringBuilder(64 * 1024);

            for (int i = 0; i < csFiles.Length; i++)
            {
                string rawPath = csFiles[i];
                string normPath = NormalizeAssetPath(rawPath, rootDirectory);
                if (IsIgnoredScriptPath(normPath)) continue;

                string text;
                try { text = File.ReadAllText(rawPath); }
                catch { continue; }

                fileTexts[normPath] = text;
                combinedCorpus.Append(text).Append('\n');
            }

            string allSourceText = combinedCorpus.ToString();

            // Pass 2: Parse each script into Method -> LogSite tree
            foreach (var kv in fileTexts)
            {
                string assetPath = kv.Key;
                string content = kv.Value;
                var scriptNode = ScanSingleScript(assetPath, content, customWrappers, customRegex);
                if (scriptNode == null || scriptNode.TotalLogs == 0)
                    continue;

                // Dead-method check (lightweight project-wide reference count check)
                for (int m = 0; m < scriptNode.Methods.Count; m++)
                {
                    var method = scriptNode.Methods[m];
                    method.IsLikelyUnused = IsMethodLikelyUnused(method, content, allSourceText);
                }

                result.AllScripts.Add(scriptNode);
                for (int m = 0; m < scriptNode.Methods.Count; m++)
                    result.AllLogs.AddRange(scriptNode.Methods[m].Logs);

                InsertIntoFolderTree(result.Root, scriptNode);
            }

            // Sort scripts cleanly and aggregate folder counts bottom-up
            result.AllScripts.Sort((a, b) => string.Compare(a.AssetPath, b.AssetPath, StringComparison.OrdinalIgnoreCase));
            AggregateFolderCounts(result.Root);
            return result;
        }

        private static Dictionary<string, DebugFilterLogKind> DiscoverCustomDebugFilterMethods(
            string[] csFiles,
            HashSet<string> typeMethodKeys)
        {
            var map = new Dictionary<string, DebugFilterLogKind>(StringComparer.Ordinal);

            // 1. Reflection scan across loaded assemblies for [DebugFilter] attribute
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

            // 2. Source fallback scan (works in EditMode tests on temp directories without compiling!)
            for (int i = 0; i < csFiles.Length; i++)
            {
                string text;
                try { text = File.ReadAllText(csFiles[i]); }
                catch { continue; }
                if (!text.Contains("[DebugFilter")) continue;

                string[] lines = text.Split('\n');
                string curClass = Path.GetFileNameWithoutExtension(csFiles[i]);
                DebugFilterLogKind? pendingAttrKind = null;
                for (int l = 0; l < lines.Length; l++)
                {
                    string line = lines[l];
                    var clsM = Regex.Match(line, @"\b(?:class|struct)\s+([A-Za-z_]\w*)");
                    if (clsM.Success) curClass = clsM.Groups[1].Value;

                    var attrM = s_AttrDebugFilterRegex.Match(line);
                    if (attrM.Success)
                    {
                        string kindStr = attrM.Groups[1].Value;
                        pendingAttrKind = kindStr.Equals("Warning", StringComparison.OrdinalIgnoreCase)
                            ? DebugFilterLogKind.Warning
                            : (kindStr.Equals("Error", StringComparison.OrdinalIgnoreCase) ? DebugFilterLogKind.Error : DebugFilterLogKind.Log);
                        continue;
                    }

                    if (pendingAttrKind.HasValue)
                    {
                        var methM = s_MethodDeclRegex.Match(line);
                        if (methM.Success)
                        {
                            string mName = methM.Groups[1].Value;
                            if (!s_NonMethodKeywords.Contains(mName))
                            {
                                string key = $"{curClass}.{mName}";
                                if (!map.ContainsKey(key)) map[key] = pendingAttrKind.Value;
                                typeMethodKeys.Add(key);
                            }
                            pendingAttrKind = null;
                        }
                        else if (line.Contains("{") || line.Contains(";"))
                        {
                            pendingAttrKind = null;
                        }
                    }
                }
            }

            return map;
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
            string content,
            Dictionary<string, DebugFilterLogKind> customWrappers,
            Regex customRegex)
        {
            // Fast skip if no log call could possibly exist
            bool maybeHasLog = content.Contains("Debug.Log") || content.Contains("Core.Log") ||
                               content.Contains(".Info(") || content.Contains(".Warn(") || content.Contains(".Error(") ||
                               (customRegex != null && customRegex.IsMatch(content));
            if (!maybeHasLog) return null;

            string[] lines = content.Replace("\r\n", "\n").Split('\n');
            var scriptNode = new DebugFilterScriptNode
            {
                AssetPath = assetPath,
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

                // Detect method header before counting braces on this line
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

                // Detect log invocation on this line
                if (!string.IsNullOrWhiteSpace(codeLine) && TryMatchLogCall(codeLine, customWrappers, customRegex, out string callExpr, out DebugFilterLogKind kind, out int openParenIdx))
                {
                    string preview = ExtractDisplayMessage(rawLine, openParenIdx);
                    string mKey = $"{currentMethod}@{currentMethodLine}";
                    if (!methodsByKey.TryGetValue(mKey, out var methodNode))
                    {
                        methodNode = new DebugFilterMethodNode
                        {
                            Id = $"{assetPath}::{currentMethod}",
                            AssetPath = assetPath,
                            MethodName = currentMethod,
                            DeclarationLine = currentMethodLine
                        };
                        methodsByKey[mKey] = methodNode;
                        scriptNode.Methods.Add(methodNode);
                    }

                    var site = new DebugFilterLogSite
                    {
                        Id = $"{assetPath}|{lineNum}",
                        AssetPath = assetPath,
                        ScriptName = scriptNode.ScriptName,
                        MethodName = currentMethod,
                        LineNumber = lineNum,
                        Kind = kind,
                        RawCallText = rawLine.Trim(),
                        DisplayMessage = preview,
                        CallExpression = callExpr
                    };

                    methodNode.Logs.Add(site);
                    if (kind == DebugFilterLogKind.Log) { methodNode.LogCount++; scriptNode.LogCount++; }
                    else if (kind == DebugFilterLogKind.Warning) { methodNode.WarnCount++; scriptNode.WarnCount++; }
                    else { methodNode.ErrorCount++; scriptNode.ErrorCount++; }
                }

                // Update brace depth outside string literals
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
                kind = fn.Contains("Warning")
                    ? DebugFilterLogKind.Warning
                    : (fn.Contains("Error") || fn.Contains("Exception") || fn.Contains("Assertion") ? DebugFilterLogKind.Error : DebugFilterLogKind.Log);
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

        private static string ExtractDisplayMessage(string rawLine, int approxParenIdx)
        {
            int p = rawLine.IndexOf('(', Math.Max(0, Math.Min(approxParenIdx, rawLine.Length - 1)));
            if (p < 0) p = rawLine.IndexOf('(');
            if (p < 0 || p + 1 >= rawLine.Length) return rawLine.Trim();

            int depth = 1;
            bool inStr = false;
            int end = rawLine.Length;
            for (int i = p + 1; i < rawLine.Length; i++)
            {
                char c = rawLine[i];
                if (c == '"' && (i == 0 || rawLine[i - 1] != '\\')) inStr = !inStr;
                if (!inStr)
                {
                    if (c == '(') depth++;
                    else if (c == ')')
                    {
                        depth--;
                        if (depth == 0) { end = i; break; }
                    }
                }
            }

            string arg = rawLine.Substring(p + 1, end - p - 1).Trim();
            if (arg.Length > 120) arg = arg.Substring(0, 117) + "...";
            return string.IsNullOrEmpty(arg) ? rawLine.Trim() : arg;
        }

        private static bool IsMethodLikelyUnused(DebugFilterMethodNode method, string ownerContent, string allSourceText)
        {
            string name = method.MethodName;
            if (string.IsNullOrEmpty(name) || name.StartsWith("(", StringComparison.Ordinal)) return false;
            if (s_UnityLifecycleMethods.Contains(name)) return false;

            // Check declaration context for attributes or override/virtual/public API
            string[] lines = ownerContent.Replace("\r\n", "\n").Split('\n');
            int declIdx = Mathf.Clamp(method.DeclarationLine - 1, 0, lines.Length - 1);
            string declLine = lines[declIdx];
            if (declLine.Contains("override ") || declLine.Contains("virtual ") || declLine.Contains("public static "))
                return false;

            // Check 2 lines above declaration for attributes ([Test], [MenuItem], [DebugCommand], [RuntimeInitializeOnLoadMethod], etc.)
            for (int k = Mathf.Max(0, declIdx - 3); k <= declIdx; k++)
            {
                if (lines[k].Contains("[")) return false;
            }

            // Count whole-word occurrences across project; declaration itself = 1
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

        private static string NormalizeAssetPath(string fullPath, string rootDirectory)
        {
            string norm = fullPath.Replace('\\', '/');
            int idx = norm.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return norm.Substring(idx);
            string rootNorm = rootDirectory.Replace('\\', '/').TrimEnd('/');
            if (norm.StartsWith(rootNorm, StringComparison.OrdinalIgnoreCase))
                return "Assets" + norm.Substring(rootNorm.Length);
            return norm;
        }

        private static bool IsIgnoredScriptPath(string normPath)
        {
            return normPath.Contains("/Obfuz/") ||
                   normPath.Contains("GeneratedEncryptionVirtualMachine") ||
                   normPath.Contains("/Plugins/");
        }

        private static void InsertIntoFolderTree(DebugFilterFolderNode root, DebugFilterScriptNode script)
        {
            string dir = Path.GetDirectoryName(script.AssetPath)?.Replace('\\', '/') ?? "Assets";
            string[] parts = dir.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);

            var cur = root;
            string acc = "Assets";
            for (int i = 0; i < parts.Length; i++)
            {
                if (i == 0 && parts[0].Equals("Assets", StringComparison.OrdinalIgnoreCase)) continue;
                acc = acc + "/" + parts[i];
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
            int l = 0, w = 0, e = 0;
            folder.Scripts.Sort((a, b) => string.Compare(a.ScriptName, b.ScriptName, StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i < folder.Scripts.Count; i++)
            {
                l += folder.Scripts[i].LogCount;
                w += folder.Scripts[i].WarnCount;
                e += folder.Scripts[i].ErrorCount;
            }
            foreach (var sub in folder.SubFolders.Values)
            {
                AggregateFolderCounts(sub);
                l += sub.LogCount;
                w += sub.WarnCount;
                e += sub.ErrorCount;
            }
            folder.LogCount = l;
            folder.WarnCount = w;
            folder.ErrorCount = e;
        }
    }
}
#endif
