#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Commercial-grade yasirkula + Quantum Console style pure uGUI Console Tab:
    /// - 5,000-entry virtualized recycled ScrollRect (0 GC on scroll)
    /// - Auto-discovered Channel/Tag pills (1-tap Isolate / Mute any [Channel])
    /// - Regex (.*), Case-Sensitive (Aa), Exclude (!term), Timestamp, Smart Collapse & Smart Auto-Scroll
    /// - Floating "↓ N new logs" jump pill when scrolled up reading older logs
    /// - Inline tap-to-expand StackTrace with its OWN ScrollRect + Copy, Filter Same, Mute [Tag], Open in IDE (Editor)
    /// - Bottom CLI bar with Touch-Clickable Autocomplete Popup Drawer (for Mobile!), Tab, Up/Down History, ';' chaining & macros!
    /// </summary>
    internal sealed class DebugConsoleTab
    {
        private const float CollapsedRowHeight = 32f;
        private const float ExpandedRowHeight = 220f;
        private const float RowSpacing = 3f;

        private sealed class RecycledRow
        {
            public RectTransform Root;
            public Image BgImage;
            public Image TypeBadgeBg;
            public Text TypeBadgeText;
            public Text MessageText;
            public GameObject CollapsePillObj;
            public Text CollapsePillText;
            public Button RowButton;
            public GameObject ExpandedAreaObj;
            public Text StackTraceText;
            public Button CopyRowButton;
            public Button FilterSameButton;
            public Button MuteChannelButton;
            public Button OpenIdeButton;
            public int BoundIndex = -1;
        }

        private readonly Action<string> _showStatus;
        private readonly ScrollRect _scrollRect;
        private readonly RectTransform _viewport;
        private readonly RectTransform _content;
        private readonly RectTransform _channelBarContent;
        private readonly Text _logBtnText;
        private readonly Text _warnBtnText;
        private readonly Text _errBtnText;
        private readonly Button _autoScrollBtn;
        private readonly GameObject _newLogsPillObj;
        private readonly Text _newLogsPillText;
        private readonly InputField _searchInput;
        private readonly InputField _cliInput;
        private readonly DebugCommandInputAutocomplete _cliAutocomplete;

        private readonly List<DebugLogEntry> _filtered = new(256);
        private readonly List<float> _rowTopY = new(256);
        private readonly List<float> _rowHeights = new(256);
        private readonly List<RecycledRow> _pool = new(28);
        private readonly HashSet<string> _mutedChannels = new(StringComparer.OrdinalIgnoreCase);

        private bool _showLog = true;
        private bool _showWarning = true;
        private bool _showError = true;
        private bool _collapse = true;
        private bool _autoScroll = true;
        private bool _useRegex;
        private bool _caseSensitive;
        private bool _showTimestamps = true;
        private string _searchQuery = string.Empty;
        private string _isolatedChannel;
        private int _expandedSeqId = -1;
        private float _totalContentHeight;
        private int _lastSeenSeqId = -1;
        private int _lastChannelCount = -1;
        private int _unseenWhilePaused;
        private bool _dataDirty = true;
        private float _lastViewportScrollY = -9999f;

        public DebugConsoleTab(RectTransform pageRoot, Action<string> showStatus)
        {
            _showStatus = showStatus;

            var vlg = pageRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 5f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;

            // 1. Toolbar Row 1: Clear | Col | Time | ↓ | I:N | W:N | E:N
            var topBar = CreateRect("ConsoleTopBar", pageRoot);
            SetFixedHeight(topBar.gameObject, 30f);
            var thlg = topBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            thlg.spacing = 3f;
            thlg.childControlHeight = true;
            thlg.childControlWidth = true;
            thlg.childForceExpandHeight = true;
            thlg.childForceExpandWidth = false;

            var clearBtn = CreateButton(topBar, "Clear", () =>
            {
                DebugLogBuffer.Instance.Clear();
                _expandedSeqId = -1;
                _unseenWhilePaused = 0;
                MarkDirty();
                Refresh();
            }, RowAltColor, 26f);
            SetFixedWidth(clearBtn.gameObject, 42f);

            Color activeToggleBg = new Color(0.18f, 0.30f, 0.52f, 1f);
            Color inactiveToggleBg = new Color(0.145f, 0.153f, 0.173f, 1f);

            Button colBtn = null, tsBtn = null;
            colBtn = CreateButton(topBar, "Col", () =>
            {
                _collapse = !_collapse;
                colBtn.GetComponent<Image>().color = _collapse ? activeToggleBg : inactiveToggleBg;
                colBtn.GetComponentInChildren<Text>().color = _collapse ? Color.white : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeToggleBg, 26f);
            SetFixedWidth(colBtn.gameObject, 32f);

            tsBtn = CreateButton(topBar, "Time", () =>
            {
                _showTimestamps = !_showTimestamps;
                tsBtn.GetComponent<Image>().color = _showTimestamps ? activeToggleBg : inactiveToggleBg;
                tsBtn.GetComponentInChildren<Text>().color = _showTimestamps ? Color.white : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeToggleBg, 26f);
            SetFixedWidth(tsBtn.gameObject, 38f);

            _autoScrollBtn = CreateButton(topBar, "↓", () =>
            {
                _autoScroll = !_autoScroll;
                UpdateAutoScrollVisual();
                if (_autoScroll) SnapToBottom();
            }, activeToggleBg, 26f);
            SetFixedWidth(_autoScrollBtn.gameObject, 26f);

            Color activeFilterBg = new Color(0.19f, 0.205f, 0.235f, 1f);
            Button logBtn = null, warnBtn = null, errBtn = null;
            logBtn = CreateButton(topBar, "I:0", () =>
            {
                _showLog = !_showLog;
                logBtn.GetComponent<Image>().color = _showLog ? activeFilterBg : inactiveToggleBg;
                _logBtnText.color = _showLog ? TextColor : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeFilterBg, 26f);
            _logBtnText = logBtn.GetComponentInChildren<Text>();
            _logBtnText.color = TextColor;

            warnBtn = CreateButton(topBar, "W:0", () =>
            {
                _showWarning = !_showWarning;
                warnBtn.GetComponent<Image>().color = _showWarning ? activeFilterBg : inactiveToggleBg;
                _warnBtnText.color = _showWarning ? WarningColor : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeFilterBg, 26f);
            _warnBtnText = warnBtn.GetComponentInChildren<Text>();
            _warnBtnText.color = WarningColor;

            errBtn = CreateButton(topBar, "E:0", () =>
            {
                _showError = !_showError;
                errBtn.GetComponent<Image>().color = _showError ? activeFilterBg : inactiveToggleBg;
                _errBtnText.color = _showError ? DangerColor : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeFilterBg, 26f);
            _errBtnText = errBtn.GetComponentInChildren<Text>();
            _errBtnText.color = DangerColor;

            // 2. Toolbar Row 2: Search Input (!exclude) | .* Regex | Aa Case | Copy Err | Save
            var searchBar = CreateRect("ConsoleSearchBar", pageRoot);
            SetFixedHeight(searchBar.gameObject, 26f);
            var shlg = searchBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            shlg.spacing = 4f;
            shlg.childControlHeight = true;
            shlg.childControlWidth = true;
            shlg.childForceExpandHeight = true;
            shlg.childForceExpandWidth = false;

            _searchInput = CreateInput(searchBar, string.Empty, "Filter logs (!exclude, regex)...", 26f);
            _searchInput.onValueChanged.AddListener(v =>
            {
                _searchQuery = v ?? string.Empty;
                MarkDirty();
                Refresh();
            });

            Button rxBtn = null, aaBtn = null;
            rxBtn = CreateButton(searchBar, ".*", () =>
            {
                _useRegex = !_useRegex;
                rxBtn.GetComponent<Image>().color = _useRegex ? activeToggleBg : inactiveToggleBg;
                rxBtn.GetComponentInChildren<Text>().color = _useRegex ? Color.white : MutedTextColor;
                MarkDirty();
                Refresh();
            }, inactiveToggleBg, 26f);
            rxBtn.GetComponentInChildren<Text>().color = MutedTextColor;
            SetFixedWidth(rxBtn.gameObject, 26f);

            aaBtn = CreateButton(searchBar, "Aa", () =>
            {
                _caseSensitive = !_caseSensitive;
                aaBtn.GetComponent<Image>().color = _caseSensitive ? activeToggleBg : inactiveToggleBg;
                aaBtn.GetComponentInChildren<Text>().color = _caseSensitive ? Color.white : MutedTextColor;
                MarkDirty();
                Refresh();
            }, inactiveToggleBg, 26f);
            aaBtn.GetComponentInChildren<Text>().color = MutedTextColor;
            SetFixedWidth(aaBtn.gameObject, 28f);

            var copyErrBtn = CreateButton(searchBar, "CopyE", () =>
            {
                GUIUtility.systemCopyBuffer = DebugLogBuffer.Instance.ExportErrorsText();
                _showStatus?.Invoke("Copied all errors.");
            }, RowAltColor, 26f);
            SetFixedWidth(copyErrBtn.gameObject, 46f);

            var saveBtn = CreateButton(searchBar, "Save", () =>
            {
                string path = DebugLogBuffer.Instance.ExportToFile();
                _showStatus?.Invoke($"Saved: {System.IO.Path.GetFileName(path)}");
            }, RowAltColor, 26f);
            SetFixedWidth(saveBtn.gameObject, 40f);

            // 3. Auto-Discovered Channel Pills Row (horizontal scroll)
            var chHost = CreateRect("ChannelBar", pageRoot);
            SetFixedHeight(chHost.gameObject, 24f);
            var chSr = chHost.gameObject.AddComponent<ScrollRect>();
            chSr.horizontal = true;
            chSr.vertical = false;
            chHost.gameObject.AddComponent<RectMask2D>();
            _channelBarContent = CreateRect("Channels", chHost);
            _channelBarContent.anchorMin = new Vector2(0f, 0f);
            _channelBarContent.anchorMax = new Vector2(0f, 1f);
            _channelBarContent.pivot = new Vector2(0f, 0.5f);
            _channelBarContent.anchoredPosition = Vector2.zero;
            _channelBarContent.sizeDelta = Vector2.zero;
            var chHlg = _channelBarContent.gameObject.AddComponent<HorizontalLayoutGroup>();
            chHlg.spacing = 4f;
            chHlg.childControlHeight = true;
            chHlg.childControlWidth = true;
            chHlg.childForceExpandHeight = true;
            chHlg.childForceExpandWidth = false;
            _channelBarContent.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            chSr.viewport = chHost;
            chSr.content = _channelBarContent;

            // 4. Full-Height Virtualized Log ScrollRect
            var scrollHost = CreateRect("ConsoleScroll", pageRoot);
            var scrollLe = scrollHost.gameObject.AddComponent<LayoutElement>();
            scrollLe.minHeight = 110f;
            scrollLe.flexibleHeight = 1f;
            AddRoundedImage(scrollHost, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(scrollHost, BorderColor);

            _scrollRect = scrollHost.gameObject.AddComponent<ScrollRect>();
            _scrollRect.horizontal = false;
            _scrollRect.vertical = true;
            _scrollRect.scrollSensitivity = 32f;
            _scrollRect.movementType = ScrollRect.MovementType.Clamped;

            _viewport = CreateRect("Viewport", scrollHost);
            FullAnchor(_viewport);
            _viewport.gameObject.AddComponent<RectMask2D>();

            _content = CreateRect("Content", _viewport);
            _content.anchorMin = new Vector2(0f, 1f);
            _content.anchorMax = new Vector2(1f, 1f);
            _content.pivot = new Vector2(0.5f, 1f);
            _content.anchoredPosition = Vector2.zero;
            _content.sizeDelta = Vector2.zero;

            _scrollRect.viewport = _viewport;
            _scrollRect.content = _content;
            _scrollRect.onValueChanged.AddListener(_ => OnScrolled());

            // Floating "↓ N new logs" pill at bottom-right of Console scroll area
            var pillBtn = CreateButton(scrollHost, "↓ New logs", () =>
            {
                _autoScroll = true;
                _unseenWhilePaused = 0;
                UpdateAutoScrollVisual();
                SnapToBottom();
            }, AccentColor, 24f, pill: true);
            var pillRect = (RectTransform)pillBtn.transform;
            pillRect.anchorMin = new Vector2(1f, 0f);
            pillRect.anchorMax = new Vector2(1f, 0f);
            pillRect.pivot = new Vector2(1f, 0f);
            pillRect.anchoredPosition = new Vector2(-10f, 8f);
            pillRect.sizeDelta = new Vector2(104f, 24f);
            _newLogsPillObj = pillBtn.gameObject;
            _newLogsPillText = pillBtn.GetComponentInChildren<Text>();
            _newLogsPillObj.SetActive(false);

            // Touch-Clickable Autocomplete Popup Drawer (anchored directly above CLI bar!)
            var popupDrawer = CreateRect("CliAutocompletePopup", scrollHost);
            popupDrawer.anchorMin = new Vector2(0f, 0f);
            popupDrawer.anchorMax = new Vector2(1f, 0f);
            popupDrawer.pivot = new Vector2(0.5f, 0f);
            popupDrawer.anchoredPosition = new Vector2(0f, 4f);
            popupDrawer.sizeDelta = new Vector2(-8f, 0f);
            AddRoundedImage(popupDrawer, HeaderColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(popupDrawer, BorderColor);
            var popVlg = popupDrawer.gameObject.AddComponent<VerticalLayoutGroup>();
            popVlg.padding = new RectOffset(6, 6, 6, 6);
            popVlg.spacing = 3f;
            popVlg.childControlHeight = true;
            popVlg.childControlWidth = true;
            popVlg.childForceExpandHeight = false;
            popVlg.childForceExpandWidth = true;
            popupDrawer.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            popupDrawer.gameObject.SetActive(false);

            // 5. Bottom CLI Bar (Mobile Touch Popup + History + Run)
            var cliRow = CreateRect("ConsoleCliRow", pageRoot);
            SetFixedHeight(cliRow.gameObject, 30f);
            var chlg = cliRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            chlg.spacing = 3f;
            chlg.childControlHeight = true;
            chlg.childControlWidth = true;
            chlg.childForceExpandHeight = true;
            chlg.childForceExpandWidth = false;

            var histBtn = CreateButton(cliRow, "↑", () =>
            {
                string prev = DebugCommandRegistry.NavigateHistoryUp();
                if (prev != null && _cliAutocomplete != null)
                    _cliAutocomplete.ApplyText(prev);
            }, RowAltColor, 28f);
            SetFixedWidth(histBtn.gameObject, 26f);

            _cliInput = CreateInput(cliRow, string.Empty, "> Command ('help', 'cmd1; cmd2', 'macro')...", 28f);
            _cliAutocomplete = AttachAutocomplete(_cliInput, popupDrawer);

            Action submitCli = () =>
            {
                string raw = _cliInput.text;
                if (string.IsNullOrWhiteSpace(raw)) return;
                if (DebugCommandRegistry.ExecuteCliCommand(raw, out string feedback))
                    _cliInput.text = string.Empty;
                if (!string.IsNullOrEmpty(feedback))
                    _showStatus?.Invoke(feedback);
                popupDrawer.gameObject.SetActive(false);
                MarkDirty();
                Refresh();
            };

            _cliInput.onEndEdit.AddListener(raw =>
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                if (!string.IsNullOrEmpty(raw) && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                    submitCli();
#endif
            });

            var runBtn = CreateButton(cliRow, "Run", submitCli, AccentColor, 28f);
            SetFixedWidth(runBtn.gameObject, 46f);
        }

        public void MarkDirty() => _dataDirty = true;

        public void Refresh()
        {
            var buf = DebugLogBuffer.Instance;
            if (_logBtnText != null) _logBtnText.text = $"I:{buf.LogCount}";
            if (_warnBtnText != null) _warnBtnText.text = $"W:{buf.WarningCount}";
            if (_errBtnText != null) _errBtnText.text = $"E:{buf.ErrorCount}";

            var channels = buf.GetDiscoveredChannels();
            if (channels.Length != _lastChannelCount)
            {
                _lastChannelCount = channels.Length;
                RebuildChannelPills(channels);
            }

            int latestSeq = buf.LatestSequenceId;
            if (_dataDirty || latestSeq != _lastSeenSeqId)
            {
                int delta = _lastSeenSeqId >= 0 ? Mathf.Max(0, latestSeq - _lastSeenSeqId) : 0;
                _dataDirty = false;
                _lastSeenSeqId = latestSeq;

                RebuildFilteredMetrics();
                if (_autoScroll)
                {
                    _unseenWhilePaused = 0;
                    SnapToBottom();
                }
                else if (delta > 0)
                {
                    _unseenWhilePaused += delta;
                }
                UpdateNewLogsPill();
                UpdateVisibleRows(forceRebind: true);
            }
            else
            {
                UpdateVisibleRows(forceRebind: false);
            }
        }

        private void RebuildChannelPills(string[] channels)
        {
            for (int i = _channelBarContent.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(_channelBarContent.GetChild(i).gameObject);

            bool allActive = string.IsNullOrEmpty(_isolatedChannel) && _mutedChannels.Count == 0;
            var allBtn = CreateButton(_channelBarContent, "All", () =>
            {
                _isolatedChannel = null;
                _mutedChannels.Clear();
                RebuildChannelPills(DebugLogBuffer.Instance.GetDiscoveredChannels());
                MarkDirty();
                Refresh();
            }, allActive ? new Color(0.18f, 0.30f, 0.52f, 1f) : RowColor, 20f);
            SetFixedWidth(allBtn.gameObject, 34f);

            for (int i = 0; i < channels.Length; i++)
            {
                string ch = channels[i];
                bool isolated = string.Equals(_isolatedChannel, ch, StringComparison.OrdinalIgnoreCase);
                bool muted = _mutedChannels.Contains(ch);
                Color col = isolated ? new Color(0.18f, 0.30f, 0.52f, 1f) : (muted ? new Color(0.28f, 0.14f, 0.16f, 1f) : RowColor);
                string lbl = muted ? $"~{ch}" : ch;

                var b = CreateButton(_channelBarContent, lbl, () =>
                {
                    if (isolated) _isolatedChannel = null;
                    else
                    {
                        _mutedChannels.Remove(ch);
                        _isolatedChannel = ch;
                    }
                    RebuildChannelPills(DebugLogBuffer.Instance.GetDiscoveredChannels());
                    MarkDirty();
                    Refresh();
                }, col, 20f);
                SetFixedWidth(b.gameObject, Mathf.Clamp(lbl.Length * 7.5f + 16f, 40f, 110f));
            }
        }

        private void RebuildFilteredMetrics()
        {
            DebugLogBuffer.Instance.CopyFilteredTo(
                _filtered, _showLog, _showWarning, _showError, _searchQuery,
                _collapse, _useRegex, _caseSensitive, _isolatedChannel, _mutedChannels);

            _rowTopY.Clear();
            _rowHeights.Clear();

            float y = 4f;
            for (int i = 0; i < _filtered.Count; i++)
            {
                bool isExpanded = _filtered[i].SequenceId == _expandedSeqId;
                float h = isExpanded ? ExpandedRowHeight : CollapsedRowHeight;
                _rowTopY.Add(y);
                _rowHeights.Add(h);
                y += h + RowSpacing;
            }

            _totalContentHeight = Mathf.Max(y + 4f, _viewport.rect.height);
            _content.sizeDelta = new Vector2(0f, _totalContentHeight);
        }

        private void OnScrolled()
        {
            float vpHeight = _viewport.rect.height;
            float maxScroll = Mathf.Max(0f, _totalContentHeight - vpHeight);
            if (maxScroll > 8f)
            {
                float curY = _content.anchoredPosition.y;
                bool nearBottom = curY >= maxScroll - 24f;
                if (_autoScroll && !nearBottom)
                {
                    _autoScroll = false;
                    UpdateAutoScrollVisual();
                }
                else if (!_autoScroll && nearBottom)
                {
                    _autoScroll = true;
                    _unseenWhilePaused = 0;
                    UpdateAutoScrollVisual();
                    UpdateNewLogsPill();
                }
            }

            UpdateVisibleRows(forceRebind: false);
        }

        private void SnapToBottom()
        {
            float vpHeight = _viewport.rect.height;
            float maxScroll = Mathf.Max(0f, _totalContentHeight - vpHeight);
            _content.anchoredPosition = new Vector2(0f, maxScroll);
            UpdateNewLogsPill();
        }

        private void UpdateAutoScrollVisual()
        {
            if (_autoScrollBtn != null)
            {
                _autoScrollBtn.GetComponent<Image>().color = _autoScroll
                    ? new Color(0.18f, 0.30f, 0.52f, 1f)
                    : new Color(0.145f, 0.153f, 0.173f, 1f);
                _autoScrollBtn.GetComponentInChildren<Text>().color = _autoScroll ? Color.white : MutedTextColor;
            }
        }

        private void UpdateNewLogsPill()
        {
            if (_newLogsPillObj == null) return;
            bool show = !_autoScroll && _unseenWhilePaused > 0;
            if (_newLogsPillObj.activeSelf != show) _newLogsPillObj.SetActive(show);
            if (show && _newLogsPillText != null)
                _newLogsPillText.text = $"↓ {_unseenWhilePaused} new";
        }

        private void UpdateVisibleRows(bool forceRebind)
        {
            float scrollY = _content.anchoredPosition.y;
            if (!forceRebind && Mathf.Abs(scrollY - _lastViewportScrollY) < 4f)
                return;
            _lastViewportScrollY = scrollY;

            int count = _filtered.Count;
            if (count == 0)
            {
                for (int i = 0; i < _pool.Count; i++)
                    if (_pool[i].Root.gameObject.activeSelf) _pool[i].Root.gameObject.SetActive(false);
                return;
            }

            float vpHeight = Mathf.Max(200f, _viewport.rect.height);
            float viewTop = Mathf.Max(0f, scrollY - 80f);
            float viewBottom = scrollY + vpHeight + 80f;

            int first = FindFirstVisibleIndex(viewTop);
            int last = first;
            while (last < count && _rowTopY[last] <= viewBottom) last++;

            int needed = Mathf.Max(0, last - first);
            while (_pool.Count < needed)
                _pool.Add(CreateRecycledRow());

            for (int p = 0; p < _pool.Count; p++)
            {
                var row = _pool[p];
                if (p >= needed)
                {
                    if (row.Root.gameObject.activeSelf) row.Root.gameObject.SetActive(false);
                    row.BoundIndex = -1;
                    continue;
                }

                int dataIdx = first + p;
                if (!row.Root.gameObject.activeSelf) row.Root.gameObject.SetActive(true);

                row.Root.anchoredPosition = new Vector2(0f, -_rowTopY[dataIdx]);
                row.Root.sizeDelta = new Vector2(-8f, _rowHeights[dataIdx]);

                if (forceRebind || row.BoundIndex != dataIdx)
                    BindRow(row, dataIdx);
            }
        }

        private int FindFirstVisibleIndex(float targetY)
        {
            int lo = 0, hi = _rowTopY.Count - 1, ans = 0;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (_rowTopY[mid] + _rowHeights[mid] >= targetY) { ans = mid; hi = mid - 1; }
                else lo = mid + 1;
            }
            return ans;
        }

        private RecycledRow CreateRecycledRow()
        {
            var root = CreateRect("LogRow", _content);
            root.anchorMin = new Vector2(0f, 1f);
            root.anchorMax = new Vector2(1f, 1f);
            root.pivot = new Vector2(0.5f, 1f);
            root.sizeDelta = new Vector2(-8f, CollapsedRowHeight);

            var bg = AddRoundedImage(root, RowColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            var btn = root.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.colors = ButtonColors(RowColor);

            var vlg = root.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(4, 6, 3, 3);
            vlg.spacing = 4f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;

            // Summary strip with sleek 3px vertical semantic indicator bar
            var top = CreateRect("Summary", root);
            SetFixedHeight(top.gameObject, 24f);
            var thlg = top.gameObject.AddComponent<HorizontalLayoutGroup>();
            thlg.spacing = 6f;
            thlg.childAlignment = TextAnchor.MiddleLeft;
            thlg.childControlHeight = true;
            thlg.childControlWidth = true;
            thlg.childForceExpandHeight = false;
            thlg.childForceExpandWidth = false;

            var badgeRect = CreateRect("Badge", top);
            var bLe = badgeRect.gameObject.AddComponent<LayoutElement>();
            bLe.minWidth = 3f; bLe.preferredWidth = 3f; bLe.preferredHeight = 18f;
            var badgeBg = AddFlatImage(badgeRect, AccentColor, raycastTarget: false);
            var badgeTxt = CreateText("Icon", top, "●", 9, FontStyle.Bold, MutedTextColor);
            badgeTxt.alignment = TextAnchor.MiddleCenter;
            badgeTxt.resizeTextForBestFit = false;
            SetFixedWidth(badgeTxt.gameObject, 12f);

            var msgTxt = CreateText("Msg", top, string.Empty, 11, FontStyle.Normal, TextColor);
            msgTxt.alignment = TextAnchor.MiddleLeft;
            msgTxt.resizeTextForBestFit = false;
            msgTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
            msgTxt.verticalOverflow = VerticalWrapMode.Truncate;
            var msgLe = msgTxt.gameObject.AddComponent<LayoutElement>();
            msgLe.flexibleWidth = 1f;
            msgLe.preferredHeight = 24f;

            var pillRect = CreateRect("CollapsePill", top);
            var pLe = pillRect.gameObject.AddComponent<LayoutElement>();
            pLe.minWidth = 26f; pLe.preferredWidth = 34f; pLe.preferredHeight = 18f;
            AddRoundedImage(pillRect, RowAltColor, DebugSkin.Active.Rounded4, raycastTarget: false);
            var pillTxt = CreateText("Count", pillRect, "1", 10, FontStyle.Bold, TextColor);
            pillTxt.alignment = TextAnchor.MiddleCenter;
            pillTxt.resizeTextForBestFit = false;
            FullAnchor(pillTxt.rectTransform);

            // Inline Expanded Area with ITS OWN ScrollRect (never truncates 40-line stacktraces!)
            var exp = CreateRect("Expanded", root);
            exp.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            AddRoundedImage(exp, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(exp, BorderColor);
            var evlg = exp.gameObject.AddComponent<VerticalLayoutGroup>();
            evlg.padding = new RectOffset(6, 6, 4, 4);
            evlg.spacing = 4f;
            evlg.childControlHeight = true;
            evlg.childControlWidth = true;
            evlg.childForceExpandHeight = false;
            evlg.childForceExpandWidth = true;

            var stackScrollHost = CreateRect("StackScroll", exp);
            stackScrollHost.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            var stackSr = stackScrollHost.gameObject.AddComponent<ScrollRect>();
            stackSr.horizontal = false;
            stackSr.scrollSensitivity = 24f;
            var stackVp = CreateRect("Vp", stackScrollHost);
            FullAnchor(stackVp);
            stackVp.gameObject.AddComponent<RectMask2D>();
            var stackContent = CreateRect("Content", stackVp);
            stackContent.anchorMin = new Vector2(0f, 1f);
            stackContent.anchorMax = new Vector2(1f, 1f);
            stackContent.pivot = new Vector2(0.5f, 1f);
            stackContent.anchoredPosition = Vector2.zero;
            stackContent.sizeDelta = Vector2.zero;
            var sVlg = stackContent.gameObject.AddComponent<VerticalLayoutGroup>();
            sVlg.childControlHeight = true; sVlg.childControlWidth = true; sVlg.childForceExpandWidth = true;
            stackContent.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var stackTxt = CreateText("Stack", stackContent, string.Empty, 10, FontStyle.Normal, new Color(0.80f, 0.86f, 0.94f, 1f));
            stackTxt.alignment = TextAnchor.UpperLeft;
            stackTxt.resizeTextForBestFit = false;
            stackSr.viewport = stackVp;
            stackSr.content = stackContent;

            // Inline Action Buttons: Copy | Filter Same | Mute Tag | Open IDE (Editor)
            var actRow = CreateRect("RowActions", exp);
            SetFixedHeight(actRow.gameObject, 24f);
            var ahlg = actRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            ahlg.spacing = 4f;
            ahlg.childControlHeight = true;
            ahlg.childControlWidth = true;
            ahlg.childForceExpandHeight = true;
            ahlg.childForceExpandWidth = true;

            var copyBtn = CreateButton(actRow, "Copy", null, AccentColor, 22f);
            var filterBtn = CreateButton(actRow, "Filter Same", null, RowAltColor, 22f);
            var muteBtn = CreateButton(actRow, "Mute Tag", null, RowAltColor, 22f);
            Button ideBtn = null;
#if UNITY_EDITOR
            ideBtn = CreateButton(actRow, "Open IDE", null, SuccessColor, 22f);
#endif
            exp.gameObject.SetActive(false);

            return new RecycledRow
            {
                Root = root,
                BgImage = bg,
                TypeBadgeBg = badgeBg,
                TypeBadgeText = badgeTxt,
                MessageText = msgTxt,
                CollapsePillObj = pillRect.gameObject,
                CollapsePillText = pillTxt,
                RowButton = btn,
                ExpandedAreaObj = exp.gameObject,
                StackTraceText = stackTxt,
                CopyRowButton = copyBtn,
                FilterSameButton = filterBtn,
                MuteChannelButton = muteBtn,
                OpenIdeButton = ideBtn
            };
        }

        private void BindRow(RecycledRow row, int dataIdx)
        {
            row.BoundIndex = dataIdx;
            var entry = _filtered[dataIdx];
            bool expanded = entry.SequenceId == _expandedSeqId;

            Color typeColor = entry.Type == LogType.Log ? MutedTextColor : (entry.Type == LogType.Warning ? WarningColor : DangerColor);
            string iconChar = entry.Type == LogType.Log ? "●" : (entry.Type == LogType.Warning ? "▲" : "×");

            row.BgImage.color = expanded ? HeaderColor : ((dataIdx & 1) == 0 ? new Color(0.115f, 0.120f, 0.135f, 1f) : new Color(0.135f, 0.142f, 0.160f, 1f));
            row.TypeBadgeBg.color = typeColor;
            row.TypeBadgeText.text = iconChar;
            row.TypeBadgeText.color = typeColor;

            string prefix = _showTimestamps ? $"[{entry.Timestamp}] " : string.Empty;
            string preview = prefix + entry.Condition;
            if (!expanded && preview.Length > 96) preview = preview.Substring(0, 96) + "...";
            row.MessageText.text = preview;
            row.MessageText.color = entry.Type == LogType.Log ? TextColor : (entry.Type == LogType.Warning ? WarningColor : new Color(1f, 0.54f, 0.54f));

            bool showPill = _collapse && entry.CollapseCount > 1;
            if (row.CollapsePillObj.activeSelf != showPill) row.CollapsePillObj.SetActive(showPill);
            if (showPill) row.CollapsePillText.text = entry.CollapseCount > 999 ? "999+" : entry.CollapseCount.ToString();

            if (row.ExpandedAreaObj.activeSelf != expanded) row.ExpandedAreaObj.SetActive(expanded);

            if (expanded)
            {
                row.StackTraceText.text = string.IsNullOrEmpty(entry.StackTrace)
                    ? entry.Condition
                    : $"{entry.Condition}\n\n{entry.StackTrace}";

                var captured = entry;
                row.CopyRowButton.onClick.RemoveAllListeners();
                row.CopyRowButton.onClick.AddListener(() =>
                {
                    GUIUtility.systemCopyBuffer = $"[{captured.Timestamp}] [{captured.Type}] {captured.Condition}\n{captured.StackTrace}";
                    _showStatus?.Invoke("Copied log + stacktrace.");
                });

                row.FilterSameButton.onClick.RemoveAllListeners();
                row.FilterSameButton.onClick.AddListener(() =>
                {
                    string q = captured.Condition.Length > 36 ? captured.Condition.Substring(0, 36) : captured.Condition;
                    _searchQuery = q;
                    if (_searchInput != null) _searchInput.SetTextWithoutNotify(q);
                    MarkDirty();
                    Refresh();
                });

                bool hasChannel = !string.IsNullOrEmpty(captured.Channel);
                row.MuteChannelButton.gameObject.SetActive(hasChannel);
                if (hasChannel)
                {
                    row.MuteChannelButton.GetComponentInChildren<Text>().text = $"Mute [{captured.Channel}]";
                    row.MuteChannelButton.onClick.RemoveAllListeners();
                    row.MuteChannelButton.onClick.AddListener(() =>
                    {
                        _mutedChannels.Add(captured.Channel);
                        if (string.Equals(_isolatedChannel, captured.Channel, StringComparison.OrdinalIgnoreCase))
                            _isolatedChannel = null;
                        RebuildChannelPills(DebugLogBuffer.Instance.GetDiscoveredChannels());
                        MarkDirty();
                        Refresh();
                    });
                }

#if UNITY_EDITOR
                if (row.OpenIdeButton != null)
                {
                    row.OpenIdeButton.onClick.RemoveAllListeners();
                    row.OpenIdeButton.onClick.AddListener(() => TryOpenInIde(captured.StackTrace));
                }
#endif
            }

            row.RowButton.onClick.RemoveAllListeners();
            int seqId = entry.SequenceId;
            row.RowButton.onClick.AddListener(() =>
            {
                _expandedSeqId = _expandedSeqId == seqId ? -1 : seqId;
                _autoScroll = false;
                UpdateAutoScrollVisual();
                RebuildFilteredMetrics();
                UpdateVisibleRows(forceRebind: true);
            });
        }

#if UNITY_EDITOR
        private static readonly Regex s_StackFileRegex = new(@"\(at\s+([^:()]+):(\d+)\)", RegexOptions.Compiled);

        private void TryOpenInIde(string stackTrace)
        {
            if (string.IsNullOrEmpty(stackTrace)) return;
            var matches = s_StackFileRegex.Matches(stackTrace);
            for (int i = 0; i < matches.Count; i++)
            {
                string path = matches[i].Groups[1].Value;
                if (path.Contains("LogService.cs") || path.Contains("DebugLogBuffer.cs")) continue;
                if (int.TryParse(matches[i].Groups[2].Value, out int line))
                {
                    UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(path, line);
                    _showStatus?.Invoke($"Opened {System.IO.Path.GetFileName(path)}:{line}");
                    return;
                }
            }
            _showStatus?.Invoke("No user source file found in stacktrace.");
        }
#endif

        private static DebugCommandInputAutocomplete AttachAutocomplete(InputField input, RectTransform popupDrawer)
        {
            var suggestion = CreateText("Suggestion", input.transform, string.Empty, 11, FontStyle.Normal, new Color(0.55f, 0.68f, 0.85f, 0.42f));
            suggestion.alignment = TextAnchor.MiddleLeft;
            suggestion.resizeTextForBestFit = false;
            suggestion.horizontalOverflow = HorizontalWrapMode.Overflow;
            FullAnchor(suggestion.rectTransform);
            suggestion.rectTransform.offsetMin = new Vector2(8f, 2f);
            suggestion.rectTransform.offsetMax = new Vector2(-8f, -2f);
            suggestion.transform.SetAsFirstSibling();

            var ac = input.gameObject.AddComponent<DebugCommandInputAutocomplete>();
            ac.Input = input;
            ac.SuggestionText = suggestion;
            ac.PopupDrawer = popupDrawer;
            ac.CommandUsagesProvider = DebugCommandRegistry.GetAllCliUsages;
            return ac;
        }
    }
}
#endif
