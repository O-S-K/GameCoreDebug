#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// GameCore Debug Suite PRO (v2) — Pure uGUI Orchestrator (ZERO OnGUI, ZERO Prefabs, Lazy Panel Build):
    /// - Draggable Snap-to-Edge Floating Bubble (FPS dot + [I|W|E] pills + red Exception pulse)
    /// - 5 Dock Modes (Bottom / Top / Right / Float / Full) + Drag-Resize + Opacity + 2 Themes
    /// - Draggable Persistent Pinned HUD + 4-Digit Numeric PIN Keypad + On-Screen 3D/2D/UI Object Picker
    /// - 5 Commercial Tabs: Console | Cheats | Hier | Core | System (Multi-Graph Profiler + Leak Hunter + Bug Reports)
    /// - Completely stripped in Release builds.
    /// </summary>
    public sealed class DebugOverlayBehaviour : MonoBehaviour
    {
        private enum Tab : byte
        {
            Console = 0,
            Cheats = 1,
            Hierarchy = 2,
            Core = 3,
            System = 4
        }

        private const string PrefDockMode = "GameCore.Debug.DockMode.v2";
        private const string PrefOpacity = "GameCore.Debug.Opacity.v2";
        private const string PrefPanelRatio = "GameCore.Debug.PanelRatio.v2";

        private static readonly string[] s_TabLabels = { "Console", "Cheats", "Hier", "Core", "System" };
        private static readonly float[] s_TimeScales = { 0f, 0.25f, 0.5f, 1f, 2f, 4f };

        private static DebugOverlayBehaviour s_Instance;
        private static string s_RequiredPinCode;
        private static bool s_EnforcePinInEditor;

        private bool _panelOpen;
        private bool _panelBuilt;
        private bool _pinUnlocked;
        private bool _miniBarVisible = true;
        private Tab _activeTab = Tab.Console;
        private DebugDockMode _dockMode = DebugDockMode.Bottom;
        private DebugDockMode _dockBeforeFullscreen = DebugDockMode.Bottom;
        private float _panelOpacity = 0.99f;
        private float _panelSizeRatio = 0.58f;

        // Canvas & Chrome
        private Canvas _canvas;
        private RectTransform _canvasRect;
        private CanvasScaler _scaler;
        private DebugFloatingBubble _floatingBubble;
        private DebugObjectPicker _objectPicker;
        private DebugPinKeypad _pinKeypad;

        // Draggable Pinned HUD
        private RectTransform _pinnedDockRoot;
        private readonly List<(DebugWatchEntry watch, Text label)> _pinnedWatchRows = new(8);
        private bool _pinnedDirty = true;

        // Main Window (Lazy-built on first open)
        private RectTransform _panelRoot;
        private GameObject _resizeGripObj;
        private CanvasGroup _panelCanvasGroup;
        private DebugDragHandle _panelDragHandle;
        private Text _panelHeaderStats;
        private Image _headerFpsDot;
        private Text _dockBtnLabel;
        private Button _fullToggleBtn;
        private Text _fullToggleLabel;
        private Text _statusBannerText;
        private float _statusBannerUntil;
        private Button[] _tabButtons;
        private Image[] _tabUnderlines;
        private RectTransform[] _tabPages;
        private readonly List<DebugUIBuilder> _ownedBuilders = new(16);

        // Tabs & Telemetry
        private DebugProfilerSampler _sampler;
        private DebugConsoleTab _consoleTab;
        private DebugHierarchyTab _hierarchyTab;
        private DebugCoreTab _coreTab;

        // Cheats tab refs
        private string _cheatSearch = string.Empty;
        private RectTransform _dynamicCheatsContainer;
        private readonly List<DebugUIBuilder> _dynamicCheatBuilders = new(8);
        private readonly List<(DebugWatchEntry watch, Text label)> _watchRows = new(8);
        private Slider _timeScaleSlider;
        private bool _cheatsDirty = true;

        // System / Profiler tab refs
        private RawImage _fpsGraph;
        private RawImage _msGraph;
        private RawImage _ramGraph;
        private RawImage _dcGraph;
        private Text _profilerSummaryText;
        private Text _leakDeltaText;
        private Text _systemInfoText;
        private RectTransform _reportHistoryHost;

        // Gesture & Frame-step state
        private float _threeFingerHoldTime;
        private bool _threeFingerTriggered;
        private float _shakeCooldown;
        private int _lastScreenW;
        private int _lastScreenH;
        private int _lastErrorCountSeen;
        private float _nextCoreRefresh;
        private float _nextSystemSlowRefresh;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_Instance = null;
            s_RequiredPinCode = null;
            s_EnforcePinInEditor = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap() => EnsureCreated();

        public static DebugOverlayBehaviour EnsureCreated()
        {
            if (s_Instance != null) return s_Instance;
            if (!Application.isPlaying) return null;

            DebugLogBuffer.Instance.EnsureHooked();
            RegisterBuiltInCliCommands();

            var go = new GameObject("[GameCore.DebugOverlay]");
            DontDestroyOnLoad(go);
            s_Instance = go.AddComponent<DebugOverlayBehaviour>();
            return s_Instance;
        }

        public static void SetRequiredPinCode(string pinCode, bool enforceInEditor = false)
        {
            s_RequiredPinCode = string.IsNullOrWhiteSpace(pinCode) ? null : pinCode.Trim();
            s_EnforcePinInEditor = enforceInEditor;
            if (s_Instance != null) s_Instance._pinUnlocked = false;
        }

        public static void SetPanelOpen(bool open) => EnsureCreated()?.RequestPanelOpen(open);
        public static void TogglePanel() { var inst = EnsureCreated(); if (inst != null) inst.RequestPanelOpen(!inst._panelOpen); }

        public static void SetMiniBarVisible(bool visible)
        {
            var inst = EnsureCreated();
            if (inst == null) return;
            inst._miniBarVisible = visible;
            inst.RefreshBubbleAndPinnedVisibility();
        }

        public static void TriggerBugReport() => EnsureCreated()?.CaptureBugReportAsync().Forget();

        private static void RegisterBuiltInCliCommands()
        {
            DebugCommandRegistry.RegisterCliCommand("help", "help", _ => { });
            DebugCommandRegistry.RegisterCliCommand("echo", "echo <text>", _ => { });
            DebugCommandRegistry.RegisterCliCommand("timescale", "timescale 1", args =>
            {
                if (float.TryParse(args, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s))
                    ApplyTimeScale(Mathf.Clamp(s, 0f, 10f));
            });
            DebugCommandRegistry.RegisterCliCommand("reload", "reload", _ => ReloadActiveScene());
            DebugCommandRegistry.RegisterCliCommand("gc", "gc", _ => GC.Collect());
            DebugCommandRegistry.RegisterCliCommand("clear", "clear", _ => DebugLogBuffer.Instance.Clear());
            DebugCommandRegistry.RegisterCliCommand("bugreport", "bugreport", _ => TriggerBugReport());
        }

        private void OnEnable()
        {
            DebugLogBuffer.Instance.EnsureHooked();
        }

        private void Awake()
        {
            _dockMode = (DebugDockMode)Mathf.Clamp(PlayerPrefs.GetInt(PrefDockMode, (int)DebugDockMode.Bottom), 0, 4);
            _dockBeforeFullscreen = _dockMode == DebugDockMode.Fullscreen ? DebugDockMode.Bottom : _dockMode;
            _panelOpacity = Mathf.Clamp(PlayerPrefs.GetFloat(PrefOpacity, 0.99f), 0.35f, 1f);
            _panelSizeRatio = Mathf.Clamp(PlayerPrefs.GetFloat(PrefPanelRatio, 0.58f), 0.32f, 0.92f);

            _sampler = new DebugProfilerSampler();
            EnsureEventSystem();
            BuildStartupShell();

            DebugCommandRegistry.OnRegistryChanged += HandleRegistryChanged;
            DebugCommandRegistry.OnPinnedChanged += HandlePinnedChanged;
            RefreshBubbleAndPinnedVisibility();
            RebuildPinnedDock();
        }

        private void OnDestroy()
        {
            DebugCommandRegistry.OnRegistryChanged -= HandleRegistryChanged;
            DebugCommandRegistry.OnPinnedChanged -= HandlePinnedChanged;

            _sampler?.Dispose();
            _hierarchyTab?.Dispose();
            _coreTab?.Dispose();
            for (int i = 0; i < _ownedBuilders.Count; i++) _ownedBuilders[i].DisposeTextures();
            _ownedBuilders.Clear();
            DisposeDynamicCheatBuilders();

            if (s_Instance == this) s_Instance = null;
        }

        private void HandleRegistryChanged() { _cheatsDirty = true; _pinnedDirty = true; }
        private void HandlePinnedChanged() { _pinnedDirty = true; if (!_panelOpen) RebuildPinnedDock(); }

        private void Update()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(KeyCode.F1) || Input.GetKeyDown(KeyCode.BackQuote))
                RequestPanelOpen(!_panelOpen);

            if (DebugCommandRegistry.PollHotkeys(out string triggered))
                ShowStatus($"Hotkey → '{triggered}'");

            // 3-finger hold 0.6s mobile gesture
            if (Input.touchCount >= 3)
            {
                _threeFingerHoldTime += Time.unscaledDeltaTime;
                if (_threeFingerHoldTime >= 0.6f && !_threeFingerTriggered)
                {
                    _threeFingerTriggered = true;
                    RequestPanelOpen(!_panelOpen);
                }
            }
            else { _threeFingerHoldTime = 0f; _threeFingerTriggered = false; }

            // Shake-to-Open on physical mobile devices
            if (Application.isMobilePlatform && Time.unscaledTime > _shakeCooldown && Input.acceleration.sqrMagnitude > 6.5f)
            {
                _shakeCooldown = Time.unscaledTime + 1.5f;
                RequestPanelOpen(!_panelOpen);
            }
