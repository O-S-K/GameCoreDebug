#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Text;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GameCore.DebugTools
{
    /// <summary>
    /// PRO 1-Click QA Bug Report Bundle (6 diagnostic files + History Browser):
    /// - screenshot.png (hides debug canvas for 1 frame!)
    /// - logs.txt (up to 5,000 logs + stacktraces)
    /// - device_info.txt (hardware, GPU, SafeArea, Battery, NetworkReachability)
    /// - profiler_snapshot.txt (FPS 1% low, memory breakdown, draw calls, memory leak baseline delta)
    /// - core_snapshot.txt (UI, Pool, Storage keys)
    /// - hierarchy_dump.txt (scene tree snapshot)
    /// </summary>
    public static class DebugBugReporter
    {
        public static string GetReportsRoot(string customRoot = null)
            => string.IsNullOrEmpty(customRoot) ? Path.Combine(Application.persistentDataPath, "BugReports") : customRoot;

        public static string[] ListReports(string customRoot = null)
        {
            string root = GetReportsRoot(customRoot);
            if (!Directory.Exists(root)) return Array.Empty<string>();
            return Directory.GetDirectories(root, "Report_*")
                .OrderByDescending(d => d, StringComparer.Ordinal)
                .ToArray();
        }

        public static void DeleteReport(string reportDir)
        {
            if (!string.IsNullOrEmpty(reportDir) && Directory.Exists(reportDir))
            {
                try { Directory.Delete(reportDir, recursive: true); }
                catch { }
            }
        }

        public static async UniTask<string> CaptureAsync(
            Canvas overlayCanvas,
            DebugProfilerSampler sampler,
            string customRoot = null)
        {
            string root = GetReportsRoot(customRoot);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string reportDir = Path.Combine(root, $"Report_{stamp}");
            Directory.CreateDirectory(reportDir);

            // 1. Clean PNG screenshot (hide debug canvas for 1 frame in PlayMode)
            if (Application.isPlaying)
            {
                bool prevEnabled = overlayCanvas != null && overlayCanvas.enabled;
                if (overlayCanvas != null) overlayCanvas.enabled = false;
                try
                {
                    await UniTask.WaitForEndOfFrame();
                    var shot = ScreenCapture.CaptureScreenshotAsTexture();
                    if (shot != null)
                    {
                        try
                        {
                            byte[] png = shot.EncodeToPNG();
                            if (png != null && png.Length > 0)
                                File.WriteAllBytes(Path.Combine(reportDir, "screenshot.png"), png);
                        }
                        finally { UnityEngine.Object.Destroy(shot); }
                    }
                }
                catch (Exception ex) { Debug.LogWarning($"[GameCore.Debug] Screenshot skipped: {ex.Message}"); }
                finally { if (overlayCanvas != null) overlayCanvas.enabled = prevEnabled; }
            }

            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(Path.Combine(reportDir, "logs.txt"), DebugLogBuffer.Instance.ExportAllText(), utf8);
            File.WriteAllText(Path.Combine(reportDir, "device_info.txt"), BuildDeviceInfo(sampler), utf8);
            File.WriteAllText(Path.Combine(reportDir, "profiler_snapshot.txt"), BuildProfilerSnapshot(sampler), utf8);
            File.WriteAllText(Path.Combine(reportDir, "core_snapshot.txt"), BuildCoreSnapshot(), utf8);
            File.WriteAllText(Path.Combine(reportDir, "hierarchy_dump.txt"), DebugHierarchyTab.DumpSceneHierarchyText(), utf8);

            Debug.Log($"[GameCore.Debug] Full Bug Report (6 files) saved to '{reportDir}'.");
            CoreDebug.NotifyBugReportCreated(reportDir);
            return reportDir;
        }

        private static string s_StaticHardwareHeader;
        private static readonly StringBuilder s_DeviceInfoSb = new StringBuilder(512);

        private static string GetStaticHardwareHeader()
        {
            if (s_StaticHardwareHeader != null) return s_StaticHardwareHeader;
            var sb = new StringBuilder(256);
            sb.AppendLine($"App: {Application.productName} v{Application.version} ({Application.identifier})");
            sb.AppendLine($"Unity: {Application.unityVersion}");
            sb.AppendLine($"Device: {SystemInfo.deviceModel} ({SystemInfo.operatingSystem})");
            sb.AppendLine($"CPU: {SystemInfo.processorType} ({SystemInfo.processorCount} cores) | SysRAM: {SystemInfo.systemMemorySize} MB");
            sb.Append($"GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsMemorySize} MB)");
            s_StaticHardwareHeader = sb.ToString();
            return s_StaticHardwareHeader;
        }

        public static string BuildDeviceInfo(DebugProfilerSampler sampler)
        {
            var sa = Screen.safeArea;
            s_DeviceInfoSb.Length = 0;
            s_DeviceInfoSb.Append("Timestamp: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
                          .Append(" | Scene: ").AppendLine(SceneManager.GetActiveScene().name);
            s_DeviceInfoSb.AppendLine(GetStaticHardwareHeader());
            s_DeviceInfoSb.Append($"Screen: {Screen.width}x{Screen.height} @ {Screen.dpi:0} DPI | SafeArea: ({sa.x:0},{sa.y:0},{sa.width:0}x{sa.height:0})\n");
            s_DeviceInfoSb.Append($"Battery: {(SystemInfo.batteryLevel >= 0 ? $"{SystemInfo.batteryLevel * 100f:0}%" : "N/A")} ({SystemInfo.batteryStatus}) | Net: {Application.internetReachability}\n");
            if (sampler != null)
                s_DeviceInfoSb.AppendLine(sampler.FormatFullProfilerSummary());
            return s_DeviceInfoSb.ToString();
        }

        public static string BuildProfilerSnapshot(DebugProfilerSampler sampler)
        {
            var sb = new StringBuilder(512);
            if (sampler != null)
            {
                sb.AppendLine("=== Profiler Telemetry ===");
                sb.AppendLine(sampler.FormatFullProfilerSummary());
                sb.AppendLine("=== Memory Leak Diff ===");
                sb.AppendLine(sampler.FormatBaselineDelta());
            }
            return sb.ToString();
        }

        public static string BuildCoreSnapshot()
        {
            var sb = new StringBuilder(512);
            if (!Core.IsReady) { sb.AppendLine("Core.IsReady = false"); return sb.ToString(); }

            sb.AppendLine("=== Core.UI ===");
            if (Core.TryGet<IUIService>(out var ui))
            {
                sb.AppendLine($"PendingPopupCount: {ui.PendingPopupCount}");
                var views = ui.GetOpenViewsSnapshot();
                if (views != null)
                    foreach (var kv in views) sb.AppendLine($"  {(kv.Value ? "[OPEN]" : "[Cached]")} {kv.Key.Name}");
            }

            sb.AppendLine("\n=== Core.Pool ===");
            if (Core.TryGet<IPrefabPoolService>(out var pool))
            {
                var stats = pool.GetAllStats();
                for (int i = 0; i < stats.Count; i++)
                {
                    var s = stats[i];
                    sb.AppendLine($"  {s.Name} [{s.Group}] Act={s.ActiveCount} Inact={s.InactiveCount} Peak={s.PeakActiveCount}");
                }
            }

            sb.AppendLine("\n=== Core.Performance ===");
            if (Core.TryGet<IPerformanceService>(out var perf))
                sb.AppendLine($"  ActiveTier={perf.ActiveTier} (Detected={perf.DetectedTier}) | TargetFPS={perf.TargetFrameRate} | RenderScale={perf.RenderScale:0.00} | Guard={perf.AdaptiveGuardEnabled}");

            sb.AppendLine("\n=== Core.Storage Keys ===");
            if (Core.TryGet<IStorageService>(out var storage))
            {
                try
                {
                    var keys = storage.ListKeys();
                    sb.AppendLine(keys != null && keys.Length > 0 ? "  " + string.Join(", ", keys) : "  (none)");
                }
                catch (Exception ex) { sb.AppendLine($"  (error: {ex.Message})"); }
            }

            return sb.ToString();
        }

        public static UniTask<WebhookSendResult> SendToWebhookAsync(
            string reportDir,
            DebugWebhookConfigSO config = null,
            string note = null)
        {
            return DebugWebhookSink.SendReportDirectoryAsync(reportDir, config, note);
        }
    }
}
#endif
