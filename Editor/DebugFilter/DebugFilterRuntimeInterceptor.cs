#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Zero-Recompile Editor Log Interceptor for Debug Filter:
    /// Wraps UnityEngine.Debug.unityLogger.logHandler so unchecking any Folder / Script / Method / Line
    /// inside the Debug Filter Window IMMEDIATELY hides those logs from Unity Console (EditMode & PlayMode)
    /// without commenting out C# files, dirtying Git, or waiting for domain reload!
    /// Fast-path: zero StackTrace allocation when no checkboxes are muted.
    /// </summary>
    [InitializeOnLoad]
    internal sealed class DebugFilterRuntimeInterceptor : ILogHandler
    {
        private static DebugFilterRuntimeInterceptor s_Active;
        private readonly ILogHandler _inner;

        static DebugFilterRuntimeInterceptor()
        {
            Install();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void EnsureInstalledOnPlay()
        {
            Install();
        }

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

        private DebugFilterRuntimeInterceptor(ILogHandler inner)
        {
            _inner = inner;
        }

        public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
        {
            if (_inner == null) return;

            var state = DebugFilterState.Instance;
            if (state != null && state.HasAnyMutedRule && ShouldSuppressCurrentCaller(state))
                return;

            _inner.LogFormat(logType, context, format, args);
        }

        public void LogException(Exception exception, UnityEngine.Object context)
        {
            if (_inner == null) return;

            var state = DebugFilterState.Instance;
            if (state != null && state.HasAnyMutedRule && ShouldSuppressCurrentCaller(state))
                return;

            _inner.LogException(exception, context);
        }

        private static bool ShouldSuppressCurrentCaller(DebugFilterState state)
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

                // Skip Unity logging internals, our interceptor, GameCore LogService, and [DebugFilter] wrappers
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

                string normPath = DebugFilterState.NormalizeAssetPath(file);
                return state.ShouldSuppress(normPath, line);
            }

            return false;
        }
    }
}
#endif
