using System;
using UnityEngine;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Marks a static OR instance method (registered via CoreDebug.RegisterObject) to appear
    /// in the in-game Cheats tab AND the CLI Command Bar (with Touch + Tab Autocomplete).
    /// Supports void, async UniTask, and parameters: int, float, bool, string, Enum.
    /// Optional Hotkey triggers even when the debug panel is closed; Confirm=true makes it a 2-click Danger button.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class DebugCommandAttribute : Attribute
    {
        public string Category { get; }
        public string DisplayName { get; }
        public string Description { get; }
        public KeyCode Hotkey { get; set; } = KeyCode.None;
        public bool Confirm { get; set; }

        public DebugCommandAttribute(string category = "General", string displayName = null, string description = null)
        {
            Category = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim();
            DisplayName = displayName;
            Description = description;
        }
    }

    /// <summary>
    /// Marks a static OR instance property/field to automatically generate a live 2-way UI widget:
    /// - bool -> iOS Switch Toggle
    /// - enum -> Dropdown
    /// - float/int with Min < Max -> Slider (with optional Step)
    /// - float/int without range -> InputField (or Stepper)
    /// - string -> String InputField
    /// - ReadOnly = true -> Read-only InfoRow
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field, AllowMultiple = false, Inherited = false)]
    public sealed class DebugOptionAttribute : Attribute
    {
        public string Category { get; }
        public string DisplayName { get; }
        public float Min { get; }
        public float Max { get; }
        public float Step { get; set; }
        public bool ReadOnly { get; set; }
        public bool HasRange => Max > Min;

        public DebugOptionAttribute(string category = "Options", string displayName = null, float min = 0f, float max = 0f)
        {
            Category = string.IsNullOrWhiteSpace(category) ? "Options" : category.Trim();
            DisplayName = displayName;
            Min = min;
            Max = max;
        }
    }
}
