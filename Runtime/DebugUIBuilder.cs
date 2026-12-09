#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Fluent uGUI builder inspired by OSK-Framework's DebugUIBuilder — zero OnGUI, zero Prefabs!
    /// Supports Foldout, Label, Button, DangerButton (2-click confirm), Toggle, IntField, FloatField,
    /// StringField, Vector3Field, ColorField (with HSV Color Wheel + HEX), SliderField, DropdownField,
    /// SearchField, CommandInput (with Tab autocomplete), TabBar, InfoRow, StatusBadge,
    /// ProgressBar, ResourceBar (K/M/B compact), Table, and live Sparkline graphs.
    /// </summary>
    public sealed class DebugUIBuilder
    {
        public RectTransform Root { get; }
        public RectTransform Content { get; }
        private readonly RectTransform _headerBar;
        private readonly Text _headerLabel;
        private readonly Text _chevronLabel;
        private readonly List<Texture2D> _ownedTextures = new(2);

        public DebugUIBuilder(RectTransform parent, string title)
        {
            Root = CreateRect("Section_" + title, parent);
            AddRoundedImage(Root, SectionColor, DebugSkin.Active.Rounded4, raycastTarget: false);
            AddBorderOverlay(Root, BorderColor);

            var layout = Root.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(0, 0, 0, 0);
            layout.spacing = 0f;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.childForceExpandWidth = true;
            Root.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // SRDebugger-style section header bar with 3px left accent stripe
            _headerBar = CreateRect("HeaderBar", Root);
            SetFixedHeight(_headerBar.gameObject, 26f);
            AddRoundedImage(_headerBar, HeaderColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            var hHlg = _headerBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            hHlg.padding = new RectOffset(0, 8, 0, 0);
            hHlg.spacing = 6f;
            hHlg.childAlignment = TextAnchor.MiddleLeft;
            hHlg.childControlHeight = true;
            hHlg.childControlWidth = true;
            hHlg.childForceExpandHeight = true;
            hHlg.childForceExpandWidth = false;

            var accentBar = CreateRect("AccentBar", _headerBar);
            SetFixedWidth(accentBar.gameObject, 3f);
            AddFlatImage(accentBar, AccentColor, raycastTarget: false);

            _chevronLabel = CreateText("Chevron", _headerBar, string.Empty, 9, FontStyle.Bold, MutedTextColor);
            _chevronLabel.alignment = TextAnchor.MiddleCenter;
            _chevronLabel.resizeTextForBestFit = false;
            SetFixedWidth(_chevronLabel.gameObject, 12f);
            _chevronLabel.gameObject.SetActive(false);

            _headerLabel = CreateText("Header", _headerBar, title, 11, FontStyle.Bold, TextColor);
            _headerLabel.alignment = TextAnchor.MiddleLeft;
            _headerLabel.resizeTextForBestFit = false;
            _headerLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            Content = CreateRect("Rows", Root);
            var rows = Content.gameObject.AddComponent<VerticalLayoutGroup>();
            rows.padding = new RectOffset(8, 8, 6, 8);
            rows.spacing = 5f;
            rows.childControlHeight = true;
            rows.childControlWidth = true;
            rows.childForceExpandHeight = false;
            rows.childForceExpandWidth = true;
            Content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        }

        public void DisposeTextures()
        {
            for (int i = 0; i < _ownedTextures.Count; i++)
            {
                if (_ownedTextures[i] != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(_ownedTextures[i]);
                    else UnityEngine.Object.DestroyImmediate(_ownedTextures[i]);
                }
            }
            _ownedTextures.Clear();
        }

        public DebugUIBuilder Foldout(bool expanded = true)
        {
            Content.gameObject.SetActive(expanded);
            _chevronLabel.gameObject.SetActive(true);
            _chevronLabel.text = expanded ? "▼" : "▶";

            var headerImg = _headerBar.GetComponent<Image>();
            var btn = _headerBar.gameObject.AddComponent<Button>();
            btn.targetGraphic = headerImg;
            btn.colors = ButtonColors(HeaderColor);
            btn.onClick.AddListener(() =>
            {
                bool open = !Content.gameObject.activeSelf;
                Content.gameObject.SetActive(open);
                _chevronLabel.text = open ? "▼" : "▶";
                LayoutRebuilder.ForceRebuildLayoutImmediate(Root);
            });
            return this;
        }

        public DebugUIBuilder Label(out Text text, int fontSize = 12, FontStyle style = FontStyle.Normal, float minHeight = 22f)
        {
            text = CreateText("Label", Content, string.Empty, fontSize, style, TextColor);
            text.alignment = TextAnchor.UpperLeft;
            text.resizeTextForBestFit = false;
            var le = text.gameObject.AddComponent<LayoutElement>();
            le.minHeight = minHeight;
            return this;
        }

        public DebugUIBuilder Button(string label, Action action)
        {
            CreateButton(Content, label, action);
            return this;
        }

        public DebugUIBuilder DangerButton(string label, Action action)
        {
            var button = CreateButton(Content, label, null, DangerColor);
            var txt = button.GetComponentInChildren<Text>();
            var img = button.GetComponent<Image>();
            bool armed = false;

            button.onClick.AddListener(() =>
            {
                if (!armed)
                {
                    armed = true;
                    if (txt != null) txt.text = "CONFIRM: " + label;
                    if (img != null) img.color = new Color(0.75f, 0.16f, 0.16f, 1f);
                    return;
                }

                armed = false;
                if (txt != null) txt.text = label;
                if (img != null) img.color = DangerColor;
                action?.Invoke();
            });
            return this;
        }

        public DebugUIBuilder ConfirmButton(string label, Action action) => DangerButton(label, action);

        public DebugUIBuilder Toggle(string label, bool value, Action<bool> onChanged) => Toggle(label, value, onChanged, out _);

        public DebugUIBuilder Toggle(string label, bool value, Action<bool> onChanged, out Toggle toggle)
        {
            var row = CreateRow("Toggle_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.flexibleWidth = 1f;
            lblLe.preferredHeight = 24f;

            toggle = CreateSwitchToggle(row, value, onChanged);
            return this;
        }

        public DebugUIBuilder StepperField(string label, float value, float step, Action<float> onChanged, float min = float.MinValue, float max = float.MaxValue)
        {
            var row = CreateRow("Stepper_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            txt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            float cur = value;
            Text valTxt = null;
            Action<float> apply = next =>
            {
                cur = Mathf.Clamp(next, min, max);
                if (valTxt != null) valTxt.text = FormatFloat(cur);
                onChanged?.Invoke(cur);
            };

            var minus = CreateButton(row, "-", () => apply(cur - step), RowAltColor, 24f);
            SetFixedWidth(minus.gameObject, 28f);

            valTxt = CreateText("Val", row, FormatFloat(cur), 12, FontStyle.Bold, AccentColor);
            valTxt.alignment = TextAnchor.MiddleCenter;
            SetFixedWidth(valTxt.gameObject, 52f);

            var plus = CreateButton(row, "+", () => apply(cur + step), RowAltColor, 24f);
            SetFixedWidth(plus.gameObject, 28f);
            return this;
        }

        public DebugUIBuilder TexturePreview(string label, Texture texture, float previewHeight = 84f)
        {
            var row = CreateRow("Tex_" + label, minHeight: previewHeight + 10f);
            var txt = CreateText("Label", row, label, 11, FontStyle.Bold, MutedTextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            SetFixedWidth(txt.gameObject, 78f);

            var imgRect = CreateRect("Preview", row);
            var le = imgRect.gameObject.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.preferredHeight = previewHeight;
            var raw = imgRect.gameObject.AddComponent<RawImage>();
            raw.texture = texture;
            raw.raycastTarget = false;
            return this;
        }

        public DebugUIBuilder InfoRow(string label, string value, Color? valueColor = null) => InfoRow(label, value, out _, valueColor);

        public DebugUIBuilder InfoRow(string label, string value, out Text valueText, Color? valueColor = null)
        {
            var row = CreateRow("Info_" + label);
            var key = CreateText("Key", row, label, 12, FontStyle.Normal, MutedTextColor);
            key.alignment = TextAnchor.MiddleLeft;
            key.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            valueText = CreateText("Value", row, value, 12, FontStyle.Bold, valueColor ?? TextColor);
            valueText.alignment = TextAnchor.MiddleRight;
            valueText.horizontalOverflow = HorizontalWrapMode.Overflow;
            var valLe = valueText.gameObject.AddComponent<LayoutElement>();
            valLe.flexibleWidth = 1f;
            return this;
        }

        public DebugUIBuilder StatusBadge(string label, string status, Color statusColor)
        {
            var row = CreateRow("Badge_" + label);
            var key = CreateText("Key", row, label, 12, FontStyle.Normal, TextColor);
            key.alignment = TextAnchor.MiddleLeft;
            key.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var badge = CreateRect("Status", row);
            var le = badge.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 88f;
            le.preferredWidth = 104f;
            le.preferredHeight = 22f;
            AddImage(badge, statusColor, raycastTarget: false);

            var txt = CreateText("Text", badge, status, 11, FontStyle.Bold, Color.white);
            txt.alignment = TextAnchor.MiddleCenter;
            FullAnchor(txt.rectTransform);
            return this;
        }

        public DebugUIBuilder ProgressBar(string label, float current, float max, Color fillColor)
        {
            float normalized = max <= 0f ? 0f : Mathf.Clamp01(current / max);
            var row = CreateRow("Progress_" + label);

            var key = CreateText("Key", row, label, 12, FontStyle.Normal, TextColor);
            key.alignment = TextAnchor.MiddleLeft;
            var keyLe = key.gameObject.AddComponent<LayoutElement>();
            keyLe.minWidth = 76f;
            keyLe.preferredWidth = 84f;

            var bar = CreateRect("Bar", row);
            var barLe = bar.gameObject.AddComponent<LayoutElement>();
            barLe.flexibleWidth = 1f;
            barLe.preferredHeight = 16f;
            AddImage(bar, InputBgColor, raycastTarget: false);

            var fill = CreateRect("Fill", bar);
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2(normalized, 1f);
            fill.offsetMin = Vector2.zero;
            fill.offsetMax = Vector2.zero;
            AddImage(fill, fillColor, raycastTarget: false);

            var val = CreateText("Value", row, $"{Mathf.RoundToInt(current)}/{Mathf.RoundToInt(max)}", 11, FontStyle.Bold, TextColor);
            val.alignment = TextAnchor.MiddleRight;
            var valLe = val.gameObject.AddComponent<LayoutElement>();
            valLe.minWidth = 54f;
            valLe.preferredWidth = 60f;
            return this;
        }

        public DebugUIBuilder ResourceBar(string label, long amount, long capacity, Color iconColor, Color fillColor)
        {
            float normalized = capacity <= 0L ? 0f : Mathf.Clamp01((float)amount / capacity);
            var row = CreateRow("Resource_" + label);

            var icon = CreateRect("Icon", row);
            var iconLe = icon.gameObject.AddComponent<LayoutElement>();
            iconLe.minWidth = 16f;
            iconLe.preferredWidth = 16f;
            iconLe.preferredHeight = 16f;
            AddImage(icon, iconColor, raycastTarget: false);

            var key = CreateText("Key", row, label, 11, FontStyle.Bold, TextColor);
            key.alignment = TextAnchor.MiddleLeft;
            var keyLe = key.gameObject.AddComponent<LayoutElement>();
            keyLe.minWidth = 68f;
            keyLe.preferredWidth = 74f;

            var bar = CreateRect("Bar", row);
            var barLe = bar.gameObject.AddComponent<LayoutElement>();
            barLe.flexibleWidth = 1f;
            barLe.preferredHeight = 15f;
            AddImage(bar, InputBgColor, raycastTarget: false);

            var fill = CreateRect("Fill", bar);
            fill.anchorMin = Vector2.zero;
            fill.anchorMax = new Vector2(normalized, 1f);
            fill.offsetMin = Vector2.zero;
            fill.offsetMax = Vector2.zero;
            AddImage(fill, fillColor, raycastTarget: false);

            var val = CreateText("Value", row, FormatCompact(amount), 11, FontStyle.Bold, TextColor);
            val.alignment = TextAnchor.MiddleRight;
            var valLe = val.gameObject.AddComponent<LayoutElement>();
            valLe.minWidth = 50f;
            valLe.preferredWidth = 56f;
            return this;
        }

        public DebugUIBuilder IntField(string label, int value, Action<int> onChanged) => IntField(label, value, onChanged, out _);

        public DebugUIBuilder IntField(string label, int value, Action<int> onChanged, out InputField input)
        {
            var row = CreateRow("Int_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 96f;
            lblLe.preferredWidth = 110f;

            input = CreateInput(row, value.ToString(CultureInfo.InvariantCulture));
            input.contentType = InputField.ContentType.IntegerNumber;
            input.onEndEdit.AddListener(raw =>
            {
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    onChanged?.Invoke(parsed);
            });
            return this;
        }

        public DebugUIBuilder FloatField(string label, float value, Action<float> onChanged) => FloatField(label, value, onChanged, out _);

        public DebugUIBuilder FloatField(string label, float value, Action<float> onChanged, out InputField input)
        {
            var row = CreateRow("Float_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 96f;
            lblLe.preferredWidth = 110f;

            input = CreateInput(row, FormatFloat(value, "0.###"));
            input.onEndEdit.AddListener(raw =>
            {
                if (TryParseFloat(raw, out float parsed))
                    onChanged?.Invoke(parsed);
            });
            return this;
        }

        public DebugUIBuilder StringField(string label, string value, Action<string> onChanged) => StringField(label, value, onChanged, out _);

        public DebugUIBuilder StringField(string label, string value, Action<string> onChanged, out InputField input)
        {
            var row = CreateRow("String_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 88f;
            lblLe.preferredWidth = 100f;

            input = CreateInput(row, value);
            input.onEndEdit.AddListener(raw => onChanged?.Invoke(raw));
            return this;
        }

        public DebugUIBuilder SearchField(string label, string value, Action<string> onChanged, out InputField input)
        {
            var row = CreateRow("Search_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, MutedTextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 54f;
            lblLe.preferredWidth = 60f;

            input = CreateInput(row, value, "Filter...");
            input.onValueChanged.AddListener(raw => onChanged?.Invoke(raw));
            return this;
        }

        public DebugUIBuilder CommandInput(string buttonLabel, string placeholder, Func<string[]> commandUsagesProvider, Action<string> onSubmit, out InputField input)
        {
            var row = CreateRow("Command_" + buttonLabel);
            var cmdInput = CreateInput(row, string.Empty, placeholder);

            if (commandUsagesProvider != null)
            {
                var suggestion = CreateText("Suggestion", cmdInput.transform, string.Empty, 11, FontStyle.Normal, new Color(0.55f, 0.68f, 0.85f, 0.45f));
                suggestion.alignment = TextAnchor.MiddleLeft;
                suggestion.resizeTextForBestFit = false;
                suggestion.horizontalOverflow = HorizontalWrapMode.Overflow;
                FullAnchor(suggestion.rectTransform);
                suggestion.rectTransform.offsetMin = new Vector2(6f, 2f);
                suggestion.rectTransform.offsetMax = new Vector2(-6f, -2f);
                suggestion.transform.SetAsFirstSibling();

                var ac = cmdInput.gameObject.AddComponent<DebugCommandInputAutocomplete>();
                ac.Input = cmdInput;
                ac.SuggestionText = suggestion;
                ac.CommandUsagesProvider = commandUsagesProvider;
            }

            var run = CreateButton(row, buttonLabel, () => onSubmit?.Invoke(cmdInput.text), AccentColor, height: 26f);
            var runLe = run.GetComponent<LayoutElement>();
            runLe.minWidth = 56f;
            runLe.preferredWidth = 62f;
            runLe.flexibleWidth = 0f;

            cmdInput.onEndEdit.AddListener(raw =>
            {
#if ENABLE_LEGACY_INPUT_MANAGER
                if (!string.IsNullOrEmpty(raw) && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
                    onSubmit?.Invoke(raw);
#endif
            });

            input = cmdInput;
            return this;
        }

        public DebugUIBuilder SliderField(string label, float value, float min, float max, Action<float> onChanged) => SliderField(label, value, min, max, onChanged, out _);

        public DebugUIBuilder SliderField(string label, float value, float min, float max, Action<float> onChanged, out Slider slider)
        {
            var row = CreateRow("Slider_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 78f;
            lblLe.preferredWidth = 86f;

            slider = CreateSlider(row, min, max, value);
            var valText = CreateText("Value", row, value.ToString("0.##", CultureInfo.InvariantCulture), 11, FontStyle.Bold, TextColor);
            valText.alignment = TextAnchor.MiddleRight;
            var valLe = valText.gameObject.AddComponent<LayoutElement>();
            valLe.minWidth = 42f;
            valLe.preferredWidth = 46f;

            slider.onValueChanged.AddListener(next =>
            {
                valText.text = next.ToString("0.##", CultureInfo.InvariantCulture);
                onChanged?.Invoke(next);
            });
            return this;
        }

        public DebugUIBuilder DropdownField(string label, string[] options, int selectedIndex, Action<int> onChanged) => DropdownField(label, options, selectedIndex, onChanged, out _);

        public DebugUIBuilder DropdownField(string label, string[] options, int selectedIndex, Action<int> onChanged, out Dropdown dropdown)
        {
            var row = CreateRow("Dropdown_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 86f;
            lblLe.preferredWidth = 96f;

            dropdown = CreateDropdown(row, options, selectedIndex);
            dropdown.onValueChanged.AddListener(index => onChanged?.Invoke(index));
            return this;
        }

        public DebugUIBuilder Vector3Field(string label, Vector3 value, Action<Vector3> onChanged)
        {
            var row = CreateRow("Vector3_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 74f;
            lblLe.preferredWidth = 82f;

            var x = CreateInput(row, FormatFloat(value.x));
            var y = CreateInput(row, FormatFloat(value.y));
            var z = CreateInput(row, FormatFloat(value.z));

            Action apply = () =>
            {
                Vector3 next = value;
                if (TryParseFloat(x.text, out float px)) next.x = px;
                if (TryParseFloat(y.text, out float py)) next.y = py;
                if (TryParseFloat(z.text, out float pz)) next.z = pz;
                value = next;
                onChanged?.Invoke(next);
            };

            x.onEndEdit.AddListener(_ => apply());
            y.onEndEdit.AddListener(_ => apply());
            z.onEndEdit.AddListener(_ => apply());
            return this;
        }

        public DebugUIBuilder ColorField(string label, Color value, Action<Color> onChanged)
        {
            var row = CreateRow("Color_" + label);
            var txt = CreateText("Label", row, label, 12, FontStyle.Normal, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 52f;
            lblLe.preferredWidth = 58f;

            var swatchRect = CreateRect("Swatch", row);
            var swatchLe = swatchRect.gameObject.AddComponent<LayoutElement>();
            swatchLe.minWidth = 24f;
            swatchLe.preferredWidth = 24f;
            swatchLe.preferredHeight = 24f;
            var swatch = AddImage(swatchRect, value);
            var swatchBtn = swatchRect.gameObject.AddComponent<Button>();
            swatchBtn.targetGraphic = swatch;

            var r = CreateInput(row, FormatFloat(value.r));
            var g = CreateInput(row, FormatFloat(value.g));
            var b = CreateInput(row, FormatFloat(value.b));
            var a = CreateInput(row, FormatFloat(value.a));

            var picker = CreateColorPicker(value, out RawImage wheel, out RectTransform marker, out InputField hexInput);
            picker.gameObject.SetActive(false);

            swatchBtn.onClick.AddListener(() =>
            {
                picker.gameObject.SetActive(!picker.gameObject.activeSelf);
                LayoutRebuilder.ForceRebuildLayoutImmediate(Root);
            });

            Action<Color, bool> setColor = (next, updateInputs) =>
            {
                next.r = Mathf.Clamp01(next.r);
                next.g = Mathf.Clamp01(next.g);
                next.b = Mathf.Clamp01(next.b);
                next.a = Mathf.Clamp01(next.a);
                value = next;
                swatch.color = next;
                if (updateInputs)
                {
                    r.text = FormatFloat(next.r);
                    g.text = FormatFloat(next.g);
                    b.text = FormatFloat(next.b);
                    a.text = FormatFloat(next.a);
                }
                hexInput.text = ColorUtility.ToHtmlStringRGBA(next);
                MoveColorMarker(marker, wheel.rectTransform, next);
                onChanged?.Invoke(next);
            };

            Action applyNumbers = () =>
            {
                Color next = value;
                if (TryParseFloat(r.text, out float pr)) next.r = pr;
                if (TryParseFloat(g.text, out float pg)) next.g = pg;
                if (TryParseFloat(b.text, out float pb)) next.b = pb;
                if (TryParseFloat(a.text, out float pa)) next.a = pa;
                setColor(next, false);
            };

            r.onEndEdit.AddListener(_ => applyNumbers());
            g.onEndEdit.AddListener(_ => applyNumbers());
            b.onEndEdit.AddListener(_ => applyNumbers());
            a.onEndEdit.AddListener(_ => applyNumbers());
            hexInput.onEndEdit.AddListener(raw =>
            {
                string hex = raw.TrimStart('#');
                if (ColorUtility.TryParseHtmlString("#" + hex, out Color parsed))
                {
                    if (hex.Length <= 6) parsed.a = value.a;
                    setColor(parsed, true);
                }
            });

            AddColorWheelEvents(wheel, next =>
            {
                next.a = value.a;
                setColor(next, true);
            });

            setColor(value, true);
            return this;
        }

        public DebugUIBuilder TabBar(string[] tabs, int selectedIndex, Action<int> onChanged, out Button[] buttons)
        {
            int count = tabs == null ? 0 : tabs.Length;
            buttons = new Button[count];
            var row = CreateRow("Tabs");
            for (int i = 0; i < count; i++)
            {
                int idx = i;
                var btn = CreateButton(row, tabs[i], () => onChanged?.Invoke(idx), i == selectedIndex ? AccentColor : RowColor, height: 26f);
                buttons[i] = btn;
            }
            return this;
        }

        public DebugUIBuilder Table(string[] headers, string[,] rows)
        {
            int cols = headers == null ? 0 : headers.Length;
            if (cols <= 0) return this;
            AddTableRow("Header", headers, isHeader: true);

            int rowCount = rows == null ? 0 : rows.GetLength(0);
            for (int r = 0; r < rowCount; r++)
            {
                var vals = new string[cols];
                for (int c = 0; c < cols; c++) vals[c] = rows[r, c];
                AddTableRow("Row_" + r, vals, isHeader: false);
            }
            return this;
        }

        public DebugUIBuilder Sparkline(string label, float[] values, Color lineColor, out RawImage image)
        {
            var row = CreateRow("Sparkline_" + label, minHeight: 38f);
            var txt = CreateText("Label", row, label, 12, FontStyle.Bold, MutedTextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            var lblLe = txt.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 54f;
            lblLe.preferredWidth = 60f;
            lblLe.preferredHeight = 32f;

            var graph = CreateRect("Graph", row);
            var gLe = graph.gameObject.AddComponent<LayoutElement>();
            gLe.flexibleWidth = 1f;
            gLe.preferredHeight = 32f;
            image = graph.gameObject.AddComponent<RawImage>();
            var tex = CreateSparklineTexture(values, lineColor, 180, 32);
            _ownedTextures.Add(tex);
            image.texture = tex;
            image.raycastTarget = false;
            return this;
        }

        public static void UpdateSparkline(RawImage image, float[] values, Color lineColor)
        {
            if (image == null) return;
            if (image.texture is Texture2D tex)
                DrawSparklineTexture(tex, values, lineColor);
        }

        private void AddTableRow(string name, string[] values, bool isHeader)
        {
            var row = CreateRow("Table_" + name);
            for (int i = 0; i < values.Length; i++)
            {
                var txt = CreateText("Cell_" + i, row, values[i], 11, isHeader ? FontStyle.Bold : FontStyle.Normal, isHeader ? AccentColor : TextColor);
                txt.alignment = i == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
                txt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            }
        }

        private RectTransform CreateRow(string name, float minHeight = 30f)
        {
            var row = CreateRect(name, Content);
            var le = row.gameObject.AddComponent<LayoutElement>();
            le.minHeight = minHeight;
            le.preferredHeight = minHeight;
            le.flexibleHeight = 0f;
            AddImage(row, RowColor, raycastTarget: false);

            var layout = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(8, 8, 3, 3);
            layout.spacing = 6f;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlHeight = true;
            layout.childControlWidth = true;
            layout.childForceExpandHeight = false;
            layout.childForceExpandWidth = false;
            return row;
        }

        private static Slider CreateSlider(RectTransform parent, float min, float max, float value)
        {
            var root = CreateRect("Slider", parent);
            var rootLe = root.gameObject.AddComponent<LayoutElement>();
            rootLe.flexibleWidth = 1f;
            rootLe.minHeight = 22f;
            rootLe.preferredHeight = 22f;
            rootLe.flexibleHeight = 0f;

            var slider = root.gameObject.AddComponent<Slider>();
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = Mathf.Clamp(value, min, max);

            var bg = CreateRect("Background", root);
            bg.anchorMin = new Vector2(0f, 0.5f);
            bg.anchorMax = new Vector2(1f, 0.5f);
            bg.offsetMin = new Vector2(0f, -3f);
            bg.offsetMax = new Vector2(0f, 3f);
            AddRoundedImage(bg, InputBgColor, DebugSkin.Active.ThinPill, raycastTarget: false);

            var fillArea = CreateRect("Fill Area", root);
            fillArea.anchorMin = new Vector2(0f, 0.5f);
            fillArea.anchorMax = new Vector2(1f, 0.5f);
            fillArea.offsetMin = new Vector2(0f, -3f);
            fillArea.offsetMax = new Vector2(0f, 3f);

            var fill = CreateRect("Fill", fillArea);
            FullAnchor(fill);
            AddRoundedImage(fill, AccentColor, DebugSkin.Active.ThinPill, raycastTarget: false);

            var handleArea = CreateRect("Handle Slide Area", root);
            handleArea.anchorMin = new Vector2(0f, 0.5f);
            handleArea.anchorMax = new Vector2(1f, 0.5f);
            handleArea.offsetMin = new Vector2(9f, -9f);
            handleArea.offsetMax = new Vector2(-9f, 9f);

            var handle = CreateRect("Handle", handleArea);
            handle.sizeDelta = new Vector2(18f, 0f);
            var handleImg = AddRoundedImage(handle, Color.white, DebugSkin.Active.Circle, raycastTarget: true);

            slider.fillRect = fill;
            slider.handleRect = handle;
            slider.targetGraphic = handleImg;
            return slider;
        }

        private static Dropdown CreateDropdown(RectTransform parent, string[] options, int selectedIndex)
        {
            var root = CreateRect("Dropdown", parent);
            var rootLe = root.gameObject.AddComponent<LayoutElement>();
            rootLe.flexibleWidth = 1f;
            rootLe.preferredHeight = 26f;

            var rootImg = AddImage(root, InputBgColor);
            var dropdown = root.gameObject.AddComponent<Dropdown>();
            dropdown.targetGraphic = rootImg;

            dropdown.captionText = CreateText("Label", root, string.Empty, 12, FontStyle.Normal, TextColor);
            dropdown.captionText.alignment = TextAnchor.MiddleLeft;
            FullAnchor(dropdown.captionText.rectTransform);
            dropdown.captionText.rectTransform.offsetMin = new Vector2(8f, 0f);
            dropdown.captionText.rectTransform.offsetMax = new Vector2(-22f, 0f);

            var arrow = CreateText("Arrow", root, "v", 11, FontStyle.Bold, MutedTextColor);
            arrow.alignment = TextAnchor.MiddleCenter;
            arrow.rectTransform.anchorMin = new Vector2(1f, 0f);
            arrow.rectTransform.anchorMax = new Vector2(1f, 1f);
            arrow.rectTransform.pivot = new Vector2(1f, 0.5f);
            arrow.rectTransform.sizeDelta = new Vector2(20f, 0f);

            int count = options != null ? options.Length : 0;
            var template = CreateDropdownTemplate(root, count);
            dropdown.template = template;
            var itemLabel = template.Find("Viewport/Content/Item/Item Label");
            if (itemLabel != null) dropdown.itemText = itemLabel.GetComponent<Text>();

            dropdown.options.Clear();
            if (options != null)
            {
                for (int i = 0; i < options.Length; i++)
                    dropdown.options.Add(new Dropdown.OptionData(options[i]));
            }
            dropdown.value = Mathf.Clamp(selectedIndex, 0, Mathf.Max(0, dropdown.options.Count - 1));
            dropdown.RefreshShownValue();
            SetLayerRecursively(root.gameObject, "UI");
            return dropdown;
        }

        private static RectTransform CreateDropdownTemplate(RectTransform parent, int optionCount)
        {
            float h = Mathf.Clamp(Mathf.Max(1, optionCount) * 30f + 10f, 68f, 210f);
            var template = CreateRect("Template", parent);
            template.anchorMin = new Vector2(0f, 0f);
            template.anchorMax = new Vector2(1f, 0f);
            template.pivot = new Vector2(0.5f, 1f);
            template.anchoredPosition = new Vector2(0f, -2f);
            template.sizeDelta = new Vector2(0f, h);
            AddImage(template, SectionColor);

            var canvas = template.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 32767;
            template.gameObject.AddComponent<GraphicRaycaster>();
            template.gameObject.SetActive(false);

            var sr = template.gameObject.AddComponent<ScrollRect>();
            sr.horizontal = false;

            var viewport = CreateRect("Viewport", template);
            FullAnchor(viewport);
            viewport.gameObject.AddComponent<RectMask2D>();

            var content = CreateRect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = new Vector2(0f, Mathf.Max(1, optionCount) * 30f + 8f);
            var vlg = content.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(4, 4, 4, 4);
            vlg.spacing = 3f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var itemRect = CreateRect("Item", content);
            var itemLe = itemRect.gameObject.AddComponent<LayoutElement>();
            itemLe.minHeight = 28f;
            itemLe.preferredHeight = 28f;
            var itemImg = AddImage(itemRect, RowColor);
            var fix = itemRect.gameObject.AddComponent<DropdownItemRaycastFix>();
            fix.Target = itemImg;

            var toggle = itemRect.gameObject.AddComponent<Toggle>();
            toggle.targetGraphic = itemImg;

            var check = CreateText("Item Checkmark", itemRect, "✓", 12, FontStyle.Bold, AccentColor);
            check.alignment = TextAnchor.MiddleCenter;
            check.rectTransform.anchorMin = new Vector2(0f, 0f);
            check.rectTransform.anchorMax = new Vector2(0f, 1f);
            check.rectTransform.pivot = new Vector2(0f, 0.5f);
            check.rectTransform.sizeDelta = new Vector2(22f, 0f);
            toggle.graphic = check;

            var lbl = CreateText("Item Label", itemRect, "Option", 12, FontStyle.Normal, TextColor);
            lbl.alignment = TextAnchor.MiddleLeft;
            FullAnchor(lbl.rectTransform);
            lbl.rectTransform.offsetMin = new Vector2(24f, 0f);
            lbl.rectTransform.offsetMax = new Vector2(-4f, 0f);

            sr.viewport = viewport;
            sr.content = content;
            return template;
        }

        private RectTransform CreateColorPicker(Color initialColor, out RawImage wheel, out RectTransform marker, out InputField hexInput)
        {
            var picker = CreateRect("ColorPicker", Content);
            var le = picker.gameObject.AddComponent<LayoutElement>();
            le.minHeight = 112f;
            le.preferredHeight = 112f;
            AddImage(picker, RowColor, raycastTarget: false);

            var hlg = picker.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(8, 8, 8, 8);
            hlg.spacing = 10f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = false;
            hlg.childControlWidth = false;

            var wheelRect = CreateRect("Wheel", picker);
            wheelRect.sizeDelta = new Vector2(92f, 92f);
            var wheelLe = wheelRect.gameObject.AddComponent<LayoutElement>();
            wheelLe.preferredWidth = 92f;
            wheelLe.preferredHeight = 92f;
            wheel = wheelRect.gameObject.AddComponent<RawImage>();
            var wheelTex = CreateColorWheelTexture(96);
            _ownedTextures.Add(wheelTex);
            wheel.texture = wheelTex;
            wheel.raycastTarget = true;

            var markerTxt = CreateText("Marker", wheelRect, "o", 14, FontStyle.Bold, Color.white);
            markerTxt.alignment = TextAnchor.MiddleCenter;
            markerTxt.rectTransform.sizeDelta = new Vector2(16f, 16f);
            marker = markerTxt.rectTransform;

            var right = CreateRect("Right", picker);
            right.sizeDelta = new Vector2(180f, 92f);
            var rightLe = right.gameObject.AddComponent<LayoutElement>();
            rightLe.flexibleWidth = 1f;
            rightLe.preferredHeight = 92f;
            var rightVlg = right.gameObject.AddComponent<VerticalLayoutGroup>();
            rightVlg.spacing = 4f;
            rightVlg.childControlHeight = true;
            rightVlg.childControlWidth = true;
            rightVlg.childForceExpandHeight = false;
            rightVlg.childForceExpandWidth = true;

            var hexLbl = CreateText("HexLabel", right, "HEX (RGBA)", 10, FontStyle.Bold, MutedTextColor);
            hexLbl.gameObject.AddComponent<LayoutElement>().preferredHeight = 16f;
            hexInput = CreateInput(right, ColorUtility.ToHtmlStringRGBA(initialColor));
            var hint = CreateText("Hint", right, "Drag wheel or edit HEX/RGBA", 10, FontStyle.Normal, MutedTextColor);
            hint.gameObject.AddComponent<LayoutElement>().preferredHeight = 28f;

            return picker;
        }

        private static void AddColorWheelEvents(RawImage wheel, Action<Color> onPicked)
        {
            var trigger = wheel.gameObject.AddComponent<EventTrigger>();
            AddTrigger(trigger, EventTriggerType.PointerClick, data => PickWheelColor(wheel.rectTransform, data, onPicked));
            AddTrigger(trigger, EventTriggerType.Drag, data => PickWheelColor(wheel.rectTransform, data, onPicked));
        }

        private static void AddTrigger(EventTrigger trigger, EventTriggerType type, Action<BaseEventData> cb)
        {
            var entry = new EventTrigger.Entry { eventID = type };
            entry.callback.AddListener(d => cb(d));
            trigger.triggers.Add(entry);
        }

        private static void PickWheelColor(RectTransform wheel, BaseEventData data, Action<Color> onPicked)
        {
            if (!(data is PointerEventData ptr)) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(wheel, ptr.position, ptr.pressEventCamera, out Vector2 local)) return;
            float radius = Mathf.Min(wheel.rect.width, wheel.rect.height) * 0.48f;
            Vector2 clamped = Vector2.ClampMagnitude(local, radius);
            float hue = Mathf.Atan2(clamped.y, clamped.x) / (Mathf.PI * 2f);
            if (hue < 0f) hue += 1f;
            onPicked?.Invoke(Color.HSVToRGB(hue, clamped.magnitude / Mathf.Max(0.001f, radius), 1f));
        }

        private static void MoveColorMarker(RectTransform marker, RectTransform wheel, Color color)
        {
            Color.RGBToHSV(color, out float h, out float s, out _);
            float radius = Mathf.Min(wheel.rect.width, wheel.rect.height) * 0.48f * s;
            float angle = h * Mathf.PI * 2f;
            marker.anchoredPosition = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }

        private static Texture2D CreateColorWheelTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            float radius = size * 0.48f;
            var center = new Vector2(size * 0.5f, size * 0.5f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    Vector2 d = new Vector2(x, y) - center;
                    float dist = d.magnitude;
                    if (dist > radius) { tex.SetPixel(x, y, Color.clear); continue; }
                    float hue = Mathf.Atan2(d.y, d.x) / (Mathf.PI * 2f);
                    if (hue < 0f) hue += 1f;
                    tex.SetPixel(x, y, Color.HSVToRGB(hue, dist / radius, 1f));
                }
            }
            tex.Apply();
            return tex;
        }

        private static Texture2D CreateSparklineTexture(float[] values, Color lineColor, int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            DrawSparklineTexture(tex, values, lineColor);
            return tex;
        }

        private static void DrawSparklineTexture(Texture2D tex, float[] values, Color lineColor)
        {
            var bg = InputBgColor;
            var pixels = new Color32[tex.width * tex.height];
            Color32 bg32 = bg;
            for (int i = 0; i < pixels.Length; i++) pixels[i] = bg32;
            tex.SetPixels32(pixels);

            if (values == null || values.Length == 0) { tex.Apply(); return; }

            float min = values[0], max = values[0];
            for (int i = 1; i < values.Length; i++)
            {
                if (values[i] < min) min = values[i];
                if (values[i] > max) max = values[i];
            }
            float range = Mathf.Max(5f, max - min);
            Vector2 prev = Vector2.zero;
            for (int i = 0; i < values.Length; i++)
            {
                float x = values.Length <= 1 ? 0f : (tex.width - 1f) * i / (values.Length - 1f);
                float y = Mathf.Lerp(2f, tex.height - 3f, (values[i] - min) / range);
                var cur = new Vector2(x, y);
                if (i > 0) DrawLine(tex, prev, cur, lineColor);
                prev = cur;
            }
            tex.Apply();
        }

        private static void DrawLine(Texture2D tex, Vector2 start, Vector2 end, Color color)
        {
            int steps = Mathf.CeilToInt(Vector2.Distance(start, end));
            for (int i = 0; i <= steps; i++)
            {
                float t = steps == 0 ? 0f : (float)i / steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(start.x, end.x, t));
                int y = Mathf.RoundToInt(Mathf.Lerp(start.y, end.y, t));
                if (x >= 0 && y >= 0 && x < tex.width && y < tex.height)
                    tex.SetPixel(x, y, color);
            }
        }

        private static string FormatCompact(long value)
        {
            if (value >= 1_000_000_000L) return (value / 1_000_000_000f).ToString("0.##", CultureInfo.InvariantCulture) + "B";
            if (value >= 1_000_000L) return (value / 1_000_000f).ToString("0.##", CultureInfo.InvariantCulture) + "M";
            if (value >= 1_000L) return (value / 1_000f).ToString("0.##", CultureInfo.InvariantCulture) + "K";
            return value.ToString(CultureInfo.InvariantCulture);
        }

        private static bool TryParseFloat(string raw, out float value)
        {
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
            string norm = string.IsNullOrEmpty(raw) ? string.Empty : raw.Replace(',', '.');
            return float.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static string FormatFloat(float value, string format = "0.##")
            => value.ToString(format, CultureInfo.InvariantCulture);
    }
}
#endif
