using UnityEngine;

namespace GameCore.DebugTools
{
    public enum DebugWebhookProvider
    {
        Discord = 0,
        Telegram = 1,
        Custom = 2
    }

    /// <summary>
    /// Optional QA Webhook configuration stored in Resources/GameCoreDebugWebhookConfig.asset.
    /// Supports Discord Webhooks, Telegram Bot API (sendPhoto + sendDocument + optional Topic thread),
    /// and generic multipart webhooks. Add to .gitignore when holding private tokens/URLs.
    /// Stripped from Release builds when GAMECORE_DEBUG is OFF.
    /// </summary>
    [CreateAssetMenu(fileName = "GameCoreDebugWebhookConfig", menuName = "GameCore/Debug/QA Webhook Config")]
    public sealed class DebugWebhookConfigSO : ScriptableObject
    {
        public const string DefaultResourceName = "GameCoreDebugWebhookConfig";

        [Header("Provider")]
        public bool Enabled = false;
        public DebugWebhookProvider Provider = DebugWebhookProvider.Telegram;
        public string ChannelLabel = "QA-Mobile";

        [Header("Telegram Bot API (when Provider == Telegram)")]
        [Tooltip("Bot token from @BotFather, e.g. 123456789:AAH...")]
        public string TelegramBotToken = string.Empty;
        [Tooltip("Target Chat ID or Group ID (e.g. -1001234567890)")]
        public string TelegramChatId = string.Empty;
        [Tooltip("Optional Forum/Supergroup Topic ID (0 = default general topic)")]
        public int TelegramMessageThreadId = 0;

        [Header("Discord / Custom Webhook (when Provider == Discord | Custom)")]
        [Tooltip("Discord Webhook URL (https://discord.com/api/webhooks/...) or compatible multipart endpoint.")]
        public string WebhookUrl = string.Empty;
        public string BotUsername = "GameCore QA Bot";

        [Header("Attachments")]
        public bool IncludeScreenshot = true;
        public bool IncludeLogs = true;
        public bool IncludeDeviceInfo = true;
        [Min(500)] public int MaxSummaryChars = 1800;

        public bool IsValid
        {
            get
            {
                if (!Enabled) return false;
                if (Provider == DebugWebhookProvider.Telegram)
                    return !string.IsNullOrWhiteSpace(TelegramBotToken) && !string.IsNullOrWhiteSpace(TelegramChatId);
                return !string.IsNullOrWhiteSpace(WebhookUrl) &&
                       (WebhookUrl.StartsWith("https://") || WebhookUrl.StartsWith("http://"));
            }
        }

        public static DebugWebhookConfigSO LoadFromResources()
            => Resources.Load<DebugWebhookConfigSO>(DefaultResourceName);
    }
}
