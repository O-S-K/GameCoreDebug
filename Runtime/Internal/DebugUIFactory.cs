#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.DebugTools
{
    internal static class DebugUIFactory
    {
        public static Color PanelColor => DebugSkin.Active.Palette.WindowBg;
        public static Color HeaderColor => DebugSkin.Active.Palette.HeaderBg;
        public static Color SectionColor => DebugSkin.Active.Palette.CardBg;
        public static Color BorderColor => DebugSkin.Active.Palette.CardBorder;
        public static Color RowColor => DebugSkin.Active.Palette.RowBg;
        public static Color RowAltColor => DebugSkin.Active.Palette.RowAltBg;
        public static Color InputBgColor => DebugSkin.Active.Palette.InputBg;
        public static Color TextColor => DebugSkin.Active.Palette.TextPrimary;
        public static Color MutedTextColor => DebugSkin.Active.Palette.TextMuted;
        public static Color AccentColor => DebugSkin.Active.Palette.Accent;
        public static Color SuccessColor => DebugSkin.Active.Palette.Success;
        public static Color WarningColor => DebugSkin.Active.Palette.Warning;
        public static Color DangerColor => DebugSkin.Active.Palette.Danger;

        private static Font s_BuiltinFont;

        public static Font GetBuiltinFont()
        {
            if (s_BuiltinFont == null)
                s_BuiltinFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            return s_BuiltinFont;
        }

        public static RectTransform CreateRect(string name, Transform parent)
        {
            var obj = new GameObject(name, typeof(RectTransform));
            var rect = obj.GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.localScale = Vector3.one;
            return rect;
        }

        public static Image AddImage(RectTransform rect, Color color, bool raycastTarget = true)
            => AddRoundedImage(rect, color, DebugSkin.Active.Rounded4, raycastTarget);

        public static Image AddBorderOverlay(RectTransform parent, Color? color = null)
        {
            var border = CreateRect("_Border", parent);
            FullAnchor(border);
            var le = border.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            return AddRoundedImage(border, color ?? BorderColor, DebugSkin.Active.Border4, raycastTarget: false);
        }

        public static RectTransform CreateDivider(RectTransform parent, Color? color = null)
        {
            var line = CreateRect("Divider", parent);
            SetFixedHeight(line.gameObject, 1f);
            AddFlatImage(line, color ?? BorderColor, raycastTarget: false);
            return line;
        }

        public static Image AddFlatImage(RectTransform rect, Color color, bool raycastTarget = true)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = raycastTarget;
            return image;
        }

        public static Image AddRoundedImage(RectTransform rect, Color color, Sprite sprite, bool raycastTarget = true)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.type = sprite != null && sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            image.color = color;
            image.raycastTarget = raycastTarget;
            return image;
        }

        public static void FullAnchor(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        public static LayoutElement SetFixedHeight(GameObject go, float h)
        {
            var le = go.TryGetComponent(out LayoutElement existing) ? existing : go.AddComponent<LayoutElement>(); // GetComponent + ?? never adds in the Editor (fake null)
            le.minHeight = h;
            le.preferredHeight = h;
            le.flexibleHeight = 0f;
            return le;
        }

        public static LayoutElement SetFixedWidth(GameObject go, float w)
        {
            var le = go.TryGetComponent(out LayoutElement existing) ? existing : go.AddComponent<LayoutElement>(); // GetComponent + ?? never adds in the Editor (fake null)
            le.minWidth = w;
            le.preferredWidth = w;
            le.flexibleWidth = 0f;
            return le;
        }

        public static Text CreateText(string name, Transform parent, string value, int size, FontStyle style, Color color)
        {
            var rect = CreateRect(name, parent);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = GetBuiltinFont();
            text.fontSize = size;
            text.fontStyle = style;
            text.color = color;
            text.text = value ?? string.Empty;
            text.raycastTarget = false;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = Mathf.Max(9, size - 3);
            text.resizeTextMaxSize = size;
            return text;
        }

        public static Button CreateButton(RectTransform parent, string label, Action action, Color? bgColor = null, float height = 26f, bool pill = false)
        {
            Color bg = bgColor ?? RowAltColor;
            var rect = CreateRect("Btn_" + label, parent);
            var layout = rect.gameObject.AddComponent<LayoutElement>();
            layout.minHeight = height;
            layout.preferredHeight = height;
            layout.flexibleHeight = 0f;
            layout.flexibleWidth = 1f;
            rect.sizeDelta = new Vector2(0f, height);

            var img = AddRoundedImage(rect, bg, pill ? DebugSkin.Active.Pill : DebugSkin.Active.Rounded4, raycastTarget: true);
            if (!pill && bg.a > 0.05f) AddBorderOverlay(rect, new Color(1f, 1f, 1f, 0.07f));
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = img;
            button.colors = ButtonColors(bg);
            if (action != null)
                button.onClick.AddListener(() => action());

            var text = CreateText("Label", rect, label, 11, FontStyle.Bold, TextColor);
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.resizeTextMinSize = 9;
            text.resizeTextMaxSize = 11;
            FullAnchor(text.rectTransform);
            text.rectTransform.offsetMin = new Vector2(6f, 0f);
            text.rectTransform.offsetMax = new Vector2(-6f, 0f);
            return button;
        }

        /// <summary>
        /// Creates a commercial-grade iOS-style pill toggle switch (sliding circular thumb + active accent track).
        /// </summary>
        public static Toggle CreateSwitchToggle(RectTransform parent, bool initialValue, Action<bool> onChanged)
        {
            var root = CreateRect("Switch", parent);
            var le = root.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 42f;
            le.preferredWidth = 42f;
            le.minHeight = 22f;
            le.preferredHeight = 22f;
            le.flexibleWidth = 0f;
            le.flexibleHeight = 0f;

            var trackImg = AddRoundedImage(root, initialValue ? AccentColor : new Color(0.22f, 0.25f, 0.32f, 1f), DebugSkin.Active.Pill, raycastTarget: true);

            var knob = CreateRect("Knob", root);
            knob.anchorMin = new Vector2(0f, 0.5f);
            knob.anchorMax = new Vector2(0f, 0.5f);
            knob.pivot = new Vector2(0.5f, 0.5f);
            knob.sizeDelta = new Vector2(18f, 18f);
            AddRoundedImage(knob, Color.white, DebugSkin.Active.Circle, raycastTarget: false);

            var toggle = root.gameObject.AddComponent<Toggle>();
            toggle.targetGraphic = trackImg;
            toggle.graphic = null;
            toggle.transition = Selectable.Transition.None;
            toggle.isOn = initialValue;

            Action<bool> applyVisual = isOn =>
            {
                trackImg.color = isOn ? AccentColor : new Color(0.22f, 0.25f, 0.32f, 1f);
                knob.anchoredPosition = new Vector2(isOn ? 31f : 11f, 0f);
            };
            applyVisual(initialValue);

            toggle.onValueChanged.AddListener(v =>
            {
                applyVisual(v);
                onChanged?.Invoke(v);
            });
            return toggle;
        }

        public static InputField CreateInput(RectTransform parent, string value, string placeholder = "", float height = 28f, float preferredWidth = -1f)
        {
            var fieldRect = CreateRect("Input", parent);
            var layout = fieldRect.gameObject.AddComponent<LayoutElement>();
            layout.minHeight = height;
            layout.preferredHeight = height;
            layout.flexibleHeight = 0f;
            if (preferredWidth > 0f)
            {
                layout.preferredWidth = preferredWidth;
                layout.flexibleWidth = 0f;
                fieldRect.sizeDelta = new Vector2(preferredWidth, height);
            }
            else
            {
                layout.flexibleWidth = 1f;
                fieldRect.sizeDelta = new Vector2(0f, height);
            }

            AddRoundedImage(fieldRect, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(fieldRect, BorderColor);

            var input = fieldRect.gameObject.AddComponent<InputField>();
            var txt = CreateText("Text", fieldRect, value, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            txt.resizeTextForBestFit = false;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            FullAnchor(txt.rectTransform);
            txt.rectTransform.offsetMin = new Vector2(8f, 2f);
            txt.rectTransform.offsetMax = new Vector2(-8f, -2f);
            input.textComponent = txt;

            var ph = CreateText("Placeholder", fieldRect, placeholder, 11, FontStyle.Italic, MutedTextColor);
            ph.alignment = TextAnchor.MiddleLeft;
            ph.resizeTextForBestFit = false;
            ph.horizontalOverflow = HorizontalWrapMode.Overflow;
            FullAnchor(ph.rectTransform);
            ph.rectTransform.offsetMin = new Vector2(8f, 2f);
            ph.rectTransform.offsetMax = new Vector2(-8f, -2f);
            input.placeholder = ph;

            input.text = value ?? string.Empty;
            return input;
        }

        public static ColorBlock ButtonColors(Color baseColor)
        {
            var colors = ColorBlock.defaultColorBlock;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(1.16f, 1.20f, 1.28f, 1f);
            colors.pressedColor = new Color(0.78f, 0.86f, 0.98f, 1f);
            colors.selectedColor = Color.white;
            colors.disabledColor = new Color(0.55f, 0.55f, 0.55f, 0.55f);
            colors.colorMultiplier = 1f;
            return colors;
        }

        public static void SetLayerRecursively(GameObject target, string layerName)
        {
            int layer = LayerMask.NameToLayer(layerName);
            if (layer < 0 || target == null) return;
            target.layer = layer;
            for (int i = 0; i < target.transform.childCount; i++)
                SetLayerRecursively(target.transform.GetChild(i).gameObject, layerName);
        }
    }

    internal sealed class DropdownItemRaycastFix : MonoBehaviour
    {
        public Image Target;

        private void OnEnable()
        {
            if (Target == null) Target = GetComponent<Image>();
            if (Target == null) return;
            Target.enabled = true;
            Target.raycastTarget = true;
        }
    }

    /// <summary>
    /// Mobile + PC CLI Autocomplete:
    /// - Desktop: ghost inline suggestion + Tab autocomplete + Up/Down history
    /// - Mobile: touch-clickable suggestion popup drawer directly above the input field!
    /// </summary>
    internal sealed class DebugCommandInputAutocomplete : MonoBehaviour
    {
        public InputField Input;
        public Text SuggestionText;
        public RectTransform PopupDrawer;
        public Func<string[]> CommandUsagesProvider;

        private string _lastInput;
        private readonly System.Collections.Generic.List<string> _matches = new(8);

        private void OnEnable()
        {
            _lastInput = null;
            RefreshSuggestion();
        }

        private void Update()
        {
            if (Input == null) return;
            if (!string.Equals(_lastInput, Input.text, StringComparison.Ordinal))
            {
                _lastInput = Input.text;
                RefreshSuggestion();
            }

#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.isFocused)
            {
                if (UnityEngine.Input.GetKeyDown(KeyCode.Tab))
                    CompleteFirstSuggestion();
                else if (UnityEngine.Input.GetKeyDown(KeyCode.UpArrow))
                {
                    string prev = DebugCommandRegistry.NavigateHistoryUp();
                    if (prev != null) ApplyText(prev);
                }
                else if (UnityEngine.Input.GetKeyDown(KeyCode.DownArrow))
                {
                    string next = DebugCommandRegistry.NavigateHistoryDown();
                    if (next != null) ApplyText(next);
                }
            }
#endif
        }

        public void ApplyText(string text)
        {
            Input.text = text;
            Input.caretPosition = text.Length;
            Input.selectionAnchorPosition = text.Length;
            Input.selectionFocusPosition = text.Length;
            _lastInput = text;
            RefreshSuggestion();
        }

        private void RefreshSuggestion()
        {
            _matches.Clear();
            string raw = Input != null ? Input.text : string.Empty;
            string prefix = raw != null ? raw.Trim().ToLowerInvariant() : string.Empty;

            if (prefix.Length > 0 && prefix.IndexOf(' ') < 0 && CommandUsagesProvider != null)
            {
                string[] usages = CommandUsagesProvider();
                if (usages != null)
                {
                    for (int i = 0; i < usages.Length && _matches.Count < 6; i++)
                    {
                        string u = usages[i];
                        if (string.IsNullOrEmpty(u)) continue;
                        int sp = u.IndexOf(' ');
                        string cmd = (sp < 0 ? u : u.Substring(0, sp)).ToLowerInvariant();
                        if (cmd.StartsWith(prefix, StringComparison.Ordinal))
                            _matches.Add(u);
                    }
                }
            }

            if (SuggestionText != null)
                SuggestionText.text = _matches.Count > 0 ? string.Join(" | ", _matches) : string.Empty;

            RebuildTouchPopup();
        }

        private void RebuildTouchPopup()
        {
            if (PopupDrawer == null) return;
            bool show = _matches.Count > 0 && Input != null && Input.isFocused;
            PopupDrawer.gameObject.SetActive(show);
            if (!show) return;

            for (int i = PopupDrawer.childCount - 1; i >= 0; i--)
                Destroy(PopupDrawer.GetChild(i).gameObject);

            for (int i = 0; i < _matches.Count; i++)
            {
                string usage = _matches[i];
                var btn = DebugUIFactory.CreateButton(PopupDrawer, usage, () =>
                {
                    ApplyText(usage);
                    Input.ActivateInputField();
                }, DebugUIFactory.HeaderColor, 26f);
                var txt = btn.GetComponentInChildren<Text>();
                txt.alignment = TextAnchor.MiddleLeft;
                txt.fontSize = 11;
            }
        }

        private void CompleteFirstSuggestion()
        {
            if (_matches.Count == 0) return;
            ApplyText(_matches[0]);
        }
    }
}
#endif