#endif

            if (Screen.width != _lastScreenW || Screen.height != _lastScreenH)
                ApplyStrictCanvasScale();

            if (_sampler != null && _sampler.Tick(Time.unscaledDeltaTime))
            {
                var buf = DebugLogBuffer.Instance;
                bool newErr = buf.ErrorCount > _lastErrorCountSeen;
                _lastErrorCountSeen = buf.ErrorCount;

                if (_floatingBubble != null)
                    _floatingBubble.UpdateMetrics(_sampler.Fps, buf.LogCount, buf.WarningCount, buf.ErrorCount, newErr);

                if (!_panelOpen)
                {
                    if (_pinnedDirty) RebuildPinnedDock();
                    RefreshPinnedWatches();
                }
                else
                {
                    RefreshActivePanelTelemetry();
                }
            }

            if (_statusBannerText != null && _statusBannerText.gameObject.activeSelf && Time.unscaledTime >= _statusBannerUntil)
                _statusBannerText.gameObject.SetActive(false);
        }

        private bool RequiresPinGate()
        {
            if (Application.isEditor && !s_EnforcePinInEditor) return false;
            return !string.IsNullOrEmpty(s_RequiredPinCode) && !_pinUnlocked;
        }

        private void RequestPanelOpen(bool open)
        {
            if (open && RequiresPinGate())
            {
                _pinKeypad?.Show();
                return;
            }

            _pinKeypad?.Hide();

            if (open && !_panelBuilt)
            {
                _panelBuilt = true;
                BuildMainInspectorWindow(_canvasRect);
                ApplyDockLayout();
                SetLayerRecursively(_panelRoot.gameObject, "UI");
            }

            _panelOpen = open;
            _sampler?.SetDetailedProfilingEnabled(open);
            if (_panelRoot != null) _panelRoot.gameObject.SetActive(open);
            RefreshBubbleAndPinnedVisibility();

            if (open)
            {
                EnsureEventSystem();
                if (_cheatsDirty) RebuildDynamicCheats();
                _consoleTab?.MarkDirty();
                if (_activeTab == Tab.Hierarchy) _hierarchyTab?.RefreshTree();
                if (_activeTab == Tab.System) RefreshBugReportHistory();
                RefreshActivePanelTelemetry();
            }
            else if (_pinnedDirty)
            {
                RebuildPinnedDock();
            }
        }

        private void RefreshBubbleAndPinnedVisibility()
        {
            bool picking = _objectPicker != null && _objectPicker.IsPicking;
            bool showFloating = !_panelOpen && !picking;
            if (_floatingBubble != null) _floatingBubble.gameObject.SetActive(showFloating && _miniBarVisible);
            if (_pinnedDockRoot != null) _pinnedDockRoot.gameObject.SetActive(showFloating && DebugCommandRegistry.PinnedCount > 0);
        }

        private void ApplyStrictCanvasScale()
        {
            _lastScreenW = Screen.width;
            _lastScreenH = Screen.height;
            if (_scaler == null) return;

            bool isPortrait = Screen.height >= Screen.width;
            _scaler.referenceResolution = isPortrait ? new Vector2(540f, 960f) : new Vector2(960f, 540f);
            float longOverShort = Mathf.Max(Screen.width, Screen.height) / (float)Mathf.Max(1, Mathf.Min(Screen.width, Screen.height));
            bool isTablet = longOverShort <= 1.55f;
            _scaler.matchWidthOrHeight = isPortrait ? (isTablet ? 1f : 0f) : (isTablet ? 0f : 1f);

            _floatingBubble?.ReclampToCanvas();
            if (_panelBuilt) ApplyDockLayout();
        }

        private static void EnsureEventSystem()
        {
            if (EventSystem.current != null) return;
            var es = new GameObject("[GameCore.DebugEventSystem]");
            DontDestroyOnLoad(es);
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();
        }

        // ===========================
        // STARTUP SHELL (FLOATING BUBBLE + PINNED DOCK + PICKER + PIN KEYPAD)
        // ===========================
        private void BuildStartupShell()
        {
            var canvasObj = new GameObject("DebugCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObj.transform.SetParent(transform, false);

            _canvas = canvasObj.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32760;

            _scaler = canvasObj.GetComponent<CanvasScaler>();
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;

            _canvasRect = canvasObj.GetComponent<RectTransform>();
            _objectPicker = DebugObjectPicker.Create(_canvasRect, canvasObj.transform);
            _floatingBubble = DebugFloatingBubble.Create(_canvasRect, () => RequestPanelOpen(true));
            BuildDraggablePinnedDock(_canvasRect);
            _pinKeypad = new DebugPinKeypad(_canvasRect, () => s_RequiredPinCode, () =>
            {
                _pinUnlocked = true;
                RequestPanelOpen(true);
            });

            ApplyStrictCanvasScale();
            SetLayerRecursively(canvasObj, "UI");
        }

        private void BuildDraggablePinnedDock(RectTransform canvasRect)
        {
            _pinnedDockRoot = CreateRect("PinnedDock", canvasRect);
            _pinnedDockRoot.anchorMin = new Vector2(0.5f, 0.5f);
            _pinnedDockRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _pinnedDockRoot.pivot = new Vector2(0f, 1f);
            _pinnedDockRoot.anchoredPosition = new Vector2(-240f, 380f);
            _pinnedDockRoot.sizeDelta = new Vector2(188f, 0f);
            AddRoundedImage(_pinnedDockRoot, PanelColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(_pinnedDockRoot, BorderColor);

            var vlg = _pinnedDockRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(6, 6, 6, 6);
            vlg.spacing = 4f;
            vlg.childControlHeight = true; vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false; vlg.childForceExpandWidth = true;
            _pinnedDockRoot.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _pinnedDockRoot.gameObject.SetActive(false);
        }

        private void RebuildPinnedDock()
        {
            _pinnedDirty = false;
            _pinnedWatchRows.Clear();
            if (_pinnedDockRoot == null) return;

            for (int i = _pinnedDockRoot.childCount - 1; i >= 0; i--)
                Destroy(_pinnedDockRoot.GetChild(i).gameObject);

            if (DebugCommandRegistry.PinnedCount == 0) { _pinnedDockRoot.gameObject.SetActive(false); return; }

            var hdr = CreateRect("PinHdr", _pinnedDockRoot);
            SetFixedHeight(hdr.gameObject, 22f);
            AddRoundedImage(hdr, HeaderColor, DebugSkin.Active.Rounded6, raycastTarget: true);
            var drag = hdr.gameObject.AddComponent<DebugDragHandle>();
            drag.Target = _pinnedDockRoot;
            drag.Bounds = _canvasRect;

            var hlg = hdr.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(6, 3, 1, 1);
            hlg.spacing = 4f;
            hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

            var t = CreateText("Title", hdr, "≡ Pinned", 11, FontStyle.Bold, AccentColor);
            t.alignment = TextAnchor.MiddleLeft;
            t.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var clr = CreateButton(hdr, "X", () => DebugCommandRegistry.ClearAllPins(), DangerColor, 18f);
            SetFixedWidth(clr.gameObject, 20f);

            var watches = DebugCommandRegistry.Watches;
            for (int i = 0; i < watches.Count; i++)
            {
                if (!DebugCommandRegistry.IsPinned(watches[i].Id)) continue;
                var wTxt = CreateText("PinW_" + watches[i].Label, _pinnedDockRoot, watches[i].Label, 11, FontStyle.Bold, TextColor);
                SetFixedHeight(wTxt.gameObject, 20f);
                _pinnedWatchRows.Add((watches[i], wTxt));
            }

            var cmds = DebugCommandRegistry.Commands;
            for (int i = 0; i < cmds.Count; i++)
            {
                var cmd = cmds[i];
                if (!DebugCommandRegistry.IsPinned(cmd.Id)) continue;
                if (cmd.Kind == DebugCommandKind.Action)
                    CreateButton(_pinnedDockRoot, cmd.Label, () => { try { cmd.SimpleAction?.Invoke(); } catch (Exception ex) { Debug.LogException(ex); } }, RowAltColor, 26f);
                else if (cmd.Kind == DebugCommandKind.Toggle)
                {
                    Button tb = null;
                    Func<bool> getV = () => { try { return cmd.ToggleGetter != null && cmd.ToggleGetter(); } catch { return false; } };
                    bool cur = getV();
                    tb = CreateButton(_pinnedDockRoot, $"{cmd.Label}: {(cur ? "ON" : "OFF")}", () =>
                    {
                        bool next = !getV();
                        try { cmd.ToggleSetter?.Invoke(next); } catch (Exception ex) { Debug.LogException(ex); }
                        tb.GetComponentInChildren<Text>().text = $"{cmd.Label}: {(next ? "ON" : "OFF")}";
                        tb.GetComponent<Image>().color = next ? AccentColor : RowAltColor;
                    }, cur ? AccentColor : RowAltColor, 26f);
                }
            }

            RefreshBubbleAndPinnedVisibility();
            RefreshPinnedWatches();
        }

        private void RefreshPinnedWatches()
        {
            for (int i = 0; i < _pinnedWatchRows.Count; i++)
            {
                var (w, lbl) = _pinnedWatchRows[i];
                if (lbl == null) continue;
                try { lbl.text = $"{w.Label}: {w.Provider?.Invoke()}"; }
                catch { lbl.text = $"{w.Label}: <err>"; }
            }
        }

        // ===========================
        // COMMERCIAL 5-TAB WINDOW (DOCKABLE + RESIZABLE + OPACITY)
        // ===========================
        private void BuildMainInspectorWindow(RectTransform canvasRect)
        {
            _panelRoot = CreateRect("InspectorWindow", canvasRect);
            AddRoundedImage(_panelRoot, PanelColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(_panelRoot, BorderColor);
            _panelCanvasGroup = _panelRoot.gameObject.AddComponent<CanvasGroup>();
            _panelCanvasGroup.alpha = _panelOpacity;

            var rootVlg = _panelRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            rootVlg.padding = new RectOffset(0, 0, 0, 0);
            rootVlg.spacing = 0f;
            rootVlg.childControlHeight = true; rootVlg.childControlWidth = true;
            rootVlg.childForceExpandHeight = false; rootVlg.childForceExpandWidth = true;

            // Subtle centered 44x4px grab handle inside a 14px touch-friendly drag strip
            var grip = CreateRect("ResizeGrip", _panelRoot);
            _resizeGripObj = grip.gameObject;
            SetFixedHeight(grip.gameObject, 14f);
            AddFlatImage(grip, HeaderColor, raycastTarget: true);
            var resizer = grip.gameObject.AddComponent<DebugResizeHandle>();
            resizer.GetDockMode = () => _dockMode;
            resizer.OnResizeDelta = HandleResizeDelta;

            var gripBar = CreateRect("GripPill", grip);
            gripBar.anchorMin = new Vector2(0.5f, 0.5f);
            gripBar.anchorMax = new Vector2(0.5f, 0.5f);
            gripBar.pivot = new Vector2(0.5f, 0.5f);
            gripBar.sizeDelta = new Vector2(44f, 4f);
            var gripImg = AddRoundedImage(gripBar, new Color(0.46f, 0.50f, 0.58f, 0.90f), DebugSkin.Active.ThinPill, raycastTarget: false);
            resizer.CanvasRect = _canvasRect;
            resizer.HighlightGraphic = gripImg;

            // Clean SRDebugger Utility Header Bar: [Dot] Metrics | Dock | Bug | X
            var header = CreateRect("Header", _panelRoot);
            SetFixedHeight(header.gameObject, 32f);
            AddFlatImage(header, HeaderColor, raycastTarget: true);
            _panelDragHandle = header.gameObject.AddComponent<DebugDragHandle>();
            _panelDragHandle.Target = _panelRoot;
            _panelDragHandle.Bounds = _canvasRect;
            _panelDragHandle.enabled = _dockMode == DebugDockMode.Floating;

            var headerHlg = header.gameObject.AddComponent<HorizontalLayoutGroup>();
            headerHlg.padding = new RectOffset(10, 8, 3, 4);
            headerHlg.spacing = 6f;
            headerHlg.childAlignment = TextAnchor.MiddleLeft;
            headerHlg.childControlHeight = true; headerHlg.childControlWidth = true;
            headerHlg.childForceExpandHeight = false; headerHlg.childForceExpandWidth = false;

            var fpsDotRect = CreateRect("HdrDot", header);
            var dotLe = fpsDotRect.gameObject.AddComponent<LayoutElement>();
            dotLe.minWidth = 8f; dotLe.preferredWidth = 8f; dotLe.minHeight = 8f; dotLe.preferredHeight = 8f;
            _headerFpsDot = AddRoundedImage(fpsDotRect, SuccessColor, DebugSkin.Active.Circle, raycastTarget: false);

            _panelHeaderStats = CreateText("Title", header, "GameCore Debug", 11, FontStyle.Bold, TextColor);
            _panelHeaderStats.alignment = TextAnchor.MiddleLeft;
            _panelHeaderStats.resizeTextForBestFit = false;
            var titleLe = _panelHeaderStats.gameObject.AddComponent<LayoutElement>();
            titleLe.flexibleWidth = 1f;
            titleLe.preferredHeight = 22f;

            var dockBtn = CreateButton(header, ShortDockLabel(_dockMode == DebugDockMode.Fullscreen ? _dockBeforeFullscreen : _dockMode), CycleDockMode, RowAltColor, 22f);
            SetFixedWidth(dockBtn.gameObject, 42f);
            _dockBtnLabel = dockBtn.GetComponentInChildren<Text>();

            _fullToggleBtn = CreateButton(header, _dockMode == DebugDockMode.Fullscreen ? "Min" : "Full", ToggleFullscreenMode, RowAltColor, 22f);
            SetFixedWidth(_fullToggleBtn.gameObject, 38f);
            _fullToggleLabel = _fullToggleBtn.GetComponentInChildren<Text>();

            var bugBtn = CreateButton(header, "Bug", () => CaptureBugReportAsync().Forget(), RowAltColor, 22f);
            SetFixedWidth(bugBtn.gameObject, 34f);

            var closeBtn = CreateButton(header, "×", () => RequestPanelOpen(false), RowAltColor, 22f);
            SetFixedWidth(closeBtn.gameObject, 26f);

            CreateDivider(_panelRoot, BorderColor);

            // SRDebugger Underline Tab Bar (32px flat segmented tabs + 2px Unity Blue bottom indicator)
            var tabBar = CreateRect("TabBar", _panelRoot);
            SetFixedHeight(tabBar.gameObject, 32f);
            AddFlatImage(tabBar, new Color(0.088f, 0.092f, 0.104f, 1f), raycastTarget: false);
            var tabHlg = tabBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            tabHlg.spacing = 0f;
            tabHlg.childControlHeight = true; tabHlg.childControlWidth = true;
            tabHlg.childForceExpandHeight = true; tabHlg.childForceExpandWidth = true;

            _tabButtons = new Button[s_TabLabels.Length];
            _tabUnderlines = new Image[s_TabLabels.Length];
            for (int i = 0; i < s_TabLabels.Length; i++)
            {
                var tab = (Tab)i;
                var tabRect = CreateRect("Tab_" + s_TabLabels[i], tabBar);
                var tabImg = AddFlatImage(tabRect, Color.clear, raycastTarget: true);
                var tabBtn = tabRect.gameObject.AddComponent<Button>();
                tabBtn.targetGraphic = tabImg;
                tabBtn.colors = ButtonColors(Color.clear);
                tabBtn.onClick.AddListener(() => SelectTab(tab));

                var tabLbl = CreateText("Label", tabRect, s_TabLabels[i], 11, FontStyle.Bold, MutedTextColor);
                tabLbl.alignment = TextAnchor.MiddleCenter;
                tabLbl.resizeTextForBestFit = false;
                FullAnchor(tabLbl.rectTransform);

                var ul = CreateRect("Underline", tabRect);
                ul.anchorMin = new Vector2(0f, 0f);
                ul.anchorMax = new Vector2(1f, 0f);
                ul.pivot = new Vector2(0.5f, 0f);
                ul.anchoredPosition = Vector2.zero;
                ul.sizeDelta = new Vector2(0f, 2f);
                var ulImg = AddFlatImage(ul, AccentColor, raycastTarget: false);
                ulImg.enabled = false;

                _tabButtons[i] = tabBtn;
                _tabUnderlines[i] = ulImg;
            }

            CreateDivider(_panelRoot, BorderColor);

            // Status Banner (compact 20px strip)
            _statusBannerText = CreateText("StatusBanner", _panelRoot, string.Empty, 10, FontStyle.Bold, SuccessColor);
            _statusBannerText.alignment = TextAnchor.MiddleCenter;
            _statusBannerText.resizeTextForBestFit = false;
            SetFixedHeight(_statusBannerText.gameObject, 20f);
            _statusBannerText.gameObject.SetActive(false);

            // Pages Host (padded cleanly inside window body)
            var pagesWrap = CreateRect("PagesWrap", _panelRoot);
            var pagesLe = pagesWrap.gameObject.AddComponent<LayoutElement>();
            pagesLe.minHeight = 120f;
            pagesLe.flexibleHeight = 1f;

            var pagesHost = CreateRect("PagesHost", pagesWrap);
            FullAnchor(pagesHost);
            pagesHost.offsetMin = new Vector2(8f, 8f);
            pagesHost.offsetMax = new Vector2(-8f, -6f);

            _tabPages = new RectTransform[s_TabLabels.Length];
            _tabPages[(int)Tab.Console] = BuildConsolePage(pagesHost);
            _tabPages[(int)Tab.Cheats] = BuildCheatsPage(pagesHost);
            _tabPages[(int)Tab.Hierarchy] = BuildHierarchyPage(pagesHost);
            _tabPages[(int)Tab.Core] = BuildCorePage(pagesHost);
            _tabPages[(int)Tab.System] = BuildSystemPage(pagesHost);

            SelectTab(_activeTab);
        }

        private static string ShortDockLabel(DebugDockMode mode) => mode switch
        {
            DebugDockMode.Bottom => "Bot",
            DebugDockMode.Top => "Top",
            DebugDockMode.Right => "Right",
            DebugDockMode.Floating => "Float",
            DebugDockMode.Fullscreen => "Full",
            _ => "Bot"
        };

        private void CycleDockMode()
        {
            DebugDockMode baseMode = _dockMode == DebugDockMode.Fullscreen ? _dockBeforeFullscreen : _dockMode;
            _dockMode = (DebugDockMode)(((int)baseMode + 1) % 4); // Cycles Bottom -> Top -> Right -> Floating
            _dockBeforeFullscreen = _dockMode;
            PlayerPrefs.SetInt(PrefDockMode, (int)_dockMode);
            ApplyDockLayout();
            ShowStatus($"Dock → {_dockMode}");
        }

        public void ToggleFullscreenMode()
        {
            if (_dockMode == DebugDockMode.Fullscreen)
            {
                _dockMode = _dockBeforeFullscreen == DebugDockMode.Fullscreen ? DebugDockMode.Bottom : _dockBeforeFullscreen;
            }
            else
            {
                _dockBeforeFullscreen = _dockMode;
                _dockMode = DebugDockMode.Fullscreen;
            }
            PlayerPrefs.SetInt(PrefDockMode, (int)_dockMode);
            ApplyDockLayout();
            ShowStatus(_dockMode == DebugDockMode.Fullscreen ? "Expanded to Fullscreen" : $"Restored → {_dockMode}");
        }

        private void UpdateDockHeaderVisuals()
        {
            bool isFull = _dockMode == DebugDockMode.Fullscreen;
            if (_dockBtnLabel != null)
                _dockBtnLabel.text = ShortDockLabel(isFull ? _dockBeforeFullscreen : _dockMode);
            if (_fullToggleLabel != null)
                _fullToggleLabel.text = isFull ? "Min" : "Full";
            if (_fullToggleBtn != null)
            {
                var img = _fullToggleBtn.GetComponent<Image>();
                if (img != null) img.color = isFull ? new Color(0.18f, 0.30f, 0.52f, 1f) : RowAltColor;
            }
            if (_resizeGripObj != null)
                _resizeGripObj.SetActive(!isFull);
        }

        private void HandleResizeDelta(Vector2 delta)
        {
            if (_canvasRect == null || _panelRoot == null) return;
            float cw = Mathf.Max(300f, _canvasRect.rect.width);
            float ch = Mathf.Max(300f, _canvasRect.rect.height);

            if (_dockMode == DebugDockMode.Bottom)
                _panelSizeRatio = Mathf.Clamp(_panelSizeRatio + delta.y / ch, 0.30f, 0.92f);
            else if (_dockMode == DebugDockMode.Top)
                _panelSizeRatio = Mathf.Clamp(_panelSizeRatio - delta.y / ch, 0.30f, 0.92f);
            else if (_dockMode == DebugDockMode.Right)
                _panelSizeRatio = Mathf.Clamp(_panelSizeRatio - delta.x / cw, 0.34f, 0.92f);
            else if (_dockMode == DebugDockMode.Floating)
            {
                Vector2 sz = _panelRoot.sizeDelta + new Vector2(delta.x, -delta.y);
                _panelRoot.sizeDelta = new Vector2(Mathf.Clamp(sz.x, 320f, cw - 16f), Mathf.Clamp(sz.y, 260f, ch - 16f));
                return;
            }

            PlayerPrefs.SetFloat(PrefPanelRatio, _panelSizeRatio);
            ApplyDockLayout();
        }

        private void ApplyDockLayout()
        {
            if (_panelRoot == null || _canvasRect == null) return;
            if (_panelDragHandle != null) _panelDragHandle.enabled = _dockMode == DebugDockMode.Floating;
            UpdateDockHeaderVisuals();

            float cw = _canvasRect.rect.width > 10f ? _canvasRect.rect.width : _scaler.referenceResolution.x;
            float ch = _canvasRect.rect.height > 10f ? _canvasRect.rect.height : _scaler.referenceResolution.y;

            // Convert Screen.safeArea into canvas-space insets (respects iPhone Home Indicator / Notch / Dynamic Island)
            float sw = Mathf.Max(1f, Screen.width);
            float sh = Mathf.Max(1f, Screen.height);
            Rect sa = Screen.safeArea;
            float safeLeft = (sa.xMin / sw) * cw;
            float safeRight = ((sw - sa.xMax) / sw) * cw;
            float safeBottom = (sa.yMin / sh) * ch;
            float safeTop = ((sh - sa.yMax) / sh) * ch;

            switch (_dockMode)
            {
                case DebugDockMode.Bottom:
                    _panelRoot.anchorMin = new Vector2(0f, 0f);
                    _panelRoot.anchorMax = new Vector2(1f, 0f);
                    _panelRoot.pivot = new Vector2(0.5f, 0f);
                    _panelRoot.anchoredPosition = new Vector2((safeLeft - safeRight) * 0.5f, safeBottom);
                    _panelRoot.sizeDelta = new Vector2(-(safeLeft + safeRight), Mathf.Clamp((ch - safeTop - safeBottom) * _panelSizeRatio, 260f, ch - safeTop - safeBottom - 16f));
                    break;
                case DebugDockMode.Top:
                    _panelRoot.anchorMin = new Vector2(0f, 1f);
                    _panelRoot.anchorMax = new Vector2(1f, 1f);
                    _panelRoot.pivot = new Vector2(0.5f, 1f);
                    _panelRoot.anchoredPosition = new Vector2((safeLeft - safeRight) * 0.5f, -safeTop);
                    _panelRoot.sizeDelta = new Vector2(-(safeLeft + safeRight), Mathf.Clamp((ch - safeTop - safeBottom) * _panelSizeRatio, 260f, ch - safeTop - safeBottom - 16f));
                    break;
                case DebugDockMode.Right:
                    _panelRoot.anchorMin = new Vector2(1f, 0f);
                    _panelRoot.anchorMax = new Vector2(1f, 1f);
                    _panelRoot.pivot = new Vector2(1f, 0.5f);
                    _panelRoot.anchoredPosition = new Vector2(-Mathf.Max(6f, safeRight), (safeBottom - safeTop) * 0.5f);
                    bool isPortrait = ch >= cw;
                    float availW = cw - safeLeft - safeRight;
                    float w = isPortrait ? Mathf.Min(availW - 12f, 520f) : Mathf.Clamp(availW * _panelSizeRatio, 360f, availW - 16f);
                    _panelRoot.sizeDelta = new Vector2(w, -(safeTop + safeBottom + 12f));
                    break;
                case DebugDockMode.Floating:
                    _panelRoot.anchorMin = new Vector2(0.5f, 0.5f);
                    _panelRoot.anchorMax = new Vector2(0.5f, 0.5f);
                    _panelRoot.pivot = new Vector2(0.5f, 0.5f);
                    _panelRoot.sizeDelta = new Vector2(Mathf.Min(cw - safeLeft - safeRight - 24f, 460f), Mathf.Min(ch - safeTop - safeBottom - 36f, 520f));
                    break;
                case DebugDockMode.Fullscreen:
                    _panelRoot.anchorMin = Vector2.zero;
                    _panelRoot.anchorMax = Vector2.one;
                    _panelRoot.pivot = new Vector2(0.5f, 0.5f);
                    _panelRoot.offsetMin = new Vector2(safeLeft, safeBottom);
                    _panelRoot.offsetMax = new Vector2(-safeRight, -safeTop);
                    break;
            }
        }

        private void SelectTab(Tab tab)
        {
            _activeTab = tab;
            if (!_panelBuilt) return;

            for (int i = 0; i < _tabPages.Length; i++)
            {
                bool active = i == (int)tab;
                _tabPages[i].gameObject.SetActive(active);
                var img = _tabButtons[i].GetComponent<Image>();
                if (img != null) img.color = active ? new Color(0.145f, 0.155f, 0.175f, 1f) : Color.clear;
                var lbl = _tabButtons[i].GetComponentInChildren<Text>();
                if (lbl != null) lbl.color = active ? Color.white : MutedTextColor;
                if (_tabUnderlines != null && i < _tabUnderlines.Length && _tabUnderlines[i] != null)
                    _tabUnderlines[i].enabled = active;
            }

            if (tab == Tab.Console) _consoleTab?.MarkDirty();
            if (tab == Tab.Cheats && _cheatsDirty) RebuildDynamicCheats();
            if (tab == Tab.Hierarchy) _hierarchyTab?.RefreshTree();
            if (tab == Tab.System) RefreshBugReportHistory();
            RefreshActivePanelTelemetry();
        }

        private static RectTransform CreateScrollPage(RectTransform parent, string name, out RectTransform content)
        {
            var scrollRoot = CreateRect(name, parent);
            FullAnchor(scrollRoot);
            AddFlatImage(scrollRoot, Color.clear, raycastTarget: true);

            var sr = scrollRoot.gameObject.AddComponent<ScrollRect>();
            sr.horizontal = false; sr.scrollSensitivity = 28f;
            sr.movementType = ScrollRect.MovementType.Elastic;

            var vp = CreateRect("Viewport", scrollRoot);
            FullAnchor(vp);
            vp.gameObject.AddComponent<RectMask2D>();

            content = CreateRect("Content", vp);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = Vector2.zero;
            var vlg = content.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(4, 4, 4, 4); vlg.spacing = 8f;
            vlg.childControlHeight = true; vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false; vlg.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            sr.viewport = vp; sr.content = content;
            return scrollRoot;
        }

        // ===========================
        // TAB 1: CONSOLE
        // ===========================
        private RectTransform BuildConsolePage(RectTransform parent)
        {
            var page = CreateRect("Page_Console", parent);
            FullAnchor(page);
            _consoleTab = new DebugConsoleTab(page, ShowStatus);
            return page;
        }

        // ===========================
        // TAB 2: CHEATS, OPTIONS, FRAME STEPPING & STRESS SIMULATORS
        // ===========================
        private RectTransform BuildCheatsPage(RectTransform parent)
        {
            var page = CreateScrollPage(parent, "Page_Cheats", out RectTransform content);

            // Time, Frame-Step (+1 Frame!) & Stress Simulators
            var rtSec = new DebugUIBuilder(content, "Time, Frame Step & Stress Simulators");
            _ownedBuilders.Add(rtSec);
            rtSec.Foldout(true)
                 .SliderField("Time Scale", Mathf.Clamp(Time.timeScale, 0f, 4f), 0f, 4f, v => ApplyTimeScale(v), out _timeScaleSlider);

            var tsRow = CreateRect("TimePresets", rtSec.Content);
            SetFixedHeight(tsRow.gameObject, 28f);
            var tsHlg = tsRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            tsHlg.spacing = 4f; tsHlg.childControlHeight = true; tsHlg.childControlWidth = true;
            tsHlg.childForceExpandHeight = true; tsHlg.childForceExpandWidth = true;
            for (int i = 0; i < s_TimeScales.Length; i++)
            {
                float ts = s_TimeScales[i];
                CreateButton(tsRow, $"{ts:0.##}x", () =>
                {
                    ApplyTimeScale(ts);
                    if (_timeScaleSlider != null) _timeScaleSlider.SetValueWithoutNotify(ts);
                    ShowStatus($"TimeScale → {ts:0.##}x");
                }, RowAltColor, 26f);
            }

            var stepRow = CreateRect("StressRow", rtSec.Content);
            SetFixedHeight(stepRow.gameObject, 28f);
            var stHlg = stepRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            stHlg.spacing = 4f; stHlg.childControlHeight = true; stHlg.childControlWidth = true;
            stHlg.childForceExpandHeight = true; stHlg.childForceExpandWidth = true;

            CreateButton(stepRow, "Step +1F", () => StepOneFrameAsync().Forget(), RowAltColor, 26f);
            CreateButton(stepRow, "Lag +150ms", () =>
            {
                System.Threading.Thread.Sleep(150);
                ShowStatus("Simulated 150ms frame hitch.");
            }, RowAltColor, 26f);
            CreateButton(stepRow, "Force GC", () => { GC.Collect(); ShowStatus("Forced GC.Collect()."); }, RowAltColor, 26f);

            // Fuzzy Search Bar
            var filterSec = new DebugUIBuilder(content, "Search Cheats & Options");
            _ownedBuilders.Add(filterSec);
            filterSec.SearchField("Find", string.Empty, q =>
            {
                _cheatSearch = q ?? string.Empty;
                RebuildDynamicCheats();
            }, out _);

            _dynamicCheatsContainer = CreateRect("DynamicCheats", content);
            var dvlg = _dynamicCheatsContainer.gameObject.AddComponent<VerticalLayoutGroup>();
            dvlg.spacing = 8f; dvlg.childControlHeight = true; dvlg.childControlWidth = true;
            dvlg.childForceExpandHeight = false; dvlg.childForceExpandWidth = true;
            _dynamicCheatsContainer.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            return page;
        }

        private async UniTaskVoid StepOneFrameAsync()
        {
            ApplyTimeScale(1f);
            await UniTask.Yield(PlayerLoopTiming.Update);
            ApplyTimeScale(0f);
            if (_timeScaleSlider != null) _timeScaleSlider.SetValueWithoutNotify(0f);
            ShowStatus("Stepped +1 frame (paused at 0x).");
        }

        private void RebuildDynamicCheats()
        {
            _cheatsDirty = false;
            DisposeDynamicCheatBuilders();
            _watchRows.Clear();
            if (_dynamicCheatsContainer == null) return;

            for (int i = _dynamicCheatsContainer.childCount - 1; i >= 0; i--)
                Destroy(_dynamicCheatsContainer.GetChild(i).gameObject);

            // A. Watches
            var watches = DebugCommandRegistry.Watches;
            var matchedW = new List<DebugWatchEntry>();
            for (int i = 0; i < watches.Count; i++)
                if (DebugCommandRegistry.FuzzyMatch(watches[i].Label, _cheatSearch)) matchedW.Add(watches[i]);
            if (matchedW.Count > 0)
            {
                var wSec = new DebugUIBuilder(_dynamicCheatsContainer, "Live Watches");
                _dynamicCheatBuilders.Add(wSec);
                wSec.Foldout(true);
                for (int i = 0; i < matchedW.Count; i++)
                {
                    var w = matchedW[i];
                    var row = CreatePinWrapperRow(wSec.Content, w.Id);
                    var key = CreateText("Key", row, w.Label, 12, FontStyle.Normal, MutedTextColor);
                    key.alignment = TextAnchor.MiddleLeft;
                    key.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                    var val = CreateText("Val", row, "...", 12, FontStyle.Bold, AccentColor);
                    val.alignment = TextAnchor.MiddleRight;
                    val.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                    _watchRows.Add((w, val));
                }
            }

            // B. [DebugOption] (static + live instances!)
            var options = DebugCommandRegistry.Options;
            var optGroups = new SortedDictionary<string, List<DebugOptionEntry>>(StringComparer.Ordinal);
            for (int i = 0; i < options.Count; i++)
            {
                var opt = options[i];
                if (!DebugCommandRegistry.FuzzyMatch($"{opt.Category} {opt.Label}", _cheatSearch)) continue;
                if (!optGroups.TryGetValue(opt.Category, out var list)) optGroups[opt.Category] = list = new List<DebugOptionEntry>();
                list.Add(opt);
            }
            foreach (var kv in optGroups)
            {
                var sec = new DebugUIBuilder(_dynamicCheatsContainer, $"Options: {kv.Key}");
                _dynamicCheatBuilders.Add(sec);
                sec.Foldout(true);
                for (int i = 0; i < kv.Value.Count; i++) BuildOptionWidget(sec, kv.Value[i]);
            }

            // C. [DebugCommand] & CoreDebug.Register (static + live instances + UniTask + Confirm!)
            var cmds = DebugCommandRegistry.Commands;
            var grouped = new SortedDictionary<string, List<DebugCommandEntry>>(StringComparer.Ordinal);
            for (int i = 0; i < cmds.Count; i++)
            {
                var c = cmds[i];
                if (!DebugCommandRegistry.FuzzyMatch($"{c.Category} {c.Label}", _cheatSearch)) continue;
                if (!grouped.TryGetValue(c.Category, out var list)) grouped[c.Category] = list = new List<DebugCommandEntry>();
                list.Add(c);
            }
            foreach (var kv in grouped)
            {
                var sec = new DebugUIBuilder(_dynamicCheatsContainer, kv.Key);
                _dynamicCheatBuilders.Add(sec);
                sec.Foldout(true);
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    var cmd = kv.Value[i];
                    string title = cmd.Hotkey != KeyCode.None ? $"{cmd.Label} [{cmd.Hotkey}]" : cmd.Label;
                    if (cmd.Kind == DebugCommandKind.Action)
                    {
                        if (cmd.RequireConfirm)
                            sec.DangerButton(title, () => { try { cmd.SimpleAction?.Invoke(); ShowStatus($"Executed '{cmd.Label}'."); } catch (Exception ex) { Debug.LogException(ex); } });
                        else
                        {
                            var row = CreatePinWrapperRow(sec.Content, cmd.Id);
                            CreateButton(row, title, () => { try { cmd.SimpleAction?.Invoke(); ShowStatus($"Executed '{cmd.Label}'."); } catch (Exception ex) { Debug.LogException(ex); } }, RowAltColor, 26f);
                        }
                    }
                    else if (cmd.Kind == DebugCommandKind.Toggle)
                    {
                        var row = CreatePinWrapperRow(sec.Content, cmd.Id);
                        var lbl = CreateText("Lbl", row, cmd.Label, 12, FontStyle.Normal, TextColor);
                        lbl.alignment = TextAnchor.MiddleLeft;
                        lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
                        bool cur = false;
                        try { cur = cmd.ToggleGetter != null && cmd.ToggleGetter(); } catch { }
                        CreateSwitchToggle(row, cur, next => { try { cmd.ToggleSetter?.Invoke(next); ShowStatus($"'{cmd.Label}' → {(next ? "ON" : "OFF")}"); } catch (Exception ex) { Debug.LogException(ex); } });
                    }
                    else if (cmd.Kind == DebugCommandKind.Parameterized)
                        BuildParameterizedCommandRow(sec.Content, cmd);
                }
            }

            // D. Custom DebugUIBuilder sections
            var sections = DebugCommandRegistry.CustomSections;
            for (int i = 0; i < sections.Count; i++)
            {
                var custom = sections[i];
                if (!DebugCommandRegistry.FuzzyMatch(custom.Title, _cheatSearch)) continue;
                var sec = new DebugUIBuilder(_dynamicCheatsContainer, custom.Title);
                _dynamicCheatBuilders.Add(sec);
                try { custom.BuildCallback?.Invoke(sec); } catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        private RectTransform CreatePinWrapperRow(RectTransform parent, string pinId)
        {
            var row = CreateRect("PinRow", parent);
            SetFixedHeight(row.gameObject, 30f);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 5f; hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = false; hlg.childForceExpandWidth = false;

            bool pinned = DebugCommandRegistry.IsPinned(pinId);
            Button pinBtn = null;
            pinBtn = CreateButton(row, pinned ? "Pin*" : "Pin", () =>
            {
                bool now = DebugCommandRegistry.TogglePin(pinId);
                pinBtn.GetComponentInChildren<Text>().text = now ? "Pin*" : "Pin";
                pinBtn.GetComponent<Image>().color = now ? SuccessColor : SectionColor;
                ShowStatus(now ? "Pinned to floating dock." : "Unpinned.");
            }, pinned ? SuccessColor : SectionColor, 26f, pill: true);
            SetFixedWidth(pinBtn.gameObject, 38f);
            return row;
        }

        private static void BuildOptionWidget(DebugUIBuilder sec, DebugOptionEntry opt)
        {
            object cur;
            try { cur = opt.Getter(); } catch { return; }

            if (opt.ReadOnly || opt.Setter == null)
            {
                sec.InfoRow(opt.Label, cur != null ? cur.ToString() : "null", AccentColor);
                return;
            }

            Type t = opt.ValueType;
            if (t == typeof(bool)) sec.Toggle(opt.Label, (bool)cur, v => opt.Setter(v));
            else if (t == typeof(float))
            {
                float val = Convert.ToSingle(cur);
                if (opt.HasRange) sec.SliderField(opt.Label, val, opt.Min, opt.Max, v => opt.Setter(opt.Step > 0f ? Mathf.Round(v / opt.Step) * opt.Step : v));
                else if (opt.Step > 0f) sec.StepperField(opt.Label, val, opt.Step, v => opt.Setter(v));
                else sec.FloatField(opt.Label, val, v => opt.Setter(v));
            }
            else if (t == typeof(int))
            {
                int val = Convert.ToInt32(cur);
                if (opt.HasRange) sec.SliderField(opt.Label, val, opt.Min, opt.Max, v => opt.Setter(Mathf.RoundToInt(v)));
                else if (opt.Step > 0f) sec.StepperField(opt.Label, val, opt.Step, v => opt.Setter(Mathf.RoundToInt(v)));
                else sec.IntField(opt.Label, val, v => opt.Setter(v));
            }
            else if (t == typeof(string)) sec.StringField(opt.Label, cur as string ?? string.Empty, v => opt.Setter(v));
            else if (t.IsEnum)
            {
                string[] names = Enum.GetNames(t);
                int idx = Math.Max(0, Array.IndexOf(names, cur?.ToString()));
                sec.DropdownField(opt.Label, names, idx, next => { if (next >= 0 && next < names.Length) opt.Setter(Enum.Parse(t, names[next])); });
            }
        }

        private void BuildParameterizedCommandRow(RectTransform parent, DebugCommandEntry cmd)
        {
            var row = CreateRect("ParamCmd_" + cmd.Label, parent);
            SetFixedHeight(row.gameObject, 32f);
            AddRoundedImage(row, RowColor, DebugSkin.Active.Rounded6, raycastTarget: false);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(6, 6, 3, 3); hlg.spacing = 4f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = false; hlg.childForceExpandWidth = false;

            var lbl = CreateText("Label", row, cmd.Label, 11, FontStyle.Normal, TextColor);
            lbl.alignment = TextAnchor.MiddleLeft;
            SetFixedWidth(lbl.gameObject, 96f);

            for (int p = 0; p < cmd.Parameters.Length; p++)
            {
                int idx = p;
                var inp = CreateInput(row, cmd.InputBuffers[p], cmd.Parameters[p].Name, 24f);
                inp.onValueChanged.AddListener(v => cmd.InputBuffers[idx] = v);
            }

            var run = CreateButton(row, "Run", () =>
            {
                if (DebugCommandRegistry.TryInvokeParameterized(cmd, cmd.InputBuffers, out string err)) ShowStatus($"Executed '{cmd.Label}'.");
                else ShowStatus($"Failed: {err}");
            }, AccentColor, 24f);
            SetFixedWidth(run.gameObject, 46f);
        }

        private void DisposeDynamicCheatBuilders()
        {
            for (int i = 0; i < _dynamicCheatBuilders.Count; i++) _dynamicCheatBuilders[i].DisposeTextures();
            _dynamicCheatBuilders.Clear();
        }

        // ===========================
        // TAB 3: HIERARCHY & OBJECT PICKER
        // ===========================
        private RectTransform BuildHierarchyPage(RectTransform parent)
        {
            var page = CreateRect("Page_Hierarchy", parent);
            FullAnchor(page);
            _hierarchyTab = new DebugHierarchyTab(
                page,
                ShowStatus,
                onRequestPickMode: () =>
                {
                    RequestPanelOpen(false);
                    _objectPicker.BeginPick(
                        onPicked: go =>
                        {
                            _activeTab = Tab.Hierarchy;
                            RequestPanelOpen(true);
                            _hierarchyTab.SelectGameObject(go);
                            ShowStatus($"Picked '{go.name}'");
                        },
                        onCancelled: () => RequestPanelOpen(true));
                    RefreshBubbleAndPinnedVisibility();
                },
                onHighlightObject: go => _objectPicker?.HighlightForSeconds(go, 2.5f));
            return page;
        }

        // ===========================
        // TAB 4: UNIFIED DEEP GAMECORE DIAGNOSTICS
        // ===========================
        private RectTransform BuildCorePage(RectTransform parent)
        {
            var page = CreateScrollPage(parent, "Page_Core", out RectTransform content);
            _coreTab = new DebugCoreTab(content, ShowStatus, go =>
            {
                SelectTab(Tab.Hierarchy);
                _hierarchyTab?.SelectGameObject(go);
            });
            return page;
        }

        // ===========================
        // TAB 5: PROFILER + MEMORY LEAK HUNTER + BUG REPORT HISTORY + SHELL SETTINGS
        // ===========================
        private RectTransform BuildSystemPage(RectTransform parent)
        {
            var page = CreateScrollPage(parent, "Page_System", out RectTransform content);

            // 1. Multi-Graph Profiler (FPS, FrameMs, RAM MB, DrawCalls + Spike Markers!)
            var profSec = new DebugUIBuilder(content, "Performance Profiler (Unity 6 Recorder)");
            _ownedBuilders.Add(profSec);
            profSec.Foldout(true);

            var telemetryBox = CreateRect("TelemetryBox", profSec.Content);
            AddRoundedImage(telemetryBox, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: false);
            AddBorderOverlay(telemetryBox, BorderColor);
            var tvlg = telemetryBox.gameObject.AddComponent<VerticalLayoutGroup>();
            tvlg.padding = new RectOffset(8, 8, 6, 6);
            tvlg.childControlHeight = true; tvlg.childControlWidth = true; tvlg.childForceExpandWidth = true;
            telemetryBox.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _profilerSummaryText = CreateText("Summary", telemetryBox, string.Empty, 11, FontStyle.Normal, TextColor);
            _profilerSummaryText.alignment = TextAnchor.UpperLeft;
            _profilerSummaryText.resizeTextForBestFit = false;
            _profilerSummaryText.gameObject.AddComponent<LayoutElement>().minHeight = 72f;

            profSec.Sparkline("FPS", _sampler.FpsHistory, SuccessColor, out _fpsGraph)
                   .Sparkline("Ms", _sampler.FrameMsHistory, AccentColor, out _msGraph)
                   .Sparkline("RAM MB", _sampler.MemoryMbHistory, WarningColor, out _ramGraph)
                   .Sparkline("DrawC", _sampler.DrawCallsHistory, new Color(0.70f, 0.52f, 0.96f, 1f), out _dcGraph);

            var pRow = CreateRect("ProfBtns", profSec.Content);
            SetFixedHeight(pRow.gameObject, 26f);
            var phlg = pRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            phlg.spacing = 4f; phlg.childControlHeight = true; phlg.childControlWidth = true;
            phlg.childForceExpandHeight = true; phlg.childForceExpandWidth = true;
            Button pauseG = null;
            pauseG = CreateButton(pRow, "Pause Graphs", () =>
            {
                _sampler.GraphPaused = !_sampler.GraphPaused;
                pauseG.GetComponentInChildren<Text>().text = _sampler.GraphPaused ? "Resume Graphs" : "Pause Graphs";
                pauseG.GetComponent<Image>().color = _sampler.GraphPaused ? WarningColor : RowAltColor;
            }, RowAltColor, 24f);
            CreateButton(pRow, "Reset Min/Max", () => { _sampler.ResetMinMax(); ShowStatus("Reset FPS Min/Max."); }, RowAltColor, 24f);

            // 2. Memory Leak Diff Hunter
            var leakSec = new DebugUIBuilder(content, "Memory Leak Diff Hunter");
            _ownedBuilders.Add(leakSec);
            leakSec.Foldout(true)
                   .Button("Set Memory Baseline Snapshot", () =>
                   {
                       _sampler.CaptureBaseline();
                       if (_leakDeltaText != null) _leakDeltaText.text = _sampler.FormatBaselineDelta();
                       ShowStatus("Captured memory baseline.");
                   })
                   .Label(out _leakDeltaText, 10, FontStyle.Normal, 86f);
            _leakDeltaText.text = _sampler.FormatBaselineDelta();

            // 3. Bug Report & History Browser + 1-Tap Telegram/Discord QA Send
            var bugSec = new DebugUIBuilder(content, "QA Bug Report & History (Telegram / Discord)");
            _ownedBuilders.Add(bugSec);
            bugSec.Foldout(true);
            var bugBtnRow = CreateRect("BugBtnRow", bugSec.Content);
            SetFixedHeight(bugBtnRow.gameObject, 28f);
            var bhlg = bugBtnRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            bhlg.spacing = 4f; bhlg.childControlHeight = true; bhlg.childControlWidth = true;
            bhlg.childForceExpandHeight = true; bhlg.childForceExpandWidth = true;
            CreateButton(bugBtnRow, "Save Bug Report (6 Files)", () => CaptureBugReportAsync(sendToWebhook: false).Forget(), AccentColor, 26f);
            CreateButton(bugBtnRow, "Capture & Send (TG/Discord)", () => CaptureBugReportAsync(sendToWebhook: true).Forget(), SuccessColor, 26f);

            _reportHistoryHost = CreateRect("ReportHistory", bugSec.Content);
            var rvlg = _reportHistoryHost.gameObject.AddComponent<VerticalLayoutGroup>();
            rvlg.spacing = 3f; rvlg.childControlHeight = true; rvlg.childControlWidth = true; rvlg.childForceExpandWidth = true;
            _reportHistoryHost.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // 3B. Performance & Device Tier Live Control (Core.Performance)
            var tierSec = new DebugUIBuilder(content, "Performance & Device Tiers (Core.Performance)");
            _ownedBuilders.Add(tierSec);
            tierSec.Foldout(true);
            var tierRow = CreateRect("TierBtns", tierSec.Content);
            SetFixedHeight(tierRow.gameObject, 28f);
            var thlg = tierRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            thlg.spacing = 4f; thlg.childControlHeight = true; thlg.childControlWidth = true;
            thlg.childForceExpandHeight = true; thlg.childForceExpandWidth = true;
            CreateButton(tierRow, "Low", () => SetPerfTier(Abstractions.DeviceTier.Low), RowAltColor, 26f);
            CreateButton(tierRow, "Medium", () => SetPerfTier(Abstractions.DeviceTier.Medium), RowAltColor, 26f);
            CreateButton(tierRow, "High", () => SetPerfTier(Abstractions.DeviceTier.High), RowAltColor, 26f);
            CreateButton(tierRow, "Ultra", () => SetPerfTier(Abstractions.DeviceTier.Ultra), RowAltColor, 26f);
            CreateButton(tierSec.Content, "Toggle Adaptive Thermal Guard / Battery Saver", () =>
            {
                if (Core.TryGet<Abstractions.IPerformanceService>(out var perf))
                {
                    perf.SetAdaptiveGuardEnabled(!perf.AdaptiveGuardEnabled);
                    ShowStatus($"Adaptive Guard: {(perf.AdaptiveGuardEnabled ? "ON" : "OFF")} | Tier={perf.ActiveTier} | Scale={perf.RenderScale:0.00}x");
                }
                else ShowStatus("IPerformanceService not registered.");
            }, RowAltColor, 24f);

            // 4. Shell Appearance (Opacity, Theme, Target FPS, Quality) & Device Info
            var sysSec = new DebugUIBuilder(content, "Window Settings & Device Info");
            _ownedBuilders.Add(sysSec);
            sysSec.Foldout(false)
                  .SliderField("Opacity", _panelOpacity, 0.35f, 1f, v =>
                  {
                      _panelOpacity = v;
                      if (_panelCanvasGroup != null) _panelCanvasGroup.alpha = v;
                      PlayerPrefs.SetFloat(PrefOpacity, v);
                  })
                  .DropdownField("Theme", new[] { "SR Utility Dark", "High-Contrast" }, (int)DebugSkin.Active.Mode, idx =>
                  {
                      var nextMode = (DebugThemeMode)idx;
                      if (DebugSkin.Active.Mode == nextMode) return;
                      DebugSkin.Active.SetTheme(nextMode);
                      RebuildPanelForThemeNextFrameAsync(nextMode).Forget();
                  })
                  .Label(out _systemInfoText, 10, FontStyle.Normal, 130f)
                  .Button("Copy Device Info", () =>
                  {
                      GUIUtility.systemCopyBuffer = DebugBugReporter.BuildDeviceInfo(_sampler);
                      ShowStatus("Copied device info.");
                  });

            var fpsRow = CreateRect("TargetFpsRow", sysSec.Content);
            SetFixedHeight(fpsRow.gameObject, 28f);
            var fhlg = fpsRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            fhlg.spacing = 4f; fhlg.childControlHeight = true; fhlg.childControlWidth = true;
            fhlg.childForceExpandHeight = true; fhlg.childForceExpandWidth = true;
            CreateButton(fpsRow, "15", () => { Application.targetFrameRate = 15; ShowStatus("Cap 15 FPS (low-end sim)"); }, RowAltColor, 26f);
            CreateButton(fpsRow, "30", () => { Application.targetFrameRate = 30; ShowStatus("Cap 30 FPS"); }, RowAltColor, 26f);
            CreateButton(fpsRow, "60", () => { Application.targetFrameRate = 60; ShowStatus("Cap 60 FPS"); }, RowAltColor, 26f);
            CreateButton(fpsRow, "120", () => { Application.targetFrameRate = 120; ShowStatus("Cap 120 FPS"); }, RowAltColor, 26f);
            CreateButton(fpsRow, "Max", () => { Application.targetFrameRate = -1; ShowStatus("Target FPS Unlimited"); }, RowAltColor, 26f);

            string[] qualityNames = QualitySettings.names;
            if (qualityNames != null && qualityNames.Length > 0)
            {
                sysSec.DropdownField("Quality", qualityNames, QualitySettings.GetQualityLevel(), idx =>
                {
                    QualitySettings.SetQualityLevel(idx, applyExpensiveChanges: true);
                    ShowStatus($"Quality → {qualityNames[idx]}");
                });
            }

            return page;
        }

        private void RefreshBugReportHistory()
        {
            if (_reportHistoryHost == null) return;
            for (int i = _reportHistoryHost.childCount - 1; i >= 0; i--)
                Destroy(_reportHistoryHost.GetChild(i).gameObject);

            var reports = DebugBugReporter.ListReports();
            if (reports.Length == 0)
            {
                var empty = CreateText("Empty", _reportHistoryHost, "(No bug reports captured yet)", 10, FontStyle.Italic, MutedTextColor);
                SetFixedHeight(empty.gameObject, 18f);
                return;
            }

            int max = Mathf.Min(reports.Length, 6);
            for (int i = 0; i < max; i++)
            {
                string dir = reports[i];
                string name = System.IO.Path.GetFileName(dir);
                var row = CreateRect("Rep_" + i, _reportHistoryHost);
                SetFixedHeight(row.gameObject, 24f);
                var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 4f; hlg.childControlHeight = true; hlg.childControlWidth = true;
                hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

                CreateButton(row, name, () =>
                {
                    GUIUtility.systemCopyBuffer = dir;
                    ShowStatus($"Copied path: {name}");
                }, RowAltColor, 22f);

                var send = CreateButton(row, "Send", () =>
                {
                    SendSavedReportAsync(dir).Forget();
                }, SuccessColor, 22f);
                SetFixedWidth(send.gameObject, 44f);

                var del = CreateButton(row, "Del", () =>
                {
                    DebugBugReporter.DeleteReport(dir);
                    RefreshBugReportHistory();
                }, DangerColor, 22f);
                SetFixedWidth(del.gameObject, 36f);
            }
        }

        // ===========================
        // TELEMETRY TICK
        // ===========================
        private void RefreshActivePanelTelemetry()
        {
            if (!_panelBuilt) return;

            float ts = Time.timeScale;
            if (_headerFpsDot != null)
                _headerFpsDot.color = _sampler.Fps >= 55f ? SuccessColor : (_sampler.Fps >= 30f ? WarningColor : DangerColor);
            if (_panelHeaderStats != null)
            {
                _panelHeaderStats.text = Mathf.Abs(ts - 1f) > 0.01f
                    ? $"{_sampler.Fps:0} FPS  |  {_sampler.FrameMs:0.0}ms  |  {_sampler.AllocatedMb:0}MB  |  {ts:0.##}x"
                    : $"{_sampler.Fps:0} FPS  |  {_sampler.FrameMs:0.0}ms  |  {_sampler.AllocatedMb:0}MB";
            }

            switch (_activeTab)
            {
                case Tab.Console:
                    _consoleTab?.Refresh();
                    break;
                case Tab.Cheats:
                    if (_cheatsDirty) RebuildDynamicCheats();
                    if (_timeScaleSlider != null)
                        _timeScaleSlider.SetValueWithoutNotify(Mathf.Clamp(Time.timeScale, _timeScaleSlider.minValue, _timeScaleSlider.maxValue));
                    RefreshWatchesAndCustomSections();
                    break;
                case Tab.Core:
                    if (Time.unscaledTime >= _nextCoreRefresh)
                    {
                        _nextCoreRefresh = Time.unscaledTime + 0.5f;
                        _coreTab?.Refresh();
                    }
                    break;
                case Tab.System:
                    if (_profilerSummaryText != null) _profilerSummaryText.text = _sampler.FormatFullProfilerSummary();
                    if (Time.unscaledTime >= _nextSystemSlowRefresh)
                    {
                        _nextSystemSlowRefresh = Time.unscaledTime + 1.5f;
                        if (_leakDeltaText != null && _sampler.Baseline.Valid) _leakDeltaText.text = _sampler.FormatBaselineDelta();
                        if (_systemInfoText != null) _systemInfoText.text = DebugBugReporter.BuildDeviceInfo(_sampler);
                    }
                    DebugGraphRenderer.Redraw(_fpsGraph, _sampler.FpsHistory, _sampler.SpikeMarkers, SuccessColor);
                    DebugGraphRenderer.Redraw(_msGraph, _sampler.FrameMsHistory, _sampler.SpikeMarkers, AccentColor);
                    DebugGraphRenderer.Redraw(_ramGraph, _sampler.MemoryMbHistory, null, WarningColor);
                    DebugGraphRenderer.Redraw(_dcGraph, _sampler.DrawCallsHistory, null, new Color(0.75f, 0.50f, 1f, 1f));
                    break;
            }
        }

        private void RefreshWatchesAndCustomSections()
        {
            for (int i = 0; i < _watchRows.Count; i++)
            {
                var (w, lbl) = _watchRows[i];
                if (lbl == null) continue;
                try { lbl.text = w.Provider?.Invoke() ?? "null"; }
                catch (Exception ex) { lbl.text = $"<ERR: {ex.Message}>"; }
            }
            var sections = DebugCommandRegistry.CustomSections;
            for (int i = 0; i < sections.Count; i++)
            {
                try { sections[i].RefreshCallback?.Invoke(); } catch { }
            }
        }

        private async UniTaskVoid CaptureBugReportAsync(bool sendToWebhook = false)
        {
            string dir = await DebugBugReporter.CaptureAsync(_canvas, _sampler);
            RefreshBugReportHistory();
            if (!sendToWebhook)
            {
                ShowStatus($"Bug Report saved: {System.IO.Path.GetFileName(dir)}");
                return;
            }

            ShowStatus("Sending report to QA Webhook...");
            var res = await DebugBugReporter.SendToWebhookAsync(dir);
            ShowStatus(res.Success
                ? $"Sent {System.IO.Path.GetFileName(dir)} (HTTP {res.StatusCode})"
                : $"Webhook failed: {res.ErrorMessage}");
        }

        private async UniTaskVoid SendSavedReportAsync(string dir)
        {
            ShowStatus("Sending saved report...");
            var res = await DebugBugReporter.SendToWebhookAsync(dir);
            ShowStatus(res.Success
                ? $"Sent {System.IO.Path.GetFileName(dir)} (HTTP {res.StatusCode})"
                : $"Webhook failed: {res.ErrorMessage}");
        }

        private void SetPerfTier(Abstractions.DeviceTier tier)
        {
            if (Core.TryGet<Abstractions.IPerformanceService>(out var perf))
            {
                perf.SetTier(tier, persist: false);
                ShowStatus($"Performance Tier -> {perf.ActiveTier} ({perf.TargetFrameRate} FPS, Scale {perf.RenderScale:0.00}x)");
            }
            else
            {
                ShowStatus("IPerformanceService not registered in this scene.");
            }
        }

        private static void ApplyTimeScale(float scale)
        {
            if (Core.TryGet<GameCore.Kernel.ITimeService>(out var timeSvc))
                timeSvc.SetTimeScale(scale, syncUnityTimeScale: true);
            else
                Time.timeScale = scale;
        }

        private static void ReloadActiveScene()
        {
            if (Core.TryGet<Abstractions.ISceneLoader>(out var loader))
                loader.ReloadCurrentAsync().Forget();
            else
                SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }

        private async UniTaskVoid RebuildPanelForThemeNextFrameAsync(DebugThemeMode nextMode)
        {
            await UniTask.Yield(PlayerLoopTiming.Update);
            if (this == null) return;
            RebuildPanelForTheme();
            ShowStatus($"Theme → {nextMode}");
        }

        private void RebuildPanelForTheme()
        {
            if (!_panelBuilt || _canvasRect == null) return;
            Tab savedTab = _activeTab;
            bool wasOpen = _panelOpen;

            _hierarchyTab?.Dispose(); _hierarchyTab = null;
            _coreTab?.Dispose(); _coreTab = null;
            _consoleTab = null;
            for (int i = 0; i < _ownedBuilders.Count; i++) _ownedBuilders[i].DisposeTextures();
            _ownedBuilders.Clear();
            DisposeDynamicCheatBuilders();
            _watchRows.Clear();

            if (_panelRoot != null)
            {
                Destroy(_panelRoot.gameObject);
                _panelRoot = null;
            }

            _panelBuilt = false;
            _cheatsDirty = true;
            BuildMainInspectorWindow(_canvasRect);
            _panelBuilt = true;
            ApplyDockLayout();
            _panelRoot.gameObject.SetActive(wasOpen);
            SelectTab(savedTab);
            RefreshActivePanelTelemetry();
        }

        private void ShowStatus(string message)
        {
            if (_statusBannerText == null) return;
            _statusBannerText.text = message;
            _statusBannerText.gameObject.SetActive(true);
            _statusBannerUntil = Time.unscaledTime + 3.5f;
        }
    }
}
#endif
