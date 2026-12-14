using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>A tab of the overlay. New tabs are added with <see cref="PerfOverlay.AddTab"/> without touching others.</summary>
    internal interface IPerfOverlayTab
    {
        string Title { get; }
        /// <summary>Called inside a GUILayout area, only while this tab is the visible one.</summary>
        void Draw(OverlayStyle style);
    }

    /// <summary>
    /// IMGUI overlay: no Canvas, prefab or font asset, so it cannot disturb the game's UI batching.
    /// Toggled by the corner button or a three-finger tap. Scaled to the screen size and kept inside the safe area.
    /// </summary>
    internal sealed class PerfOverlay : IDisposable
    {
        const float ButtonWidth = 60f;
        const float ButtonHeight = 36f;
        const float Margin = 6f;
        const float PortraitHeightFraction = 0.9f;
        /// <summary>Layout unit: the short side of the screen is 360 units, like Android dp on a typical phone.</summary>
        const float ReferenceShortSide = 360f;

        readonly PerfKitConfig config;
        readonly List<IPerfOverlayTab> tabs = new List<IPerfOverlayTab>();
        string[] tabTitles = Array.Empty<string>();
        OverlayStyle style;
        bool visible;
        int currentTab;
        Vector2 scroll;
        /// <summary>The current press started on the content (not the scrollbar), so dragging it scrolls.</summary>
        bool contentDrag;
        bool dragging;
        Vector2 pressPosition;
        const float DragThreshold = 10f;
#if ENABLE_LEGACY_INPUT_MANAGER
        bool threeFingerLatch;
#endif

        public PerfOverlay(PerfKitConfig config, PerfKitServices services)
        {
            this.config = config;
            visible = config.showOverlayOnStart;
            AddTab(new OverlayTabGeneral(services));
            AddTab(new OverlayTabAutomation(services));
            AddTab(new OverlayTabMemory(services));
            AddTab(new OverlayTabLog(services));
        }

        public bool Visible
        {
            get => visible;
            set => visible = value;
        }

        public void AddTab(IPerfOverlayTab tab)
        {
            tabs.Add(tab);
            tabTitles = new string[tabs.Count];
            for (var i = 0; i < tabs.Count; i++)
                tabTitles[i] = tabs[i].Title;
        }

        public void Update()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!config.threeFingerTapToggle)
                return;

            var count = Input.touchCount;
            if (count < 3)
            {
                threeFingerLatch = false;
                return;
            }

            if (count != 3 || threeFingerLatch)
                return;

            for (var i = 0; i < count; i++)
            {
                if (Input.GetTouch(i).phase != TouchPhase.Began)
                    continue;
                visible = !visible;
                threeFingerLatch = true;
                return;
            }
#endif
        }

        public void OnGUI()
        {
            if (!visible && !config.showToggleButton)
                return;

            style ??= new OverlayStyle();
            style.EnsureInitialized();

            var scale = ComputeScale();
            var previousMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
            try
            {
                // Screen.safeArea has its origin at the bottom-left; IMGUI at the top-left.
                var safe = Screen.safeArea;
                var left = safe.xMin / scale;
                var top = (Screen.height - safe.yMax) / scale;
                var width = safe.width / scale;
                var height = safe.height / scale;

                if (config.showToggleButton || visible)
                {
                    var buttonRect = new Rect(left + Margin, top + Margin, ButtonWidth, ButtonHeight);
                    if (GUI.Button(buttonRect, visible ? "Ẩn" : "PK", style.ToggleButton))
                        visible = !visible;
                }

                if (!visible)
                    return;

                var panelTop = top + Margin * 2 + ButtonHeight;
                var available = height - (panelTop - top) - Margin;
                // Landscape: the whole safe area.
                // Portrait: full width and most of the height, leaving a strip of the game visible below.
                var landscape = width > height;
                var panelHeight = landscape ? available : Mathf.Min(available, height * PortraitHeightFraction);
                var panel = new Rect(left + Margin, panelTop, width - Margin * 2, Mathf.Max(160f, panelHeight));
                GUI.Box(panel, GUIContent.none, style.Panel);
                DrawPanel(panel);
            }
            finally
            {
                GUI.matrix = previousMatrix;
            }
        }

        public void Dispose()
        {
            style?.Dispose();
            style = null;
        }

        void DrawPanel(Rect panel)
        {
            var inner = new Rect(panel.x + 8, panel.y + 8, panel.width - 16, panel.height - 16);

            // Touch-drag scrolling: on a touch screen IMGUI scroll views only move via the scrollbar, so dragging the
            // content scrolls it too. The scrollbar strip is left alone so its thumb can still be dragged, and a drag
            // that starts on a button cancels the press so lifting the finger does not click it.
            var e = Event.current;
            var bar = GUI.skin.verticalScrollbar;
            var barStrip = bar.fixedWidth + bar.margin.horizontal + 8f;
            var content = new Rect(inner.x, inner.y, inner.width - barStrip, inner.height);
            if (e.type == EventType.MouseDown)
            {
                contentDrag = content.Contains(e.mousePosition);
                dragging = false;
                pressPosition = e.mousePosition;
            }
            if (e.type == EventType.MouseDrag && contentDrag)
            {
                // A small wobble during a tap is not a drag; only past the threshold the press stops being a click.
                if (!dragging && (e.mousePosition - pressPosition).sqrMagnitude >= DragThreshold * DragThreshold)
                {
                    dragging = true;
                    GUIUtility.hotControl = 0;
                }
                if (dragging)
                {
                    scroll.y = Mathf.Max(0f, scroll.y - e.delta.y);
                    e.Use();
                }
            }

            GUILayout.BeginArea(inner);
            if (tabs.Count > 1)
                currentTab = GUILayout.Toolbar(currentTab, tabTitles, style.Tab);
            currentTab = Mathf.Clamp(currentTab, 0, tabs.Count - 1);

            scroll = GUILayout.BeginScrollView(scroll);
            tabs[currentTab].Draw(style);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        /// <summary>
        /// From the screen size, not Screen.dpi: dpi is wrong or missing on some devices and in the Editor Game view,
        /// and a game that lowers its render resolution keeps the physical dpi, which made the text tiny or huge.
        /// </summary>
        float ComputeScale()
        {
            var shortSide = Mathf.Min(Screen.width, Screen.height);
            var scale = shortSide / ReferenceShortSide;
            return Mathf.Max(0.75f, scale) * Mathf.Clamp(config.overlayScale, 0.5f, 3f);
        }
    }
}
