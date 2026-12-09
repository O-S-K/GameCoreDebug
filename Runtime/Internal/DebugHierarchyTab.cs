#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// PRO Runtime Scene Hierarchy & Component Inspector (DevSuite + Runtime Unity Inspector):
    /// - Multi-scene (Active + Additive + DontDestroyOnLoad)
    /// - Smart Search: name, t:Tag, l:Layer, c:Component
    /// - On-Screen Multi-Ray Pick Mode + Screen-Space Highlight Box
    /// - Breadcrumb parent jump bar + Clone / Destroy (2-click) / Copy Path / Reset Transform
    /// - Specialized Inspectors: RectTransform, Camera, Light, Canvas, Image, Text, Animator (live params!), ParticleSystem, AudioSource
    /// - Deep MonoBehaviour Reflection: primitives, Enum, Vector2/3, Color, Object jump links, Array/List counts, [ContextMenu] invoker!
    /// </summary>
    internal sealed class DebugHierarchyTab
    {
        private const string PrefTreeRatio = "GameCore.Debug.HierTreeRatio";

        private readonly RectTransform _pageRoot;
        private readonly RectTransform _treeHost;
        private readonly LayoutElement _treeLayout;
        private readonly RectTransform _inspHost;
        private readonly LayoutElement _inspLayout;
        private readonly Text _splitterTitle;
        private readonly Text _inspToggleLabel;
        private readonly RectTransform _treeContent;
        private readonly RectTransform _breadcrumbContent;
        private readonly RectTransform _inspectorContent;
        private readonly Action<string> _showStatus;
        private readonly Action _onRequestPickMode;
        private readonly Action<GameObject> _onHighlightObject;

        private readonly HashSet<int> _expandedIds = new();
        private readonly HashSet<string> _collapsedScenes = new(StringComparer.Ordinal);
        private readonly List<DebugUIBuilder> _inspectorBuilders = new(12);
        private string _searchQuery = string.Empty;
        private GameObject _selectedGo;
        private float _treeSplitRatio = 0.52f;
        private bool _inspectorOpen;

        public DebugHierarchyTab(
            RectTransform pageRoot,
            Action<string> showStatus,
            Action onRequestPickMode,
            Action<GameObject> onHighlightObject)
        {
            _pageRoot = pageRoot;
            _showStatus = showStatus;
            _onRequestPickMode = onRequestPickMode;
            _onHighlightObject = onHighlightObject;
            _treeSplitRatio = Mathf.Clamp(PlayerPrefs.GetFloat(PrefTreeRatio, 0.52f), 0.22f, 0.85f);

            var vlg = pageRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 4f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;

            // 1. Top Toolbar: Search | CollapseAll (-) | Pick | Refresh
            var topRow = CreateRect("HierarchyTop", pageRoot);
            SetFixedHeight(topRow.gameObject, 28f);
            var thlg = topRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            thlg.spacing = 4f;
            thlg.childControlHeight = true;
            thlg.childControlWidth = true;
            thlg.childForceExpandHeight = true;
            thlg.childForceExpandWidth = false;

            var search = CreateInput(topRow, string.Empty, "Search (name, t:Tag, l:Layer, c:Comp)...", 26f);
            search.onValueChanged.AddListener(v =>
            {
                _searchQuery = v ?? string.Empty;
                RefreshTree();
            });

            var colAllBtn = CreateButton(topRow, "−", () =>
            {
                _expandedIds.Clear();
                RefreshTree();
            }, RowAltColor, 26f);
            SetFixedWidth(colAllBtn.gameObject, 26f);

            var pickBtn = CreateButton(topRow, "Pick", () => _onRequestPickMode?.Invoke(), AccentColor, 26f);
            SetFixedWidth(pickBtn.gameObject, 44f);

            var refBtn = CreateButton(topRow, "Ref", RefreshTree, RowAltColor, 26f);
            SetFixedWidth(refBtn.gameObject, 38f);

            // 2. Breadcrumb bar (clean recessed strip with 8px padding)
            var bcHost = CreateRect("Breadcrumbs", pageRoot);
            SetFixedHeight(bcHost.gameObject, 24f);
            AddRoundedImage(bcHost, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: false);
            AddBorderOverlay(bcHost, BorderColor);
            var bcSr = bcHost.gameObject.AddComponent<ScrollRect>();
            bcSr.horizontal = true; bcSr.vertical = false;
            bcHost.gameObject.AddComponent<RectMask2D>();
            _breadcrumbContent = CreateRect("CrumbContent", bcHost);
            _breadcrumbContent.anchorMin = new Vector2(0f, 0f);
            _breadcrumbContent.anchorMax = new Vector2(0f, 1f);
            _breadcrumbContent.pivot = new Vector2(0f, 0.5f);
            _breadcrumbContent.anchoredPosition = Vector2.zero;
            _breadcrumbContent.sizeDelta = Vector2.zero;
            var bcHlg = _breadcrumbContent.gameObject.AddComponent<HorizontalLayoutGroup>();
            bcHlg.padding = new RectOffset(8, 8, 2, 2);
            bcHlg.spacing = 4f;
            bcHlg.childAlignment = TextAnchor.MiddleLeft;
            bcHlg.childControlHeight = true; bcHlg.childControlWidth = true;
            bcHlg.childForceExpandHeight = true; bcHlg.childForceExpandWidth = false;
            _breadcrumbContent.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            bcSr.viewport = bcHost;
            bcSr.content = _breadcrumbContent;

            // 3. Upper Pane: Visual Scene Tree (auto-expands to full height when Inspector is collapsed!)
            _treeHost = CreateRect("TreeHost", pageRoot);
            _treeLayout = _treeHost.gameObject.AddComponent<LayoutElement>();
            _treeLayout.minHeight = 80f;
            _treeLayout.flexibleHeight = 1f;
            CreateScroll(_treeHost, "TreeScroll", out _treeContent);

            // 4. Interactive Draggable Splitter Bar between Tree & Inspector
            var splitBar = CreateRect("SplitDivider", pageRoot);
            SetFixedHeight(splitBar.gameObject, 22f);
            AddRoundedImage(splitBar, HeaderColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(splitBar, BorderColor);
            var spHlg = splitBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            spHlg.padding = new RectOffset(8, 4, 2, 2);
            spHlg.spacing = 6f;
            spHlg.childAlignment = TextAnchor.MiddleLeft;
            spHlg.childControlHeight = true; spHlg.childControlWidth = true;
            spHlg.childForceExpandHeight = false; spHlg.childForceExpandWidth = false;

            _splitterTitle = CreateText("SplitTitle", splitBar, "Inspector (select an object)", 10, FontStyle.Bold, MutedTextColor);
            _splitterTitle.alignment = TextAnchor.MiddleLeft;
            _splitterTitle.resizeTextForBestFit = false;
            var stLe = _splitterTitle.gameObject.AddComponent<LayoutElement>();
            stLe.flexibleWidth = 1f;
            stLe.preferredHeight = 18f;

            var gripPill = CreateRect("SplitGrip", splitBar);
            var gpLe = gripPill.gameObject.AddComponent<LayoutElement>();
            gpLe.minWidth = 36f; gpLe.preferredWidth = 36f; gpLe.minHeight = 4f; gpLe.preferredHeight = 4f;
            var gpImg = AddRoundedImage(gripPill, new Color(0.46f, 0.50f, 0.58f, 0.90f), DebugSkin.Active.ThinPill, raycastTarget: false);

            var toggleBtn = CreateButton(splitBar, "Show", () =>
            {
                _inspectorOpen = !_inspectorOpen;
                ApplySplitLayout();
            }, RowAltColor, 18f);
            SetFixedWidth(toggleBtn.gameObject, 44f);
            _inspToggleLabel = toggleBtn.GetComponentInChildren<Text>();

            var splitter = splitBar.gameObject.AddComponent<DebugSplitDivider>();
            splitter.ContainerRect = pageRoot;
            splitter.HighlightGraphic = gpImg;
            splitter.OnDeltaY = HandleSplitDrag;

            // 5. Lower Pane: Deep Component Inspector (starts collapsed until an object is selected!)
            _inspHost = CreateRect("InspectorHost", pageRoot);
            _inspLayout = _inspHost.gameObject.AddComponent<LayoutElement>();
            _inspLayout.minHeight = 80f;
            _inspLayout.flexibleHeight = 0.48f;
            CreateScroll(_inspHost, "InspectorScroll", out _inspectorContent);

            ApplySplitLayout();
        }

        private void HandleSplitDrag(float dy)
        {
            if (!_inspectorOpen)
            {
                _inspectorOpen = true;
            }

            float availH = Mathf.Max(180f, _pageRoot.rect.height - 82f);
            // Dragging divider UP (+dy) shrinks Tree and grows Inspector; dragging DOWN (-dy) grows Tree!
            _treeSplitRatio = Mathf.Clamp(_treeSplitRatio - dy / availH, 0.22f, 0.85f);
            PlayerPrefs.SetFloat(PrefTreeRatio, _treeSplitRatio);
            ApplySplitLayout();
        }

        private void ApplySplitLayout()
        {
            if (_inspHost == null || _treeLayout == null || _inspLayout == null) return;
            _inspHost.gameObject.SetActive(_inspectorOpen);

            if (_inspectorOpen)
            {
                _treeLayout.flexibleHeight = _treeSplitRatio;
                _inspLayout.flexibleHeight = 1f - _treeSplitRatio;
            }
            else
            {
                _treeLayout.flexibleHeight = 1f;
            }

            if (_inspToggleLabel != null)
                _inspToggleLabel.text = _inspectorOpen ? "Hide" : "Show";

            if (_splitterTitle != null)
            {
                _splitterTitle.text = _selectedGo != null
                    ? $"Inspector: {_selectedGo.name}"
                    : (_inspectorOpen ? "Inspector (none selected)" : "Inspector — tap object or drag ↑");
                _splitterTitle.color = _selectedGo != null ? TextColor : MutedTextColor;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(_pageRoot);
        }

        public void Dispose() => ClearInspectorBuilders();

        public void SelectGameObject(GameObject go)
        {
            _selectedGo = go;
            if (go != null)
            {
                var cur = go.transform.parent;
                while (cur != null)
                {
                    _expandedIds.Add(cur.gameObject.GetInstanceID());
                    cur = cur.parent;
                }
                _inspectorOpen = true;
                _onHighlightObject?.Invoke(go);
            }
            ApplySplitLayout();
            RefreshTree();
            RebuildInspector(go);
        }

        public void RefreshTree()
        {
            ClearChildren(_treeContent);

            bool filtering = !string.IsNullOrWhiteSpace(_searchQuery);
            int shown = 0;

            int sceneCount = SceneManager.sceneCount;
            var roots = new List<GameObject>(32);
            for (int s = 0; s < sceneCount && shown < 180; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                roots.Clear();
                scene.GetRootGameObjects(roots);
                string sceneKey = "scene:" + scene.name;
                bool open = filtering || !_collapsedScenes.Contains(sceneKey);
                AddSceneHeader(sceneKey, "SCENE", scene.name, $"{roots.Count} roots", open);
                if (open)
                {
                    for (int i = 0; i < roots.Count && shown < 180; i++)
                        DrawNodeRecursive(roots[i], 0, filtering, ref shown);
                }
            }

            var ddolRoots = GetDontDestroyOnLoadRoots();
            int visibleDdol = 0;
            for (int i = 0; i < ddolRoots.Count; i++)
            {
                if (ddolRoots[i] != null && !ddolRoots[i].name.StartsWith("[GameCore.Debug", StringComparison.Ordinal))
                    visibleDdol++;
            }

            if (visibleDdol > 0 && shown < 180)
            {
                const string ddolKey = "scene:DontDestroyOnLoad";
                bool open = filtering || !_collapsedScenes.Contains(ddolKey);
                AddSceneHeader(ddolKey, "DDOL", "DontDestroyOnLoad", $"{visibleDdol} roots", open);
                if (open)
                {
                    for (int i = 0; i < ddolRoots.Count && shown < 180; i++)
                    {
                        if (ddolRoots[i] != null && ddolRoots[i].name.StartsWith("[GameCore.Debug", StringComparison.Ordinal))
                            continue;
                        DrawNodeRecursive(ddolRoots[i], 0, filtering, ref shown);
                    }
                }
            }

            RebuildBreadcrumbs(_selectedGo);
            if (_selectedGo == null) RebuildInspector(null);
        }

        private bool MatchesSmartQuery(GameObject go)
        {
            if (string.IsNullOrWhiteSpace(_searchQuery)) return true;
            string q = _searchQuery.Trim();

            if (q.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
                return DebugCommandRegistry.FuzzyMatch(go.tag, q.Substring(2));

            if (q.StartsWith("l:", StringComparison.OrdinalIgnoreCase))
                return DebugCommandRegistry.FuzzyMatch(LayerMask.LayerToName(go.layer), q.Substring(2));

            if (q.StartsWith("c:", StringComparison.OrdinalIgnoreCase))
            {
                string compQuery = q.Substring(2);
                var comps = go.GetComponents<Component>();
                for (int i = 0; i < comps.Length; i++)
                {
                    if (comps[i] != null && DebugCommandRegistry.FuzzyMatch(comps[i].GetType().Name, compQuery))
                        return true;
                }
                return false;
            }

            return DebugCommandRegistry.FuzzyMatch(go.name, q);
        }

        private void AddSceneHeader(string sceneKey, string badge, string title, string countLabel, bool expanded)
        {
            var hdr = CreateRect("SceneHdr_" + title, _treeContent);
            SetFixedHeight(hdr.gameObject, 24f);
            var bg = AddRoundedImage(hdr, HeaderColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            var btn = hdr.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.colors = ButtonColors(HeaderColor);
            btn.onClick.AddListener(() =>
            {
                if (!_collapsedScenes.Add(sceneKey)) _collapsedScenes.Remove(sceneKey);
                RefreshTree();
            });

            var hlg = hdr.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(0, 6, 0, 0);
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

            var bar = CreateRect("Bar", hdr);
            SetFixedWidth(bar.gameObject, 3f);
            AddFlatImage(bar, AccentColor, raycastTarget: false);

            var chev = CreateText("Chev", hdr, expanded ? "▼" : "▶", 9, FontStyle.Bold, MutedTextColor);
            chev.alignment = TextAnchor.MiddleCenter;
            chev.resizeTextForBestFit = false;
            SetFixedWidth(chev.gameObject, 12f);

            var tag = CreateText("Tag", hdr, badge, 9, FontStyle.Bold, AccentColor);
            tag.alignment = TextAnchor.MiddleLeft;
            tag.resizeTextForBestFit = false;
            SetFixedWidth(tag.gameObject, 36f);

            var nameTxt = CreateText("Name", hdr, title, 11, FontStyle.Bold, TextColor);
            nameTxt.alignment = TextAnchor.MiddleLeft;
            nameTxt.resizeTextForBestFit = false;
            nameTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var cntTxt = CreateText("Cnt", hdr, countLabel, 10, FontStyle.Normal, MutedTextColor);
            cntTxt.alignment = TextAnchor.MiddleRight;
            cntTxt.resizeTextForBestFit = false;
            SetFixedWidth(cntTxt.gameObject, 50f);
        }

        private void DrawNodeRecursive(GameObject go, int depth, bool filtering, ref int shown)
        {
            if (go == null || shown >= 180) return;

            bool matches = MatchesSmartQuery(go);
            int childCount = go.transform.childCount;
            bool expanded = filtering || _expandedIds.Contains(go.GetInstanceID());

            if (matches)
            {
                shown++;
                DrawTreeRow(go, depth, childCount, expanded);
            }

            if (expanded && childCount > 0)
            {
                for (int i = 0; i < childCount && shown < 180; i++)
                    DrawNodeRecursive(go.transform.GetChild(i).gameObject, depth + 1, filtering, ref shown);
            }
        }

        private static (string tag, Color color) ClassifyGameObject(GameObject go)
        {
            if (go.GetComponent<Camera>() != null) return ("CAM", new Color(0.35f, 0.74f, 0.80f, 1f));
            if (go.GetComponent<Canvas>() != null) return ("CVS", new Color(0.72f, 0.56f, 0.86f, 1f));
            if (go.GetComponent<Light>() != null) return ("LGT", new Color(0.92f, 0.76f, 0.42f, 1f));
            if (go.GetComponent<ParticleSystem>() != null) return ("VFX", new Color(0.86f, 0.58f, 0.36f, 1f));
            if (go.GetComponent<AudioSource>() != null) return ("AUD", new Color(0.80f, 0.48f, 0.86f, 1f));
            if (go.GetComponent<Renderer>() != null) return ("3D", new Color(0.34f, 0.78f, 0.64f, 1f));
            if (go.transform is RectTransform) return ("UI", new Color(0.40f, 0.68f, 0.96f, 1f));
            if (go.GetComponent<MonoBehaviour>() != null) return ("SCR", new Color(0.56f, 0.78f, 0.64f, 1f));
            return ("DIR", MutedTextColor);
        }

        private void DrawTreeRow(GameObject go, int depth, int childCount, bool expanded)
        {
            var row = CreateRect("Node_" + go.name, _treeContent);
            SetFixedHeight(row.gameObject, 24f);
            bool isSelected = _selectedGo == go;
            Color rowBg = isSelected
                ? new Color(0.16f, 0.27f, 0.46f, 1f)
                : ((depth & 1) == 0 ? new Color(0.115f, 0.122f, 0.138f, 1f) : new Color(0.128f, 0.136f, 0.154f, 1f));
            AddRoundedImage(row, rowBg, DebugSkin.Active.Rounded4, raycastTarget: false);

            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(4, 4, 1, 1);
            hlg.spacing = 4f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true; hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true; hlg.childForceExpandWidth = false;

            // Selected left indicator bar (2px)
            if (isSelected)
            {
                var selBar = CreateRect("SelBar", row);
                SetFixedWidth(selBar.gameObject, 2f);
                AddFlatImage(selBar, AccentColor, raycastTarget: false);
            }

            // Visual Tree Indent Guide Lines (1px vertical rail per nesting level + L-branch on child!)
            int clampedDepth = Mathf.Min(depth, 8);
            for (int d = 0; d < clampedDepth; d++)
            {
                var guide = CreateRect("Indent", row);
                SetFixedWidth(guide.gameObject, 12f);

                var vLine = CreateRect("V", guide);
                vLine.anchorMin = new Vector2(0.5f, 0f);
                vLine.anchorMax = new Vector2(0.5f, 1f);
                vLine.pivot = new Vector2(0.5f, 0.5f);
                vLine.anchoredPosition = Vector2.zero;
                vLine.sizeDelta = new Vector2(1f, 0f);
                AddFlatImage(vLine, new Color(0.26f, 0.29f, 0.35f, 0.85f), raycastTarget: false);

                if (d == clampedDepth - 1)
                {
                    var hLine = CreateRect("H", guide);
                    hLine.anchorMin = new Vector2(0.5f, 0.5f);
                    hLine.anchorMax = new Vector2(1f, 0.5f);
                    hLine.pivot = new Vector2(0f, 0.5f);
                    hLine.anchoredPosition = Vector2.zero;
                    hLine.sizeDelta = new Vector2(0f, 1f);
                    AddFlatImage(hLine, new Color(0.26f, 0.29f, 0.35f, 0.85f), raycastTarget: false);
                }
            }

            // Fixed 18px foldout column on EVERY row so sibling names align ruler-straight!
            if (childCount > 0)
            {
                int id = go.GetInstanceID();
                var expBtn = CreateButton(row, expanded ? "▼" : "▶", () =>
                {
                    if (!_expandedIds.Add(id)) _expandedIds.Remove(id);
                    RefreshTree();
                }, new Color(0.18f, 0.195f, 0.225f, 1f), 19f);
                expBtn.GetComponentInChildren<Text>().fontSize = 9;
                SetFixedWidth(expBtn.gameObject, 18f);
            }
            else
            {
                var leafDot = CreateText("Leaf", row, "•", 9, FontStyle.Normal, new Color(0.36f, 0.40f, 0.48f, 1f));
                leafDot.alignment = TextAnchor.MiddleCenter;
                leafDot.resizeTextForBestFit = false;
                SetFixedWidth(leafDot.gameObject, 18f);
            }

            // Compact color-coded Object Type Tag ([CAM]/[CVS]/[UI]/[3D]/[SCR]/[DIR])
            var (typeTag, typeCol) = ClassifyGameObject(go);
            var tagRect = CreateRect("TypeTag", row);
            SetFixedWidth(tagRect.gameObject, 28f);
            AddRoundedImage(tagRect, new Color(typeCol.r * 0.22f, typeCol.g * 0.22f, typeCol.b * 0.22f, 1f), DebugSkin.Active.Rounded4, raycastTarget: false);
            var tagLbl = CreateText("Lbl", tagRect, typeTag, 9, FontStyle.Bold, go.activeInHierarchy ? typeCol : MutedTextColor);
            tagLbl.alignment = TextAnchor.MiddleCenter;
            tagLbl.resizeTextForBestFit = false;
            FullAnchor(tagLbl.rectTransform);

            // Object Name button
            var selBtn = CreateButton(row, go.name, () => SelectGameObject(go), Color.clear, 20f);
            var selTxt = selBtn.GetComponentInChildren<Text>();
            selTxt.alignment = TextAnchor.MiddleLeft;
            selTxt.fontStyle = isSelected ? FontStyle.Bold : FontStyle.Normal;
            selTxt.color = go.activeInHierarchy ? (isSelected ? Color.white : TextColor) : new Color(0.48f, 0.51f, 0.57f, 0.80f);

            // Subtle child count indicator
            if (childCount > 0)
            {
                var cntLbl = CreateText("Children", row, $"({childCount})", 9, FontStyle.Normal, MutedTextColor);
                cntLbl.alignment = TextAnchor.MiddleRight;
                cntLbl.resizeTextForBestFit = false;
                SetFixedWidth(cntLbl.gameObject, 24f);
            }

            Color chipBg = go.activeSelf ? new Color(0.11f, 0.22f, 0.16f, 1f) : new Color(0.24f, 0.12f, 0.13f, 1f);
            Color chipFg = go.activeSelf ? SuccessColor : DangerColor;
            var actBtn = CreateButton(row, go.activeSelf ? "ON" : "OFF", () =>
            {
                if (go != null)
                {
                    go.SetActive(!go.activeSelf);
                    RefreshTree();
                    if (_selectedGo == go) RebuildInspector(go);
                }
            }, chipBg, 19f);
            actBtn.GetComponentInChildren<Text>().color = chipFg;
            SetFixedWidth(actBtn.gameObject, 32f);
        }

        private void RebuildBreadcrumbs(GameObject go)
        {
            ClearChildren(_breadcrumbContent);
            if (go == null)
            {
                var lbl = CreateText("Empty", _breadcrumbContent, "Path: (select a node to inspect)", 10, FontStyle.Italic, MutedTextColor);
                SetFixedWidth(lbl.gameObject, 200f);
                return;
            }

            var chain = new List<Transform>(8);
            var cur = go.transform;
            while (cur != null) { chain.Add(cur); cur = cur.parent; }
            chain.Reverse();

            for (int i = 0; i < chain.Count; i++)
            {
                var tr = chain[i];
                bool isLast = i == chain.Count - 1;
                string shortName = tr.name.Length > 20 ? tr.name.Substring(0, 18) + "…" : tr.name;
                string lbl = isLast ? shortName : shortName + " ›";
                var btn = CreateButton(_breadcrumbContent, lbl, () => SelectGameObject(tr.gameObject), isLast ? new Color(0.18f, 0.30f, 0.52f, 1f) : RowAltColor, 18f);
                var txt = btn.GetComponentInChildren<Text>();
                txt.horizontalOverflow = HorizontalWrapMode.Wrap;
                txt.verticalOverflow = VerticalWrapMode.Truncate;
                SetFixedWidth(btn.gameObject, Mathf.Clamp(lbl.Length * 7.2f + 16f, 44f, 148f));
            }
        }

        private void RebuildInspector(GameObject go)
        {
            ClearInspectorBuilders();
            ClearChildren(_inspectorContent);

            if (go == null)
            {
                var empty = CreateText("Hint", _inspectorContent, "Tap 'Pick' or select a GameObject to inspect Transform, RectTransform, Animator & MonoBehaviours.", 11, FontStyle.Italic, MutedTextColor);
                SetFixedHeight(empty.gameObject, 32f);
                return;
            }

            // 1. GameObject Header + Quick Actions
            var goSec = new DebugUIBuilder(_inspectorContent, $"Object: {go.name}");
            _inspectorBuilders.Add(goSec);
            goSec.InfoRow("Tag / Layer", $"{go.tag} / {LayerMask.LayerToName(go.layer)}")
                 .Toggle("ActiveSelf", go.activeSelf, v => { if (go != null) { go.SetActive(v); RefreshTree(); } });

            // Quick Actions Row: Highlight | Copy Path | Clone | Reset Tr
            var actRow = CreateRect("ObjActions", goSec.Content);
            SetFixedHeight(actRow.gameObject, 26f);
            var ahlg = actRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            ahlg.spacing = 4f; ahlg.childControlHeight = true; ahlg.childControlWidth = true;
            ahlg.childForceExpandHeight = true; ahlg.childForceExpandWidth = true;

            CreateButton(actRow, "Highlight", () => _onHighlightObject?.Invoke(go), AccentColor, 24f);
            CreateButton(actRow, "Copy Path", () =>
            {
                GUIUtility.systemCopyBuffer = BuildHierarchyPath(go.transform);
                _showStatus?.Invoke("Copied hierarchy path.");
            }, RowAltColor, 24f);
            CreateButton(actRow, "Clone", () =>
            {
                var clone = UnityEngine.Object.Instantiate(go, go.transform.parent);
                clone.name = go.name + "_Clone";
                SelectGameObject(clone);
                _showStatus?.Invoke($"Cloned '{go.name}'.");
            }, RowAltColor, 24f);
            CreateButton(actRow, "Reset Tr", () =>
            {
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                RebuildInspector(go);
            }, RowAltColor, 24f);

            // Transform / RectTransform
            if (go.transform is RectTransform rt)
            {
                goSec.Vector3Field("AnchoredPos", rt.anchoredPosition3D, v => { if (rt != null) rt.anchoredPosition3D = v; })
                     .Vector3Field("SizeDelta", new Vector3(rt.sizeDelta.x, rt.sizeDelta.y, 0f), v => { if (rt != null) rt.sizeDelta = new Vector2(v.x, v.y); })
                     .Vector3Field("Local Scale", rt.localScale, v => { if (rt != null) rt.localScale = v; });
            }
            else
            {
                goSec.Vector3Field("Local Pos", go.transform.localPosition, v => { if (go != null) go.transform.localPosition = v; })
                     .Vector3Field("Local Rot", go.transform.localEulerAngles, v => { if (go != null) go.transform.localEulerAngles = v; })
                     .Vector3Field("Local Scale", go.transform.localScale, v => { if (go != null) go.transform.localScale = v; });
            }

            goSec.DangerButton($"Destroy '{go.name}'", () =>
            {
                string n = go.name;
                UnityEngine.Object.Destroy(go);
                _selectedGo = null;
                RefreshTree();
                _showStatus?.Invoke($"Destroyed '{n}'.");
            });

            // 2. Specialized Unity Component Inspectors + MonoBehaviour Reflection
            var components = go.GetComponents<Component>();
            for (int i = 0; i < components.Length; i++)
            {
                var comp = components[i];
                if (comp == null || comp is Transform) continue;

                var cSec = new DebugUIBuilder(_inspectorContent, comp.GetType().Name);
                _inspectorBuilders.Add(cSec);
                cSec.Foldout(i < 4);

                if (comp is Behaviour beh) cSec.Toggle("Enabled", beh.enabled, v => { if (beh != null) beh.enabled = v; });
                else if (comp is Renderer rend) cSec.Toggle("Enabled", rend.enabled, v => { if (rend != null) rend.enabled = v; });
                else if (comp is Collider col) cSec.Toggle("Enabled", col.enabled, v => { if (col != null) col.enabled = v; });

                BuildSpecializedInspector(cSec, comp);
                if (comp is MonoBehaviour mb)
                    AddMonoBehaviourFieldsAndContextMenus(cSec, mb);
            }
        }

        private void BuildSpecializedInspector(DebugUIBuilder sec, Component comp)
        {
            if (comp is Camera cam)
            {
                if (cam.orthographic) sec.FloatField("OrthoSize", cam.orthographicSize, v => cam.orthographicSize = Mathf.Max(0.1f, v));
                else sec.SliderField("FieldOfView", cam.fieldOfView, 15f, 120f, v => cam.fieldOfView = v);
                sec.FloatField("Depth", cam.depth, v => cam.depth = v);
            }
            else if (comp is Light light)
            {
                sec.SliderField("Intensity", light.intensity, 0f, 8f, v => light.intensity = v)
                   .ColorField("Color", light.color, c => light.color = c);
            }
            else if (comp is Canvas canvas)
            {
                sec.InfoRow("RenderMode", canvas.renderMode.ToString())
                   .IntField("SortingOrder", canvas.sortingOrder, v => canvas.sortingOrder = v);
            }
            else if (comp is Image img)
            {
                sec.ColorField("Color", img.color, c => img.color = c)
                   .Toggle("RaycastTarget", img.raycastTarget, v => img.raycastTarget = v);
            }
            else if (comp is Text txt)
            {
                sec.StringField("Text", txt.text, s => txt.text = s)
                   .ColorField("Color", txt.color, c => txt.color = c);
            }
            else if (comp is AudioSource audio)
            {
                sec.InfoRow("Clip", audio.clip != null ? audio.clip.name : "(none)")
                   .SliderField("Volume", audio.volume, 0f, 1f, v => audio.volume = v)
                   .Toggle("Mute", audio.mute, v => audio.mute = v)
                   .Button(audio.isPlaying ? "Stop" : "Play", () => { if (audio.isPlaying) audio.Stop(); else audio.Play(); });
            }
            else if (comp is ParticleSystem ps)
            {
                sec.InfoRow("Particles", ps.particleCount.ToString())
                   .Button("Play", () => ps.Play())
                   .Button("Stop & Clear", () => ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear));
            }
            else if (comp is Animator anim && anim.runtimeAnimatorController != null)
            {
                var st = anim.GetCurrentAnimatorStateInfo(0);
                sec.InfoRow("State Hash / NormTime", $"{st.shortNameHash} ({st.normalizedTime:0.00})")
                   .SliderField("Speed", anim.speed, 0f, 3f, v => anim.speed = v);

                var parms = anim.parameters;
                for (int p = 0; p < parms.Length && p < 10; p++)
                {
                    var prm = parms[p];
                    string pname = prm.name;
                    if (prm.type == AnimatorControllerParameterType.Bool)
                        sec.Toggle(pname, anim.GetBool(pname), v => anim.SetBool(pname, v));
                    else if (prm.type == AnimatorControllerParameterType.Float)
                        sec.FloatField(pname, anim.GetFloat(pname), v => anim.SetFloat(pname, v));
                    else if (prm.type == AnimatorControllerParameterType.Int)
                        sec.IntField(pname, anim.GetInteger(pname), v => anim.SetInteger(pname, v));
                    else if (prm.type == AnimatorControllerParameterType.Trigger)
                        sec.Button($"Trigger: {pname}", () => anim.SetTrigger(pname));
                }
            }
        }

        private void AddMonoBehaviourFieldsAndContextMenus(DebugUIBuilder sec, MonoBehaviour mb)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            FieldInfo[] fields;
            try { fields = mb.GetType().GetFields(flags); }
            catch { return; }

            int added = 0;
            for (int i = 0; i < fields.Length && added < 16; i++)
            {
                var f = fields[i];
                if (f.IsInitOnly || f.IsLiteral) continue;
                if (!f.IsPublic && !f.IsDefined(typeof(SerializeField), false)) continue;

                object val;
                try { val = f.GetValue(mb); }
                catch { continue; }

                Type ft = f.FieldType;
                var field = f;
                if (ft == typeof(bool)) { sec.Toggle(field.Name, (bool)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(int)) { sec.IntField(field.Name, (int)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(float)) { sec.FloatField(field.Name, (float)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(string)) { sec.StringField(field.Name, val as string ?? string.Empty, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(Vector3)) { sec.Vector3Field(field.Name, (Vector3)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(Color)) { sec.ColorField(field.Name, (Color)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft.IsEnum)
                {
                    string[] names = Enum.GetNames(ft);
                    int idx = Math.Max(0, Array.IndexOf(names, val?.ToString()));
                    sec.DropdownField(field.Name, names, idx, next => { if (mb != null) field.SetValue(mb, Enum.Parse(ft, names[next])); });
                    added++;
                }
                else if (typeof(Component).IsAssignableFrom(ft) && val is Component refComp && refComp != null)
                {
                    sec.Button($"{field.Name} → {refComp.gameObject.name}", () => SelectGameObject(refComp.gameObject));
                    added++;
                }
                else if (typeof(GameObject).IsAssignableFrom(ft) && val is GameObject refGo && refGo != null)
                {
                    sec.Button($"{field.Name} → {refGo.name}", () => SelectGameObject(refGo));
                    added++;
                }
                else if (val is System.Collections.ICollection col)
                {
                    sec.InfoRow(field.Name, $"[{col.Count} items]", MutedTextColor);
                    added++;
                }
            }

            // Invoke [ContextMenu] methods right on-device!
            try
            {
                var methods = mb.GetType().GetMethods(flags);
                for (int i = 0; i < methods.Length; i++)
                {
                    var cm = methods[i].GetCustomAttribute<ContextMenu>(false);
                    if (cm != null && methods[i].GetParameters().Length == 0)
                    {
                        var m = methods[i];
                        sec.Button($"[Menu] {cm.menuItem}", () => { if (mb != null) m.Invoke(mb, null); _showStatus?.Invoke($"Invoked {m.Name}"); });
                    }
                }
            }
            catch { }
        }

        public static string BuildHierarchyPath(Transform t)
        {
            if (t == null) return string.Empty;
            var parts = new List<string>(6);
            while (t != null) { parts.Add(t.name); t = t.parent; }
            parts.Reverse();
            return string.Join("/", parts);
        }

        public static string DumpSceneHierarchyText(int maxNodes = 250)
        {
            var sb = new System.Text.StringBuilder(2048);
            int count = 0;
            var roots = new List<GameObject>(32);
            for (int s = 0; s < SceneManager.sceneCount && count < maxNodes; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                sb.AppendLine($"=== Scene: {scene.name} ===");
                roots.Clear();
                scene.GetRootGameObjects(roots);
                for (int i = 0; i < roots.Count && count < maxNodes; i++)
                    AppendDumpNode(sb, roots[i], 0, ref count, maxNodes);
            }
            return sb.ToString();
        }

        private static void AppendDumpNode(System.Text.StringBuilder sb, GameObject go, int depth, ref int count, int max)
        {
            if (go == null || count >= max) return;
            count++;
            sb.Append(' ', depth * 2).Append(go.activeSelf ? "+ " : "- ").AppendLine(go.name);
            for (int i = 0; i < go.transform.childCount && count < max; i++)
                AppendDumpNode(sb, go.transform.GetChild(i).gameObject, depth + 1, ref count, max);
        }

        private static List<GameObject> GetDontDestroyOnLoadRoots()
        {
            var result = new List<GameObject>();
            if (!Application.isPlaying) return result;
            GameObject probe = null;
            try
            {
                probe = new GameObject("__gc_ddol_probe__");
                UnityEngine.Object.DontDestroyOnLoad(probe);
                var ddolScene = probe.scene;
                if (ddolScene.IsValid()) ddolScene.GetRootGameObjects(result);
                result.Remove(probe);
            }
            catch { }
            finally { if (probe != null) UnityEngine.Object.Destroy(probe); }
            return result;
        }

        private void ClearInspectorBuilders()
        {
            for (int i = 0; i < _inspectorBuilders.Count; i++) _inspectorBuilders[i].DisposeTextures();
            _inspectorBuilders.Clear();
        }

        private static void ClearChildren(RectTransform parent)
        {
            if (parent == null) return;
            for (int i = parent.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
        }

        private static void CreateScroll(RectTransform parent, string name, out RectTransform content)
        {
            var scrollRoot = CreateRect(name, parent);
            FullAnchor(scrollRoot);
            AddRoundedImage(scrollRoot, InputBgColor, DebugSkin.Active.Rounded4, raycastTarget: true);
            AddBorderOverlay(scrollRoot, BorderColor);

            var sr = scrollRoot.gameObject.AddComponent<ScrollRect>();
            sr.horizontal = false; sr.scrollSensitivity = 28f;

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
            vlg.padding = new RectOffset(4, 4, 4, 4); vlg.spacing = 4f;
            vlg.childControlHeight = true; vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false; vlg.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            sr.viewport = vp; sr.content = content;
        }
    }
}
#endif
