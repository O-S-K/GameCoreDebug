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
    /// to a Discord or generic multipart/form-data QA Webhook.
    /// </summary>
    public static class DebugWebhookSink
    {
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
                return new WebhookSendResult(false, 0, "QA Webhook is not configured or disabled.");

            if (string.IsNullOrEmpty(reportDir) || !Directory.Exists(reportDir))
                return new WebhookSendResult(false, 0, "Report directory does not exist.");

            string deviceInfo = string.Empty;
            string deviceInfoPath = Path.Combine(reportDir, "device_info.txt");
            if (config.IncludeDeviceInfo && File.Exists(deviceInfoPath))
            {
                try { deviceInfo = File.ReadAllText(deviceInfoPath, Encoding.UTF8); }
                catch { }
            }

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
                    byte[] logBytes = File.ReadAllBytes(logsPath);
                    // Trim very large logs to last 2 MB to respect webhook upload caps
                    const int maxBytes = 2 * 1024 * 1024;
                    if (logBytes.Length > maxBytes)
                    {
                        var trimmed = new byte[maxBytes];
                        Buffer.BlockCopy(logBytes, logBytes.Length - maxBytes, trimmed, 0, maxBytes);
                        logBytes = trimmed;
                    }
                    sections.Add(new MultipartFormFileSection("files[1]", logBytes, "logs.txt", "text/plain"));
                }
                catch { }
            }

            using (var req = UnityWebRequest.Post(config.WebhookUrl, sections))
            {
                req.timeout = 20;
                try
                {
                    await req.SendWebRequest().ToUniTask();
                    bool ok = req.result == UnityWebRequest.Result.Success;
                    return new WebhookSendResult(ok, req.responseCode, ok ? null : req.error);
                }
                catch (Exception ex)
                {
                    return new WebhookSendResult(false, req.responseCode, ex.Message);
                }
            }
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
