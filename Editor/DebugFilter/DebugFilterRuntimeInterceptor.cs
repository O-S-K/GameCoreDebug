#if UNITY_EDITOR
using System;
using System.Diagnostics;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Zero-Recompile Editor Log Interceptor for Debug Filter:
    /// - Wraps UnityEngine.Debug.unityLogger.logHandler (covers Debug.Log/Warning/Error/Assert AND Core.Log.*)
    /// - Suppresses muted lines/methods/scripts/folders INSTANTLY without editing C# files or recompiling
    /// - Line-drift tolerant: matches exact (file|line) OR fallback (file::method::snippet)
    /// - Tracks Live PlayMode Hit Counts (e.g. ×482) so you instantly spot log spam in Update()!
    /// Fast-path: zero StackTrace allocation when nothing is muted and not in PlayMode hit tracking.
    /// </summary>
    [InitializeOnLoad]
    internal sealed class DebugFilterRuntimeInterceptor : ILogHandler
    {
        private static DebugFilterRuntimeInterceptor s_Active;
        private readonly ILogHandler _inner;

        static DebugFilterRuntimeInterceptor()
        {
            Install();
            // Entering Play Mode no longer resets the counts by itself: with Console sync on they follow the Console
            // (cleared only if its "Clear on Play" is on); without sync the old behaviour is kept.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredPlayMode && !DebugFilterState.Instance.SyncWithConsole)
                    DebugFilterState.Instance.ClearHitCounts();
            };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void EnsureInstalledOnPlay() => Install();

        public static void Install()
        {
            var current = UnityEngine.Debug.unityLogger.logHandler;
            if (current is DebugFilterRuntimeInterceptor existing)
            {
                s_Active = existing;
                return;
            }

            s_Active = new DebugFilterRuntimeInterceptor(current);
            UnityEngine.Debug.unityLogger.logHandler = s_Active;
        }

        private DebugFilterRuntimeInterceptor(ILogHandler inner) => _inner = inner;

        [HideInCallstack]
        public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
        {
            if (_inner == null) return;

            var state = DebugFilterState.Instance;
            bool trackHits = TrackHits(state);
            bool checkMute = state != null && state.HasAnyMutedRule;

            if (trackHits || checkMute)
            {
                string msg = null;
                if (checkMute)
                {
                    try { msg = (args != null && args.Length > 0) ? string.Format(format, args) : format; }
                    catch { msg = format; }
                }

                if (InspectCaller(state, trackHits, checkMute, msg))
                    return;
            }

            ConsoleSync.NoteForwarded();
            _inner.LogFormat(logType, context, format, args);
        }

        [HideInCallstack]
        public void LogException(Exception exception, UnityEngine.Object context)
        {
            if (_inner == null) return;

            var state = DebugFilterState.Instance;
            bool trackHits = TrackHits(state);
            bool checkMute = state != null && state.HasAnyMutedRule;

            if ((trackHits || checkMute) && InspectCaller(state, trackHits, checkMute, exception?.Message))
                return;

            ConsoleSync.NoteForwarded();
            _inner.LogException(exception, context);
        }

        // With Console sync the window mirrors the Console, so editor-time logs (tools, importers) count too.
        private static bool TrackHits(DebugFilterState state) =>
            state != null && state.ShowLiveHitCounts && (Application.isPlaying || state.SyncWithConsole);

        private static bool InspectCaller(DebugFilterState state, bool trackHits, bool checkMute, string formattedMessage)
        {
            var trace = new StackTrace(skipFrames: 2, fNeedFileInfo: true);
            int count = trace.FrameCount;
            for (int i = 0; i < count; i++)
            {
                var frame = trace.GetFrame(i);
                var method = frame?.GetMethod();
                if (method == null) continue;

                var declaring = method.DeclaringType;
                if (declaring == null) continue;

                string ns = declaring.Namespace ?? string.Empty;
                string typeName = declaring.Name;

                if (declaring == typeof(DebugFilterRuntimeInterceptor) ||
                    typeName == "Debug" ||
                    typeName == "Logger" ||
                    typeName == "LogService" ||
                    ns.StartsWith("UnityEngine", StringComparison.Ordinal))
                    continue;

                if (method.IsDefined(typeof(DebugFilterAttribute), inherit: false))
                    continue;

                string file = frame.GetFileName();
                int line = frame.GetFileLineNumber();
                if (string.IsNullOrEmpty(file) || line <= 0)
                    continue;

                if (trackHits)
                    state.RecordHit(file, line);

                if (checkMute && state.ShouldSuppress(file, line, method.Name, formattedMessage))
                    return true;

                return false;
            }

            return false;
        }
    }
}
#endif
