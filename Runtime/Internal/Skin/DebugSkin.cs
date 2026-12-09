#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using UnityEngine;

namespace GameCore.DebugTools
{
    public enum DebugThemeMode : byte
    {
        ObsidianDark = 0,
        HighContrast = 1
    }

    public readonly struct DebugThemePalette
    {
        public readonly Color WindowBg;
        public readonly Color HeaderBg;
        public readonly Color CardBg;
        public readonly Color CardBorder;
        public readonly Color RowBg;
        public readonly Color RowAltBg;
        public readonly Color InputBg;
        public readonly Color TextPrimary;
        public readonly Color TextMuted;
        public readonly Color Accent;
        public readonly Color Success;
        public readonly Color Warning;
        public readonly Color Danger;

        public DebugThemePalette(
            Color windowBg, Color headerBg, Color cardBg, Color cardBorder,
            Color rowBg, Color rowAltBg, Color inputBg,
            Color textPrimary, Color textMuted,
            Color accent, Color success, Color warning, Color danger)
        {
            WindowBg = windowBg;
            HeaderBg = headerBg;
            CardBg = cardBg;
            CardBorder = cardBorder;
            RowBg = rowBg;
            RowAltBg = rowAltBg;
            InputBg = inputBg;
            TextPrimary = textPrimary;
            TextMuted = textMuted;
            Accent = accent;
            Success = success;
            Warning = warning;
            Danger = danger;
        }
    }

    /// <summary>
    /// Procedural SDF anti-aliased 9-slice rounded sprite & theme generator (ZERO external assets / Prefabs!).
    /// Produces commercial-grade rounded cards, 1px borders, pill badges, circular handles, and iOS toggle tracks.
    /// </summary>
    public sealed class DebugSkin : IDisposable
    {
        private static DebugSkin s_Active;
        public static DebugSkin Active => s_Active ?? (s_Active = new DebugSkin());

        public DebugThemeMode Mode { get; private set; } = DebugThemeMode.ObsidianDark;
        public DebugThemePalette Palette { get; private set; }

        public Sprite Rounded4 { get; private set; }
        public Sprite Border4 { get; private set; }
        public Sprite ThinPill { get; private set; }
        public Sprite Rounded6 { get; private set; }
        public Sprite Rounded10 { get; private set; }
        public Sprite Rounded14 { get; private set; }
        public Sprite CardBorder10 { get; private set; }
        public Sprite Pill { get; private set; }
        public Sprite Circle { get; private set; }

        private Texture2D _texR4;
        private Texture2D _texB4;
        private Texture2D _texThinPill;
        private Texture2D _texR6;
        private Texture2D _texR10;
        private Texture2D _texR14;
        private Texture2D _texBorder10;
        private Texture2D _texPill;
        private Texture2D _texCircle;
        private bool _disposed;

        // SRDebugger / Unity Editor Pro Utility Dark Palette (neutral charcoal, crisp contrast, restrained accent)
        public static readonly DebugThemePalette ObsidianDarkPalette = new(
            windowBg: new Color(0.102f, 0.106f, 0.118f, 0.99f),    // #1A1B1E opaque charcoal
            headerBg: new Color(0.137f, 0.145f, 0.161f, 1.00f),    // #232529 toolbar surface
            cardBg: new Color(0.125f, 0.133f, 0.149f, 1.00f),      // #202226 card surface
            cardBorder: new Color(0.227f, 0.243f, 0.278f, 1.00f),  // #3A3E47 crisp 1px hairline border
            rowBg: new Color(0.157f, 0.165f, 0.184f, 1.00f),       // #282A2F row / neutral surface
            rowAltBg: new Color(0.200f, 0.212f, 0.239f, 1.00f),    // #33363D button surface
            inputBg: new Color(0.075f, 0.078f, 0.090f, 1.00f),     // #131417 recessed input field
            textPrimary: new Color(0.918f, 0.925f, 0.941f, 1.00f), // #EAECEF crisp off-white
            textMuted: new Color(0.561f, 0.592f, 0.647f, 1.00f),   // #8F97A5 muted technical gray
            accent: new Color(0.227f, 0.478f, 0.996f, 1.00f),      // #3A7AFE Unity Pro Blue
            success: new Color(0.235f, 0.725f, 0.431f, 1.00f),     // #3CB96E semantic green
            warning: new Color(0.902f, 0.663f, 0.235f, 1.00f),     // #E6A93C semantic amber
            danger: new Color(0.875f, 0.302f, 0.302f, 1.00f));     // #DF4D4D semantic red

