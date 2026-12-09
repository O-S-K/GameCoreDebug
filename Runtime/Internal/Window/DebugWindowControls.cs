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
    /// yasirkula-style Draggable Floating Bubble that snaps smoothly to left/right screen edges,
    /// remembers its position via PlayerPrefs, shows live FPS dot + [I | W | E] pills,
    /// flashes red on new Exceptions, and cleanly distinguishes Drag (>10px) vs Tap!
    /// </summary>
    internal sealed class DebugFloatingBubble : MonoBehaviour, IPointerDownHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler
    {
        private const string PrefX = "GameCore.Debug.BubbleX";
        private const string PrefY = "GameCore.Debug.BubbleY";

        private RectTransform _rect;
        private RectTransform _canvasRect;
        private Image _bgImage;
        private Image _fpsDot;
        private Text _fpsText;
        private Text _logText;
        private Text _warnText;
        private Text _errText;
        private Action _onTap;

        private bool _dragging;
        private Vector2 _dragOffset;
        private bool _snapping;
        private Vector2 _snapTarget;
        private float _flashUntil;

        public static DebugFloatingBubble Create(RectTransform canvasRect, Action onTap)
        {
            var root = CreateRect("FloatingBubble", canvasRect);
            root.anchorMin = new Vector2(0.5f, 0.5f);
            root.anchorMax = new Vector2(0.5f, 0.5f);
            root.pivot = new Vector2(0.5f, 0.5f);
            root.sizeDelta = new Vector2(158f, 28f);

            var bg = AddRoundedImage(root, PanelColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(root, BorderColor);
            var hlg = root.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(8, 8, 2, 2);
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = false;
            hlg.childForceExpandWidth = false;

            var dotRect = CreateRect("FpsDot", root);
            var dotLe = dotRect.gameObject.AddComponent<LayoutElement>();
            dotLe.minWidth = 8f; dotLe.preferredWidth = 8f; dotLe.minHeight = 8f; dotLe.preferredHeight = 8f;
            var dotImg = AddRoundedImage(dotRect, SuccessColor, DebugSkin.Active.Circle, raycastTarget: false);

            var fpsTxt = CreateText("Fps", root, "60", 11, FontStyle.Bold, TextColor);
            fpsTxt.alignment = TextAnchor.MiddleLeft;
            fpsTxt.resizeTextForBestFit = false;
            SetFixedWidth(fpsTxt.gameObject, 28f);

            var sep = CreateRect("Sep", root);
            SetFixedWidth(sep.gameObject, 1f);
            SetFixedHeight(sep.gameObject, 14f);
            AddFlatImage(sep, BorderColor, raycastTarget: false);

            CreateCounterLabel(root, "I:0", MutedTextColor, out Text logTxt);
            CreateCounterLabel(root, "W:0", MutedTextColor, out Text warnTxt);
            CreateCounterLabel(root, "E:0", MutedTextColor, out Text errTxt);

            var bubble = root.gameObject.AddComponent<DebugFloatingBubble>();
            bubble._rect = root;
            bubble._canvasRect = canvasRect;
            bubble._bgImage = bg;
            bubble._fpsDot = dotImg;
            bubble._fpsText = fpsTxt;
            bubble._logText = logTxt;
            bubble._warnText = warnTxt;
            bubble._errText = errTxt;
            bubble._onTap = onTap;
            bubble.RestoreSavedPosition();
            return bubble;
        }

        private static void CreateCounterLabel(RectTransform parent, string text, Color color, out Text label)
        {
            label = CreateText("Cnt", parent, text, 10, FontStyle.Bold, color);
            label.alignment = TextAnchor.MiddleCenter;
            label.resizeTextForBestFit = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            SetFixedWidth(label.gameObject, 28f);
            SetFixedHeight(label.gameObject, 20f);
        }

        public void UpdateMetrics(float fps, int logs, int warns, int errs, bool newErrorOccurred)
        {
            if (_fpsText != null) _fpsText.text = $"{fps:0}";
            if (_fpsDot != null)
                _fpsDot.color = fps >= 55f ? SuccessColor : (fps >= 30f ? WarningColor : DangerColor);

            if (_logText != null)
            {
                _logText.text = logs > 999 ? "999" : $"I:{logs}";
                _logText.color = logs > 0 ? TextColor : MutedTextColor;
            }
            if (_warnText != null)
            {
                _warnText.text = warns > 999 ? "999" : $"W:{warns}";
                _warnText.color = warns > 0 ? WarningColor : MutedTextColor;
            }
            if (_errText != null)
            {
                _errText.text = errs > 999 ? "999" : $"E:{errs}";
                _errText.color = errs > 0 ? DangerColor : MutedTextColor;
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
                    _rect.anchoredPosition = _snapTarget;
                    _snapping = false;
                }
            }

            if (_bgImage != null)
            {
                if (Time.unscaledTime < _flashUntil)
                {
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 16f);
                    _bgImage.color = Color.Lerp(PanelColor, DangerColor, pulse * 0.65f);
                }
                else
                {
                    _bgImage.color = PanelColor;
                }
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            _snapping = false;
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

        private void SnapToNearestEdge()
        {
            if (_canvasRect == null) return;
            float halfW = _canvasRect.rect.width * 0.5f;
            float halfBubble = _rect.rect.width * 0.5f + 8f;
            float targetX = _rect.anchoredPosition.x >= 0f ? (halfW - halfBubble) : (-halfW + halfBubble);
            _snapTarget = ClampToCanvas(new Vector2(targetX, _rect.anchoredPosition.y));
            _snapping = true;
            PlayerPrefs.SetFloat(PrefX, _snapTarget.x);
            PlayerPrefs.SetFloat(PrefY, _snapTarget.y);
        }

        private void RestoreSavedPosition()
        {
            if (PlayerPrefs.HasKey(PrefX) && PlayerPrefs.HasKey(PrefY))
            {
                _rect.anchoredPosition = new Vector2(PlayerPrefs.GetFloat(PrefX), PlayerPrefs.GetFloat(PrefY));
            }
            else
            {
                // Default top-right
                _rect.anchoredPosition = new Vector2(180f, 380f);
            }
        }

        public void ReclampToCanvas()
        {
            if (_rect == null || _canvasRect == null) return;
            _rect.anchoredPosition = ClampToCanvas(_rect.anchoredPosition);
        }

        private Vector2 ClampToCanvas(Vector2 pos)
        {
            if (_canvasRect == null) return pos;
            float halfW = Mathf.Max(100f, _canvasRect.rect.width * 0.5f - _rect.rect.width * 0.5f - 6f);
            float halfH = Mathf.Max(100f, _canvasRect.rect.height * 0.5f - _rect.rect.height * 0.5f - 14f);
            return new Vector2(Mathf.Clamp(pos.x, -halfW, halfW), Mathf.Clamp(pos.y, -halfH, halfH));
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
