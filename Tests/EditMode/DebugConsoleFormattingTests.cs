using GameCore.DebugTools;
using NUnit.Framework;
using UnityEngine;

namespace GameCore.DebugTools.Tests
{
    public sealed class DebugConsoleFormattingTests
    {
        [Test]
        public void TruncateRichTextSafe_NeverBreaksOpenColorOrBoldTags()
        {
            string rich = "<b><color=#89DDFF>[Boot]</color></b> BootReport: OK (123.4 ms, 4 steps) extra long message here";
            string cut = DebugLogBuffer.TruncateRichTextSafe(rich, 18);

            Assert.IsTrue(cut.Contains("<color=#89DDFF>[Boot]</color>"), $"Color tag broken: {cut}");
            Assert.IsTrue(cut.EndsWith("..."), $"Expected ellipsis: {cut}");

            // Cut right INSIDE colored text -> must auto-close </color> and </b>!
            string cutInside = DebugLogBuffer.TruncateRichTextSafe("<b><color=#FF0000>HelloWorld</color></b>", 5);
            Assert.AreEqual("<b><color=#FF0000>Hello...</color></b>", cutInside);
        }

        [Test]
        public void ExtractFirstLineAndCaller_MatchesUnityEditorConsoleBehavior()
        {
            var buf = new DebugLogBuffer(32);
            buf.Add(
                "<b><color=#89DDFF>[Boot]</color></b> BootReport: OK\n  - LoadSave: 12ms\n  - LoadArt: 3ms",
                "UnityEngine.Debug:Log (object)\nGameCore.Kernel.UnityConsoleLogSink:Write (LogLevel,string,string)\nGameCore.Demo.MatchPuzzle.PuzzleDemoBootstrapper:OnBootCompletedAsync () (at Assets/Samples/Demo_MatchPuzzle/Bootstrap/PuzzleDemoBootstrapper.cs:171)\n",
                LogType.Log);

            var list = new System.Collections.Generic.List<DebugLogEntry>();
            buf.CopyFilteredTo(list, true, true, true, "", collapse: false);

            Assert.AreEqual(1, list.Count);
            Assert.AreEqual("<b><color=#89DDFF>[Boot]</color></b> BootReport: OK", list[0].FirstLine);
            Assert.IsTrue(list[0].CallerLine.Contains("PuzzleDemoBootstrapper:OnBootCompletedAsync"),
                $"Expected real caller frame, got: {list[0].CallerLine}");
        }
    }
}
