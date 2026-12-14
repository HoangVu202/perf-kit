using System;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>GUIStyles for the overlay. Built lazily inside OnGUI (GUI.skin is only valid there).</summary>
    internal sealed class OverlayStyle : IDisposable
    {
        public static readonly Color Muted = new Color(0.72f, 0.74f, 0.78f);
        public static readonly Color Good = new Color(0.45f, 0.85f, 0.55f);
        public static readonly Color Warn = new Color(1f, 0.75f, 0.35f);

        Texture2D panelTexture;

        public GUIStyle Panel { get; private set; }
        public GUIStyle ToggleButton { get; private set; }
        public GUIStyle Tab { get; private set; }
        public GUIStyle Title { get; private set; }
        public GUIStyle Label { get; private set; }
        public GUIStyle Small { get; private set; }
        public GUIStyle Reason { get; private set; }
        public GUIStyle Toggle { get; private set; }
        public GUIStyle Button { get; private set; }
        public GUIStyle BigButton { get; private set; }
        public GUIStyle Status { get; private set; }
        public GUIStyle TextField { get; private set; }

        public void EnsureInitialized()
        {
            if (Panel != null && panelTexture != null)
                return;

            panelTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            panelTexture.SetPixel(0, 0, new Color(0.08f, 0.09f, 0.11f, 0.88f));
            panelTexture.Apply();

            var skin = GUI.skin;
            Panel = new GUIStyle(skin.box) { normal = { background = panelTexture } };
            ToggleButton = new GUIStyle(skin.button) { fontSize = 15, fontStyle = FontStyle.Bold };
            Tab = new GUIStyle(skin.button) { fontSize = 15, fixedHeight = 38, padding = new RectOffset(2, 2, 4, 4), clipping = TextClipping.Overflow };
            Title = new GUIStyle(skin.label) { fontSize = 19, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
            Label = new GUIStyle(skin.label) { fontSize = 16, wordWrap = true, normal = { textColor = Color.white } };
            Small = new GUIStyle(skin.label) { fontSize = 14, wordWrap = true, normal = { textColor = Muted } };
            Reason = new GUIStyle(Small) { normal = { textColor = Warn } };
            Toggle = new GUIStyle(skin.toggle)
            {
                fontSize = 16,
                normal = { textColor = Color.white }, hover = { textColor = Color.white },
                onNormal = { textColor = Good }, onHover = { textColor = Good }, onActive = { textColor = Good },
            };
            Button = new GUIStyle(skin.button) { fontSize = 16, fixedHeight = 40 };
            BigButton = new GUIStyle(skin.button) { fontSize = 18, fontStyle = FontStyle.Bold, fixedHeight = 52 };
            Status = new GUIStyle(skin.label) { fontSize = 16, wordWrap = true, normal = { textColor = Good } };
            TextField = new GUIStyle(skin.textField) { fontSize = 16, fixedHeight = 36, alignment = TextAnchor.MiddleLeft };
        }

        public void Dispose()
        {
            if (panelTexture != null)
                UnityEngine.Object.Destroy(panelTexture);
            panelTexture = null;
            Panel = null;
        }
    }
}
