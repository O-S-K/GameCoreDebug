using System;
using System.Diagnostics;
using UnityEngine;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Clean, zero-boilerplate facade for in-game debugging, cheats, options, pinned widgets,
    /// CLI commands, live watches, bug reports, PIN lock, and custom uGUI inspector sections.
    /// All calls use [Conditional] so gameplay scripts do NOT need #if blocks and Release builds
    /// strip 100% of Debug code (0 overhead, 0 cheat leak).
    /// </summary>
    public static class CoreDebug
    {
        public const string EnableSymbol = "GAMECORE_DEBUG";

        /// <summary>Raised whenever a 1-click Bug Report folder (screenshot + logs + device/core snapshot) is created.</summary>
        public static event Action<string> OnBugReportCreated;

        public static bool IsActive
        {
            get
            {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        internal static void NotifyBugReportCreated(string folderPath)
        {
            OnBugReportCreated?.Invoke(folderPath);
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void Register(string category, string label, Action action, KeyCode hotkey = KeyCode.None, bool requireConfirm = false)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.RegisterAction(category, label, action, hotkey: hotkey, requireConfirm: requireConfirm);
#endif
        }

        /// <summary>
        /// Binds a live game object instance (e.g. PlayerController, BossAI, PuzzleBoardEngine) so all
        /// instance [DebugCommand] and [DebugOption] members automatically appear in the Cheats/Options tab.
        /// Uses WeakReference internally and returns an IDisposable (null in Release builds).
        /// </summary>
        public static IDisposable RegisterObject(object instance, string groupName = null)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            return DebugCommandRegistry.RegisterObject(instance, groupName);
#else
            return null;
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void UnregisterObject(object instance)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.UnregisterObject(instance);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void Register(string label, Action action)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.RegisterAction("Game", label, action);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void RegisterToggle(string category, string label, Func<bool> getter, Action<bool> setter)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.RegisterToggle(category, label, getter, setter);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void RegisterCliCommand(string commandName, string usage, Action<string> handler)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.RegisterCliCommand(commandName, usage, handler);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void Watch(string label, Func<string> valueProvider)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.RegisterWatch(label, valueProvider);
#endif
        }

        /// <summary>Pin a registered command/toggle/watch to the floating on-screen Pinned Dock.</summary>
        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void Pin(string category, string label)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.SetPinned($"{category}::{label}", true);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void PinWatch(string watchLabel)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.SetPinned($"WATCH::{watchLabel}", true);
#endif
        }

        /// <summary>
        /// Sets an optional 4-digit PIN code required to unlock the Debug Panel on device builds
        /// (pass null/empty to disable; always bypassed inside Unity Editor for dev convenience).
        /// </summary>
        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void SetPinCode(string pinCode, bool enforceInEditor = false)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugOverlayBehaviour.SetRequiredPinCode(pinCode, enforceInEditor);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void CaptureBugReport()
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugOverlayBehaviour.TriggerBugReport();
#endif
        }

#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
        public static void RegisterSection(string title, Action<DebugUIBuilder> buildUI, Action onRefresh = null)
        {
            DebugCommandRegistry.RegisterSection(title, buildUI, onRefresh);
        }
#endif

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void UnregisterSection(string title)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.UnregisterSection(title);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void Unregister(string category, string label)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.Unregister(category, label);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void UnregisterCliCommand(string commandName)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.UnregisterCliCommand(commandName);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void UnregisterWatch(string label)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugCommandRegistry.UnregisterWatch(label);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void OpenPanel()
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugOverlayBehaviour.SetPanelOpen(true);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void ClosePanel()
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugOverlayBehaviour.SetPanelOpen(false);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void TogglePanel()
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugOverlayBehaviour.TogglePanel();
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void SetMiniBarVisible(bool visible)
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugOverlayBehaviour.SetMiniBarVisible(visible);
#endif
        }

        [Conditional("GAMECORE_DEBUG"), Conditional("DEVELOPMENT_BUILD"), Conditional("UNITY_EDITOR")]
        public static void ClearLogs()
        {
#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
            DebugLogBuffer.Instance.Clear();
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticEvents()
        {
            OnBugReportCreated = null;
        }
    }
}
