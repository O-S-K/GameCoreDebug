using UnityEngine;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Optional QA Webhook configuration stored in Resources/GameCoreDebugWebhookConfig.asset
    /// (add to .gitignore if using a private Discord/Slack webhook URL).
    /// Stripped from Release builds when GAMECORE_DEBUG is OFF.
    /// </summary>
    [CreateAssetMenu(fileName = "GameCoreDebugWebhookConfig", menuName = "GameCore/Debug/QA Webhook Config")]
    public sealed class DebugWebhookConfigSO : ScriptableObject
    {
        public const string DefaultResourceName = "GameCoreDebugWebhookConfig";

        [Header("Target Webhook")]
        public bool Enabled = false;
        [Tooltip("Discord Webhook URL (https://discord.com/api/webhooks/...) or compatible multipart webhook endpoint.")]
        public string WebhookUrl = string.Empty;
        public string ChannelLabel = "QA-Mobile";
        public string BotUsername = "GameCore QA Bot";

        [Header("Attachments")]
        public bool IncludeScreenshot = true;
        public bool IncludeLogs = true;
        public bool IncludeDeviceInfo = true;
        [Min(500)] public int MaxSummaryChars = 1800;

        public bool IsValid => Enabled && !string.IsNullOrWhiteSpace(WebhookUrl) &&
                               (WebhookUrl.StartsWith("https://") || WebhookUrl.StartsWith("http://"));

        public static DebugWebhookConfigSO LoadFromResources()
            => Resources.Load<DebugWebhookConfigSO>(DefaultResourceName);
    }
}
