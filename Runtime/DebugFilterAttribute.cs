using System;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Marks custom logging wrapper methods (e.g. Logger.Info, MyLog.Success) so the GameCore Debug Filter
    /// Editor window automatically discovers every call site across the project, shows it inside the caller's
    /// Folder -> Script -> Method -> Line tree, and lets you mute/unmute individual call sites with 1 click!
    /// Built-in UnityEngine.Debug.Log* and GameCore Core.Log.* methods are always supported automatically.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
    public sealed class DebugFilterAttribute : Attribute
    {
        public DebugFilterLogKind LogKind { get; }

        public DebugFilterAttribute(DebugFilterLogKind logKind = DebugFilterLogKind.Log)
        {
            LogKind = logKind;
        }
    }

    public enum DebugFilterLogKind : byte
    {
        Log = 0,
        Warning = 1,
        Error = 2,
        Assert = 3
    }
}
