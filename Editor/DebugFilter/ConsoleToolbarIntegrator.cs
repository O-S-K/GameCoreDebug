#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace GameCore.DebugTools.Editor
{
    /// <summary>
    /// Integrates a live "Filter ▾" button directly into Unity's native Console Window toolbar
    /// (matching Debug Filter 319186 Images 1 & 2), with 100% reflection-safe silent fallback!
    /// Clicking it opens DebugFilterWindow as a quick dropdown popup right under the Console toolbar
    /// (or focuses it if already docked).
    /// </summary>
    [InitializeOnLoad]
    internal static class ConsoleToolbarIntegrator
    {
        private const string ButtonName = "GameCore_DebugFilter_ConsoleBtn";
        private static readonly Type s_ConsoleWindowType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ConsoleWindow");
        private static double s_NextCheckTime;

        static ConsoleToolbarIntegrator()
        {
            EditorApplication.update += PollConsoleWindow;
        }

        private static void PollConsoleWindow()
        {
            if (EditorApplication.timeSinceStartup < s_NextCheckTime) return;
            s_NextCheckTime = EditorApplication.timeSinceStartup + 1.0;

            if (s_ConsoleWindowType == null) return;

            try
            {
                var windows = Resources.FindObjectsOfTypeAll(s_ConsoleWindowType);
                if (windows == null || windows.Length == 0) return;

                for (int i = 0; i < windows.Length; i++)
                {
                    if (windows[i] is EditorWindow cw && cw.rootVisualElement != null)
                        EnsureFilterButton(cw);
                }
            }
            catch
            {
                // Silent fallback if Unity changes ConsoleWindow internals
            }
        }

        private static void EnsureFilterButton(EditorWindow consoleWin)
        {
            var root = consoleWin.rootVisualElement;
            var existing = root.Q<Button>(ButtonName);
            int muted = DebugFilterState.Instance.MutedCount;
            string desiredText = muted > 0 ? $"Filter ({muted}) ▾" : "Filter ▾";

            if (existing != null)
            {
                if (existing.text != desiredText) existing.text = desiredText;
                existing.style.color = muted > 0 ? new Color(0.96f, 0.76f, 0.28f, 1f) : new Color(0.84f, 0.86f, 0.90f, 1f);
                return;
            }

            var btn = new Button(() =>
            {
                var screenPos = GUIUtility.GUIToScreenPoint(new Vector2(consoleWin.position.x + 220f, consoleWin.position.y + 24f));
                DebugFilterWindow.OpenAsPopupOrFocus(new Rect(screenPos.x, screenPos.y, 100f, 20f));
            })
            {
                name = ButtonName,
                text = desiredText,
                tooltip = "Open GameCore Debug Filter (Ctrl+Shift+L) — toggle individual log lines without commenting code!"
            };

            btn.style.position = Position.Absolute;
            btn.style.top = 1f;
            btn.style.right = 198f;
            btn.style.height = 18f;
            btn.style.paddingLeft = 7f;
            btn.style.paddingRight = 7f;
            btn.style.paddingTop = 0f;
            btn.style.paddingBottom = 0f;
            btn.style.marginLeft = 0f;
            btn.style.marginRight = 0f;
            btn.style.fontSize = 11f;
            btn.style.borderTopLeftRadius = 3f;
            btn.style.borderTopRightRadius = 3f;
            btn.style.borderBottomLeftRadius = 3f;
            btn.style.borderBottomRightRadius = 3f;
            btn.style.backgroundColor = new Color(0.24f, 0.26f, 0.30f, 0.96f);
            btn.style.borderLeftWidth = 1f;
            btn.style.borderRightWidth = 1f;
            btn.style.borderTopWidth = 1f;
            btn.style.borderBottomWidth = 1f;
            btn.style.borderLeftColor = new Color(0.36f, 0.39f, 0.45f, 1f);
            btn.style.borderRightColor = new Color(0.36f, 0.39f, 0.45f, 1f);
            btn.style.borderTopColor = new Color(0.36f, 0.39f, 0.45f, 1f);
            btn.style.borderBottomColor = new Color(0.36f, 0.39f, 0.45f, 1f);
            btn.style.color = muted > 0 ? new Color(0.96f, 0.76f, 0.28f, 1f) : new Color(0.84f, 0.86f, 0.90f, 1f);

            root.Add(btn);
        }
    }
}
#endif
