#if UNITY_EDITOR
using System;
using System.Reflection;
using System.Threading;
using UnityEditor;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Keeps Debug Filter in step with Unity's Console. Unity has no "console cleared" callback, so this polls the
    /// Console's entry counts (internal UnityEditor.LogEntries, via reflection) a few times per second: when the total
    /// is below what it should be — Clear button, Clear on Play, Clear on Build, Clear on Recompile — the live hit
    /// counts are reset too. "Should be" = last total + messages the interceptor forwarded since, so a clear right
    /// after logging, inside one poll, is still caught.
    /// Toggling the Console's Collapse flag also changes the counts, so a flag change only re-baselines.
    /// </summary>
    [InitializeOnLoad]
    internal static class ConsoleSync
    {
        private const double PollInterval = 0.25;
        private const int CollapseFlag = 1 << 0;

        private static readonly Type s_LogEntries = typeof(EditorWindow).Assembly.GetType("UnityEditor.LogEntries");
        private static readonly MethodInfo s_GetCountsByType = s_LogEntries?.GetMethod("GetCountsByType", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo s_GetCount = s_LogEntries?.GetMethod("GetCount", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo s_Clear = s_LogEntries?.GetMethod("Clear", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly PropertyInfo s_ConsoleFlags = s_LogEntries?.GetProperty("consoleFlags", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        private static double s_NextPoll;
        private static int s_LastTotal = -1;
        private static int s_LastFlags = -1;
        private static int s_Forwarded;

        /// <summary>Called by the log interceptor for every message it passes on to the Console (any thread).</summary>
        internal static void NoteForwarded() => Interlocked.Increment(ref s_Forwarded);

        /// <summary>Raised after the Console was cleared (and the hit counts reset).</summary>
        public static event Action Cleared;

        /// <summary>False when this Unity version does not expose the Console counters (sync then falls back to manual Clear).</summary>
        public static bool IsAvailable => s_GetCountsByType != null || s_GetCount != null;

        static ConsoleSync()
        {
            EditorApplication.update += Poll;
        }

        /// <summary>Clears Unity's Console and Debug Filter's hit counts together.</summary>
        public static void ClearConsoleAndCounts()
        {
            try { s_Clear?.Invoke(null, null); }
            catch { /* reflection target missing on this Unity version: counts are still cleared below */ }
            s_LastTotal = 0;
            Interlocked.Exchange(ref s_Forwarded, 0);
            NotifyCleared();
        }

        /// <summary>Entries currently in the Console (errors + warnings + logs), or -1 when unavailable.</summary>
        public static int ConsoleTotal()
        {
            try
            {
                if (s_GetCountsByType != null)
                {
                    object[] args = { 0, 0, 0 };
                    s_GetCountsByType.Invoke(null, args);
                    return (int)args[0] + (int)args[1] + (int)args[2];
                }
                if (s_GetCount != null) return (int)s_GetCount.Invoke(null, null);
            }
            catch { }
            return -1;
        }

        private static int ConsoleFlags()
        {
            try { return s_ConsoleFlags != null ? (int)s_ConsoleFlags.GetValue(null) : 0; }
            catch { return 0; }
        }

        private static void Poll()
        {
            if (EditorApplication.timeSinceStartup < s_NextPoll) return;
            s_NextPoll = EditorApplication.timeSinceStartup + PollInterval;

            var state = DebugFilterState.Instance;
            if (state == null || !state.SyncWithConsole) return;

            int total = ConsoleTotal();
            if (total < 0) return;
            int flags = ConsoleFlags() & CollapseFlag;

            int forwarded = Interlocked.Exchange(ref s_Forwarded, 0);
            bool flagsChanged = s_LastFlags >= 0 && flags != s_LastFlags;
            if (!flagsChanged && s_LastTotal >= 0)
            {
                int expected = s_LastTotal + forwarded;
                // total == 0 catches log-then-clear within one poll; total < last catches a clear with older entries.
                if (total < expected && (total < s_LastTotal || total == 0))
                    NotifyCleared();
            }

            s_LastTotal = total;
            s_LastFlags = flags;
        }

        private static void NotifyCleared()
        {
            DebugFilterState.Instance?.ClearHitCounts();
            Cleared?.Invoke();
        }
    }
}
#endif
