#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace GameCore.DebugTools
{
    public sealed class DebugLogEntry
    {
        public int SequenceId;
        public string Timestamp;
        public string Channel;
        public string Condition;
        public string FirstLine;
        public string CallerLine;
        public string StackTrace;
        public LogType Type;
        public int CollapseCount;
    }

    /// <summary>
    /// Thread-safe 5,000-entry ring buffer capturing Unity logs.
    /// Auto-extracts [Channel] tags (even through rich-text color tags from Core.Log),
    /// supports Regex, Case-Sensitive, Exclude (!term), Channel Isolate/Mute, Collapse, and .txt export.
    /// </summary>
    public sealed class DebugLogBuffer
    {
        public const int DefaultCapacity = 5000;

        private static DebugLogBuffer s_Instance;
        public static DebugLogBuffer Instance => s_Instance ?? (s_Instance = new DebugLogBuffer(DefaultCapacity));

        private readonly object _lock = new();
        private readonly int _capacity;
        private readonly List<DebugLogEntry> _entries;
        private readonly HashSet<string> _discoveredChannels = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DebugLogEntry> _collapseScratchMap = new(128, StringComparer.Ordinal);
        private int _nextSeq;
        private bool _hooked;

        public int LogCount { get; private set; }
        public int WarningCount { get; private set; }
        public int ErrorCount { get; private set; }
        public int LatestSequenceId { get; private set; }
        public int TotalCount
        {
            get { lock (_lock) { return _entries.Count; } }
        }

        public DebugLogBuffer(int capacity = DefaultCapacity)
        {
            _capacity = Mathf.Max(16, capacity);
            _entries = new List<DebugLogEntry>(Mathf.Min(_capacity, 256));
        }

        public void EnsureHooked()
        {
            if (_hooked) return;
            _hooked = true;
            Application.logMessageReceivedThreaded += HandleUnityLog;
        }

        public void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            Application.logMessageReceivedThreaded -= HandleUnityLog;
        }

        private void HandleUnityLog(string condition, string stackTrace, LogType type)
            => Add(condition, stackTrace, type);

        public void Add(string condition, string stackTrace, LogType type)
        {
            string msg = condition ?? string.Empty;
            string stack = stackTrace ?? string.Empty;
            string channel = ExtractChannelTag(msg);
            string firstLine = ExtractFirstLine(msg, out string secondMsgLine);
            string callerLine = ExtractPrimaryCallerLine(stack);
            if (string.IsNullOrEmpty(callerLine))
                callerLine = secondMsgLine;

            lock (_lock)
            {
                if (_entries.Count >= _capacity)
                {
                    var evicted = _entries[0];
                    _entries.RemoveAt(0);
                    DecrementCounter(evicted.Type);
                }

                int seq = ++_nextSeq;
                LatestSequenceId = seq;
                if (!string.IsNullOrEmpty(channel))
                    _discoveredChannels.Add(channel);

                _entries.Add(new DebugLogEntry
                {
                    SequenceId = seq,
                    Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                    Channel = channel,
                    Condition = msg,
                    FirstLine = firstLine,
                    CallerLine = callerLine,
                    StackTrace = stack,
                    Type = type,
                    CollapseCount = 1
                });

                IncrementCounter(type);
            }
        }

        public string[] GetDiscoveredChannels()
        {
            lock (_lock)
            {
                if (_discoveredChannels.Count == 0) return Array.Empty<string>();
                var arr = new string[_discoveredChannels.Count];
                _discoveredChannels.CopyTo(arr);
                Array.Sort(arr, StringComparer.OrdinalIgnoreCase);
                return arr;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _entries.Clear();
                LogCount = 0;
                WarningCount = 0;
                ErrorCount = 0;
            }
        }

        public void CopyFilteredTo(
            List<DebugLogEntry> destination,
            bool showLog,
            bool showWarning,
            bool showError,
            string searchQuery,
            bool collapse,
            bool useRegex = false,
            bool caseSensitive = false,
            string isolatedChannel = null,
            HashSet<string> mutedChannels = null)
        {
            destination.Clear();
            bool hasSearch = !string.IsNullOrWhiteSpace(searchQuery);
            string needle = hasSearch ? searchQuery.Trim() : null;
            bool isExclude = hasSearch && needle.Length > 1 && needle[0] == '!';
            if (isExclude) needle = needle.Substring(1).Trim();

            Regex regex = null;
            if (hasSearch && useRegex && !string.IsNullOrEmpty(needle))
            {
                try
                {
                    var opts = caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
                    regex = new Regex(needle, opts);
                }
                catch { regex = null; }
            }

            var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            bool hasIsolate = !string.IsNullOrEmpty(isolatedChannel);
            bool hasMuted = mutedChannels != null && mutedChannels.Count > 0;

            lock (_lock)
            {
                if (collapse) _collapseScratchMap.Clear();
                Dictionary<string, DebugLogEntry> collapseMap = collapse ? _collapseScratchMap : null;

                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    if (!MatchesType(e.Type, showLog, showWarning, showError))
                        continue;

                    if (hasIsolate && !string.Equals(e.Channel, isolatedChannel, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (hasMuted && !string.IsNullOrEmpty(e.Channel) && mutedChannels.Contains(e.Channel))
                        continue;

                    if (hasSearch && !string.IsNullOrEmpty(needle))
                    {
                        bool matched;
                        if (regex != null)
                            matched = regex.IsMatch(e.Condition) || regex.IsMatch(e.StackTrace);
                        else
                            matched = e.Condition.IndexOf(needle, comparison) >= 0 || e.StackTrace.IndexOf(needle, comparison) >= 0;

                        if (isExclude ? matched : !matched)
                            continue;
                    }

                    if (collapse)
                    {
                        string key = $"{(int)e.Type}|{e.Condition}";
                        if (collapseMap.TryGetValue(key, out var existing))
                        {
                            existing.CollapseCount++;
                            existing.Timestamp = e.Timestamp;
                        }
                        else
                        {
                            var clone = new DebugLogEntry
                            {
                                SequenceId = e.SequenceId,
                                Timestamp = e.Timestamp,
                                Channel = e.Channel,
                                Condition = e.Condition,
                                FirstLine = e.FirstLine,
                                CallerLine = e.CallerLine,
                                StackTrace = e.StackTrace,
                                Type = e.Type,
                                CollapseCount = 1
                            };
                            collapseMap[key] = clone;
                            destination.Add(clone);
                        }
                    }
                    else
                    {
                        destination.Add(e);
                    }
                }
            }
        }

        public string ExportErrorsText()
        {
            var sb = new StringBuilder(1024);
            lock (_lock)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    if (e.Type == LogType.Error || e.Type == LogType.Exception || e.Type == LogType.Assert)
                    {
                        sb.Append('[').Append(e.Timestamp).Append("] [").Append(e.Type).Append("] ").AppendLine(e.Condition);
                        if (!string.IsNullOrEmpty(e.StackTrace))
                            sb.AppendLine(e.StackTrace);
                        sb.AppendLine("---");
                    }
                }
            }
            return sb.Length > 0 ? sb.ToString() : "(No errors captured)";
        }

        public string ExportAllText()
        {
            var sb = new StringBuilder(2048);
            lock (_lock)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    sb.Append('[').Append(e.Timestamp).Append("] [").Append(e.Type).Append("] ").AppendLine(e.Condition);
                    if (!string.IsNullOrEmpty(e.StackTrace))
                        sb.AppendLine(e.StackTrace);
                }
            }
            return sb.Length > 0 ? sb.ToString() : "(No logs captured)";
        }

        public string ExportToFile(string customDir = null)
        {
            string dir = string.IsNullOrEmpty(customDir)
                ? System.IO.Path.Combine(Application.persistentDataPath, "DebugLogs")
                : customDir;
            System.IO.Directory.CreateDirectory(dir);
            string path = System.IO.Path.Combine(dir, $"logs_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            System.IO.File.WriteAllText(path, ExportAllText(), new UTF8Encoding(false));
            return path;
        }

        public static string ExtractChannelTag(string message)
        {
            if (string.IsNullOrEmpty(message)) return string.Empty;
            int open = message.IndexOf('[');
            if (open < 0 || open > 32) return string.Empty;
            int close = message.IndexOf(']', open + 1);
            if (close <= open + 1 || close - open > 26) return string.Empty;

            string raw = message.Substring(open + 1, close - open - 1).Trim();
            if (raw.IndexOf('<') >= 0 || raw.IndexOf(' ') >= 0) return string.Empty;
            return raw;
        }

        private static bool MatchesType(LogType type, bool showLog, bool showWarning, bool showError)
        {
            switch (type)
            {
                case LogType.Log: return showLog;
                case LogType.Warning: return showWarning;
                default: return showError;
            }
        }

        private void IncrementCounter(LogType type)
        {
            if (type == LogType.Log) LogCount++;
            else if (type == LogType.Warning) WarningCount++;
            else ErrorCount++;
        }

        private void DecrementCounter(LogType type)
        {
            if (type == LogType.Log) LogCount = Math.Max(0, LogCount - 1);
            else if (type == LogType.Warning) WarningCount = Math.Max(0, WarningCount - 1);
            else ErrorCount = Math.Max(0, ErrorCount - 1);
        }

        public static string ExtractFirstLine(string message, out string secondLine)
        {
            secondLine = string.Empty;
            if (string.IsNullOrEmpty(message)) return string.Empty;

            int nl = message.IndexOf('\n');
            if (nl < 0)
                return message.TrimEnd('\r');

            string first = message.Substring(0, nl).TrimEnd('\r');
            int restStart = nl + 1;
            if (restStart < message.Length)
            {
                int nl2 = message.IndexOf('\n', restStart);
                secondLine = (nl2 >= 0 ? message.Substring(restStart, nl2 - restStart) : message.Substring(restStart)).Trim();
            }
            return first;
        }

        public static string ExtractPrimaryCallerLine(string stackTrace)
        {
            if (string.IsNullOrEmpty(stackTrace)) return string.Empty;

            int pos = 0;
            int len = stackTrace.Length;
            string fallback = string.Empty;

            while (pos < len)
            {
                int end = stackTrace.IndexOf('\n', pos);
                if (end < 0) end = len;
                string line = stackTrace.Substring(pos, end - pos).Trim();
                pos = end + 1;

                if (string.IsNullOrEmpty(line)) continue;
                if (string.IsNullOrEmpty(fallback)) fallback = line;

                // Skip Unity & GameCore logging wrappers so the 2nd line shows the REAL user caller like Unity Editor Console
                if (line.StartsWith("UnityEngine.Debug:", StringComparison.Ordinal) ||
                    line.StartsWith("UnityEngine.DebugLogHandler:", StringComparison.Ordinal) ||
                    line.StartsWith("UnityEngine.Logger:", StringComparison.Ordinal) ||
                    line.Contains("UnityConsoleLogSink:") ||
                    line.Contains("LogService:") ||
                    line.Contains("DebugFilterRuntimeInterceptor:") ||
                    line.Contains("DebugLogBuffer:"))
                    continue;

                return line;
            }

            return fallback;
        }

        /// <summary>
        /// Truncates a string to maxVisibleChars WITHOUT ever slicing inside a Unity RichText tag (&lt;color=...&gt;, &lt;b&gt;),
        /// and automatically closes any unclosed tags so RichText rendering never breaks!
        /// </summary>
        public static string TruncateRichTextSafe(string input, int maxVisibleChars)
        {
            if (string.IsNullOrEmpty(input) || maxVisibleChars <= 0) return string.Empty;

            var sb = new StringBuilder(Mathf.Min(input.Length + 16, maxVisibleChars + 48));
            var openTags = new Stack<string>(4);
            int visible = 0;
            bool truncated = false;

            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '<')
                {
                    int close = input.IndexOf('>', i + 1);
                    if (close > i)
                    {
                        string tag = input.Substring(i, close - i + 1);
                        sb.Append(tag);
                        if (tag.StartsWith("</", StringComparison.Ordinal))
                        {
                            if (openTags.Count > 0) openTags.Pop();
                        }
                        else if (!tag.EndsWith("/>", StringComparison.Ordinal))
                        {
                            int eq = tag.IndexOf('=');
                            string tagName = eq > 1 ? tag.Substring(1, eq - 1) : tag.Substring(1, tag.Length - 2);
                            if (tagName == "b" || tagName == "i" || tagName == "color" || tagName == "size")
                                openTags.Push(tagName);
                        }
                        i = close;
                        continue;
                    }
                }

                if (visible >= maxVisibleChars)
                {
                    truncated = true;
                    break;
                }

                sb.Append(c);
                visible++;
            }

            if (truncated) sb.Append("...");
            while (openTags.Count > 0)
                sb.Append("</").Append(openTags.Pop()).Append('>');

            return sb.ToString();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            if (s_Instance != null)
            {
                s_Instance.Unhook();
                s_Instance = null;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void HookEarlyOnBoot()
        {
            Instance.EnsureHooked();
        }
    }
}
#endif
