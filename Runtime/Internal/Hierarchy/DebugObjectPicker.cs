#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static GameCore.DebugTools.DebugUIFactory;

namespace GameCore.DebugTools
{
    /// <summary>
    /// On-Screen Multi-Ray Object Picker (3D Physics + 2D Physics + uGUI GraphicRaycaster)
    /// with Cycle Depth for stacked UI layers + live Screen-Space Highlight Box!
    /// </summary>
    internal sealed class DebugObjectPicker : MonoBehaviour, IPointerClickHandler
    {
        private RectTransform _overlayRoot;
        private Text _bannerText;
        private RectTransform _highlightBox;
        private Transform _debugCanvasRoot;
        private Action<GameObject> _onPicked;
        private Action _onCancelled;

        private readonly List<GameObject> _lastHitStack = new(16);
        private int _cycleIndex;
        private GameObject _highlightedTarget;
        private float _highlightUntil;

        public bool IsPicking => _overlayRoot != null && _overlayRoot.gameObject.activeSelf;

        public static DebugObjectPicker Create(RectTransform canvasRect, Transform debugCanvasRoot)
        {
            var host = CreateRect("ObjectPickerLayer", canvasRect);
            FullAnchor(host);

            // Screen-space highlight frame (visible even after picker closes!)
            var hl = CreateRect("SelectionHighlight", host);
            hl.anchorMin = Vector2.zero;
            hl.anchorMax = Vector2.zero;
            hl.pivot = new Vector2(0.5f, 0.5f);
            AddRoundedImage(hl, new Color(0.26f, 0.72f, 1f, 0.24f), DebugSkin.Active.CardBorder10, raycastTarget: false);
            hl.gameObject.SetActive(false);

            // Fullscreen raycast catcher when Pick mode is active
            var overlay = CreateRect("PickCatcher", host);
            FullAnchor(overlay);
            AddFlatImage(overlay, new Color(0.05f, 0.12f, 0.22f, 0.14f), raycastTarget: true);

            // Top instruction bar
            var bar = CreateRect("PickBanner", overlay);
            bar.anchorMin = new Vector2(0.5f, 1f);
            bar.anchorMax = new Vector2(0.5f, 1f);
            bar.pivot = new Vector2(0.5f, 1f);
            bar.anchoredPosition = new Vector2(0f, -18f);
            bar.sizeDelta = new Vector2(360f, 38f);
            AddRoundedImage(bar, HeaderColor, DebugSkin.Active.Pill, raycastTarget: true);

            var hlg = bar.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(12, 8, 4, 4);
            hlg.spacing = 6f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlHeight = true;
            hlg.childControlWidth = true;
            hlg.childForceExpandHeight = true;
            hlg.childForceExpandWidth = false;

            var txt = CreateText("Info", bar, "Tap any 3D / 2D / UI object to inspect", 11, FontStyle.Bold, TextColor);
            txt.alignment = TextAnchor.MiddleLeft;
            txt.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;

            var picker = overlay.gameObject.AddComponent<DebugObjectPicker>();
            picker._overlayRoot = overlay;
            picker._bannerText = txt;
            picker._highlightBox = hl;
            picker._debugCanvasRoot = debugCanvasRoot;

            var cycleBtn = CreateButton(bar, "Cycle", picker.CycleLastHits, AccentColor, 26f, pill: true);
            SetFixedWidth(cycleBtn.gameObject, 52f);

            var cancelBtn = CreateButton(bar, "Cancel", picker.CancelPick, DangerColor, 26f, pill: true);
            SetFixedWidth(cancelBtn.gameObject, 56f);

            overlay.gameObject.SetActive(false);
            return picker;
        }

        public void BeginPick(Action<GameObject> onPicked, Action onCancelled)
        {
            _onPicked = onPicked;
            _onCancelled = onCancelled;
            _lastHitStack.Clear();
            _cycleIndex = 0;
            if (_bannerText != null) _bannerText.text = "Tap any 3D / 2D / UI object to inspect";
            _overlayRoot.gameObject.SetActive(true);
        }

        public void CancelPick()
        {
            _overlayRoot.gameObject.SetActive(false);
            _onCancelled?.Invoke();
        }

        public void HighlightForSeconds(GameObject target, float seconds = 2.5f)
        {
            _highlightedTarget = target;
            _highlightUntil = Time.unscaledTime + seconds;
            UpdateHighlightRect();
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            CollectAllHitsAt(eventData.position, _lastHitStack);
            if (_lastHitStack.Count == 0)
            {
                if (_bannerText != null) _bannerText.text = "No Collider/UI hit there — try again";
                return;
            }

            _cycleIndex = 0;
            var picked = _lastHitStack[0];
            _overlayRoot.gameObject.SetActive(false);
            HighlightForSeconds(picked, 2.5f);
            _onPicked?.Invoke(picked);
        }

