#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace GameCore.DebugTools
{
    public readonly struct WebhookSendResult
    {
        public readonly bool Success;
        public readonly long StatusCode;
        public readonly string ErrorMessage;

        public WebhookSendResult(bool success, long statusCode, string errorMessage = null)
        {
            Success = success;
            StatusCode = statusCode;
            ErrorMessage = errorMessage;
        }
    }

    /// <summary>
    /// Sends captured DebugBugReporter bundles (summary + screenshot.png + logs.txt)
    /// to Telegram Bot API, Discord Webhook, or a generic multipart/form-data endpoint.
    /// </summary>
    public static class DebugWebhookSink
    {
        public static string BuildTelegramEndpoint(string botToken, string method)
        {
            string cleanToken = (botToken ?? string.Empty).Trim();
            string cleanMethod = (method ?? "sendMessage").Trim().TrimStart('/');
            return $"https://api.telegram.org/bot{cleanToken}/{cleanMethod}";
        }

        public static string BuildTelegramCaption(
            string channelLabel,
            string note,
            string deviceInfo,
            int maxChars = 1000)
        {
            var sb = new StringBuilder(512);
            sb.Append('[');
            sb.Append(string.IsNullOrWhiteSpace(channelLabel) ? "QA" : channelLabel);
            sb.Append("] ");
            sb.Append(Application.productName);
            sb.Append(" v");
            sb.AppendLine(Application.version);

            if (!string.IsNullOrWhiteSpace(note))
            {
                sb.Append("Note: ");
                sb.AppendLine(note);
            }

            if (!string.IsNullOrWhiteSpace(deviceInfo))
            {
                sb.AppendLine("---");
                sb.Append(deviceInfo.Trim());
            }

            string text = sb.ToString();
            int limit = Mathf.Clamp(maxChars, 120, 4000);
            if (text.Length > limit)
                text = text.Substring(0, limit - 4) + "\n...";
            return text;
        }

        public static string BuildDiscordPayloadJson(
            string botUsername,
            string channelLabel,
            string note,
            string deviceInfo,
            int maxChars = 1800)
        {
            var sb = new StringBuilder(512);
            sb.Append("**[");
            sb.Append(string.IsNullOrWhiteSpace(channelLabel) ? "QA" : channelLabel);
            sb.Append("] ");
            sb.Append(Application.productName);
            sb.Append(" v");
            sb.Append(Application.version);
            sb.AppendLine("**");

            if (!string.IsNullOrWhiteSpace(note))
            {
                sb.Append("Note: ");
                sb.AppendLine(note);
            }

            if (!string.IsNullOrWhiteSpace(deviceInfo))
            {
                sb.AppendLine("```");
                sb.Append(deviceInfo.Trim());
                sb.AppendLine();
                sb.Append("```");
            }

            string content = sb.ToString();
            int limit = Mathf.Clamp(maxChars, 200, 1950);
            if (content.Length > limit)
                content = content.Substring(0, limit - 4) + "\n...";

            string user = string.IsNullOrWhiteSpace(botUsername) ? "GameCore QA Bot" : botUsername;
            return "{\"username\":\"" + EscapeJson(user) + "\",\"content\":\"" + EscapeJson(content) + "\"}";
        }

        public static async UniTask<WebhookSendResult> SendReportDirectoryAsync(
            string reportDir,
            DebugWebhookConfigSO config = null,
            string note = null)
        {
            config ??= DebugWebhookConfigSO.LoadFromResources();
            if (config == null || !config.IsValid)
                return new WebhookSendResult(false, 0, "QA Webhook is not configured or disabled (create Resources/GameCoreDebugWebhookConfig).");

            if (string.IsNullOrEmpty(reportDir) || !Directory.Exists(reportDir))
                return new WebhookSendResult(false, 0, "Report directory does not exist.");

            string deviceInfo = string.Empty;
            string deviceInfoPath = Path.Combine(reportDir, "device_info.txt");
            if (config.IncludeDeviceInfo && File.Exists(deviceInfoPath))
            {
                try { deviceInfo = File.ReadAllText(deviceInfoPath, Encoding.UTF8); }
                catch { }
            }

            if (config.Provider == DebugWebhookProvider.Telegram)
                return await SendToTelegramAsync(reportDir, config, note, deviceInfo);

            return await SendToDiscordOrCustomAsync(reportDir, config, note, deviceInfo);
        }

        private static async UniTask<WebhookSendResult> SendToTelegramAsync(
            string reportDir,
            DebugWebhookConfigSO config,
            string note,
            string deviceInfo)
        {
            string screenshotPath = Path.Combine(reportDir, "screenshot.png");
            bool hasScreenshot = config.IncludeScreenshot && File.Exists(screenshotPath);
            WebhookSendResult primaryResult;

            if (hasScreenshot)
            {
                // Telegram photo caption max is 1024 chars
                string caption = BuildTelegramCaption(config.ChannelLabel, note, deviceInfo, maxChars: 1000);
                var sections = new List<IMultipartFormSection>(4)
                {
                    new MultipartFormDataSection("chat_id", config.TelegramChatId.Trim()),
                    new MultipartFormDataSection("caption", caption, Encoding.UTF8, "text/plain")
                };
                if (config.TelegramMessageThreadId > 0)
                    sections.Add(new MultipartFormDataSection("message_thread_id", config.TelegramMessageThreadId.ToString()));

                byte[] png = File.ReadAllBytes(screenshotPath);
                sections.Add(new MultipartFormFileSection("photo", png, "screenshot.png", "image/png"));

                primaryResult = await PostMultipartAsync(BuildTelegramEndpoint(config.TelegramBotToken, "sendPhoto"), sections);
            }
            else
            {
                string message = BuildTelegramCaption(config.ChannelLabel, note, deviceInfo, maxChars: Mathf.Min(config.MaxSummaryChars, 3900));
                var sections = new List<IMultipartFormSection>(3)
                {
                    new MultipartFormDataSection("chat_id", config.TelegramChatId.Trim()),
                    new MultipartFormDataSection("text", message, Encoding.UTF8, "text/plain")
                };
                if (config.TelegramMessageThreadId > 0)
                    sections.Add(new MultipartFormDataSection("message_thread_id", config.TelegramMessageThreadId.ToString()));

                primaryResult = await PostMultipartAsync(BuildTelegramEndpoint(config.TelegramBotToken, "sendMessage"), sections);
            }

            if (!primaryResult.Success)
                return primaryResult;

            // Follow up with logs.txt as a Telegram document attachment so QA can download full stacktraces
            string logsPath = Path.Combine(reportDir, "logs.txt");
            if (config.IncludeLogs && File.Exists(logsPath))
            {
                byte[] logBytes = ReadTrimmedBytes(logsPath, 5 * 1024 * 1024);
                var docSections = new List<IMultipartFormSection>(4)
                {
                    new MultipartFormDataSection("chat_id", config.TelegramChatId.Trim()),
                    new MultipartFormDataSection("caption", $"Logs for {Path.GetFileName(reportDir)}"),
                    new MultipartFormFileSection("document", logBytes, "logs.txt", "text/plain")
                };
                if (config.TelegramMessageThreadId > 0)
                    docSections.Add(new MultipartFormDataSection("message_thread_id", config.TelegramMessageThreadId.ToString()));

                var docResult = await PostMultipartAsync(BuildTelegramEndpoint(config.TelegramBotToken, "sendDocument"), docSections);
                if (!docResult.Success)
                    return docResult;
            }

            return primaryResult;
        }

        private static async UniTask<WebhookSendResult> SendToDiscordOrCustomAsync(
            string reportDir,
            DebugWebhookConfigSO config,
            string note,
            string deviceInfo)
        {
            string payloadJson = BuildDiscordPayloadJson(
                config.BotUsername,
                config.ChannelLabel,
                note,
                deviceInfo,
                config.MaxSummaryChars);

            var sections = new List<IMultipartFormSection>(4)
            {
                new MultipartFormDataSection("payload_json", payloadJson, Encoding.UTF8, "application/json")
            };

            string screenshotPath = Path.Combine(reportDir, "screenshot.png");
            if (config.IncludeScreenshot && File.Exists(screenshotPath))
            {
                try
                {
                    byte[] png = File.ReadAllBytes(screenshotPath);
                    sections.Add(new MultipartFormFileSection("files[0]", png, "screenshot.png", "image/png"));
                }
                catch { }
            }

            string logsPath = Path.Combine(reportDir, "logs.txt");
            if (config.IncludeLogs && File.Exists(logsPath))
            {
                try
                {
                    byte[] logBytes = ReadTrimmedBytes(logsPath, 2 * 1024 * 1024);
                    sections.Add(new MultipartFormFileSection("files[1]", logBytes, "logs.txt", "text/plain"));
                }
                catch { }
            }

            return await PostMultipartAsync(config.WebhookUrl.Trim(), sections);
        }

        private static async UniTask<WebhookSendResult> PostMultipartAsync(string url, List<IMultipartFormSection> sections)
        {
            using (var req = UnityWebRequest.Post(url, sections))
            {
                req.timeout = 20;
                try
                {
                    await req.SendWebRequest().ToUniTask();
                    bool ok = req.result == UnityWebRequest.Result.Success;
                    return new WebhookSendResult(ok, req.responseCode, ok ? null : $"{req.error} {req.downloadHandler?.text}");
                }
                catch (Exception ex)
                {
                    return new WebhookSendResult(false, req.responseCode, ex.Message);
                }
            }
        }

        private static byte[] ReadTrimmedBytes(string path, int maxBytes)
        {
            byte[] data = File.ReadAllBytes(path);
            if (data.Length <= maxBytes) return data;
            var trimmed = new byte[maxBytes];
            Buffer.BlockCopy(data, data.Length - maxBytes, trimmed, 0, maxBytes);
            return trimmed;
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
#endif
