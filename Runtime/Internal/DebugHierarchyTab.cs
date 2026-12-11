#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Clean Unity-Editor / RuntimeInspector style Scene Hierarchy &amp; Component Inspector:
    /// - Side-by-Side (Left Hierarchy | Right Inspector) with draggable splitter + 1-tap Side/Stack toggle for narrow phones
    /// - Clean Hierarchy Tree with Scene header bar, crisp ancestor vertical rails + horizontal L/T connectors,
    ///   subtle full-width horizontal alignment hairlines, clean ▶/▼ foldouts, dimmed inactive nodes, and Unity selection blue
    /// - Exact 2-column aligned Inspector (Is Active [✓], Name, Tag, Layer, collapsible Transform/RectTransform &amp; Components,
    ///   dark bordered inputs, square [✓] checkboxes, enum dropdowns, and Object Reference boxes with '→' jump button!)
    /// </summary>
    internal sealed class DebugHierarchyTab
    {
        private const string PrefSplitRatio = "GameCore.Debug.HierSplitRatio.v2";
        private const string PrefSideBySide = "GameCore.Debug.HierSideBySide.v2";

        // Clean RuntimeInspector / Unity Pro Dark Palette (matching reference screenshot)
        private static readonly Color TreeBgColor = new Color(0.180f, 0.184f, 0.192f, 1f);
        private static readonly Color InspBgColor = new Color(0.168f, 0.172f, 0.180f, 1f);
        private static readonly Color SceneHeaderBg = new Color(0.245f, 0.252f, 0.265f, 1f);
        private static readonly Color RowSelectedBg = new Color(0.145f, 0.365f, 0.575f, 1f);
        private static readonly Color RowHairlineColor = new Color(0.235f, 0.242f, 0.255f, 0.72f);
        private static readonly Color GuideLineColor = new Color(0.36f, 0.38f, 0.42f, 0.85f);
        private static readonly Color ActiveNodeText = new Color(0.89f, 0.90f, 0.92f, 1f);
        private static readonly Color InactiveNodeText = new Color(0.50f, 0.52f, 0.56f, 0.90f);
        private static readonly Color FieldBoxBg = new Color(0.235f, 0.240f, 0.250f, 1f);
        private static readonly Color FieldBoxBorder = new Color(0.125f, 0.128f, 0.135f, 1f);
        private static readonly Color CompHeaderBg = new Color(0.210f, 0.216f, 0.226f, 1f);
        private static readonly Color ArrowMuted = new Color(0.62f, 0.65f, 0.70f, 1f);
        private static readonly Color LabelTextColor = new Color(0.82f, 0.84f, 0.87f, 1f);

        private sealed class SplitDragHandler : MonoBehaviour, IDragHandler
        {
            public Func<bool> IsHorizontal;
            public Action<float> OnDelta;

            public void OnDrag(PointerEventData eventData)
            {
                if (OnDelta == null) return;
                float scale = 1f;
                var canvas = GetComponentInParent<Canvas>();
                if (canvas != null && canvas.scaleFactor > 0.01f) scale = canvas.scaleFactor;
                bool horiz = IsHorizontal == null || IsHorizontal();
                OnDelta((horiz ? eventData.delta.x : eventData.delta.y) / scale);
            }
        }

        private readonly RectTransform _pageRoot;
        private readonly RectTransform _splitContainer;
        private readonly RectTransform _treeHost;
        private readonly LayoutElement _treeLayout;
        private readonly RectTransform _splitterRect;
        private readonly LayoutElement _splitterLayout;
        private readonly RectTransform _inspHost;
        private readonly LayoutElement _inspLayout;
        private readonly Text _layoutToggleLabel;
        private readonly RectTransform _treeContent;
        private readonly RectTransform _inspectorContent;
        private readonly Action<string> _showStatus;
        private readonly Action _onRequestPickMode;
        private readonly Action<GameObject> _onHighlightObject;

        private readonly HashSet<int> _expandedIds = new();
        private readonly HashSet<string> _collapsedScenes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _collapsedComponents = new(StringComparer.Ordinal);
        private readonly List<bool> _ancestorHasNext = new(16);

        private string _searchQuery = string.Empty;
        private GameObject _selectedGo;
        private float _splitRatio = 0.44f;
        private bool _sideBySide = true;
        private bool _objectHeaderExpanded = true;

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
            _splitRatio = Mathf.Clamp(PlayerPrefs.GetFloat(PrefSplitRatio, 0.44f), 0.24f, 0.76f);
            _sideBySide = PlayerPrefs.GetInt(PrefSideBySide, 1) == 1;

            var vlg = pageRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 4f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;

            // 1. Compact Top Bar: Search | Collapse (-) | Split Mode (|| / =) | Pick | Ref
            var topRow = CreateRect("HierarchyTop", pageRoot);
            SetFixedHeight(topRow.gameObject, 26f);
            var thlg = topRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            thlg.spacing = 4f;
            thlg.childControlHeight = true;
            thlg.childControlWidth = true;
            thlg.childForceExpandHeight = true;
            thlg.childForceExpandWidth = false;

            var search = CreateInput(topRow, string.Empty, "Search (name, t:Tag, l:Layer, c:Comp)...", 24f);
            search.onValueChanged.AddListener(v =>
            {
                _searchQuery = v ?? string.Empty;
                RefreshTree();
            });

            var colAllBtn = CreateButton(topRow, "−", () =>
            {
                _expandedIds.Clear();
                RefreshTree();
            }, RowAltColor, 24f);
            SetFixedWidth(colAllBtn.gameObject, 24f);

            var layoutBtn = CreateButton(topRow, _sideBySide ? "◫" : "⬓", () =>
            {
                _sideBySide = !_sideBySide;
                PlayerPrefs.SetInt(PrefSideBySide, _sideBySide ? 1 : 0);
                ApplySplitOrientation();
            }, RowAltColor, 24f);
            SetFixedWidth(layoutBtn.gameObject, 26f);
            _layoutToggleLabel = layoutBtn.GetComponentInChildren<Text>();

            var pickBtn = CreateButton(topRow, "Pick", () => _onRequestPickMode?.Invoke(), AccentColor, 24f);
            SetFixedWidth(pickBtn.gameObject, 42f);

            var refBtn = CreateButton(topRow, "Ref", RefreshTree, RowAltColor, 24f);
            SetFixedWidth(refBtn.gameObject, 36f);

            // 2. Main Split Container (Side-by-Side Left Hierarchy | Right Inspector by default!)
            _splitContainer = CreateRect("HierSplitContainer", pageRoot);
            var scLe = _splitContainer.gameObject.AddComponent<LayoutElement>();
            scLe.minHeight = 140f;
            scLe.flexibleHeight = 1f;

            // Left Pane: Hierarchy Tree
            _treeHost = CreateRect("HierarchyTreePane", _splitContainer);
            _treeLayout = _treeHost.gameObject.AddComponent<LayoutElement>();
            _treeLayout.minWidth = 110f;
            _treeLayout.minHeight = 90f;
            CreateCleanScroll(_treeHost, "TreeScroll", TreeBgColor, out _treeContent, spacing: 0f, padH: 0, padV: 0);

            // Draggable Splitter Handle
            _splitterRect = CreateRect("HierSplitter", _splitContainer);
            _splitterLayout = _splitterRect.gameObject.AddComponent<LayoutElement>();
            AddFlatImage(_splitterRect, new Color(0.12f, 0.125f, 0.135f, 1f), raycastTarget: true);
            var grip = CreateRect("Grip", _splitterRect);
            grip.anchorMin = new Vector2(0.5f, 0.5f);
            grip.anchorMax = new Vector2(0.5f, 0.5f);
            grip.pivot = new Vector2(0.5f, 0.5f);
            grip.sizeDelta = new Vector2(2f, 36f);
            AddFlatImage(grip, new Color(0.45f, 0.48f, 0.54f, 0.85f), raycastTarget: false);

            var dragger = _splitterRect.gameObject.AddComponent<SplitDragHandler>();
            dragger.IsHorizontal = () => _sideBySide;
            dragger.OnDelta = HandleSplitDrag;

            // Right Pane: Clean 2-Column Unity Inspector
            _inspHost = CreateRect("InspectorPane", _splitContainer);
            _inspLayout = _inspHost.gameObject.AddComponent<LayoutElement>();
            _inspLayout.minWidth = 140f;
            _inspLayout.minHeight = 90f;
            CreateCleanScroll(_inspHost, "InspectorScroll", InspBgColor, out _inspectorContent, spacing: 0f, padH: 6, padV: 6);

            ApplySplitOrientation();
        }

        private void ApplySplitOrientation()
        {
            if (_splitContainer == null) return;

            var oldHlg = _splitContainer.GetComponent<HorizontalLayoutGroup>();
            var oldVlg = _splitContainer.GetComponent<VerticalLayoutGroup>();
            if (oldHlg != null) UnityEngine.Object.DestroyImmediate(oldHlg);
            if (oldVlg != null) UnityEngine.Object.DestroyImmediate(oldVlg);

            if (_sideBySide)
            {
                var hlg = _splitContainer.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 0f;
                hlg.childControlHeight = true;
                hlg.childControlWidth = true;
                hlg.childForceExpandHeight = true;
                hlg.childForceExpandWidth = false;

                _splitterLayout.minWidth = 6f;
                _splitterLayout.preferredWidth = 6f;
                _splitterLayout.flexibleWidth = 0f;
                _splitterLayout.minHeight = 0f;
                _splitterLayout.preferredHeight = -1f;
                _splitterLayout.flexibleHeight = 1f;

                var grip = _splitterRect.Find("Grip") as RectTransform;
                if (grip != null) grip.sizeDelta = new Vector2(2f, 36f);
            }
            else
            {
                var vlg = _splitContainer.gameObject.AddComponent<VerticalLayoutGroup>();
                vlg.spacing = 0f;
                vlg.childControlHeight = true;
                vlg.childControlWidth = true;
                vlg.childForceExpandHeight = false;
                vlg.childForceExpandWidth = true;

                _splitterLayout.minHeight = 8f;
                _splitterLayout.preferredHeight = 8f;
                _splitterLayout.flexibleHeight = 0f;
                _splitterLayout.minWidth = 0f;
                _splitterLayout.preferredWidth = -1f;
                _splitterLayout.flexibleWidth = 1f;

                var grip = _splitterRect.Find("Grip") as RectTransform;
                if (grip != null) grip.sizeDelta = new Vector2(36f, 2f);
            }

            if (_layoutToggleLabel != null)
                _layoutToggleLabel.text = _sideBySide ? "◫" : "⬓";

            ApplySplitRatio();
        }

        private void HandleSplitDrag(float delta)
        {
            if (_sideBySide)
            {
                float availW = Mathf.Max(220f, _splitContainer.rect.width - 6f);
                _splitRatio = Mathf.Clamp(_splitRatio + delta / availW, 0.24f, 0.76f);
            }
            else
            {
                float availH = Mathf.Max(180f, _splitContainer.rect.height - 8f);
                _splitRatio = Mathf.Clamp(_splitRatio - delta / availH, 0.24f, 0.76f);
            }

            PlayerPrefs.SetFloat(PrefSplitRatio, _splitRatio);
            ApplySplitRatio();
        }

        private void ApplySplitRatio()
        {
            if (_sideBySide)
            {
                _treeLayout.flexibleWidth = _splitRatio;
                _inspLayout.flexibleWidth = 1f - _splitRatio;
                _treeLayout.flexibleHeight = 1f;
                _inspLayout.flexibleHeight = 1f;
            }
            else
            {
                _treeLayout.flexibleHeight = _splitRatio;
                _inspLayout.flexibleHeight = 1f - _splitRatio;
                _treeLayout.flexibleWidth = 1f;
                _inspLayout.flexibleWidth = 1f;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(_splitContainer);
        }

        public void Dispose() { }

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
                _onHighlightObject?.Invoke(go);
            }
            RefreshTree();
            RebuildInspector(go);
        }

        // ==========================================================
        // LEFT PANE — CLEAN RUNTIME HIERARCHY WITH GUIDE LINES
        // ==========================================================
        public void RefreshTree()
        {
            ClearChildren(_treeContent);

            bool filtering = !string.IsNullOrWhiteSpace(_searchQuery);
            int shown = 0;

            int sceneCount = SceneManager.sceneCount;
            var roots = new List<GameObject>(32);
            for (int s = 0; s < sceneCount && shown < 220; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                roots.Clear();
                scene.GetRootGameObjects(roots);
                string sceneKey = "scene:" + scene.name;
                bool open = filtering || !_collapsedScenes.Contains(sceneKey);
                AddSceneHeader(sceneKey, scene.name, open);
                if (open)
                {
                    _ancestorHasNext.Clear();
                    for (int i = 0; i < roots.Count && shown < 220; i++)
                    {
                        bool isLast = (i == roots.Count - 1);
                        DrawNodeRecursive(roots[i], 0, isLast, filtering, ref shown);
                    }
                }
            }

            var ddolRoots = GetDontDestroyOnLoadRoots();
            var visibleDdol = new List<GameObject>(ddolRoots.Count);
            for (int i = 0; i < ddolRoots.Count; i++)
            {
                if (ddolRoots[i] != null && !ddolRoots[i].name.StartsWith("[GameCore.Debug", StringComparison.Ordinal))
                    visibleDdol.Add(ddolRoots[i]);
            }

            if (visibleDdol.Count > 0 && shown < 220)
            {
                const string ddolKey = "scene:DontDestroyOnLoad";
                bool open = filtering || !_collapsedScenes.Contains(ddolKey);
                AddSceneHeader(ddolKey, "DontDestroyOnLoad", open);
                if (open)
                {
                    _ancestorHasNext.Clear();
                    for (int i = 0; i < visibleDdol.Count && shown < 220; i++)
                    {
                        bool isLast = (i == visibleDdol.Count - 1);
                        DrawNodeRecursive(visibleDdol[i], 0, isLast, filtering, ref shown);
                    }
                }
            }

            if (_selectedGo == null)
                RebuildInspector(null);
        }

        private void AddSceneHeader(string sceneKey, string title, bool expanded)
        {
            var hdr = CreateRect("SceneHdr_" + title, _treeContent);
            SetFixedHeight(hdr.gameObject, 26f);
            var bg = AddFlatImage(hdr, SceneHeaderBg, raycastTarget: true);
            var btn = hdr.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                if (!_collapsedScenes.Add(sceneKey)) _collapsedScenes.Remove(sceneKey);
                RefreshTree();
            });

            var hlg = hdr.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(8, 8, 0, 0);
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            var chev = CreateText("Chev", hdr, expanded ? "▼" : "▶", 10, FontStyle.Normal, ArrowMuted);
            chev.alignment = TextAnchor.MiddleCenter;
            chev.resizeTextForBestFit = false;
            SetFixedWidth(chev.gameObject, 14f);

            var nameTxt = CreateText("Name", hdr, title, 11, FontStyle.Normal, ActiveNodeText);
            nameTxt.alignment = TextAnchor.MiddleLeft;
            nameTxt.resizeTextForBestFit = false;
            nameTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            AddBottomHairline(hdr, new Color(0.14f, 0.145f, 0.155f, 1f));
        }

        private void DrawNodeRecursive(GameObject go, int depth, bool isLastSibling, bool filtering, ref int shown)
        {
            if (go == null || shown >= 220) return;

            bool matches = MatchesSmartQuery(go);
            int childCount = go.transform.childCount;
            bool expanded = filtering || _expandedIds.Contains(go.GetInstanceID());

            if (matches)
            {
                shown++;
                DrawTreeRow(go, depth, isLastSibling, childCount, expanded);
            }

            if (expanded && childCount > 0)
            {
                _ancestorHasNext.Add(!isLastSibling);
                for (int i = 0; i < childCount && shown < 220; i++)
                {
                    bool childLast = (i == childCount - 1);
                    DrawNodeRecursive(go.transform.GetChild(i).gameObject, depth + 1, childLast, filtering, ref shown);
                }
                _ancestorHasNext.RemoveAt(_ancestorHasNext.Count - 1);
            }
        }

        private void DrawTreeRow(GameObject go, int depth, bool isLastSibling, int childCount, bool expanded)
        {
            var row = CreateRect("Node_" + go.name, _treeContent);
            SetFixedHeight(row.gameObject, 26f);

            bool isSelected = _selectedGo == go;
            var bg = AddFlatImage(row, isSelected ? RowSelectedBg : TreeBgColor, raycastTarget: true);
            var rowBtn = row.gameObject.AddComponent<Button>();
            rowBtn.targetGraphic = bg;
            rowBtn.transition = Selectable.Transition.None;
            rowBtn.onClick.AddListener(() => SelectGameObject(go));

            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(8, 6, 0, 0);
            hlg.spacing = 4f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            // Tree Indent Guide Lines: vertical ancestor rails + horizontal L/T connector to child
            int clampedDepth = Mathf.Min(depth, 10);
            for (int d = 0; d < clampedDepth; d++)
            {
                var cell = CreateRect("Guide_" + d, row);
                SetFixedWidth(cell.gameObject, 16f);

                bool isImmediateParent = (d == clampedDepth - 1);
                bool drawFullVertical = !isImmediateParent && (d < _ancestorHasNext.Count && _ancestorHasNext[d]);

                if (drawFullVertical || isImmediateParent)
                {
                    var vLine = CreateRect("V", cell);
                    vLine.anchorMin = new Vector2(0.5f, isImmediateParent && isLastSibling ? 0.5f : 0f);
                    vLine.anchorMax = new Vector2(0.5f, 1f);
                    vLine.pivot = new Vector2(0.5f, 0.5f);
                    vLine.anchoredPosition = Vector2.zero;
                    vLine.sizeDelta = new Vector2(1f, 0f);
                    AddFlatImage(vLine, isSelected ? new Color(0.65f, 0.80f, 0.95f, 0.70f) : GuideLineColor, raycastTarget: false);
                }

                if (isImmediateParent)
                {
                    var hLine = CreateRect("H", cell);
                    hLine.anchorMin = new Vector2(0.5f, 0.5f);
                    hLine.anchorMax = new Vector2(1f, 0.5f);
                    hLine.pivot = new Vector2(0f, 0.5f);
                    hLine.anchoredPosition = Vector2.zero;
                    hLine.sizeDelta = new Vector2(0f, 1f);
                    AddFlatImage(hLine, isSelected ? new Color(0.65f, 0.80f, 0.95f, 0.70f) : GuideLineColor, raycastTarget: false);
                }
            }

            // Clean Foldout Arrow (16px) — NO box background, NO dot on leaf nodes (exact reference style!)
            var arrowHost = CreateRect("Arrow", row);
            SetFixedWidth(arrowHost.gameObject, 16f);
            if (childCount > 0)
            {
                int id = go.GetInstanceID();
                var arrowHit = AddFlatImage(arrowHost, Color.clear, raycastTarget: true);
                var expBtn = arrowHost.gameObject.AddComponent<Button>();
                expBtn.targetGraphic = arrowHit;
                expBtn.transition = Selectable.Transition.None;
                expBtn.onClick.AddListener(() =>
                {
                    if (!_expandedIds.Add(id)) _expandedIds.Remove(id);
                    RefreshTree();
                });

                var chev = CreateText("Chev", arrowHost, expanded ? "▼" : "▶", 10, FontStyle.Normal, isSelected ? Color.white : ArrowMuted);
                chev.alignment = TextAnchor.MiddleCenter;
                chev.resizeTextForBestFit = false;
                FullAnchor(chev.rectTransform);
            }

            // Crisp Object Name (Active = bright, Inactive = dimmed grey, Selected = white)
            var nameTxt = CreateText("Name", row, go.name, 11, FontStyle.Normal,
                isSelected ? Color.white : (go.activeInHierarchy ? ActiveNodeText : InactiveNodeText));
            nameTxt.alignment = TextAnchor.MiddleLeft;
            nameTxt.resizeTextForBestFit = false;
            nameTxt.horizontalOverflow = HorizontalWrapMode.Overflow;
            nameTxt.verticalOverflow = VerticalWrapMode.Truncate;
            nameTxt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            // Subtle full-width horizontal alignment hairline on every row (user requested!)
            AddBottomHairline(row, isSelected ? new Color(0.22f, 0.46f, 0.68f, 0.75f) : RowHairlineColor);
        }

        // ==========================================================
        // RIGHT PANE — CLEAN 2-COLUMN UNITY / RUNTIME INSPECTOR
        // ==========================================================
        private void RebuildInspector(GameObject go)
        {
            ClearChildren(_inspectorContent);

            if (go == null)
            {
                var empty = CreateText("Hint", _inspectorContent, "Select a GameObject in Hierarchy or tap 'Pick' to inspect.", 11, FontStyle.Italic, InactiveNodeText);
                empty.alignment = TextAnchor.UpperLeft;
                empty.resizeTextForBestFit = false;
                SetFixedHeight(empty.gameObject, 32f);
                return;
            }

            // 1. Top Object Header ("▼  UI (GameObject)")
            AddCollapsibleHeader(
                _inspectorContent,
                $"{go.name} (GameObject)",
                _objectHeaderExpanded,
                () =>
                {
                    _objectHeaderExpanded = !_objectHeaderExpanded;
                    RebuildInspector(go);
                },
                isRootHeader: true);

            if (_objectHeaderExpanded)
            {
                var body = CreateIndentedBody(_inspectorContent, 16);

                AddCheckboxRow(body, "Is Active", go.activeSelf, v =>
                {
                    if (go == null) return;
                    go.SetActive(v);
                    RefreshTree();
                });

                AddStringRow(body, "Name", go.name, v =>
                {
                    if (go == null || string.IsNullOrEmpty(v)) return;
                    go.name = v;
                    RefreshTree();
                    RebuildInspector(go);
                });

                AddReadOnlyBoxRow(body, "Tag", go.tag);
                AddReadOnlyBoxRow(body, "Layer", $"{go.layer}  ({LayerMask.LayerToName(go.layer)})");

                // Compact utility action bar (Highlight | Path | Clone | Reset | Destroy)
                var actRow = CreateRect("ObjActions", body);
                SetFixedHeight(actRow.gameObject, 28f);
                var ahlg = actRow.gameObject.AddComponent<HorizontalLayoutGroup>();
                ahlg.padding = new RectOffset(0, 0, 4, 2);
                ahlg.spacing = 4f;
                ahlg.childControlHeight = true;
                ahlg.childControlWidth = true;
                ahlg.childForceExpandHeight = true;
                ahlg.childForceExpandWidth = true;

                CreateButton(actRow, "Highlight", () => _onHighlightObject?.Invoke(go), AccentColor, 22f);
                CreateButton(actRow, "Path", () =>
                {
                    GUIUtility.systemCopyBuffer = BuildHierarchyPath(go.transform);
                    _showStatus?.Invoke("Copied hierarchy path.");
                }, FieldBoxBg, 22f);
                CreateButton(actRow, "Clone", () =>
                {
                    var clone = UnityEngine.Object.Instantiate(go, go.transform.parent);
                    clone.name = go.name + "_Clone";
                    SelectGameObject(clone);
                }, FieldBoxBg, 22f);
                CreateButton(actRow, "Destroy", () =>
                {
                    string n = go.name;
                    UnityEngine.Object.Destroy(go);
                    _selectedGo = null;
                    RefreshTree();
                    _showStatus?.Invoke($"Destroyed '{n}'.");
                }, DangerColor, 22f);
            }

            // 2. Transform / RectTransform Component Section (exact match to screenshot: "▶ RectTransform component")
            AddComponentSection(go.transform, defaultExpanded: false);

            // 3. All Other Components on GameObject
            var components = go.GetComponents<Component>();
            for (int i = 0; i < components.Length; i++)
            {
                var comp = components[i];
                if (comp == null || comp is Transform) continue;
                AddComponentSection(comp, defaultExpanded: i <= 2);
            }
        }

        private void AddComponentSection(Component comp, bool defaultExpanded)
        {
            string key = $"{comp.GetInstanceID()}_{comp.GetType().Name}";
            bool isExpanded = defaultExpanded
                ? !_collapsedComponents.Contains(key)
                : _collapsedComponents.Contains("OPEN:" + key);

            void Toggle()
            {
                if (defaultExpanded)
                {
                    if (!_collapsedComponents.Add(key)) _collapsedComponents.Remove(key);
                }
                else
                {
                    string openKey = "OPEN:" + key;
                    if (!_collapsedComponents.Add(openKey)) _collapsedComponents.Remove(openKey);
                }
                RebuildInspector(_selectedGo);
            }

            AddCollapsibleHeader(_inspectorContent, $"{comp.GetType().Name} component", isExpanded, Toggle, isRootHeader: false);
            if (!isExpanded) return;

            var body = CreateIndentedBody(_inspectorContent, 18);

            if (comp is Behaviour beh)
                AddCheckboxRow(body, "Enabled", beh.enabled, v => { if (beh != null) beh.enabled = v; });
            else if (comp is Renderer rend)
                AddCheckboxRow(body, "Enabled", rend.enabled, v => { if (rend != null) rend.enabled = v; });
            else if (comp is Collider col)
                AddCheckboxRow(body, "Enabled", col.enabled, v => { if (col != null) col.enabled = v; });

            BuildSpecializedInspector(body, comp);
            if (comp is MonoBehaviour mb)
                AddMonoBehaviourFieldsAndContextMenus(body, mb);
        }

        private void BuildSpecializedInspector(RectTransform body, Component comp)
        {
            if (comp is RectTransform rt)
            {
                AddVector2Row(body, "Anchored Pos", rt.anchoredPosition, v => { if (rt != null) rt.anchoredPosition = v; });
                AddVector2Row(body, "Size Delta", rt.sizeDelta, v => { if (rt != null) rt.sizeDelta = v; });
                AddVector2Row(body, "Anchor Min", rt.anchorMin, v => { if (rt != null) rt.anchorMin = v; });
                AddVector2Row(body, "Anchor Max", rt.anchorMax, v => { if (rt != null) rt.anchorMax = v; });
                AddVector2Row(body, "Pivot", rt.pivot, v => { if (rt != null) rt.pivot = v; });
                AddVector3Row(body, "Local Scale", rt.localScale, v => { if (rt != null) rt.localScale = v; });
            }
            else if (comp is Transform tr)
            {
                AddVector3Row(body, "Local Position", tr.localPosition, v => { if (tr != null) tr.localPosition = v; });
                AddVector3Row(body, "Local Rotation", tr.localEulerAngles, v => { if (tr != null) tr.localEulerAngles = v; });
                AddVector3Row(body, "Local Scale", tr.localScale, v => { if (tr != null) tr.localScale = v; });
            }
            else if (comp is Canvas canvas)
            {
                string[] modes = Enum.GetNames(typeof(RenderMode));
                int curMode = Array.IndexOf(modes, canvas.renderMode.ToString());
                AddDropdownRow(body, "Render Mode", modes, Math.Max(0, curMode), idx =>
                {
                    if (canvas != null) canvas.renderMode = (RenderMode)Enum.Parse(typeof(RenderMode), modes[idx]);
                });
                AddObjectReferenceRow(body, "World Camera", canvas.worldCamera, typeof(Camera));
                AddFloatRow(body, "Scale Factor", canvas.scaleFactor, v => { if (canvas != null) canvas.scaleFactor = Mathf.Max(0.01f, v); });
                AddFloatRow(body, "Reference Pixels", canvas.referencePixelsPerUnit, v => { if (canvas != null) canvas.referencePixelsPerUnit = Mathf.Max(1f, v); });
                AddCheckboxRow(body, "Override Pixel Perf", canvas.overridePixelPerfect, v => { if (canvas != null) canvas.overridePixelPerfect = v; });
                AddCheckboxRow(body, "Pixel Perfect", canvas.pixelPerfect, v => { if (canvas != null) canvas.pixelPerfect = v; });
                AddFloatRow(body, "Plane Distance", canvas.planeDistance, v => { if (canvas != null) canvas.planeDistance = v; });
                AddCheckboxRow(body, "Override Sorting", canvas.overrideSorting, v => { if (canvas != null) canvas.overrideSorting = v; });
                AddIntRow(body, "Sorting Order", canvas.sortingOrder, v => { if (canvas != null) canvas.sortingOrder = v; });
            }
            else if (comp is CanvasScaler scaler)
            {
                string[] scaleModes = Enum.GetNames(typeof(CanvasScaler.ScaleMode));
                AddDropdownRow(body, "UI Scale Mode", scaleModes, Math.Max(0, Array.IndexOf(scaleModes, scaler.uiScaleMode.ToString())),
                    idx => { if (scaler != null) scaler.uiScaleMode = (CanvasScaler.ScaleMode)Enum.Parse(typeof(CanvasScaler.ScaleMode), scaleModes[idx]); });
                AddVector2Row(body, "Ref Resolution", scaler.referenceResolution, v => { if (scaler != null) scaler.referenceResolution = v; });
                AddFloatRow(body, "Match W/H", scaler.matchWidthOrHeight, v => { if (scaler != null) scaler.matchWidthOrHeight = Mathf.Clamp01(v); });
            }
            else if (comp is CanvasGroup cg)
            {
                AddFloatRow(body, "Alpha", cg.alpha, v => { if (cg != null) cg.alpha = Mathf.Clamp01(v); });
                AddCheckboxRow(body, "Interactable", cg.interactable, v => { if (cg != null) cg.interactable = v; });
                AddCheckboxRow(body, "Blocks Raycasts", cg.blocksRaycasts, v => { if (cg != null) cg.blocksRaycasts = v; });
            }
            else if (comp is Camera cam)
            {
                AddCheckboxRow(body, "Orthographic", cam.orthographic, v => { if (cam != null) { cam.orthographic = v; RebuildInspector(_selectedGo); } });
                if (cam.orthographic) AddFloatRow(body, "Ortho Size", cam.orthographicSize, v => { if (cam != null) cam.orthographicSize = Mathf.Max(0.1f, v); });
                else AddFloatRow(body, "Field Of View", cam.fieldOfView, v => { if (cam != null) cam.fieldOfView = Mathf.Clamp(v, 5f, 150f); });
                AddFloatRow(body, "Depth", cam.depth, v => { if (cam != null) cam.depth = v; });
                AddColorRow(body, "Background", cam.backgroundColor, c => { if (cam != null) cam.backgroundColor = c; });
            }
            else if (comp is Light light)
            {
                AddFloatRow(body, "Intensity", light.intensity, v => { if (light != null) light.intensity = Mathf.Max(0f, v); });
                AddColorRow(body, "Color", light.color, c => { if (light != null) light.color = c; });
            }
            else if (comp is Image img)
            {
                AddObjectReferenceRow(body, "Sprite", img.sprite, typeof(Sprite));
                AddColorRow(body, "Color", img.color, c => { if (img != null) img.color = c; });
                AddCheckboxRow(body, "Raycast Target", img.raycastTarget, v => { if (img != null) img.raycastTarget = v; });
                AddFloatRow(body, "Fill Amount", img.fillAmount, v => { if (img != null) img.fillAmount = Mathf.Clamp01(v); });
            }
            else if (comp is Text txt)
            {
                AddStringRow(body, "Text", txt.text, s => { if (txt != null) txt.text = s; });
                AddIntRow(body, "Font Size", txt.fontSize, v => { if (txt != null) txt.fontSize = Mathf.Max(1, v); });
                AddColorRow(body, "Color", txt.color, c => { if (txt != null) txt.color = c; });
                AddCheckboxRow(body, "Raycast Target", txt.raycastTarget, v => { if (txt != null) txt.raycastTarget = v; });
            }
            else if (comp is AudioSource audio)
            {
                AddObjectReferenceRow(body, "AudioClip", audio.clip, typeof(AudioClip));
                AddFloatRow(body, "Volume", audio.volume, v => { if (audio != null) audio.volume = Mathf.Clamp01(v); });
                AddCheckboxRow(body, "Mute", audio.mute, v => { if (audio != null) audio.mute = v; });
                AddCheckboxRow(body, "Loop", audio.loop, v => { if (audio != null) audio.loop = v; });
            }
            else if (comp is ParticleSystem ps)
            {
                AddReadOnlyBoxRow(body, "Particle Count", ps.particleCount.ToString());
                var pRow = CreateRect("PsBtns", body);
                SetFixedHeight(pRow.gameObject, 24f);
                var phlg = pRow.gameObject.AddComponent<HorizontalLayoutGroup>();
                phlg.spacing = 4f; phlg.childControlHeight = true; phlg.childControlWidth = true;
                phlg.childForceExpandHeight = true; phlg.childForceExpandWidth = true;
                CreateButton(pRow, "Play", () => ps.Play(), FieldBoxBg, 22f);
                CreateButton(pRow, "Stop & Clear", () => ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear), FieldBoxBg, 22f);
            }
            else if (comp is Animator anim && anim.runtimeAnimatorController != null)
            {
                AddFloatRow(body, "Speed", anim.speed, v => { if (anim != null) anim.speed = v; });
                var parms = anim.parameters;
                for (int p = 0; p < parms.Length && p < 12; p++)
                {
                    var prm = parms[p];
                    string pname = prm.name;
                    if (prm.type == AnimatorControllerParameterType.Bool)
                        AddCheckboxRow(body, pname, anim.GetBool(pname), v => anim.SetBool(pname, v));
                    else if (prm.type == AnimatorControllerParameterType.Float)
                        AddFloatRow(body, pname, anim.GetFloat(pname), v => anim.SetFloat(pname, v));
                    else if (prm.type == AnimatorControllerParameterType.Int)
                        AddIntRow(body, pname, anim.GetInteger(pname), v => anim.SetInteger(pname, v));
                    else if (prm.type == AnimatorControllerParameterType.Trigger)
                        CreateButton(body, $"Trigger: {pname}", () => anim.SetTrigger(pname), FieldBoxBg, 22f);
                }
            }
        }

        private void AddMonoBehaviourFieldsAndContextMenus(RectTransform body, MonoBehaviour mb)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            FieldInfo[] fields;
            try { fields = mb.GetType().GetFields(flags); }
            catch { return; }

            int added = 0;
            for (int i = 0; i < fields.Length && added < 20; i++)
            {
                var f = fields[i];
                if (f.IsInitOnly || f.IsLiteral) continue;
                if (!f.IsPublic && !f.IsDefined(typeof(SerializeField), false)) continue;

                object val;
                try { val = f.GetValue(mb); }
                catch { continue; }

                Type ft = f.FieldType;
                var field = f;
                string label = PrettyFieldName(field.Name);

                if (ft == typeof(bool)) { AddCheckboxRow(body, label, (bool)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(int)) { AddIntRow(body, label, (int)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(float)) { AddFloatRow(body, label, (float)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(string)) { AddStringRow(body, label, val as string ?? string.Empty, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(Vector2)) { AddVector2Row(body, label, (Vector2)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(Vector3)) { AddVector3Row(body, label, (Vector3)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft == typeof(Color)) { AddColorRow(body, label, (Color)val, v => { if (mb != null) field.SetValue(mb, v); }); added++; }
                else if (ft.IsEnum)
                {
                    string[] names = Enum.GetNames(ft);
                    int idx = Math.Max(0, Array.IndexOf(names, val?.ToString()));
                    AddDropdownRow(body, label, names, idx, next => { if (mb != null) field.SetValue(mb, Enum.Parse(ft, names[next])); });
                    added++;
                }
                else if (typeof(UnityEngine.Object).IsAssignableFrom(ft))
                {
                    AddObjectReferenceRow(body, label, val as UnityEngine.Object, ft);
                    added++;
                }
                else if (val is System.Collections.ICollection col)
                {
                    AddReadOnlyBoxRow(body, label, $"[{col.Count} items]");
                    added++;
                }
            }

            try
            {
                var methods = mb.GetType().GetMethods(flags);
                for (int i = 0; i < methods.Length; i++)
                {
                    var cm = methods[i].GetCustomAttribute<ContextMenu>(false);
                    if (cm != null && methods[i].GetParameters().Length == 0)
                    {
                        var m = methods[i];
                        CreateButton(body, $"[ContextMenu] {cm.menuItem}", () =>
                        {
                            if (mb != null) m.Invoke(mb, null);
                            _showStatus?.Invoke($"Invoked {m.Name}");
                        }, FieldBoxBg, 22f);
                    }
                }
            }
            catch { }
        }

        // ==========================================================
        // CLEAN 2-COLUMN INSPECTOR ROW PRIMITIVES (EXACT REFERENCE)
        // ==========================================================
        private static void AddCollapsibleHeader(RectTransform parent, string title, bool expanded, Action onToggle, bool isRootHeader)
        {
            var hdr = CreateRect("Hdr_" + title, parent);
            SetFixedHeight(hdr.gameObject, isRootHeader ? 28f : 26f);
            var bg = AddFlatImage(hdr, isRootHeader ? InspBgColor : CompHeaderBg, raycastTarget: true);
            var btn = hdr.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() => onToggle?.Invoke());

            var hlg = hdr.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(isRootHeader ? 2 : 6, 6, 0, 0);
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            var chev = CreateText("Chev", hdr, expanded ? "▼" : "▶", 10, FontStyle.Normal, ArrowMuted);
            chev.alignment = TextAnchor.MiddleCenter;
            chev.resizeTextForBestFit = false;
            SetFixedWidth(chev.gameObject, 14f);

            var lbl = CreateText("Title", hdr, title, 11, isRootHeader ? FontStyle.Bold : FontStyle.Normal, ActiveNodeText);
            lbl.alignment = TextAnchor.MiddleLeft;
            lbl.resizeTextForBestFit = false;
            lbl.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            AddBottomHairline(hdr, RowHairlineColor);
        }

        private static RectTransform CreateIndentedBody(RectTransform parent, int leftPad)
        {
            var body = CreateRect("Body", parent);
            var vlg = body.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(leftPad, 4, 2, 6);
            vlg.spacing = 2f;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;
            return body;
        }

        private static RectTransform CreatePropertyRow(RectTransform parent, string label, float height = 26f)
        {
            var row = CreateRect("Prop_" + label, parent);
            SetFixedHeight(row.gameObject, height);
            var hlg = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(2, 2, 2, 2);
            hlg.spacing = 8f;
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            var lbl = CreateText("Label", row, label, 11, FontStyle.Normal, LabelTextColor);
            lbl.alignment = TextAnchor.MiddleLeft;
            lbl.resizeTextForBestFit = false;
            lbl.horizontalOverflow = HorizontalWrapMode.Wrap;
            lbl.verticalOverflow = VerticalWrapMode.Truncate;
            var lblLe = lbl.gameObject.AddComponent<LayoutElement>();
            lblLe.minWidth = 84f;
            lblLe.preferredWidth = 112f;
            lblLe.flexibleWidth = 0.36f;

            var valueHost = CreateRect("Value", row);
            var valLe = valueHost.gameObject.AddComponent<LayoutElement>();
            valLe.minWidth = 80f;
            valLe.flexibleWidth = 0.64f;

            AddBottomHairline(row, RowHairlineColor);
            return valueHost;
        }

        private static void AddCheckboxRow(RectTransform parent, string label, bool initial, Action<bool> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var hlg = valHost.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.childAlignment = TextAnchor.MiddleLeft;
            hlg.childControlHeight = false;
            hlg.childControlWidth = false;

            var box = CreateRect("CheckBox", valHost);
            box.sizeDelta = new Vector2(18f, 18f);
            var bg = AddFlatImage(box, FieldBoxBg, raycastTarget: true);
            AddBorderOverlay(box, new Color(0.32f, 0.34f, 0.38f, 1f));
            var mark = CreateText("Mark", box, initial ? "✓" : string.Empty, 12, FontStyle.Bold, ActiveNodeText);
            mark.alignment = TextAnchor.MiddleCenter;
            mark.resizeTextForBestFit = false;
            FullAnchor(mark.rectTransform);

            bool state = initial;
            var btn = box.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                state = !state;
                mark.text = state ? "✓" : string.Empty;
                onChanged?.Invoke(state);
            });
        }

        private static void AddStringRow(RectTransform parent, string label, string value, Action<string> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var inp = CreateFlatFieldInput(valHost, value ?? string.Empty);
            inp.onEndEdit.AddListener(v => onChanged?.Invoke(v ?? string.Empty));
        }

        private static void AddIntRow(RectTransform parent, string label, int value, Action<int> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var inp = CreateFlatFieldInput(valHost, value.ToString(CultureInfo.InvariantCulture));
            inp.onEndEdit.AddListener(v =>
            {
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    onChanged?.Invoke(parsed);
            });
        }

        private static void AddFloatRow(RectTransform parent, string label, float value, Action<float> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var inp = CreateFlatFieldInput(valHost, value.ToString("0.#####", CultureInfo.InvariantCulture));
            inp.onEndEdit.AddListener(v =>
            {
                if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    onChanged?.Invoke(parsed);
            });
        }

        private static void AddReadOnlyBoxRow(RectTransform parent, string label, string value)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var box = CreateRect("Box", valHost);
            FullAnchor(box);
            AddFlatImage(box, FieldBoxBg, raycastTarget: false);
            AddBorderOverlay(box, FieldBoxBorder);
            var txt = CreateText("Txt", box, value ?? string.Empty, 11, FontStyle.Normal, ActiveNodeText);
            txt.alignment = TextAnchor.MiddleLeft;
            txt.resizeTextForBestFit = false;
            FullAnchor(txt.rectTransform);
            txt.rectTransform.offsetMin = new Vector2(6f, 0f);
            txt.rectTransform.offsetMax = new Vector2(-6f, 0f);
        }

        private static void AddDropdownRow(RectTransform parent, string label, string[] options, int currentIndex, Action<int> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            int idx = Mathf.Clamp(currentIndex, 0, Math.Max(0, options.Length - 1));

            var box = CreateRect("DropBox", valHost);
            FullAnchor(box);
            var bg = AddFlatImage(box, FieldBoxBg, raycastTarget: true);
            AddBorderOverlay(box, FieldBoxBorder);

            var lbl = CreateText("Val", box, options.Length > 0 ? options[idx] : "(none)", 11, FontStyle.Normal, ActiveNodeText);
            lbl.alignment = TextAnchor.MiddleLeft;
            lbl.resizeTextForBestFit = false;
            FullAnchor(lbl.rectTransform);
            lbl.rectTransform.offsetMin = new Vector2(6f, 0f);
            lbl.rectTransform.offsetMax = new Vector2(-20f, 0f);

            var chev = CreateText("Chev", box, "⌄", 12, FontStyle.Bold, ArrowMuted);
            chev.alignment = TextAnchor.MiddleCenter;
            chev.resizeTextForBestFit = false;
            var cr = chev.rectTransform;
            cr.anchorMin = new Vector2(1f, 0f);
            cr.anchorMax = new Vector2(1f, 1f);
            cr.pivot = new Vector2(1f, 0.5f);
            cr.sizeDelta = new Vector2(18f, 0f);

            var btn = box.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener(() =>
            {
                if (options.Length == 0) return;
                idx = (idx + 1) % options.Length;
                lbl.text = options[idx];
                onChanged?.Invoke(idx);
            });
        }

        private void AddObjectReferenceRow(RectTransform parent, string label, UnityEngine.Object target, Type expectedType)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var hlg = valHost.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            GameObject jumpTarget = target as GameObject ?? (target as Component)?.gameObject;
            string display = target != null
                ? $"{target.name} ({target.GetType().Name})"
                : $"None ({expectedType?.Name ?? "Object"})";

            var box = CreateRect("RefBox", valHost);
            box.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            AddFlatImage(box, new Color(0.28f, 0.29f, 0.305f, 1f), raycastTarget: false);
            AddBorderOverlay(box, FieldBoxBorder);
            var txt = CreateText("RefTxt", box, display, 10, FontStyle.Normal, target != null ? ActiveNodeText : InactiveNodeText);
            txt.alignment = TextAnchor.MiddleLeft;
            txt.resizeTextForBestFit = false;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            txt.verticalOverflow = VerticalWrapMode.Truncate;
            FullAnchor(txt.rectTransform);
            txt.rectTransform.offsetMin = new Vector2(6f, 0f);
            txt.rectTransform.offsetMax = new Vector2(-4f, 0f);

            if (jumpTarget != null)
            {
                var jumpBtn = CreateButton(valHost, "→", () => SelectGameObject(jumpTarget), FieldBoxBg, 22f);
                jumpBtn.GetComponentInChildren<Text>().fontSize = 13;
                SetFixedWidth(jumpBtn.gameObject, 24f);
            }
        }

        private static void AddVector2Row(RectTransform parent, string label, Vector2 value, Action<Vector2> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var hlg = valHost.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = true;

            Vector2 cur = value;
            var ix = CreateCompactAxisInput(valHost, "X", cur.x, new Color(0.88f, 0.42f, 0.42f, 1f), v => { cur.x = v; onChanged?.Invoke(cur); });
            var iy = CreateCompactAxisInput(valHost, "Y", cur.y, new Color(0.46f, 0.84f, 0.52f, 1f), v => { cur.y = v; onChanged?.Invoke(cur); });
            _ = ix; _ = iy;
        }

        private static void AddVector3Row(RectTransform parent, string label, Vector3 value, Action<Vector3> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var hlg = valHost.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 3f;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = true;

            Vector3 cur = value;
            CreateCompactAxisInput(valHost, "X", cur.x, new Color(0.88f, 0.42f, 0.42f, 1f), v => { cur.x = v; onChanged?.Invoke(cur); });
            CreateCompactAxisInput(valHost, "Y", cur.y, new Color(0.46f, 0.84f, 0.52f, 1f), v => { cur.y = v; onChanged?.Invoke(cur); });
            CreateCompactAxisInput(valHost, "Z", cur.z, new Color(0.42f, 0.66f, 0.96f, 1f), v => { cur.z = v; onChanged?.Invoke(cur); });
        }

        private static void AddColorRow(RectTransform parent, string label, Color value, Action<Color> onChanged)
        {
            var valHost = CreatePropertyRow(parent, label, 26f);
            var hlg = valHost.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 4f;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            var swatch = CreateRect("Swatch", valHost);
            SetFixedWidth(swatch.gameObject, 24f);
            var swImg = AddFlatImage(swatch, value, raycastTarget: false);
            AddBorderOverlay(swatch, FieldBoxBorder);

            var hexHost = CreateRect("HexHost", valHost);
            hexHost.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            var inp = CreateFlatFieldInput(hexHost, "#" + ColorUtility.ToHtmlStringRGBA(value));
            inp.onEndEdit.AddListener(v =>
            {
                if (ColorUtility.TryParseHtmlString(v.StartsWith("#") ? v : "#" + v, out Color parsed))
                {
                    swImg.color = parsed;
                    onChanged?.Invoke(parsed);
                }
            });
        }

        private static InputField CreateFlatFieldInput(RectTransform parent, string value)
        {
            var fieldRect = CreateRect("Field", parent);
            FullAnchor(fieldRect);
            var bg = AddFlatImage(fieldRect, FieldBoxBg, raycastTarget: true);
            AddBorderOverlay(fieldRect, FieldBoxBorder);

            var input = fieldRect.gameObject.AddComponent<InputField>();
            input.targetGraphic = bg;
            var txt = CreateText("Text", fieldRect, value, 11, FontStyle.Normal, ActiveNodeText);
            txt.alignment = TextAnchor.MiddleLeft;
            txt.resizeTextForBestFit = false;
            txt.horizontalOverflow = HorizontalWrapMode.Overflow;
            FullAnchor(txt.rectTransform);
            txt.rectTransform.offsetMin = new Vector2(6f, 1f);
            txt.rectTransform.offsetMax = new Vector2(-6f, -1f);

            input.textComponent = txt;
            input.text = value ?? string.Empty;
            return input;
        }

        private static InputField CreateCompactAxisInput(RectTransform parent, string axis, float initial, Color axisColor, Action<float> onChanged)
        {
            var host = CreateRect("Axis_" + axis, parent);
            var hlg = host.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 2f;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            var lbl = CreateText("L", host, axis, 9, FontStyle.Bold, axisColor);
            lbl.alignment = TextAnchor.MiddleCenter;
            lbl.resizeTextForBestFit = false;
            SetFixedWidth(lbl.gameObject, 10f);

            var boxHost = CreateRect("B", host);
            boxHost.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
            var inp = CreateFlatFieldInput(boxHost, initial.ToString("0.##", CultureInfo.InvariantCulture));
            inp.onEndEdit.AddListener(v =>
            {
                if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    onChanged?.Invoke(parsed);
            });
            return inp;
        }

        private static void AddBottomHairline(RectTransform parent, Color color)
        {
            var line = CreateRect("Hairline", parent);
            var le = line.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            line.anchorMin = new Vector2(0f, 0f);
            line.anchorMax = new Vector2(1f, 0f);
            line.pivot = new Vector2(0.5f, 0f);
            line.anchoredPosition = Vector2.zero;
            line.sizeDelta = new Vector2(0f, 1f);
            AddFlatImage(line, color, raycastTarget: false);
        }

        private static string PrettyFieldName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string s = raw.TrimStart('_');
            if (s.Length == 0) return raw;
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        // ==========================================================
        // QUERY & UTILITY HELPERS
        // ==========================================================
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

        private static void ClearChildren(RectTransform parent)
        {
            if (parent == null) return;
            for (int i = parent.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
        }

        private static void CreateCleanScroll(RectTransform parent, string name, Color bgColor, out RectTransform content, float spacing, int padH, int padV)
        {
            var scrollRoot = CreateRect(name, parent);
            FullAnchor(scrollRoot);
            AddFlatImage(scrollRoot, bgColor, raycastTarget: true);
            AddBorderOverlay(scrollRoot, FieldBoxBorder);

            var sr = scrollRoot.gameObject.AddComponent<ScrollRect>();
            sr.horizontal = false;
            sr.vertical = true;
            sr.scrollSensitivity = 32f;
            sr.movementType = ScrollRect.MovementType.Clamped;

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
            vlg.padding = new RectOffset(padH, padH, padV, padV);
            vlg.spacing = spacing;
            vlg.childControlHeight = true;
            vlg.childControlWidth = true;
            vlg.childForceExpandHeight = false;
            vlg.childForceExpandWidth = true;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            sr.viewport = vp;
            sr.content = content;
        }
    }
}
#endif