        public static readonly DebugThemePalette HighContrastPalette = new(
            windowBg: new Color(0.03f, 0.03f, 0.04f, 1.00f),
            headerBg: new Color(0.09f, 0.095f, 0.11f, 1.00f),
            cardBg: new Color(0.06f, 0.065f, 0.075f, 1.00f),
            cardBorder: new Color(0.48f, 0.52f, 0.60f, 1.00f),
            rowBg: new Color(0.09f, 0.095f, 0.11f, 1.00f),
            rowAltBg: new Color(0.16f, 0.17f, 0.20f, 1.00f),
            inputBg: new Color(0.01f, 0.01f, 0.015f, 1.00f),
            textPrimary: Color.white,
            textMuted: new Color(0.76f, 0.80f, 0.86f, 1.00f),
            accent: new Color(0.24f, 0.62f, 1.0f, 1.00f),
            success: new Color(0.22f, 0.88f, 0.48f, 1.00f),
            warning: new Color(1.0f, 0.80f, 0.18f, 1.00f),
            danger: new Color(1.0f, 0.30f, 0.30f, 1.00f));

        private DebugSkin()
        {
            Palette = ObsidianDarkPalette;
            BuildSprites();
        }

        public void SetTheme(DebugThemeMode mode)
        {
            Mode = mode;
            Palette = mode == DebugThemeMode.HighContrast ? HighContrastPalette : ObsidianDarkPalette;
        }

        private void BuildSprites()
        {
            // 2x Retina PPU (200) -> razor-sharp corners & 1px borders with zero 9-slice squashing on compact bars!
            _texR4 = GenerateRoundedRectTexture(32, 32, 8f, borderPx: 0f);
            Rounded4 = MakeSliced(_texR4, 9f, 9f, ppu: 200f);

            _texB4 = GenerateBorderOutlineTexture(32, 32, 8f, thickness: 2.0f);
            Border4 = MakeSliced(_texB4, 10f, 10f, ppu: 200f);

            // Dedicated thin pill for 4px-8px bars (GripPill & 6px Slider track): 1px vertical border never squashes!
            _texThinPill = GenerateRoundedRectTexture(32, 12, 5.5f, borderPx: 0f);
            ThinPill = MakeSliced(_texThinPill, 6f, 2f, ppu: 200f);

            _texR6 = GenerateRoundedRectTexture(32, 32, 8f, borderPx: 0f);
            Rounded6 = MakeSliced(_texR6, 9f, 9f, ppu: 200f);

            _texR10 = GenerateRoundedRectTexture(40, 40, 12f, borderPx: 0f);
            Rounded10 = MakeSliced(_texR10, 13f, 13f, ppu: 200f);

            _texR14 = GenerateRoundedRectTexture(48, 48, 16f, borderPx: 0f);
            Rounded14 = MakeSliced(_texR14, 17f, 17f, ppu: 200f);

            _texBorder10 = GenerateRoundedRectTexture(32, 32, 8f, borderPx: 2.0f);
            CardBorder10 = MakeSliced(_texBorder10, 9f, 9f, ppu: 200f);

            // Standard pill for 20px-28px controls (iOS Switch Toggle, pills): 5px vertical border never compresses!
            _texPill = GenerateRoundedRectTexture(64, 44, 21f, borderPx: 0f);
            Pill = MakeSliced(_texPill, 22f, 10f, ppu: 200f);

            _texCircle = GenerateRoundedRectTexture(64, 64, 31f, borderPx: 0f);
            Circle = Sprite.Create(_texCircle, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 200f);
        }

