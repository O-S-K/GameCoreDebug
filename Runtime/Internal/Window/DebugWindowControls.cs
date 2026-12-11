#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    public enum DebugDockMode : byte
    {
        Bottom = 0,
        Top = 1,
        Right = 2,
        Floating = 3,
        Fullscreen = 4
    }

    /// <summary>
    /// Compact draggable Floating Debug Pill (~58x24px, expands to ~86x24px only on Warnings/Errors):
    /// - Snaps smoothly to left/right screen edges and stores normalized edge+Y ratio (safe across Portrait &lt;-&gt; Landscape!)
    /// - Tracks live Canvas rect size so it can NEVER drift outside the Canvas or SafeArea on resize/orientation change.
    /// </summary>
    internal sealed class DebugFloatingBubble : MonoBehaviour, IPointerDownHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler
    {
        private const string PrefSide = "GameCore.Debug.BubbleSideV2";
        private const string PrefNormY = "GameCore.Debug.BubbleNormYV2";
        private const float CompactWidth = 58f;
        private const float AlertWidth = 88f;
        private const float BubbleHeight = 24f;
        private const float EdgeMargin = 6f;

        private RectTransform _rect;
        private RectTransform _canvasRect;
        private Image _bgImage;
        private Image _fpsDot;
        private Text _fpsText;
        private GameObject _alertRoot;
        private Text _alertText;
        private Action _onTap;

        private bool _dragging;
        private Vector2 _dragOffset;
        private bool _snapping;
        private Vector2 _snapTarget;
        private float _flashUntil;
        private int _savedSide = 1; // +1 right, -1 left
        private float _savedAnchorY = 0.86f; // 0..1 normalized Y (0.86 = upper edge, inside safe area)
        private bool _hasAlertBadge;

        public static DebugFloatingBubble Create(RectTransform canvasRect, Action onTap)
        {
            var root = CreateRect("FloatingBubble", canvasRect);
            root.pivot = new Vector2(0.5f, 0.5f);
            root.sizeDelta = new Vector2(CompactWidth, BubbleHeight);

            var bgColor = new Color(PanelColor.r, PanelColor.g, PanelColor.b, 0.88f);
            var bg = AddRoundedImage(root, bgColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(root, BorderColor);
            var hlg = root.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(7, 7, 2, 2);
            hlg.spacing = 4f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = false;
            hlg.childForceExpandWidth = false;

            var dotRect = CreateRect("FpsDot", root);
            var dotLe = dotRect.gameObject.AddComponent<LayoutElement>();
            dotLe.minWidth = 7f; dotLe.preferredWidth = 7f; dotLe.minHeight = 7f; dotLe.preferredHeight = 7f;
            var dotImg = AddRoundedImage(dotRect, SuccessColor, DebugSkin.Active.Circle, raycastTarget: false);

            var fpsTxt = CreateText("Fps", root, "60", 11, FontStyle.Bold, TextColor);
            fpsTxt.alignment = TextAnchor.MiddleCenter;
            fpsTxt.resizeTextForBestFit = false;
            fpsTxt.horizontalOverflow = HorizontalWrapMode.Overflow;
            SetFixedWidth(fpsTxt.gameObject, 28f);

            var alertRect = CreateRect("AlertBadge", root);
            SetFixedWidth(alertRect.gameObject, 28f);
            SetFixedHeight(alertRect.gameObject, 18f);
            var alertTxt = CreateText("AlertTxt", alertRect, "", 10, FontStyle.Bold, DangerColor);
            alertTxt.alignment = TextAnchor.MiddleCenter;
            alertTxt.resizeTextForBestFit = false;
            alertTxt.horizontalOverflow = HorizontalWrapMode.Overflow;
            var alertTxtRt = alertTxt.rectTransform;
            alertTxtRt.anchorMin = Vector2.zero;
            alertTxtRt.anchorMax = Vector2.one;
            alertTxtRt.offsetMin = Vector2.zero;
            alertTxtRt.offsetMax = Vector2.zero;
            alertRect.gameObject.SetActive(false);

            var bubble = root.gameObject.AddComponent<DebugFloatingBubble>();
            bubble._rect = root;
            bubble._canvasRect = canvasRect;
            bubble._bgImage = bg;
            bubble._fpsDot = dotImg;
            bubble._fpsText = fpsTxt;
            bubble._alertRoot = alertRect.gameObject;
            bubble._alertText = alertTxt;
            bubble._onTap = onTap;
            bubble.LoadNormalizedPrefs();
            bubble.ApplyDockedAnchor();
            return bubble;
        }

        public void UpdateMetrics(float fps, int logs, int warns, int errs, bool newErrorOccurred)
        {
            if (_fpsText != null) _fpsText.text = $"{fps:0}";
            if (_fpsDot != null)
                _fpsDot.color = fps >= 55f ? SuccessColor : (fps >= 30f ? WarningColor : DangerColor);

            bool showAlert = errs > 0 || warns > 0;
            if (_alertRoot != null && _alertText != null)
            {
                if (_alertRoot.activeSelf != showAlert)
                    _alertRoot.SetActive(showAlert);

                if (errs > 0)
                {
                    _alertText.text = errs > 99 ? "!99" : $"!{errs}";
                    _alertText.color = DangerColor;
                }
                else if (warns > 0)
                {
                    _alertText.text = warns > 99 ? "▲99" : $"▲{warns}";
                    _alertText.color = WarningColor;
                }
            }

            if (showAlert != _hasAlertBadge)
            {
                _hasAlertBadge = showAlert;
                _rect.sizeDelta = new Vector2(showAlert ? AlertWidth : CompactWidth, BubbleHeight);
                if (!_dragging && !_snapping)
                    ApplyDockedAnchor();
            }

            if (newErrorOccurred)
                _flashUntil = Time.unscaledTime + 1.2f;
        }

        private void Update()
        {
            if (_snapping)
            {
                _rect.anchoredPosition = Vector2.Lerp(_rect.anchoredPosition, _snapTarget, Mathf.Clamp01(Time.unscaledDeltaTime * 14f));
                if (Vector2.SqrMagnitude(_rect.anchoredPosition - _snapTarget) < 1f)
                {
                    _snapping = false;
                    ApplyDockedAnchor();
                }
            }

            if (_bgImage != null)
            {
                var baseCol = new Color(PanelColor.r, PanelColor.g, PanelColor.b, 0.88f);
                if (Time.unscaledTime < _flashUntil)
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 16f);
                    _bgImage.color = Color.Lerp(baseCol, DangerColor, pulse * 0.65f);
                }
                else
                {
                    _bgImage.color = baseCol;
                }
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _snapping = false;
            ConvertToCenterAnchorPreservingPosition();
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, eventData.position, eventData.pressEventCamera, out Vector2 local))
                _dragOffset = _rect.anchoredPosition - local;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            _dragging = true;
            _snapping = false;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, eventData.position, eventData.pressEventCamera, out Vector2 local))
                _rect.anchoredPosition = ClampToCanvas(local + _dragOffset);
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            _dragging = false;
            SnapToNearestEdge();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (_dragging) return;
            _onTap?.Invoke();
        }

        private void ConvertToCenterAnchorPreservingPosition()
        {
            if (_rect == null || _canvasRect == null) return;
            Vector2 localPos = _canvasRect.InverseTransformPoint(_rect.position);
            _rect.anchorMin = new Vector2(0.5f, 0.5f);
            _rect.anchorMax = new Vector2(0.5f, 0.5f);
            _rect.anchoredPosition = localPos;
        }

        private void SnapToNearestEdge()
        {
            if (_canvasRect == null || _canvasRect.rect.width <= 1f) return;
            GetBounds(out float maxX, out float maxY);

            _savedSide = _rect.anchoredPosition.x >= 0f ? 1 : -1;
            float normCenteredY = maxY > 1f ? Mathf.Clamp(_rect.anchoredPosition.y / maxY, -1f, 1f) : 0.72f;
            _savedAnchorY = Mathf.Clamp(0.5f + normCenteredY * 0.44f, 0.06f, 0.94f);
            _snapTarget = new Vector2(_savedSide * maxX, _rect.anchoredPosition.y);
            _snapTarget.y = Mathf.Clamp(_snapTarget.y, -maxY, maxY);
            _snapping = true;

            PlayerPrefs.SetInt(PrefSide, _savedSide);
            PlayerPrefs.SetFloat(PrefNormY, _savedAnchorY);
        }

        private void LoadNormalizedPrefs()
        {
            _savedSide = PlayerPrefs.HasKey(PrefSide) ? (PlayerPrefs.GetInt(PrefSide, 1) >= 0 ? 1 : -1) : 1;
            _savedAnchorY = PlayerPrefs.HasKey(PrefNormY) ? Mathf.Clamp(PlayerPrefs.GetFloat(PrefNormY, 0.86f), 0.06f, 0.94f) : 0.86f;
        }

        /// <summary>
        /// Anchors the bubble directly to the left (0) or right (1) Canvas edge with a small pixel inset.
        /// Guarantees it can NEVER fall outside the Canvas regardless of CanvasScaler timing, Portrait/Landscape switch, or resize!
        /// </summary>
        private void ApplyDockedAnchor()
        {
            if (_rect == null) return;
            float anchorX = _savedSide > 0 ? 1f : 0f;
            float bw = _rect.sizeDelta.x > 0f ? _rect.sizeDelta.x : CompactWidth;
            float insetX = _savedSide > 0 ? -(bw * 0.5f + EdgeMargin) : (bw * 0.5f + EdgeMargin);

            _rect.anchorMin = new Vector2(anchorX, _savedAnchorY);
            _rect.anchorMax = new Vector2(anchorX, _savedAnchorY);
            _rect.anchoredPosition = new Vector2(insetX, 0f);
        }

        public void ReclampToCanvas()
        {
            if (!_dragging && !_snapping)
                ApplyDockedAnchor();
        }

        private void GetBounds(out float maxX, out float maxY)
        {
            float bw = _rect.sizeDelta.x > 0f ? _rect.sizeDelta.x : CompactWidth;
            float bh = _rect.sizeDelta.y > 0f ? _rect.sizeDelta.y : BubbleHeight;
            maxX = Mathf.Max(0f, _canvasRect.rect.width * 0.5f - bw * 0.5f - EdgeMargin);
            maxY = Mathf.Max(0f, _canvasRect.rect.height * 0.5f - bh * 0.5f - 14f);
        }

        private Vector2 ClampToCanvas(Vector2 pos)
        {
            if (_canvasRect == null || _canvasRect.rect.width <= 1f) return pos;
            GetBounds(out float maxX, out float maxY);
            return new Vector2(Mathf.Clamp(pos.x, -maxX, maxX), Mathf.Clamp(pos.y, -maxY, maxY));
        }
    }

    /// <summary>Generic drag handle for Floating Debug Window and Draggable Pinned HUD.</summary>
    internal sealed class DebugDragHandle : MonoBehaviour, IPointerDownHandler, IDragHandler
    {
        public RectTransform Target;
        public RectTransform Bounds;
        public Action<Vector2> OnMoved;
        private Vector2 _offset;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (Target == null || Bounds == null) return;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(Bounds, eventData.position, eventData.pressEventCamera, out Vector2 local))
                _offset = Target.anchoredPosition - local;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (Target == null || Bounds == null) return;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(Bounds, eventData.position, eventData.pressEventCamera, out Vector2 local))
            {
                Vector2 next = local + _offset;
                float halfW = Mathf.Max(60f, Bounds.rect.width * 0.5f - 40f);
                float halfH = Mathf.Max(60f, Bounds.rect.height * 0.5f - 40f);
                next.x = Mathf.Clamp(next.x, -halfW, halfW);
                next.y = Mathf.Clamp(next.y, -halfH, halfH);
                Target.anchoredPosition = next;
                OnMoved?.Invoke(next);
            }
        }
    }

    /// <summary>Interactive drag-resize handle for Bottom/Top/Right/Floating debug windows (supports live Canvas coordinate conversion + hover highlight).</summary>
    internal sealed class DebugResizeHandle : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public RectTransform CanvasRect;
        public Image HighlightGraphic;
        public Func<DebugDockMode> GetDockMode;
        public Action<Vector2> OnResizeDelta;

        private Vector2 _lastLocal;
        private RectTransform _parentRect;
        private Color _idleColor;
        private bool _dragging;

        private void Start()
        {
            if (HighlightGraphic != null) _idleColor = HighlightGraphic.color;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (HighlightGraphic != null && !_dragging) HighlightGraphic.color = AccentColor;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (HighlightGraphic != null && !_dragging) HighlightGraphic.color = _idleColor;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _dragging = true;
            if (HighlightGraphic != null) HighlightGraphic.color = AccentColor;
            _parentRect = CanvasRect != null ? CanvasRect : (GetComponentInParent<Canvas>()?.transform as RectTransform);
            if (_parentRect != null)
                RectTransformUtility.ScreenPointToLocalPointInRectangle(_parentRect, eventData.position, eventData.pressEventCamera, out _lastLocal);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_parentRect == null) return;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_parentRect, eventData.position, eventData.pressEventCamera, out Vector2 cur))
            {
                Vector2 delta = cur - _lastLocal;
                _lastLocal = cur;
                OnResizeDelta?.Invoke(delta);
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _dragging = false;
            if (HighlightGraphic != null) HighlightGraphic.color = _idleColor;
        }
    }

    /// <summary>Interactive vertical split-pane divider (drag up/down to resize two stacked panes smoothly).</summary>
    internal sealed class DebugSplitDivider : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public RectTransform ContainerRect;
        public Image HighlightGraphic;
        public Action<float> OnDeltaY;

        private Vector2 _lastLocal;
        private Color _idleColor;
        private bool _dragging;

        private void Start()
        {
            if (HighlightGraphic != null) _idleColor = HighlightGraphic.color;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (HighlightGraphic != null && !_dragging) HighlightGraphic.color = AccentColor;
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            if (HighlightGraphic != null && !_dragging) HighlightGraphic.color = _idleColor;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _dragging = true;
            if (HighlightGraphic != null) HighlightGraphic.color = AccentColor;
            var host = ContainerRect != null ? ContainerRect : (GetComponentInParent<Canvas>()?.transform as RectTransform);
            if (host != null)
                RectTransformUtility.ScreenPointToLocalPointInRectangle(host, eventData.position, eventData.pressEventCamera, out _lastLocal);
        }

        public void OnDrag(PointerEventData eventData)
        {
            var host = ContainerRect != null ? ContainerRect : (GetComponentInParent<Canvas>()?.transform as RectTransform);
            if (host == null) return;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(host, eventData.position, eventData.pressEventCamera, out Vector2 cur))
            {
                float dy = cur.y - _lastLocal.y;
                _lastLocal = cur;
                OnDeltaY?.Invoke(dy);
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            _dragging = false;
            if (HighlightGraphic != null) HighlightGraphic.color = _idleColor;
        }
    }

    /// <summary>Commercial 4-digit numeric keypad PIN gate for staging/external QA builds.</summary>
    internal sealed class DebugPinKeypad
    {
        public RectTransform Root { get; }
        private readonly Text _dotsText;
        private readonly Text _errorText;
        private string _entered = string.Empty;
        private readonly Func<string> _getExpectedPin;
        private readonly Action _onUnlocked;

        public DebugPinKeypad(RectTransform canvasRect, Func<string> getExpectedPin, Action onUnlocked)
        {
            _getExpectedPin = getExpectedPin;
            _onUnlocked = onUnlocked;

            Root = CreateRect("PinKeypadModal", canvasRect);
            Root.anchorMin = new Vector2(0.5f, 0.5f);
            Root.anchorMax = new Vector2(0.5f, 0.5f);
            Root.pivot = new Vector2(0.5f, 0.5f);
            Root.sizeDelta = new Vector2(246f, 290f);
            AddRoundedImage(Root, PanelColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(Root, BorderColor);

            var vlg = Root.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(14, 14, 12, 12);
            vlg.spacing = 8f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;

            var title = CreateText("Title", Root, "Enter Debug PIN", 14, FontStyle.Bold, AccentColor);
            title.alignment = TextAnchor.MiddleCenter;
            SetFixedHeight(title.gameObject, 22f);

            _dotsText = CreateText("Dots", Root, "_ _ _ _", 20, FontStyle.Bold, TextColor);
            _dotsText.alignment = TextAnchor.MiddleCenter;
            SetFixedHeight(_dotsText.gameObject, 28f);

            _errorText = CreateText("Err", Root, string.Empty, 11, FontStyle.Normal, DangerColor);
            _errorText.alignment = TextAnchor.MiddleCenter;
            SetFixedHeight(_errorText.gameObject, 16f);

            string[,] keys =
            {
                { "1", "2", "3" },
                { "4", "5", "6" },
                { "7", "8", "9" },
                { "C", "0", "X" }
            };

            for (int r = 0; r < 4; r++)
            {
                var row = CreateRect("Row_" + r, Root);
                SetFixedHeight(row.gameObject, 38f);
                var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 6f;
                hlg.childControlHeight = true;
                hlg.childControlWidth = true;
                hlg.childForceExpandHeight = true;
                hlg.childForceExpandWidth = true;

                for (int c = 0; c < 3; c++)
                {
                    string k = keys[r, c];
                    Color col = k == "X" ? DangerColor : (k == "C" ? SectionColor : RowAltColor);
                    CreateButton(row, k, () => PressKey(k), col, 36f);
                }
            }

            Root.gameObject.SetActive(false);
        }

        public void Show()
        {
            _entered = string.Empty;
            _errorText.text = string.Empty;
            RefreshDots();
            Root.gameObject.SetActive(true);
        }

        public void Hide() => Root.gameObject.SetActive(false);

        private void PressKey(string key)
        {
            if (key == "X") { Hide(); return; }
            if (key == "C") { _entered = string.Empty; _errorText.text = string.Empty; RefreshDots(); return; }

            string expected = _getExpectedPin?.Invoke() ?? string.Empty;
            int targetLen = Mathf.Max(4, expected.Length);
            if (_entered.Length < targetLen)
                _entered += key;

            RefreshDots();
            if (_entered.Length >= targetLen)
            {
                if (string.Equals(_entered, expected, StringComparison.Ordinal))
                {
                    Hide();
                    _onUnlocked?.Invoke();
                }
                else
                {
                    _errorText.text = "Incorrect PIN";
                    _entered = string.Empty;
                    RefreshDots();
                }
            }
        }

        private void RefreshDots()
        {
            string expected = _getExpectedPin?.Invoke() ?? "0000";
            int len = Mathf.Max(4, expected.Length);
            var chars = new char[len * 2 - 1];
            for (int i = 0; i < len; i++)
            {
                chars[i * 2] = i < _entered.Length ? '●' : '_';
                if (i < len - 1) chars[i * 2 + 1] = ' ';
            }
            _dotsText.text = new string(chars);
        }
    }
}
#endif
