#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Unity Editor Console-authentic pure uGUI Runtime Console Tab:
    /// - Captures logs from frame 0 (BeforeSceneLoad) identically to Unity Editor Console
    /// - 5,000-entry 0-GC virtualized 2-line log list:
    ///     Line 1: [HH:mm:ss] First line of message (RichText color-safe, never cuts mid-tag!)
    ///     Line 2: Primary caller stack frame (Class:Method (at file:line)) in muted grey
    /// - Authentic Unity Editor icons (i / ▲ / !), dark zebra rows, Unity selection blue (#2C5D87), double-click to Open IDE
    /// - Dedicated resizable Bottom Detail &amp; StackTrace Pane with draggable splitter bar + Copy / Filter Same / Mute Tag / Open IDE
    /// - Default Collapse = OFF (chronological like Unity Editor), 1-tap toggle Collapse / Time / AutoScroll / Regex / Case / Channels
    /// - Bottom CLI bar with Touch-Clickable Autocomplete Popup Drawer, History &amp; ';' chaining
    /// </summary>
    internal sealed class DebugConsoleTab
    {
        private const float RowHeight = 42f;
        private const float RowSpacing = 1f;
        private const float DefaultDetailHeight = 148f;
        private const float MinDetailHeight = 68f;
        private const float MaxDetailHeight = 360f;
        private const float CollapsedDetailHeight = 26f;

        private static readonly Color EditorRowEven = new Color(0.155f, 0.160f, 0.175f, 1f);
        private static readonly Color EditorRowOdd = new Color(0.173f, 0.179f, 0.196f, 1f);
        private static readonly Color EditorRowSelected = new Color(0.173f, 0.365f, 0.529f, 1f);
        private static readonly Color EditorCallerColor = new Color(0.58f, 0.62f, 0.69f, 1f);
        private static readonly Color EditorInfoIconBg = new Color(0.76f, 0.79f, 0.84f, 1f);
        private static readonly Color EditorWarnIconBg = new Color(0.95f, 0.74f, 0.22f, 1f);
        private static readonly Color EditorErrorIconBg = new Color(0.88f, 0.28f, 0.28f, 1f);

        private sealed class ConsoleSplitterDragger : MonoBehaviour, IDragHandler
        {
            public LayoutElement DetailLayout;
            public Func<bool> IsCollapsed;
            public Action<float> OnHeightChanged;

            public void OnDrag(PointerEventData eventData)
            {
                if (DetailLayout == null || (IsCollapsed != null && IsCollapsed())) return;
                float scale = 1f;
                var canvas = GetComponentInParent<Canvas>();
                if (canvas != null && canvas.scaleFactor > 0.01f) scale = canvas.scaleFactor;
                float next = Mathf.Clamp(DetailLayout.preferredHeight + (eventData.delta.y / scale), MinDetailHeight, MaxDetailHeight);
                DetailLayout.preferredHeight = next;
                OnHeightChanged?.Invoke(next);
            }
        }

        private sealed class RecycledRow
        {
            public RectTransform Root;
            public Image BgImage;
            public Image IconCircleBg;
            public Text IconCharText;
            public Text Line1Text;
            public Text Line2Text;
            public GameObject CollapsePillObj;
            public Text CollapsePillText;
            public Button RowButton;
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

        // Dedicated Unity-Editor-style bottom detail pane
        private readonly LayoutElement _detailLayout;
        private readonly GameObject _detailBodyObj;
        private readonly Text _detailHeaderText;
        private readonly Text _detailStackText;
        private readonly ScrollRect _detailScrollRect;
        private readonly Button _detailCollapseBtn;
        private readonly Button _detailCopyBtn;
        private readonly Button _detailFilterBtn;
        private readonly Button _detailMuteBtn;
        private readonly Button _detailIdeBtn;

        private readonly List<DebugLogEntry> _filtered = new(256);
        private readonly List<RecycledRow> _pool = new(32);
        private readonly HashSet<string> _mutedChannels = new(StringComparer.OrdinalIgnoreCase);

        private bool _showLog = true;
        private bool _showWarning = true;
        private bool _showError = true;
        private bool _collapse = false; // Matches Unity Editor Console default (chronological)
        private bool _autoScroll = true;
        private bool _useRegex;
        private bool _caseSensitive;
        private bool _showTimestamps = true;
        private bool _detailCollapsed = false;
        private float _savedDetailHeight = DefaultDetailHeight;
        private string _searchQuery = string.Empty;
        private string _isolatedChannel;
        private int _selectedSeqId = -1;
        private DebugLogEntry _selectedEntry;
        private int _lastClickedSeqId = -1;
        private float _lastClickUnscaledTime = -10f;
        private float _totalContentHeight;
        private int _lastSeenSeqId = -1;
        private int _lastChannelCount = -1;
        private int _unseenWhilePaused;
        private bool _dataDirty = true;
        private float _lastViewportScrollY = -9999f;

        private static readonly Regex s_StackFileRegex = new(@"\(at\s+([^:()]+):(\d+)\)", RegexOptions.Compiled);

        public DebugConsoleTab(RectTransform pageRoot, Action<string> showStatus)
        {
            _showStatus = showStatus;

            var vlg = pageRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 4f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;

            Color activeToggleBg = new Color(0.18f, 0.30f, 0.52f, 1f);
            Color inactiveToggleBg = new Color(0.145f, 0.153f, 0.173f, 1f);

            // 1. Toolbar Row 1: Clear | Collapse | Time | ↓ | i N | ▲ N | ! N
            var topBar = CreateRect("ConsoleTopBar", pageRoot);
            SetFixedHeight(topBar.gameObject, 28f);
            var thlg = topBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            thlg.spacing = 3f;
            thlg.childControlHeight = true;
            thlg.childControlWidth = true;
            thlg.childForceExpandHeight = true;
            thlg.childForceExpandWidth = false;

            var clearBtn = CreateButton(topBar, "Clear", () =>
            {
                DebugLogBuffer.Instance.Clear();
                _selectedSeqId = -1;
                _selectedEntry = null;
                _unseenWhilePaused = 0;
                RefreshDetailPane();
                MarkDirty();
                Refresh();
            }, RowAltColor, 26f);
            SetFixedWidth(clearBtn.gameObject, 44f);

            Button colBtn = null, tsBtn = null;
            colBtn = CreateButton(topBar, "Collapse", () =>
            {
                _collapse = !_collapse;
                colBtn.GetComponent<Image>().color = _collapse ? activeToggleBg : inactiveToggleBg;
                colBtn.GetComponentInChildren<Text>().color = _collapse ? Color.white : MutedTextColor;
                MarkDirty();
                Refresh();
            }, _collapse ? activeToggleBg : inactiveToggleBg, 26f);
            colBtn.GetComponentInChildren<Text>().color = _collapse ? Color.white : MutedTextColor;
            SetFixedWidth(colBtn.gameObject, 58f);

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

            Color activeFilterBg = new Color(0.20f, 0.215f, 0.245f, 1f);
            Button logBtn = null, warnBtn = null, errBtn = null;
            logBtn = CreateButton(topBar, "i 0", () =>
            {
                _showLog = !_showLog;
                logBtn.GetComponent<Image>().color = _showLog ? activeFilterBg : inactiveToggleBg;
                _logBtnText.color = _showLog ? TextColor : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeFilterBg, 26f);
            _logBtnText = logBtn.GetComponentInChildren<Text>();
            _logBtnText.color = TextColor;

            warnBtn = CreateButton(topBar, "▲ 0", () =>
            {
                _showWarning = !_showWarning;
                warnBtn.GetComponent<Image>().color = _showWarning ? activeFilterBg : inactiveToggleBg;
                _warnBtnText.color = _showWarning ? WarningColor : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeFilterBg, 26f);
            _warnBtnText = warnBtn.GetComponentInChildren<Text>();
            _warnBtnText.color = WarningColor;

            errBtn = CreateButton(topBar, "! 0", () =>
            {
                _showError = !_showError;
                errBtn.GetComponent<Image>().color = _showError ? activeFilterBg : inactiveToggleBg;
                _errBtnText.color = _showError ? DangerColor : MutedTextColor;
                MarkDirty();
                Refresh();
            }, activeFilterBg, 26f);
            _errBtnText = errBtn.GetComponentInChildren<Text>();
            _errBtnText.color = DangerColor;

            // 2. Toolbar Row 2: Search Input (!exclude) | .* Regex | Aa Case | CopyE | Save
            var searchBar = CreateRect("ConsoleSearchBar", pageRoot);
            SetFixedHeight(searchBar.gameObject, 26f);
            var shlg = searchBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            shlg.spacing = 4f;
            shlg.childControlHeight = true;
            shlg.childControlWidth = true;
            shlg.childForceExpandHeight = true;
            shlg.childForceExpandWidth = false;

            _searchInput = CreateInput(searchBar, string.Empty, "Search logs (!exclude, regex)...", 26f);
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
            SetFixedHeight(chHost.gameObject, 22f);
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

            // 4. Top Pane: Virtualized 2-Line Unity Editor Style Log List
            var scrollHost = CreateRect("ConsoleScroll", pageRoot);
            var scrollLe = scrollHost.gameObject.AddComponent<LayoutElement>();
            scrollLe.minHeight = 96f;
            scrollLe.flexibleHeight = 1f;
            AddRoundedImage(scrollHost, new Color(0.135f, 0.140f, 0.153f, 1f), DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(scrollHost, BorderColor);

            _scrollRect = scrollHost.gameObject.AddComponent<ScrollRect>();
            _scrollRect.horizontal = false;
            _scrollRect.vertical = true;
            _scrollRect.scrollSensitivity = 36f;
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

            // Floating "↓ N new" pill at bottom-right of Log List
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
            pillRect.sizeDelta = new Vector2(100f, 24f);
            _newLogsPillObj = pillBtn.gameObject;
            _newLogsPillText = pillBtn.GetComponentInChildren<Text>();
            _newLogsPillObj.SetActive(false);

            // 5. Draggable Splitter Handle (like Unity Editor Console horizontal divider!)
            var splitter = CreateRect("ConsoleSplitter", pageRoot);
            SetFixedHeight(splitter.gameObject, 8f);
            AddFlatImage(splitter, new Color(0.22f, 0.24f, 0.28f, 1f), raycastTarget: true);
            var gripTxt = CreateText("Grip", splitter, "═══", 8, FontStyle.Bold, MutedTextColor);
            gripTxt.alignment = TextAnchor.MiddleCenter;
            gripTxt.resizeTextForBestFit = false;
            FullAnchor(gripTxt.rectTransform);
            var splitterDragger = splitter.gameObject.AddComponent<ConsoleSplitterDragger>();

            // 6. Dedicated Unity-Editor-Style Bottom Detail / StackTrace Pane
            var detailHost = CreateRect("ConsoleDetailPane", pageRoot);
            _detailLayout = detailHost.gameObject.AddComponent<LayoutElement>();
            _detailLayout.minHeight = CollapsedDetailHeight;
            _detailLayout.preferredHeight = DefaultDetailHeight;
            _detailLayout.flexibleHeight = 0f;
            AddRoundedImage(detailHost, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(detailHost, BorderColor);
            var dVlg = detailHost.gameObject.AddComponent<VerticalLayoutGroup>();
            dVlg.padding = new RectOffset(6, 6, 3, 4);
            dVlg.spacing = 4f;
            dVlg.childControlHeight = true;
            dVlg.childControlWidth = true;
            dVlg.childForceExpandHeight = false;
            dVlg.childForceExpandWidth = true;

            splitterDragger.DetailLayout = _detailLayout;
            splitterDragger.IsCollapsed = () => _detailCollapsed;
            splitterDragger.OnHeightChanged = h => _savedDetailHeight = h;

            // Detail Header + Action Buttons
            var detailHeader = CreateRect("DetailHeader", detailHost);
            SetFixedHeight(detailHeader.gameObject, 22f);
            var dhlg = detailHeader.gameObject.AddComponent<HorizontalLayoutGroup>();
            dhlg.spacing = 4f;
            dhlg.childControlHeight = true;
            dhlg.childControlWidth = true;
            dhlg.childForceExpandHeight = true;
            dhlg.childForceExpandWidth = false;

            _detailCollapseBtn = CreateButton(detailHeader, "▾", ToggleDetailCollapsed, RowAltColor, 20f);
            SetFixedWidth(_detailCollapseBtn.gameObject, 22f);

            _detailHeaderText = CreateText("DetailTitle", detailHeader, "Select a log entry to inspect full message & stacktrace", 10, FontStyle.Bold, MutedTextColor);
            _detailHeaderText.alignment = TextAnchor.MiddleLeft;
            _detailHeaderText.resizeTextForBestFit = false;
            _detailHeaderText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _detailHeaderText.verticalOverflow = VerticalWrapMode.Truncate;
            _detailHeaderText.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            _detailCopyBtn = CreateButton(detailHeader, "Copy", OnCopySelected, AccentColor, 20f);
            SetFixedWidth(_detailCopyBtn.gameObject, 44f);
            _detailFilterBtn = CreateButton(detailHeader, "Filter", OnFilterSameSelected, RowAltColor, 20f);
            SetFixedWidth(_detailFilterBtn.gameObject, 44f);
            _detailMuteBtn = CreateButton(detailHeader, "Mute", OnMuteSelectedChannel, RowAltColor, 20f);
            SetFixedWidth(_detailMuteBtn.gameObject, 66f);
#if UNITY_EDITOR
            _detailIdeBtn = CreateButton(detailHeader, "Open IDE", OnOpenSelectedInIde, SuccessColor, 20f);
            SetFixedWidth(_detailIdeBtn.gameObject, 64f);
#endif

            // Detail Scrollable Body
            var detailBody = CreateRect("DetailBody", detailHost);
            detailBody.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            _detailBodyObj = detailBody.gameObject;

            _detailScrollRect = detailBody.gameObject.AddComponent<ScrollRect>();
            _detailScrollRect.horizontal = false;
            _detailScrollRect.vertical = true;
            _detailScrollRect.scrollSensitivity = 28f;
            _detailScrollRect.movementType = ScrollRect.MovementType.Clamped;

            var dVp = CreateRect("Vp", detailBody);
            FullAnchor(dVp);
            dVp.gameObject.AddComponent<RectMask2D>();

            var dContent = CreateRect("Content", dVp);
            dContent.anchorMin = new Vector2(0f, 1f);
            dContent.anchorMax = new Vector2(1f, 1f);
            dContent.pivot = new Vector2(0.5f, 1f);
            dContent.anchoredPosition = Vector2.zero;
            dContent.sizeDelta = Vector2.zero;
            var dcVlg = dContent.gameObject.AddComponent<VerticalLayoutGroup>();
            dcVlg.padding = new RectOffset(4, 4, 2, 4);
            dcVlg.childControlHeight = true;
            dcVlg.childControlWidth = true;
            dcVlg.childForceExpandWidth = true;
            dContent.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _detailStackText = CreateText("StackText", dContent, string.Empty, 10, FontStyle.Normal, new Color(0.84f, 0.88f, 0.94f, 1f));
            _detailStackText.alignment = TextAnchor.UpperLeft;
            _detailStackText.resizeTextForBestFit = false;
            _detailStackText.supportRichText = true;
            _detailScrollRect.viewport = dVp;
            _detailScrollRect.content = dContent;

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

            // 7. Bottom CLI Bar (Mobile Touch Popup + History + Run)
            var cliRow = CreateRect("ConsoleCliRow", pageRoot);
            SetFixedHeight(cliRow.gameObject, 28f);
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
            }, RowAltColor, 26f);
            SetFixedWidth(histBtn.gameObject, 26f);

            _cliInput = CreateInput(cliRow, string.Empty, "> Command ('help', 'cmd1; cmd2', 'macro')...", 26f);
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

            var runBtn = CreateButton(cliRow, "Run", submitCli, AccentColor, 26f);
            SetFixedWidth(runBtn.gameObject, 46f);

            RefreshDetailPane();
        }

        public void MarkDirty() => _dataDirty = true;

        public void Refresh()
        {
            var buf = DebugLogBuffer.Instance;
            if (_logBtnText != null) _logBtnText.text = $"i {buf.LogCount}";
            if (_warnBtnText != null) _warnBtnText.text = $"▲ {buf.WarningCount}";
            if (_errBtnText != null) _errBtnText.text = $"! {buf.ErrorCount}";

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

        private void ToggleDetailCollapsed()
        {
            _detailCollapsed = !_detailCollapsed;
            _detailBodyObj.SetActive(!_detailCollapsed);
            _detailLayout.preferredHeight = _detailCollapsed ? CollapsedDetailHeight : _savedDetailHeight;
            _detailCollapseBtn.GetComponentInChildren<Text>().text = _detailCollapsed ? "▴" : "▾";
        }

        private void RefreshDetailPane()
        {
            bool hasSelection = _selectedEntry != null;
            _detailCopyBtn.gameObject.SetActive(hasSelection);
            _detailFilterBtn.gameObject.SetActive(hasSelection);
            bool hasChannel = hasSelection && !string.IsNullOrEmpty(_selectedEntry.Channel);
            _detailMuteBtn.gameObject.SetActive(hasChannel);
            if (hasChannel)
                _detailMuteBtn.GetComponentInChildren<Text>().text = $"Mute [{_selectedEntry.Channel}]";
#if UNITY_EDITOR
            if (_detailIdeBtn != null)
                _detailIdeBtn.gameObject.SetActive(hasSelection && !string.IsNullOrEmpty(_selectedEntry.StackTrace));
#endif

            if (!hasSelection)
            {
                _detailHeaderText.text = "Select a log entry to inspect full message & stacktrace";
                _detailHeaderText.color = MutedTextColor;
                _detailStackText.text = string.Empty;
                return;
            }

            string chSuffix = hasChannel ? $"  [{_selectedEntry.Channel}]" : string.Empty;
            _detailHeaderText.text = $"[{_selectedEntry.Timestamp}]  {_selectedEntry.Type}{chSuffix}";
            _detailHeaderText.color = _selectedEntry.Type == LogType.Log
                ? TextColor
                : (_selectedEntry.Type == LogType.Warning ? WarningColor : DangerColor);

            _detailStackText.text = FormatDetailStackText(_selectedEntry);
            _detailScrollRect.verticalNormalizedPosition = 1f;
        }

        private static string FormatDetailStackText(DebugLogEntry entry)
        {
            if (string.IsNullOrEmpty(entry.StackTrace))
                return entry.Condition;

            // Highlight (at path:line) in Unity Editor Console hyperlink blue
            string highlightedStack = s_StackFileRegex.Replace(
                entry.StackTrace,
                "<color=#6CB4EE>(at $1:$2)</color>");
            return $"{entry.Condition}\n\n<color=#AEB7C4>{highlightedStack}</color>";
        }

        private void OnCopySelected()
        {
            if (_selectedEntry == null) return;
            GUIUtility.systemCopyBuffer = $"[{_selectedEntry.Timestamp}] [{_selectedEntry.Type}] {_selectedEntry.Condition}\n{_selectedEntry.StackTrace}";
            _showStatus?.Invoke("Copied log + stacktrace.");
        }

        private void OnFilterSameSelected()
        {
            if (_selectedEntry == null) return;
            string src = _selectedEntry.FirstLine ?? _selectedEntry.Condition ?? string.Empty;
            string q = src.Length > 36 ? src.Substring(0, 36) : src;
            _searchQuery = q;
            if (_searchInput != null) _searchInput.SetTextWithoutNotify(q);
            MarkDirty();
            Refresh();
        }

        private void OnMuteSelectedChannel()
        {
            if (_selectedEntry == null || string.IsNullOrEmpty(_selectedEntry.Channel)) return;
            _mutedChannels.Add(_selectedEntry.Channel);
            if (string.Equals(_isolatedChannel, _selectedEntry.Channel, StringComparison.OrdinalIgnoreCase))
                _isolatedChannel = null;
            RebuildChannelPills(DebugLogBuffer.Instance.GetDiscoveredChannels());
            MarkDirty();
            Refresh();
        }

#if UNITY_EDITOR
        private void OnOpenSelectedInIde()
        {
            if (_selectedEntry == null) return;
            TryOpenInIde(_selectedEntry.StackTrace);
        }
#endif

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

            float stride = RowHeight + RowSpacing;
            float total = _filtered.Count * stride + 4f;
            _totalContentHeight = Mathf.Max(total, _viewport.rect.height);
            _content.sizeDelta = new Vector2(0f, _totalContentHeight);

            // Refresh selected entry reference if still present (e.g. CollapseCount updated)
            if (_selectedSeqId >= 0)
            {
                DebugLogEntry found = null;
                for (int i = 0; i < _filtered.Count; i++)
                {
                    if (_filtered[i].SequenceId == _selectedSeqId)
                    {
                        found = _filtered[i];
                        break;
                    }
                }
                if (found != null)
                    _selectedEntry = found;
            }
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

            float stride = RowHeight + RowSpacing;
            float vpHeight = Mathf.Max(160f, _viewport.rect.height);
            int first = Mathf.Clamp(Mathf.FloorToInt(Mathf.Max(0f, scrollY - stride) / stride), 0, count - 1);
            int last = Mathf.Clamp(Mathf.CeilToInt((scrollY + vpHeight + stride) / stride), first, count);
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

                row.Root.anchoredPosition = new Vector2(0f, -(2f + dataIdx * stride));
                row.Root.sizeDelta = new Vector2(-4f, RowHeight);

                if (forceRebind || row.BoundIndex != dataIdx)
                    BindRow(row, dataIdx);
            }
        }

        private RecycledRow CreateRecycledRow()
        {
            var root = CreateRect("LogRow", _content);
            root.anchorMin = new Vector2(0f, 1f);
            root.anchorMax = new Vector2(1f, 1f);
            root.pivot = new Vector2(0.5f, 1f);
            root.sizeDelta = new Vector2(-4f, RowHeight);

            var bg = AddFlatImage(root, EditorRowEven, raycastTarget: true);
            var btn = root.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;

            var hlg = root.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(8, 8, 4, 4);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = false;
            hlg.childForceExpandWidth = false;

            // Left: Unity-Editor-style semantic icon badge (22x22)
            var iconRect = CreateRect("Icon", root);
            var iconLe = iconRect.gameObject.AddComponent<LayoutElement>();
            iconLe.minWidth = 22f; iconLe.preferredWidth = 22f;
            iconLe.minHeight = 22f; iconLe.preferredHeight = 22f;
            var iconBg = AddRoundedImage(iconRect, EditorInfoIconBg, DebugSkin.Active.Pill, raycastTarget: false);
            var iconChar = CreateText("Char", iconRect, "i", 12, FontStyle.Bold, new Color(0.10f, 0.11f, 0.13f, 1f));
            iconChar.alignment = TextAnchor.MiddleCenter;
            iconChar.resizeTextForBestFit = false;
            FullAnchor(iconChar.rectTransform);

            // Middle: 2-line vertical stack (Line 1 = First line of message, Line 2 = Caller frame)
            var textCol = CreateRect("TextCol", root);
            var tcLe = textCol.gameObject.AddComponent<LayoutElement>();
            tcLe.flexibleWidth = 1f;
            tcLe.preferredHeight = RowHeight - 8f;
            var tvlg = textCol.gameObject.AddComponent<VerticalLayoutGroup>();
            tvlg.spacing = 1f;
            tvlg.childControlHeight = true;
            tvlg.childControlWidth = true;
            tvlg.childForceExpandHeight = false;
            tvlg.childForceExpandWidth = true;

            var line1 = CreateText("Line1", textCol, string.Empty, 11, FontStyle.Normal, TextColor);
            line1.alignment = TextAnchor.MiddleLeft;
            line1.resizeTextForBestFit = false;
            line1.supportRichText = true;
            line1.horizontalOverflow = HorizontalWrapMode.Wrap;
            line1.verticalOverflow = VerticalWrapMode.Truncate;
            SetFixedHeight(line1.gameObject, 17f);

            var line2 = CreateText("Line2", textCol, string.Empty, 9, FontStyle.Normal, EditorCallerColor);
            line2.alignment = TextAnchor.MiddleLeft;
            line2.resizeTextForBestFit = false;
            line2.supportRichText = false;
            line2.horizontalOverflow = HorizontalWrapMode.Overflow;
            line2.verticalOverflow = VerticalWrapMode.Truncate;
            SetFixedHeight(line2.gameObject, 15f);

            // Right: Unity-Editor-style Collapse Counter Pill
            var pillRect = CreateRect("CollapsePill", root);
            var pLe = pillRect.gameObject.AddComponent<LayoutElement>();
            pLe.minWidth = 28f; pLe.preferredWidth = 36f; pLe.preferredHeight = 18f;
            AddRoundedImage(pillRect, new Color(0.28f, 0.30f, 0.34f, 1f), DebugSkin.Active.Pill, raycastTarget: false);
            var pillTxt = CreateText("Count", pillRect, "1", 10, FontStyle.Bold, Color.white);
            pillTxt.alignment = TextAnchor.MiddleCenter;
            pillTxt.resizeTextForBestFit = false;
            FullAnchor(pillTxt.rectTransform);

            return new RecycledRow
            {
                Root = root,
                BgImage = bg,
                IconCircleBg = iconBg,
                IconCharText = iconChar,
                Line1Text = line1,
                Line2Text = line2,
                CollapsePillObj = pillRect.gameObject,
                CollapsePillText = pillTxt,
                RowButton = btn
            };
        }

        private void BindRow(RecycledRow row, int dataIdx)
        {
            row.BoundIndex = dataIdx;
            var entry = _filtered[dataIdx];
            bool selected = entry.SequenceId == _selectedSeqId;

            row.BgImage.color = selected
                ? EditorRowSelected
                : ((dataIdx & 1) == 0 ? EditorRowEven : EditorRowOdd);

            if (entry.Type == LogType.Log)
            {
                row.IconCircleBg.color = EditorInfoIconBg;
                row.IconCharText.text = "i";
                row.IconCharText.color = new Color(0.11f, 0.12f, 0.14f, 1f);
                row.Line1Text.color = selected ? Color.white : TextColor;
            }
            else if (entry.Type == LogType.Warning)
            {
                row.IconCircleBg.color = EditorWarnIconBg;
                row.IconCharText.text = "▲";
                row.IconCharText.color = new Color(0.12f, 0.10f, 0.05f, 1f);
                row.Line1Text.color = selected ? Color.white : new Color(0.98f, 0.87f, 0.56f, 1f);
            }
            else
            {
                row.IconCircleBg.color = EditorErrorIconBg;
                row.IconCharText.text = "!";
                row.IconCharText.color = Color.white;
                row.Line1Text.color = selected ? Color.white : new Color(1f, 0.60f, 0.60f, 1f);
            }

            string rawFirst = !string.IsNullOrEmpty(entry.FirstLine) ? entry.FirstLine : entry.Condition;
            string safeFirst = DebugLogBuffer.TruncateRichTextSafe(rawFirst, 140);
            row.Line1Text.text = _showTimestamps
                ? $"<color=#8A94A6>[{entry.Timestamp}]</color> {safeFirst}"
                : safeFirst;

            row.Line2Text.text = !string.IsNullOrEmpty(entry.CallerLine)
                ? entry.CallerLine
                : entry.Type.ToString();
            row.Line2Text.color = selected ? new Color(0.84f, 0.91f, 0.98f, 1f) : EditorCallerColor;

            bool showPill = _collapse && entry.CollapseCount > 1;
            if (row.CollapsePillObj.activeSelf != showPill) row.CollapsePillObj.SetActive(showPill);
            if (showPill) row.CollapsePillText.text = entry.CollapseCount > 999 ? "999+" : entry.CollapseCount.ToString();

            row.RowButton.onClick.RemoveAllListeners();
            int seqId = entry.SequenceId;
            var captured = entry;
            row.RowButton.onClick.AddListener(() =>
            {
                float now = Time.unscaledTime;
                bool isDoubleClick = (_lastClickedSeqId == seqId) && (now - _lastClickUnscaledTime <= 0.38f);
                _lastClickedSeqId = seqId;
                _lastClickUnscaledTime = now;

                _selectedSeqId = seqId;
                _selectedEntry = captured;
                _autoScroll = false;
                UpdateAutoScrollVisual();
                RefreshDetailPane();
                UpdateVisibleRows(forceRebind: true);

#if UNITY_EDITOR
                if (isDoubleClick && !string.IsNullOrEmpty(captured.StackTrace))
                    TryOpenInIde(captured.StackTrace);
#endif
            });
        }

#if UNITY_EDITOR
        private void TryOpenInIde(string stackTrace)
        {
            if (string.IsNullOrEmpty(stackTrace)) return;
            var matches = s_StackFileRegex.Matches(stackTrace);
            for (int i = 0; i < matches.Count; i++)
            {
                string path = matches[i].Groups[1].Value;
                if (path.Contains("LogService.cs") || path.Contains("DebugLogBuffer.cs") || path.Contains("DebugFilterRuntimeInterceptor.cs"))
                    continue;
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
