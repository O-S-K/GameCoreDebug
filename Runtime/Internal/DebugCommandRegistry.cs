#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace GameCore.DebugTools
{
    public enum DebugCommandKind : byte
    {
        Action = 0,
        Toggle = 1,
        Parameterized = 2
    }

    public sealed class DebugCommandEntry
    {
        public string Id => $"{Category}::{Label}";
        public string Category;
        public string Label;
        public string Description;
        public KeyCode Hotkey;
        public bool RequireConfirm;
        public DebugCommandKind Kind;
        public WeakReference TargetOwner;
        public Action SimpleAction;
        public Func<bool> ToggleGetter;
        public Action<bool> ToggleSetter;
        public MethodInfo ReflectedMethod;
        public ParameterInfo[] Parameters;
        public string[] InputBuffers;

        public bool IsAlive()
        {
            if (TargetOwner == null) return true;
            object target = TargetOwner.Target;
            if (target == null) return false;
            if (target is UnityEngine.Object uo && uo == null) return false;
            return true;
        }
    }

    public sealed class DebugOptionEntry
    {
        public string Id => $"OPT::{Category}::{Label}";
        public string Category;
        public string Label;
        public Type ValueType;
        public float Min;
        public float Max;
        public float Step;
        public bool HasRange;
        public bool ReadOnly;
        public WeakReference TargetOwner;
        public Func<object> Getter;
        public Action<object> Setter;

        public bool IsAlive()
        {
            if (TargetOwner == null) return true;
            object target = TargetOwner.Target;
            if (target == null) return false;
            if (target is UnityEngine.Object uo && uo == null) return false;
            return true;
        }
    }

    public sealed class DebugCliCommandEntry
    {
        public string Name;
        public string Usage;
        public Action<string> Handler;
    }

    public sealed class DebugWatchEntry
    {
        public string Id => $"WATCH::{Label}";
        public string Label;
        public Func<string> Provider;
    }

    public sealed class DebugCustomSectionEntry
    {
        public string Title;
        public Action<DebugUIBuilder> BuildCallback;
        public Action RefreshCallback;
    }

    /// <summary>
    /// PRO Command, Option, Live Instance Binding, Persistent Pin, Macro & CLI History Registry.
    /// </summary>
    public static class DebugCommandRegistry
    {
        private const string PrefPins = "GameCore.Debug.PinnedIds";
        private const string PrefMacros = "GameCore.Debug.CliMacros";

        private static readonly List<DebugCommandEntry> s_Commands = new(32);
        private static readonly List<DebugOptionEntry> s_Options = new(16);
        private static readonly Dictionary<string, DebugCliCommandEntry> s_CliCommands = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> s_Macros = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<DebugWatchEntry> s_Watches = new(16);
        private static readonly List<DebugCustomSectionEntry> s_Sections = new(8);
        private static readonly HashSet<string> s_PinnedIds = new(StringComparer.Ordinal);
        private static readonly List<string> s_CliHistory = new(40);
        private static int s_CliHistoryCursor = -1;
        private static bool s_AttributeScanDone;
        private static bool s_PrefsLoaded;

        public static event Action OnRegistryChanged;
        public static event Action OnPinnedChanged;

        public static IReadOnlyList<DebugCommandEntry> Commands
        {
            get { EnsureInitialized(); PruneDeadInstances(); return s_Commands; }
        }

        public static IReadOnlyList<DebugOptionEntry> Options
        {
            get { EnsureInitialized(); PruneDeadInstances(); return s_Options; }
        }

        public static IReadOnlyList<DebugWatchEntry> Watches => s_Watches;
        public static IReadOnlyList<DebugCustomSectionEntry> CustomSections => s_Sections;

        private sealed class InstanceRegistrationHandle : IDisposable
        {
            private object _target;
            public InstanceRegistrationHandle(object target) => _target = target;
            public void Dispose()
            {
                if (_target != null)
                {
                    UnregisterObject(_target);
                    _target = null;
                }
            }
        }

        // ===========================
        // LIVE INSTANCE BINDING (WeakReference safe — zero memory leaks!)
        // ===========================
        public static IDisposable RegisterObject(object instance, string groupName = null)
        {
            if (instance == null) return null;
            EnsureInitialized();
            UnregisterObject(instance);

            var type = instance.GetType();
            string defaultCat = !string.IsNullOrWhiteSpace(groupName) ? groupName.Trim() : type.Name;
            var weakRef = new WeakReference(instance);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            try
            {
                var methods = type.GetMethods(flags);
                for (int i = 0; i < methods.Length; i++)
                {
                    var attr = methods[i].GetCustomAttribute<DebugCommandAttribute>(true);
                    if (attr != null)
                        RegisterReflectedMethod(methods[i], attr, weakRef, string.IsNullOrWhiteSpace(groupName) ? attr.Category : defaultCat);
                }
            }
            catch { }

            try
            {
                var props = type.GetProperties(flags);
                for (int i = 0; i < props.Length; i++)
                {
                    var attr = props[i].GetCustomAttribute<DebugOptionAttribute>(true);
                    if (attr != null && props[i].CanRead && (props[i].CanWrite || attr.ReadOnly))
                        RegisterReflectedProperty(props[i], attr, weakRef, string.IsNullOrWhiteSpace(groupName) ? attr.Category : defaultCat);
                }
            }
            catch { }

            try
            {
                var fields = type.GetFields(flags);
                for (int i = 0; i < fields.Length; i++)
                {
                    var attr = fields[i].GetCustomAttribute<DebugOptionAttribute>(true);
                    if (attr != null && !fields[i].IsLiteral)
                        RegisterReflectedField(fields[i], attr, weakRef, string.IsNullOrWhiteSpace(groupName) ? attr.Category : defaultCat);
                }
            }
            catch { }

            OnRegistryChanged?.Invoke();
            return new InstanceRegistrationHandle(instance);
        }

        public static void UnregisterObject(object instance)
        {
            if (instance == null) return;
            int removed = 0;
            removed += s_Commands.RemoveAll(c => c.TargetOwner != null && ReferenceEquals(c.TargetOwner.Target, instance));
            removed += s_Options.RemoveAll(o => o.TargetOwner != null && ReferenceEquals(o.TargetOwner.Target, instance));
            if (removed > 0) OnRegistryChanged?.Invoke();
        }

        private static void PruneDeadInstances()
        {
            s_Commands.RemoveAll(c => !c.IsAlive());
            s_Options.RemoveAll(o => !o.IsAlive());
        }

        // ===========================
        // PERSISTENT PINS
        // ===========================
        public static bool IsPinned(string id)
        {
            EnsurePrefsLoaded();
            return !string.IsNullOrEmpty(id) && s_PinnedIds.Contains(id);
        }

        public static int PinnedCount
        {
            get { EnsurePrefsLoaded(); return s_PinnedIds.Count; }
        }

        public static void SetPinned(string id, bool pinned)
        {
            EnsurePrefsLoaded();
            if (string.IsNullOrEmpty(id)) return;
            bool changed = pinned ? s_PinnedIds.Add(id) : s_PinnedIds.Remove(id);
            if (changed)
            {
                SavePins();
                OnPinnedChanged?.Invoke();
            }
        }

        public static bool TogglePin(string id)
        {
            EnsurePrefsLoaded();
            if (string.IsNullOrEmpty(id)) return false;
            bool now = s_PinnedIds.Contains(id) ? !s_PinnedIds.Remove(id) : s_PinnedIds.Add(id);
            SavePins();
            OnPinnedChanged?.Invoke();
            return now;
        }

        public static void ClearAllPins()
        {
            EnsurePrefsLoaded();
            if (s_PinnedIds.Count == 0) return;
            s_PinnedIds.Clear();
            SavePins();
            OnPinnedChanged?.Invoke();
        }

        private static void EnsurePrefsLoaded()
        {
            if (s_PrefsLoaded) return;
            s_PrefsLoaded = true;
            try
            {
                string pinCsv = PlayerPrefs.GetString(PrefPins, string.Empty);
                if (!string.IsNullOrEmpty(pinCsv))
                {
                    foreach (var p in pinCsv.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        s_PinnedIds.Add(p);
                }

                string macroData = PlayerPrefs.GetString(PrefMacros, string.Empty);
                if (!string.IsNullOrEmpty(macroData))
                {
                    foreach (var line in macroData.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0)
                            s_Macros[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch { /* safe in non-main-thread EditMode calls */ }
        }

        private static void SavePins()
        {
            try
            {
                PlayerPrefs.SetString(PrefPins, string.Join("\n", s_PinnedIds));
            }
            catch { }
        }

        private static void SaveMacros()
        {
            try
            {
                var lines = new List<string>(s_Macros.Count);
                foreach (var kv in s_Macros) lines.Add($"{kv.Key}={kv.Value}");
                PlayerPrefs.SetString(PrefMacros, string.Join("\n", lines));
            }
            catch { }
        }

        // ===========================
        // HOTKEYS & FUZZY SEARCH
        // ===========================
        public static bool PollHotkeys(out string triggeredLabel)
        {
            triggeredLabel = null;
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!s_AttributeScanDone || s_Commands.Count == 0) return false;
            for (int i = 0; i < s_Commands.Count; i++)
            {
                var cmd = s_Commands[i];
                if (cmd.Hotkey == KeyCode.None) continue;
                if (cmd.Kind == DebugCommandKind.Action && cmd.IsAlive() && Input.GetKeyDown(cmd.Hotkey))
                {
                    try
                    {
                        cmd.SimpleAction?.Invoke();
                        triggeredLabel = cmd.Label;
                        return true;
                    }
                    catch (Exception ex) { Debug.LogException(ex); }
                }
            }
#endif
            return false;
        }

        public static bool FuzzyMatch(string text, string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            if (string.IsNullOrEmpty(text)) return false;

            string q = query.Trim();
            if (text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;

            int qi = 0;
            for (int ti = 0; ti < text.Length && qi < q.Length; ti++)
            {
                if (char.ToLowerInvariant(text[ti]) == char.ToLowerInvariant(q[qi]))
                    qi++;
            }
            return qi == q.Length;
        }

        // ===========================
        // REGISTRATION APIs
        // ===========================
        public static void RegisterAction(string category, string label, Action action, string description = null, KeyCode hotkey = KeyCode.None, bool requireConfirm = false)
        {
            if (string.IsNullOrWhiteSpace(label) || action == null) return;
            string cat = string.IsNullOrWhiteSpace(category) ? "Game" : category.Trim();
            string lbl = label.Trim();

            RemoveExisting(cat, lbl);
            s_Commands.Add(new DebugCommandEntry
            {
                Category = cat,
                Label = lbl,
                Description = description,
                Hotkey = hotkey,
                RequireConfirm = requireConfirm,
                Kind = DebugCommandKind.Action,
                SimpleAction = action
            });
            OnRegistryChanged?.Invoke();
        }

        public static void RegisterToggle(string category, string label, Func<bool> getter, Action<bool> setter, string description = null)
        {
            if (string.IsNullOrWhiteSpace(label) || getter == null || setter == null) return;
            string cat = string.IsNullOrWhiteSpace(category) ? "Game" : category.Trim();
            string lbl = label.Trim();

            RemoveExisting(cat, lbl);
            s_Commands.Add(new DebugCommandEntry
            {
                Category = cat,
                Label = lbl,
                Description = description,
                Kind = DebugCommandKind.Toggle,
                ToggleGetter = getter,
                ToggleSetter = setter
            });
            OnRegistryChanged?.Invoke();
        }

        public static void RegisterCliCommand(string commandName, string usage, Action<string> handler)
        {
            if (string.IsNullOrWhiteSpace(commandName) || handler == null) return;
            string key = commandName.Trim().ToLowerInvariant();
            s_CliCommands[key] = new DebugCliCommandEntry
            {
                Name = key,
                Usage = string.IsNullOrWhiteSpace(usage) ? key : usage.Trim(),
                Handler = handler
            };
        }

        public static void UnregisterCliCommand(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName)) return;
            s_CliCommands.Remove(commandName.Trim().ToLowerInvariant());
        }

        public static string[] GetAllCliUsages()
        {
            EnsureInitialized();
            var list = new List<string>(s_CliCommands.Count + s_Macros.Count + 4);
            foreach (var kv in s_CliCommands) list.Add(kv.Value.Usage);
            foreach (var kv in s_Macros) list.Add($"{kv.Key}  (macro: {kv.Value})");
            if (!s_CliCommands.ContainsKey("macro")) list.Add("macro <name> = <cmd1; cmd2>");
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list.ToArray();
        }

        /// <summary>
        /// Executes a CLI input line supporting semicolon chaining (cmd1; cmd2),
        /// persistent macros (macro boss = timescale 2; gc), and 'help'.
        /// </summary>
        public static bool ExecuteCliCommand(string rawCommand, out string feedback)
        {
            EnsureInitialized();
            string trimmed = rawCommand != null ? rawCommand.Trim() : string.Empty;
            if (trimmed.Length == 0) { feedback = string.Empty; return false; }

            AddCliHistory(trimmed);

            // Handle 'macro name = cmd1; cmd2' BEFORE splitting by ';'
            if (trimmed.StartsWith("macro ", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "macro", StringComparison.OrdinalIgnoreCase))
            {
                return HandleMacroCommand(trimmed, out feedback);
            }

            // Support semicolon chaining: "timescale 2; gold 1000; reload"
            string[] parts = trimmed.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            bool allOk = true;
            string lastMsg = string.Empty;
            for (int i = 0; i < parts.Length; i++)
            {
                if (!ExecuteSingleCli(parts[i].Trim(), depth: 0, out string msg))
                    allOk = false;
                if (!string.IsNullOrEmpty(msg)) lastMsg = msg;
            }
            feedback = parts.Length > 1 ? $"Ran {parts.Length} commands ({lastMsg})" : lastMsg;
            return allOk;
        }

        private static bool HandleMacroCommand(string trimmed, out string feedback)
        {
            string rest = trimmed.Length > 5 ? trimmed.Substring(5).Trim() : string.Empty;
            if (string.IsNullOrEmpty(rest))
            {
                if (s_Macros.Count == 0)
                {
                    feedback = "No macros saved. Usage: macro <name> = <cmd1; cmd2>";
                }
                else
                {
                    var items = new List<string>();
                    foreach (var kv in s_Macros) items.Add($"{kv.Key} = {kv.Value}");
                    feedback = "Macros: " + string.Join(" | ", items);
                    Debug.Log("[GameCore.Debug] " + feedback);
                }
                return true;
            }

            int eq = rest.IndexOf('=');
            if (eq <= 0)
            {
                feedback = "Usage: macro <name> = <cmd1; cmd2>";
                return false;
            }

            string name = rest.Substring(0, eq).Trim().ToLowerInvariant();
            string body = rest.Substring(eq + 1).Trim();
            if (string.IsNullOrEmpty(body))
            {
                s_Macros.Remove(name);
                SaveMacros();
                feedback = $"Deleted macro '{name}'.";
                return true;
            }

            s_Macros[name] = body;
            SaveMacros();
            feedback = $"Saved macro '{name}' = '{body}'";
            Debug.Log("[GameCore.Debug] " + feedback);
            return true;
        }

        private static bool ExecuteSingleCli(string single, int depth, out string feedback)
        {
            if (string.IsNullOrWhiteSpace(single) || depth > 4)
            {
                feedback = string.Empty;
                return false;
            }

            int space = single.IndexOf(' ');
            string name = (space < 0 ? single : single.Substring(0, space)).ToLowerInvariant();
            string args = space < 0 ? string.Empty : single.Substring(space + 1).Trim();

            if (name == "help")
            {
                string all = string.Join("  |  ", GetAllCliUsages());
                Debug.Log($"[GameCore.Debug] Commands: {all}");
                feedback = $"Commands: {all}";
                return true;
            }

            if (name == "echo")
            {
                Debug.Log($"[Console] {args}");
                feedback = args;
                return true;
            }

            // Expand saved macro
            if (s_Macros.TryGetValue(name, out string macroBody))
            {
                string[] steps = macroBody.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                bool ok = true;
                for (int i = 0; i < steps.Length; i++)
                    if (!ExecuteSingleCli(steps[i].Trim(), depth + 1, out _)) ok = false;
                feedback = $"Ran macro '{name}'";
                return ok;
            }

            if (!s_CliCommands.TryGetValue(name, out var entry) || entry.Handler == null)
            {
                feedback = $"Unknown command '{name}'. Type 'help' to list all commands.";
                Debug.LogWarning($"[GameCore.Debug] {feedback}");
                return false;
            }

            try
            {
                entry.Handler(args);
                feedback = $"Executed '{single}'";
                return true;
            }
            catch (Exception ex)
            {
                feedback = $"Error in '{name}': {ex.Message}";
                Debug.LogException(ex);
                return false;
            }
        }

        public static void AddCliHistory(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return;
            if (s_CliHistory.Count == 0 || !string.Equals(s_CliHistory[s_CliHistory.Count - 1], command, StringComparison.Ordinal))
            {
                if (s_CliHistory.Count >= 40) s_CliHistory.RemoveAt(0);
                s_CliHistory.Add(command);
            }
            s_CliHistoryCursor = s_CliHistory.Count;
        }

        public static string NavigateHistoryUp()
        {
            if (s_CliHistory.Count == 0) return null;
            s_CliHistoryCursor = Mathf.Clamp(s_CliHistoryCursor - 1, 0, s_CliHistory.Count - 1);
            return s_CliHistory[s_CliHistoryCursor];
        }

        public static string NavigateHistoryDown()
        {
            if (s_CliHistory.Count == 0) return null;
            s_CliHistoryCursor = Mathf.Min(s_CliHistoryCursor + 1, s_CliHistory.Count);
            return s_CliHistoryCursor >= s_CliHistory.Count ? string.Empty : s_CliHistory[s_CliHistoryCursor];
        }

        public static void RegisterWatch(string label, Func<string> provider)
        {
            if (string.IsNullOrWhiteSpace(label) || provider == null) return;
            string lbl = label.Trim();
            s_Watches.RemoveAll(w => string.Equals(w.Label, lbl, StringComparison.Ordinal));
            s_Watches.Add(new DebugWatchEntry { Label = lbl, Provider = provider });
            OnRegistryChanged?.Invoke();
        }

        public static void RegisterSection(string title, Action<DebugUIBuilder> buildCallback, Action refreshCallback = null)
        {
            if (string.IsNullOrWhiteSpace(title) || buildCallback == null) return;
            string t = title.Trim();
            s_Sections.RemoveAll(s => string.Equals(s.Title, t, StringComparison.Ordinal));
            s_Sections.Add(new DebugCustomSectionEntry { Title = t, BuildCallback = buildCallback, RefreshCallback = refreshCallback });
            OnRegistryChanged?.Invoke();
        }

        public static void UnregisterSection(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            if (s_Sections.RemoveAll(s => string.Equals(s.Title, title.Trim(), StringComparison.Ordinal)) > 0)
                OnRegistryChanged?.Invoke();
        }

        public static void Unregister(string category, string label)
        {
            if (RemoveExisting(string.IsNullOrWhiteSpace(category) ? "Game" : category.Trim(), label?.Trim()))
                OnRegistryChanged?.Invoke();
        }

        public static void UnregisterWatch(string label)
        {
            if (string.IsNullOrWhiteSpace(label)) return;
            if (s_Watches.RemoveAll(w => string.Equals(w.Label, label.Trim(), StringComparison.Ordinal)) > 0)
                OnRegistryChanged?.Invoke();
        }

        private static void EnsureInitialized()
        {
            EnsurePrefsLoaded();
            EnsureAttributeCommandsDiscovered();
        }

        public static void EnsureAttributeCommandsDiscovered()
        {
            if (s_AttributeScanDone) return;
            s_AttributeScanDone = true;

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int a = 0; a < assemblies.Length; a++)
            {
                var asm = assemblies[a];
                if (ShouldSkipAssembly(asm.GetName().Name)) continue;

                Type[] types;
                try { types = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types; }
                catch { continue; }

                if (types == null) continue;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;

                for (int t = 0; t < types.Length; t++)
                {
                    var type = types[t];
                    if (type == null) continue;

                    try
                    {
                        var methods = type.GetMethods(flags);
                        for (int m = 0; m < methods.Length; m++)
                        {
                            var attr = methods[m].GetCustomAttribute<DebugCommandAttribute>(false);
                            if (attr != null) RegisterReflectedMethod(methods[m], attr, null, attr.Category);
                        }
                    }
                    catch { }

                    try
                    {
                        var props = type.GetProperties(flags);
                        for (int p = 0; p < props.Length; p++)
                        {
                            var attr = props[p].GetCustomAttribute<DebugOptionAttribute>(false);
                            if (attr != null && props[p].CanRead && (props[p].CanWrite || attr.ReadOnly))
                                RegisterReflectedProperty(props[p], attr, null, attr.Category);
                        }
                    }
                    catch { }

                    try
                    {
                        var fields = type.GetFields(flags);
                        for (int f = 0; f < fields.Length; f++)
                        {
                            var attr = fields[f].GetCustomAttribute<DebugOptionAttribute>(false);
                            if (attr != null && !fields[f].IsLiteral)
                                RegisterReflectedField(fields[f], attr, null, attr.Category);
                        }
                    }
                    catch { }
                }
            }
        }

        private static bool IsSupportedOptionType(Type t)
            => t == typeof(bool) || t == typeof(int) || t == typeof(float) || t == typeof(string) || t.IsEnum;

        private static void RegisterReflectedProperty(PropertyInfo prop, DebugOptionAttribute attr, WeakReference owner, string category)
        {
            if (!IsSupportedOptionType(prop.PropertyType)) return;
            string label = string.IsNullOrWhiteSpace(attr.DisplayName) ? prop.Name : attr.DisplayName.Trim();
            s_Options.RemoveAll(o => o.Category == category && o.Label == label);
            s_Options.Add(new DebugOptionEntry
            {
                Category = category,
                Label = label,
                ValueType = prop.PropertyType,
                Min = attr.Min,
                Max = attr.Max,
                Step = attr.Step,
                HasRange = attr.HasRange,
                ReadOnly = attr.ReadOnly || !prop.CanWrite,
                TargetOwner = owner,
                Getter = () => prop.GetValue(owner?.Target),
                Setter = prop.CanWrite ? (Action<object>)(v => prop.SetValue(owner?.Target, v)) : null
            });
        }

        private static void RegisterReflectedField(FieldInfo field, DebugOptionAttribute attr, WeakReference owner, string category)
        {
            if (!IsSupportedOptionType(field.FieldType)) return;
            string label = string.IsNullOrWhiteSpace(attr.DisplayName) ? field.Name : attr.DisplayName.Trim();
            bool readOnly = attr.ReadOnly || field.IsInitOnly;
            s_Options.RemoveAll(o => o.Category == category && o.Label == label);
            s_Options.Add(new DebugOptionEntry
            {
                Category = category,
                Label = label,
                ValueType = field.FieldType,
                Min = attr.Min,
                Max = attr.Max,
                Step = attr.Step,
                HasRange = attr.HasRange,
                ReadOnly = readOnly,
                TargetOwner = owner,
                Getter = () => field.GetValue(owner?.Target),
                Setter = !readOnly ? (Action<object>)(v => field.SetValue(owner?.Target, v)) : null
            });
        }

        public static bool TryInvokeParameterized(DebugCommandEntry entry, string[] rawArgs, out string error)
        {
            error = null;
            if (entry == null || entry.ReflectedMethod == null || !entry.IsAlive())
            {
                error = "Command target is no longer alive.";
                return false;
            }

            var parms = entry.Parameters;
            var parsed = new object[parms.Length];
            for (int i = 0; i < parms.Length; i++)
            {
                string raw = (rawArgs != null && i < rawArgs.Length) ? rawArgs[i] : string.Empty;
                Type pType = parms[i].ParameterType;

                if (pType == typeof(string)) parsed[i] = raw ?? string.Empty;
                else if (pType == typeof(int))
                {
                    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                    { error = $"Parameter '{parms[i].Name}' must be an integer."; return false; }
                    parsed[i] = v;
                }
                else if (pType == typeof(float))
                {
                    if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    { error = $"Parameter '{parms[i].Name}' must be a float."; return false; }
                    parsed[i] = v;
                }
                else if (pType == typeof(bool))
                {
                    if (raw == "1") parsed[i] = true;
                    else if (raw == "0") parsed[i] = false;
                    else if (bool.TryParse(raw, out bool b)) parsed[i] = b;
                    else { error = $"Parameter '{parms[i].Name}' must be true/false/1/0."; return false; }
                }
                else if (pType.IsEnum)
                {
                    try { parsed[i] = Enum.Parse(pType, raw, ignoreCase: true); }
                    catch { error = $"Invalid enum '{raw}' for '{parms[i].Name}'."; return false; }
                }
                else { error = $"Unsupported parameter type '{pType.Name}'."; return false; }
            }

            try
            {
                object ret = entry.ReflectedMethod.Invoke(entry.TargetOwner?.Target, parsed);
                if (ret is UniTask ut) ut.Forget();
                return true;
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                error = inner.Message;
                Debug.LogException(inner);
                return false;
            }
        }

        public static void ClearAllForTest()
        {
            s_Commands.Clear();
            s_Options.Clear();
            s_CliCommands.Clear();
            s_Macros.Clear();
            s_Watches.Clear();
            s_Sections.Clear();
            s_PinnedIds.Clear();
            s_CliHistory.Clear();
            s_CliHistoryCursor = -1;
            s_AttributeScanDone = false;
            s_PrefsLoaded = true; // Avoid polluting tests with PlayerPrefs
        }

        private static void RegisterReflectedMethod(MethodInfo method, DebugCommandAttribute attr, WeakReference owner, string category)
        {
            var parms = method.GetParameters();
            for (int i = 0; i < parms.Length; i++)
            {
                Type pt = parms[i].ParameterType;
                if (pt != typeof(int) && pt != typeof(float) && pt != typeof(bool) && pt != typeof(string) && !pt.IsEnum)
                    return;
            }

            string label = string.IsNullOrWhiteSpace(attr.DisplayName) ? method.Name : attr.DisplayName.Trim();
            RemoveExisting(category, label);

            if (parms.Length == 0)
            {
                var entry = new DebugCommandEntry
                {
                    Category = category,
                    Label = label,
                    Description = attr.Description,
                    Hotkey = attr.Hotkey,
                    RequireConfirm = attr.Confirm,
                    Kind = DebugCommandKind.Action,
                    TargetOwner = owner,
                    SimpleAction = () =>
                    {
                        object target = owner?.Target;
                        if (owner != null && (target == null || (target is UnityEngine.Object uo && uo == null))) return;
                        object ret = method.Invoke(target, null);
                        if (ret is UniTask ut) ut.Forget();
                    }
                };
                s_Commands.Add(entry);
                RegisterCliCommand(method.Name, method.Name.ToLowerInvariant(), _ => entry.SimpleAction());
            }
            else
            {
                var buffers = new string[parms.Length];
                var usageParts = new string[parms.Length + 1];
                usageParts[0] = method.Name.ToLowerInvariant();
                for (int i = 0; i < parms.Length; i++)
                {
                    if (parms[i].HasDefaultValue && parms[i].DefaultValue != null)
                        buffers[i] = Convert.ToString(parms[i].DefaultValue, CultureInfo.InvariantCulture);
                    else if (parms[i].ParameterType == typeof(int)) buffers[i] = "0";
                    else if (parms[i].ParameterType == typeof(float)) buffers[i] = "1";
                    else if (parms[i].ParameterType == typeof(bool)) buffers[i] = "true";
                    else if (parms[i].ParameterType.IsEnum) buffers[i] = Enum.GetNames(parms[i].ParameterType)[0];
                    else buffers[i] = string.Empty;
                    usageParts[i + 1] = $"<{parms[i].Name}>";
                }

                var entry = new DebugCommandEntry
                {
                    Category = category,
                    Label = label,
                    Description = attr.Description,
                    Hotkey = attr.Hotkey,
                    RequireConfirm = attr.Confirm,
                    Kind = DebugCommandKind.Parameterized,
                    TargetOwner = owner,
                    ReflectedMethod = method,
                    Parameters = parms,
                    InputBuffers = buffers
                };
                s_Commands.Add(entry);

                RegisterCliCommand(method.Name, string.Join(" ", usageParts), rawArgs =>
                {
                    string[] split = string.IsNullOrWhiteSpace(rawArgs)
                        ? Array.Empty<string>()
                        : rawArgs.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (!TryInvokeParameterized(entry, split, out string err))
                        Debug.LogWarning($"[GameCore.Debug] {err} Usage: {string.Join(" ", usageParts)}");
                });
            }
        }

        private static bool RemoveExisting(string category, string label)
        {
            return s_Commands.RemoveAll(c =>
                string.Equals(c.Category, category, StringComparison.Ordinal) &&
                string.Equals(c.Label, label, StringComparison.Ordinal)) > 0;
        }

        private static bool ShouldSkipAssembly(string asmName)
        {
            if (string.IsNullOrEmpty(asmName)) return true;
            if (Application.isPlaying && asmName.IndexOf(".Tests", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return asmName.StartsWith("System", StringComparison.Ordinal) ||
                   asmName.StartsWith("Unity", StringComparison.Ordinal) ||
                   asmName.StartsWith("mscorlib", StringComparison.Ordinal) ||
                   asmName.StartsWith("Mono.", StringComparison.Ordinal) ||
                   asmName.StartsWith("netstandard", StringComparison.Ordinal) ||
                   asmName.StartsWith("Newtonsoft", StringComparison.Ordinal) ||
                   asmName.StartsWith("Obfuz", StringComparison.Ordinal) ||
                   asmName.StartsWith("UniTask", StringComparison.Ordinal) ||
                   asmName.StartsWith("nunit", StringComparison.OrdinalIgnoreCase) ||
                   asmName.Contains(".Editor");
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            s_Commands.Clear();
            s_Options.Clear();
            s_CliCommands.Clear();
            s_Macros.Clear();
            s_Watches.Clear();
            s_Sections.Clear();
            s_PinnedIds.Clear();
            s_CliHistory.Clear();
            s_CliHistoryCursor = -1;
            s_AttributeScanDone = false;
            s_PrefsLoaded = false;
            OnRegistryChanged = null;
            OnPinnedChanged = null;
        }
    }
}
#endif