        private static Sprite MakeSliced(Texture2D tex, float borderX, float borderY, float ppu = 200f)
        {
            return Sprite.Create(
                tex,
                new Rect(0f, 0f, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                ppu,
                0u,
                SpriteMeshType.FullRect,
                new Vector4(borderX, borderY, borderX, borderY));
        }

        /// <summary>
        /// Generates a smooth SDF anti-aliased rounded rectangle texture (with optional crisp inner highlight border).
        /// </summary>
        private static Texture2D GenerateRoundedRectTexture(int w, int h, float radius, float borderPx)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            float r = Mathf.Min(radius, Mathf.Min(halfW, halfH) - 1f);
            float bx = halfW - r - 0.5f;
            float by = halfH - r - 0.5f;

            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float py = Mathf.Abs(y + 0.5f - halfH);
                for (int x = 0; x < w; x++)
                {
                    float px = Mathf.Abs(x + 0.5f - halfW);
                    float dx = Mathf.Max(px - bx, 0f);
                    float dy = Mathf.Max(py - by, 0f);
                    float dist = Mathf.Sqrt(dx * dx + dy * dy) - r;

                    float alpha = Mathf.Clamp01(0.5f - dist);
                    float brightness = 1f;
                    if (borderPx > 0f && dist > -borderPx - 0.5f)
                    {
                        float borderFactor = Mathf.Clamp01((dist + borderPx + 0.5f));
                        brightness = Mathf.Lerp(0.84f, 1.0f, borderFactor);
                    }

                    byte v = (byte)Mathf.RoundToInt(brightness * 255f);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * w + x] = new Color32(v, v, v, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        /// <summary>Generates a razor-sharp 1px hollow rounded outline sprite for SRDebugger-style card/input borders.</summary>
        private static Texture2D GenerateBorderOutlineTexture(int w, int h, float radius, float thickness)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            float halfW = w * 0.5f;
            float halfH = h * 0.5f;
            float r = Mathf.Min(radius, Mathf.Min(halfW, halfH) - 1f);
            float bx = halfW - r - 0.5f;
            float by = halfH - r - 0.5f;

            var pixels = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float py = Mathf.Abs(y + 0.5f - halfH);
                for (int x = 0; x < w; x++)
                {
                    float px = Mathf.Abs(x + 0.5f - halfW);
                    float dx = Mathf.Max(px - bx, 0f);
                    float dy = Mathf.Max(py - by, 0f);
                    float dist = Mathf.Sqrt(dx * dx + dy * dy) - r;

                    float outer = Mathf.Clamp01(0.5f - dist);
                    float inner = Mathf.Clamp01(0.5f - (dist + thickness));
                    float alpha = Mathf.Clamp01(outer - inner);
                    byte a = (byte)Mathf.RoundToInt(alpha * 255f);
                    pixels[y * w + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            return tex;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            DestroySafe(Rounded4); DestroySafe(_texR4);
            DestroySafe(Border4); DestroySafe(_texB4);
            DestroySafe(ThinPill); DestroySafe(_texThinPill);
            DestroySafe(Rounded6); DestroySafe(_texR6);
            DestroySafe(Rounded10); DestroySafe(_texR10);
            DestroySafe(Rounded14); DestroySafe(_texR14);
            DestroySafe(CardBorder10); DestroySafe(_texBorder10);
            DestroySafe(Pill); DestroySafe(_texPill);
            DestroySafe(Circle); DestroySafe(_texCircle);
            if (s_Active == this) s_Active = null;
        }

        private static void DestroySafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            if (s_Active != null)
            {
                s_Active.Dispose();
                s_Active = null;
            }
        }
    }
}
#endif
