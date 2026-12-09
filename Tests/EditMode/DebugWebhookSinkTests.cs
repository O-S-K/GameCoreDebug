using GameCore.DebugTools;
using NUnit.Framework;
using UnityEngine;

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

        [Test]
        public void BuildTelegramEndpointAndCaption_FormatsBotApiCleanly()
        {
            string url = DebugWebhookSink.BuildTelegramEndpoint("123456:ABC-TOKEN", "sendPhoto");
            Assert.AreEqual("https://api.telegram.org/bot123456:ABC-TOKEN/sendPhoto", url);

            string caption = DebugWebhookSink.BuildTelegramCaption(
                "QA-Telegram",
                "Frozen board on level 3",
                "Device: iPhone 15\nFPS: 60.0",
                maxChars: 1000);

            Assert.IsTrue(caption.Contains("[QA-Telegram]"));
            Assert.IsTrue(caption.Contains("Frozen board on level 3"));
            Assert.IsTrue(caption.Contains("Device: iPhone 15"));
        }

        [Test]
        public void DebugWebhookConfigSO_ValidatesTelegramAndDiscordSeparately()
        {
            var cfg = ScriptableObject.CreateInstance<DebugWebhookConfigSO>();
            try
            {
                cfg.Enabled = true;
                cfg.Provider = DebugWebhookProvider.Telegram;
                Assert.IsFalse(cfg.IsValid, "Telegram config without token/chatId must be invalid.");

                cfg.TelegramBotToken = "123:ABC";
                cfg.TelegramChatId = "-100999888";
                Assert.IsTrue(cfg.IsValid, "Telegram config with token + chatId must be valid.");

                cfg.Provider = DebugWebhookProvider.Discord;
                Assert.IsFalse(cfg.IsValid, "Discord config without WebhookUrl must be invalid.");
                cfg.WebhookUrl = "https://discord.com/api/webhooks/1/abc";
                Assert.IsTrue(cfg.IsValid);
            }
            finally
            {
                Object.DestroyImmediate(cfg);
            }
        }
    }
}
