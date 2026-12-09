#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.Web;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Unified Deep GameCoreFramework Live Diagnostics Tab (ALL Core services in 1 place):
    /// 1. Core.UI (views list + jump to Hierarchy Inspector + queue controls + Force Unblock)
    /// 2. Core.Pool (Active/Inactive/Peak + [LEAK?] warning + Despawn All)
    /// 3. Core.Scene (Scene Jumper for all Build Settings scenes: Load / Additive / Reload)
    /// 4. Core.Storage (Interactive Save JSON Viewer & Live Editor + Delete / Wipe)
    /// 5. Core.Audio (Master + 5 channel sliders & iOS mutes + Pause/Resume All)
    /// 6. Core.Web + EncryptedBundleCache (Network Request Monitor + Clear Caches)
    /// 7. Core.Events (Live EventBus frequency monitor)
    /// </summary>
    internal sealed class DebugCoreTab : IDisposable
    {
        private static readonly AudioChannel[] s_AudioChannels =
        {
            AudioChannel.Music, AudioChannel.Sfx, AudioChannel.Ui, AudioChannel.Ambience, AudioChannel.Voice
        };

        private readonly Action<string> _showStatus;
        private readonly Action<GameObject> _onInspectGameObject;
        private readonly List<DebugUIBuilder> _builders = new(10);

        private Text _uiSummaryText;
        private RectTransform _uiJumpHost;
        private Text _poolSummaryText;
        private Text _poolTableText;
        private RectTransform _saveKeyListHost;
        private InputField _saveJsonInput;
        private Text _selectedSaveKeyLabel;
        private string _selectedSaveKey;
        private Text _networkFeedText;
        private Text _eventFeedText;
        private Text _tickSummaryText;

        private static readonly TickGroup[] s_InspectTickGroups =
        {
            TickGroup.Gameplay, TickGroup.Player, TickGroup.Enemy, TickGroup.Vfx
        };

        // Live EventBus & WebRequest feeds (zero-overhead static hooks!)
        private readonly Dictionary<string, int> _eventCounts = new(16);
        private readonly List<string> _recentEvents = new(24);
        private readonly List<string> _recentWebReqs = new(24);
        private int _lastViewCount = -1;

        public DebugCoreTab(RectTransform scrollContent, Action<string> showStatus, Action<GameObject> onInspectGameObject)
        {
            _showStatus = showStatus;
            _onInspectGameObject = onInspectGameObject;

            EventBus.OnGlobalEventPublished += HandleEventPublished;
            WebService.OnGlobalWebRequestCompleted += HandleWebRequestCompleted;

            BuildUiSection(scrollContent);
            BuildTickManagerSection(scrollContent);
            BuildPoolSection(scrollContent);
            BuildSceneJumperSection(scrollContent);
            BuildStorageInspectorSection(scrollContent);
            BuildAudioSection(scrollContent);
            BuildWebAndCacheSection(scrollContent);
            BuildEventBusSection(scrollContent);
        }

        public void Dispose()
        {
            EventBus.OnGlobalEventPublished -= HandleEventPublished;
            WebService.OnGlobalWebRequestCompleted -= HandleWebRequestCompleted;
            for (int i = 0; i < _builders.Count; i++) _builders[i].DisposeTextures();
            _builders.Clear();
        }

        private void HandleEventPublished(Type evtType)
        {
            if (evtType == null) return;
            string name = evtType.Name;
            _eventCounts.TryGetValue(name, out int c);
            _eventCounts[name] = c + 1;
            if (_recentEvents.Count >= 20) _recentEvents.RemoveAt(0);
            _recentEvents.Add($"[{DateTime.Now:HH:mm:ss}] {name}");
        }

        private void HandleWebRequestCompleted(string method, string url, long status, float ms, long bytes, bool cached)
        {
            if (_recentWebReqs.Count >= 20) _recentWebReqs.RemoveAt(0);
            string shortUrl = url != null && url.Length > 48 ? "..." + url.Substring(url.Length - 45) : url;
            string kb = bytes >= 1024 ? $"{bytes / 1024f:0.0}KB" : $"{bytes}B";
            _recentWebReqs.Add($"{method} {status} ({ms:0}ms, {kb}{(cached ? ", CACHE" : "")}) {shortUrl}");
        }

        private void BuildUiSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "UI Service (Core.UI)");
            _builders.Add(sec);
            sec.Foldout(true)
               .Label(out _uiSummaryText, 11, FontStyle.Normal, 28f);

            var row = CreateRect("UiBtns", sec.Content);
            SetFixedHeight(row.gameObject, 28f);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f; hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = true;
            CreateButton(row, "Back", () => { if (Core.TryGet<IUIService>(out var ui)) ui.GoBackAsync().Forget(); }, RowAltColor, 26f);
            CreateButton(row, "CloseTop", () => { if (Core.TryGet<IUIService>(out var ui)) ui.CloseTop(); }, RowAltColor, 26f);
            CreateButton(row, "Popups", () => { if (Core.TryGet<IUIService>(out var ui)) ui.CloseAllAsync(UILayer.Popup).Forget(); }, RowAltColor, 26f);
            CreateButton(row, "Unblock", () => { if (Core.TryGet<IUIService>(out var ui)) { ui.SetInputBlocked(false); _showStatus?.Invoke("Forced UI input unblocked."); } }, RowAltColor, 26f);

            _uiJumpHost = CreateRect("UiViewsJump", sec.Content);
            var vlg = _uiJumpHost.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 3f; vlg.childControlHeight = true; vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            _uiJumpHost.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        }

        private void BuildTickManagerSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "Update Manager & Groups (Core.Tick)");
            _builders.Add(sec);
            sec.Foldout(false)
               .Label(out _tickSummaryText, 11, FontStyle.Normal, 32f);

            for (int i = 0; i < s_InspectTickGroups.Length; i++)
            {
                var grp = s_InspectTickGroups[i];
                var row = CreateRect("TickGrp_" + grp, sec.Content);
                SetFixedHeight(row.gameObject, 26f);
                var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 4f; hlg.childControlHeight = true; hlg.childControlWidth = true;
                hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

                var lbl = CreateText("Lbl", row, grp.ToString(), 11, FontStyle.Bold, TextColor);
                SetFixedWidth(lbl.gameObject, 78f);

                CreateButton(row, "Pause/Play", () =>
                {
                    if (Core.TryGet<ITickService>(out var tick))
                    {
                        bool next = !tick.IsGroupPaused(grp);
                        tick.SetGroupPaused(grp, next);
                        _showStatus?.Invoke($"TickGroup.{grp} {(next ? "PAUSED" : "RESUMED")}.");
                        Refresh();
                    }
                }, RowAltColor, 24f);

                CreateButton(row, "0.25x", () =>
                {
                    if (Core.TryGet<ITickService>(out var tick))
                    {
                        tick.SetGroupTimeScale(grp, 0.25f);
                        _showStatus?.Invoke($"TickGroup.{grp} set to 0.25x Bullet-Time.");
                        Refresh();
                    }
                }, RowAltColor, 24f);

                CreateButton(row, "1.0x", () =>
                {
                    if (Core.TryGet<ITickService>(out var tick))
                    {
                        tick.SetGroupTimeScale(grp, 1f);
                        tick.SetGroupPaused(grp, false);
                        _showStatus?.Invoke($"TickGroup.{grp} restored to 1.0x.");
                        Refresh();
                    }
                }, AccentColor, 24f);
            }

            sec.Button("Reset All TickGroups (1.0x, Unpaused)", () =>
            {
                if (Core.TryGet<ITickService>(out var tick))
                {
                    tick.ResetAllGroups();
                    _showStatus?.Invoke("Reset all TickGroups to 1.0x.");
                    Refresh();
                }
            });
        }

        private void BuildPoolSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "Object Pools (Core.Pool)");
            _builders.Add(sec);
            sec.Foldout(true)
               .Label(out _poolSummaryText, 12, FontStyle.Bold, 22f)
               .Button("Despawn All Pooled Instances", () =>
               {
                   if (Core.TryGet<IPrefabPoolService>(out var pool))
                   {
                       pool.DespawnAll();
                       _showStatus?.Invoke("Despawned all pooled instances.");
                       Refresh();
                   }
               })
               .Label(out _poolTableText, 11, FontStyle.Normal, 56f);
        }

        private void BuildSceneJumperSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "Scene Jumper (Core.Scene)");
            _builders.Add(sec);
            sec.Foldout(false)
               .Button("Reload Current Scene", () =>
               {
                   if (Core.TryGet<ISceneLoader>(out var sc)) sc.ReloadCurrentAsync().Forget();
                   else SceneManager.LoadScene(SceneManager.GetActiveScene().name);
                   _showStatus?.Invoke("Reloading scene...");
               });

            int count = SceneManager.sceneCountInBuildSettings;
            for (int i = 0; i < count; i++)
            {
                string path = SceneUtility.GetScenePathByBuildIndex(i);
                string sceneName = Path.GetFileNameWithoutExtension(path);
                if (string.IsNullOrEmpty(sceneName)) continue;

                var row = CreateRect("Scene_" + sceneName, sec.Content);
                SetFixedHeight(row.gameObject, 28f);
                var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 4f; hlg.childControlHeight = true; hlg.childControlWidth = true;
                hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

                var lbl = CreateText("Name", row, $"[{i}] {sceneName}", 11, FontStyle.Normal, TextColor);
                lbl.alignment = TextAnchor.MiddleLeft;
                lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

                string captured = sceneName;
                var loadBtn = CreateButton(row, "Load", () =>
                {
                    if (Core.TryGet<ISceneLoader>(out var sc)) sc.LoadSingleAsync(captured).Forget();
                    else SceneManager.LoadScene(captured);
                    _showStatus?.Invoke($"Loading '{captured}'...");
                }, AccentColor, 24f);
                SetFixedWidth(loadBtn.gameObject, 48f);

                var addBtn = CreateButton(row, "+Add", () =>
                {
                    if (Core.TryGet<ISceneLoader>(out var sc)) sc.LoadAdditiveAsync(captured).Forget();
                    else SceneManager.LoadScene(captured, LoadSceneMode.Additive);
                    _showStatus?.Invoke($"Loaded additive '{captured}'.");
                }, RowAltColor, 24f);
                SetFixedWidth(addBtn.gameObject, 46f);
            }
        }

        private void BuildStorageInspectorSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "Storage & Save JSON Editor (Core.Storage)");
            _builders.Add(sec);
            sec.Foldout(false)
               .Button("Refresh Save Keys", RefreshStorageKeys);

            _saveKeyListHost = CreateRect("SaveKeysHost", sec.Content);
            var vlg = _saveKeyListHost.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 3f; vlg.childControlHeight = true; vlg.childControlWidth = true; vlg.childForceExpandWidth = true;
            _saveKeyListHost.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            sec.Label(out _selectedSaveKeyLabel, 11, FontStyle.Bold, 18f);
            _selectedSaveKeyLabel.text = "Select a save key above to view/edit JSON:";

            _saveJsonInput = CreateInput(sec.Content, string.Empty, "Save JSON payload...", 96f);
            _saveJsonInput.lineType = InputField.LineType.MultiLineNewline;
            _saveJsonInput.textComponent.alignment = TextAnchor.UpperLeft;

            var actRow = CreateRect("SaveActions", sec.Content);
            SetFixedHeight(actRow.gameObject, 28f);
            var ahlg = actRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            ahlg.spacing = 4f; ahlg.childControlHeight = true; ahlg.childControlWidth = true;
            ahlg.childForceExpandHeight = true; ahlg.childForceExpandWidth = true;

            CreateButton(actRow, "Save Back", SaveEditedJsonBack, SuccessColor, 26f);
            CreateButton(actRow, "Copy JSON", () =>
            {
                if (!string.IsNullOrEmpty(_saveJsonInput.text))
                {
                    GUIUtility.systemCopyBuffer = _saveJsonInput.text;
                    _showStatus?.Invoke("Copied save JSON.");
                }
            }, RowAltColor, 26f);

            sec.DangerButton("Wipe All Save Data (Reset FTUE)", () =>
            {
                if (Core.IsReady && Core.TryGet<IStorageService>(out var st)) st.DeleteAll();
                PlayerPrefs.DeleteAll();
                PlayerPrefs.Save();
                _selectedSaveKey = null;
                _saveJsonInput.text = string.Empty;
                RefreshStorageKeys();
                _showStatus?.Invoke("Wiped all save data.");
            });
        }

        private void BuildAudioSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "Audio Mixer (Core.Audio)");
            _builders.Add(sec);
            sec.Foldout(false);

            float initMaster = Core.TryGet<IAudioService>(out var aInit) ? aInit.GetMasterVolume() : 1f;
            bool initMute = aInit != null && aInit.IsMasterMuted();
            sec.SliderField("Master", initMaster, 0f, 1f, v => { if (Core.TryGet<IAudioService>(out var a)) a.SetMasterVolume(v); })
               .Toggle("Mute Master", initMute, m => { if (Core.TryGet<IAudioService>(out var a)) a.SetMasterMuted(m); });

            for (int i = 0; i < s_AudioChannels.Length; i++)
            {
                var ch = s_AudioChannels[i];
                float vol = aInit != null ? aInit.GetChannelVolume(ch) : 1f;
                bool mute = aInit != null && aInit.IsChannelMuted(ch);
                sec.SliderField(ch.ToString(), vol, 0f, 1f, v => { if (Core.TryGet<IAudioService>(out var a)) a.SetChannelVolume(ch, v); })
                   .Toggle($"Mute {ch}", mute, m => { if (Core.TryGet<IAudioService>(out var a)) a.SetChannelMuted(ch, m); });
            }

            var row = CreateRect("AudioBtns", sec.Content);
            SetFixedHeight(row.gameObject, 28f);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f; hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = true;
            CreateButton(row, "Pause All", () => { if (Core.TryGet<IAudioService>(out var a)) a.PauseAll(true); }, RowAltColor, 26f);
            CreateButton(row, "Resume All", () => { if (Core.TryGet<IAudioService>(out var a)) a.PauseAll(false); }, AccentColor, 26f);
        }

        private void BuildWebAndCacheSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "Web Network & Encrypted Cache");
            _builders.Add(sec);
            sec.Foldout(false)
               .Button("Clear Core.Web Disk Cache", () =>
               {
                   if (Core.TryGet<IWebService>(out var web)) { web.ClearDiskCache(); _showStatus?.Invoke("Cleared Web disk cache."); }
               })
               .Button("Clear Encrypted Bundle Cache (GCSB)", () =>
               {
                   if (TryClearEncryptedBundleCache(out long freed))
                       _showStatus?.Invoke($"Cleared GCSB cache ({freed / 1024f:0.0} KB freed).");
                   else
                       _showStatus?.Invoke("No EncryptedBundleCache active.");
               })
               .Label(out _networkFeedText, 10, FontStyle.Normal, 54f);
        }

        private void BuildEventBusSection(RectTransform content)
        {
            var sec = new DebugUIBuilder(content, "EventBus Live Monitor (Core.Events)");
            _builders.Add(sec);
            sec.Foldout(false)
               .Button("Clear Event Counters", () => { _eventCounts.Clear(); _recentEvents.Clear(); Refresh(); })
               .Label(out _eventFeedText, 10, FontStyle.Normal, 56f);
        }

        public void Refresh()
        {
            if (!Core.IsReady)
            {
                if (_uiSummaryText != null) _uiSummaryText.text = "(Core is not initialized in this scene)";
                if (_poolSummaryText != null) _poolSummaryText.text = "Core.Pool inactive.";
                return;
            }

            // 1. UI
            if (Core.TryGet<IUIService>(out var ui))
            {
                var views = ui.GetOpenViewsSnapshot();
                if (_uiSummaryText != null)
                    _uiSummaryText.text = $"Pending Popup Queue: {ui.PendingPopupCount}  |  Cached Views: {(views != null ? views.Count : 0)}";

                if (views != null && views.Count != _lastViewCount)
                {
                    _lastViewCount = views.Count;
                    RebuildUiJumpButtons(views);
                }
            }

            // 1b. Core.Tick Update Manager
            if (_tickSummaryText != null && Core.TryGet<ITickService>(out var tickSvc))
            {
                _tickSummaryText.text =
                    $"Update: {tickSvc.TickableCount}  |  Unscaled: {tickSvc.UnscaledTickableCount}  |  Fixed: {tickSvc.FixedTickableCount}  |  Late: {tickSvc.LateTickableCount}  |  Intervals: {tickSvc.IntervalTaskCount}\n" +
                    $"Gameplay: {(tickSvc.IsGroupPaused(TickGroup.Gameplay) ? "PAUSED" : $"{tickSvc.GetGroupTimeScale(TickGroup.Gameplay):0.##}x")}  |  Enemy: {(tickSvc.IsGroupPaused(TickGroup.Enemy) ? "PAUSED" : $"{tickSvc.GetGroupTimeScale(TickGroup.Enemy):0.##}x")}  |  Player: {(tickSvc.IsGroupPaused(TickGroup.Player) ? "PAUSED" : $"{tickSvc.GetGroupTimeScale(TickGroup.Player):0.##}x")}";
            }

            // 2. Pool
            if (Core.TryGet<IPrefabPoolService>(out var pool))
            {
                var stats = pool.GetAllStats();
                int active = 0, inactive = 0;
                var sb = new StringBuilder(512);
                for (int i = 0; i < stats.Count; i++)
                {
                    var s = stats[i];
                    active += s.ActiveCount;
                    inactive += s.InactiveCount;
                    string leakTag = (s.ActiveCount >= 10 && s.ActiveCount == s.PeakActiveCount && s.InactiveCount == 0) ? " [LEAK?]" : string.Empty;
                    sb.AppendLine($"• {s.Name} [{s.Group}] Act:{s.ActiveCount} Inact:{s.InactiveCount} Peak:{s.PeakActiveCount}{leakTag}");
                }
                if (_poolSummaryText != null) _poolSummaryText.text = $"Pools: {stats.Count} | Active: {active} | Inactive: {inactive}";
                if (_poolTableText != null) _poolTableText.text = sb.Length > 0 ? sb.ToString() : "(No pools created yet)";
            }

            // 3. Web Network Feed
            if (_networkFeedText != null)
            {
                _networkFeedText.text = _recentWebReqs.Count > 0
                    ? string.Join("\n", _recentWebReqs)
                    : "(No Core.Web HTTP requests recorded yet)";
            }

            // 4. EventBus Feed
            if (_eventFeedText != null)
            {
                if (_eventCounts.Count == 0)
                {
                    _eventFeedText.text = "(No Core.Events published yet)";
                }
                else
                {
                    var sb = new StringBuilder(384);
                    sb.AppendLine("Top Event Counts:");
                    foreach (var kv in _eventCounts) sb.AppendLine($"  {kv.Key}: {kv.Value}");
                    _eventFeedText.text = sb.ToString();
                }
            }
        }

        private void RebuildUiJumpButtons(IReadOnlyDictionary<Type, bool> views)
        {
            for (int i = _uiJumpHost.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(_uiJumpHost.GetChild(i).gameObject);

            foreach (var kv in views)
            {
                var viewType = kv.Key;
                string lbl = $"{(kv.Value ? "[OPEN]" : "[Hid]")} {viewType.Name}  → Inspect";
                var b = CreateButton(_uiJumpHost, lbl, () =>
                {
                    var found = UnityEngine.Object.FindFirstObjectByType(viewType, FindObjectsInactive.Include) as Component;
                    if (found != null) _onInspectGameObject?.Invoke(found.gameObject);
                    else _showStatus?.Invoke($"View '{viewType.Name}' not found in scene.");
                }, kv.Value ? new Color(0.16f, 0.21f, 0.29f, 1f) : RowColor, 24f);
                b.GetComponentInChildren<Text>().alignment = TextAnchor.MiddleLeft;
            }
        }

        private void RefreshStorageKeys()
        {
            for (int i = _saveKeyListHost.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(_saveKeyListHost.GetChild(i).gameObject);

            if (!Core.IsReady || !Core.TryGet<IStorageService>(out var st)) return;
            var keys = st.ListKeys();
            if (keys == null || keys.Length == 0)
            {
                var empty = CreateText("Empty", _saveKeyListHost, "(No saved keys)", 11, FontStyle.Italic, MutedTextColor);
                SetFixedHeight(empty.gameObject, 20f);
                return;
            }

            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                var row = CreateRect("Key_" + key, _saveKeyListHost);
                SetFixedHeight(row.gameObject, 26f);
                var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 4f; hlg.childControlHeight = true; hlg.childControlWidth = true;
                hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

                CreateButton(row, key, () => LoadSaveKeyToEditor(key), RowAltColor, 24f);
                var del = CreateButton(row, "Del", () =>
                {
                    st.Delete(key);
                    RefreshStorageKeys();
                    _showStatus?.Invoke($"Deleted save key '{key}'.");
                }, DangerColor, 24f);
                SetFixedWidth(del.gameObject, 38f);
            }
        }

        private void LoadSaveKeyToEditor(string key)
        {
            _selectedSaveKey = key;
            _selectedSaveKeyLabel.text = $"Editing Save Key: {key}";
            if (!Core.TryGet<IStorageService>(out var st)) return;
            try
            {
                // Try loading as raw string / JSON via default storage options
                var rawOpt = st.DefaultOptions;
                rawOpt.Format = StorageFormat.RawText;
                string text = st.Load<string>(key, string.Empty, rawOpt);
                _saveJsonInput.text = text ?? string.Empty;
            }
            catch (Exception ex)
            {
                _saveJsonInput.text = $"(Binary or unreadable payload: {ex.Message})";
            }
        }

        private void SaveEditedJsonBack()
        {
            if (string.IsNullOrEmpty(_selectedSaveKey) || !Core.TryGet<IStorageService>(out var st)) return;
            try
            {
                var rawOpt = st.DefaultOptions;
                rawOpt.Format = StorageFormat.RawText;
                st.Save(_selectedSaveKey, _saveJsonInput.text, rawOpt);
                _showStatus?.Invoke($"Saved edited JSON to '{_selectedSaveKey}'.");
            }
            catch (Exception ex)
            {
                _showStatus?.Invoke($"Save failed: {ex.Message}");
            }
        }

        private static bool TryClearEncryptedBundleCache(out long freedBytes)
        {
            freedBytes = 0L;
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                var t = assemblies[i].GetType("GameCore.Security.EncryptedBundleCache", false);
                if (t == null) continue;
                var sizeM = t.GetMethod("GetCacheSizeBytes", BindingFlags.Public | BindingFlags.Static);
                var clearM = t.GetMethod("ClearCache", BindingFlags.Public | BindingFlags.Static);
                if (sizeM != null) freedBytes = (long)sizeM.Invoke(null, new object[] { null });
                clearM?.Invoke(null, new object[] { null });
                return true;
            }
            return false;
        }
    }
}
#endif
