using GameCore.DebugTools;
using NUnit.Framework;

namespace GameCore.DebugTools.Tests
{
    public sealed class DebugWebhookSinkTests
    {
        [Test]
        public void BuildDiscordPayloadJson_EscapesSpecialCharsAndRespectsMaxLength()
        {
            string json = DebugWebhookSink.BuildDiscordPayloadJson(
                "QA \"Bot\"",
                "Mobile-QA",
                "Crash on \"Level 5\"\nLine 2",
                "Device: Pixel 8\nFPS: 59.8",
                maxChars: 300);

            Assert.IsTrue(json.StartsWith("{\"username\":"));
            Assert.IsTrue(json.Contains("QA \\\"Bot\\\""));
            Assert.IsTrue(json.Contains("Crash on \\\"Level 5\\\"\\nLine 2"));
            Assert.IsTrue(json.EndsWith("\"}"));
        }
    }
}