        private void CycleLastHits()
        {
            if (_lastHitStack.Count <= 1) return;
            _cycleIndex = (_cycleIndex + 1) % _lastHitStack.Count;
            var next = _lastHitStack[_cycleIndex];
            HighlightForSeconds(next, 2.5f);
            _overlayRoot.gameObject.SetActive(false);
            _onPicked?.Invoke(next);
        }

        private void CollectAllHitsAt(Vector2 screenPos, List<GameObject> results)
        {
            results.Clear();
            var seen = new HashSet<GameObject>();

            // 1. uGUI GraphicRaycaster hits (excluding our own Debug Canvas!)
            if (EventSystem.current != null)
            {
                var ped = new PointerEventData(EventSystem.current) { position = screenPos };
                var uiHits = new List<RaycastResult>(16);
                EventSystem.current.RaycastAll(ped, uiHits);
                for (int i = 0; i < uiHits.Count; i++)
                {
                    var go = uiHits[i].gameObject;
                    if (go == null || IsPartOfDebugCanvas(go.transform)) continue;
                    if (seen.Add(go)) results.Add(go);
                }
            }

            // 2. 3D Physics & 2D Physics hits via Main Camera
            var cam = Camera.main;
            if (cam != null)
            {
                Ray ray = cam.ScreenPointToRay(screenPos);
                var hits3D = Physics.RaycastAll(ray, 500f);
                Array.Sort(hits3D, (a, b) => a.distance.CompareTo(b.distance));
                for (int i = 0; i < hits3D.Length; i++)
                {
                    var go = hits3D[i].collider != null ? hits3D[i].collider.gameObject : null;
                    if (go != null && seen.Add(go)) results.Add(go);
                }

                var hits2D = Physics2D.GetRayIntersectionAll(ray, 500f);
                for (int i = 0; i < hits2D.Length; i++)
                {
                    var go = hits2D[i].collider != null ? hits2D[i].collider.gameObject : null;
                    if (go != null && seen.Add(go)) results.Add(go);
                }
            }
        }

        private bool IsPartOfDebugCanvas(Transform t)
        {
            if (_debugCanvasRoot == null) return false;
            return t == _debugCanvasRoot || t.IsChildOf(_debugCanvasRoot);
        }

        private void LateUpdate()
        {
            if (_highlightBox == null) return;
            if (_highlightedTarget == null || Time.unscaledTime >= _highlightUntil)
            {
                if (_highlightBox.gameObject.activeSelf) _highlightBox.gameObject.SetActive(false);
                _highlightedTarget = null;
                return;
            }
            UpdateHighlightRect();
        }

        private void UpdateHighlightRect()
        {
            if (_highlightBox == null || _highlightedTarget == null) return;
            var canvasRect = _highlightBox.parent as RectTransform;
            if (canvasRect == null) return;

            if (TryComputeScreenBounds(_highlightedTarget, out Rect screenRect))
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screenRect.min, null, out Vector2 minL);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screenRect.max, null, out Vector2 maxL);
                Vector2 size = new Vector2(Mathf.Max(20f, Mathf.Abs(maxL.x - minL.x)), Mathf.Max(20f, Mathf.Abs(maxL.y - minL.y)));
                Vector2 center = (minL + maxL) * 0.5f;
                // Convert centered local coords to bottom-left anchor coords
                _highlightBox.anchoredPosition = center + canvasRect.rect.size * 0.5f;
                _highlightBox.sizeDelta = size;
                _highlightBox.gameObject.SetActive(true);
            }
            else
            {
                _highlightBox.gameObject.SetActive(false);
            }
        }

        private static bool TryComputeScreenBounds(GameObject go, out Rect screenRect)
        {
            screenRect = default;
            if (go.transform is RectTransform rt)
            {
                var corners = new Vector3[4];
                rt.GetWorldCorners(corners);
                var canvas = rt.GetComponentInParent<Canvas>();
                Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;

                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                    if (sp.x < minX) minX = sp.x;
                    if (sp.y < minY) minY = sp.y;
                    if (sp.x > maxX) maxX = sp.x;
                    if (sp.y > maxY) maxY = sp.y;
                }
                screenRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
                return true;
            }

            var mainCam = Camera.main;
            var rend = go.GetComponentInChildren<Renderer>();
            if (mainCam != null && rend != null)
            {
                Bounds b = rend.bounds;
                Vector3 c = b.center, e = b.extents;
                float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
                bool anyInFront = false;
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                for (int z = -1; z <= 1; z += 2)
                {
                    Vector3 sp = mainCam.WorldToScreenPoint(c + new Vector3(e.x * x, e.y * y, e.z * z));
                    if (sp.z > 0f)
                    {
                        anyInFront = true;
                        if (sp.x < minX) minX = sp.x;
                        if (sp.y < minY) minY = sp.y;
                        if (sp.x > maxX) maxX = sp.x;
                        if (sp.y > maxY) maxY = sp.y;
                    }
                }
                if (anyInFront)
                {
                    screenRect = Rect.MinMaxRect(minX, minY, maxX, maxY);
                    return true;
                }
            }

            return false;
        }
    }
}
#endif
