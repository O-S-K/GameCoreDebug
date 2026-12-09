#if GAMECORE_DEBUG || DEVELOPMENT_BUILD || UNITY_EDITOR
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.DebugTools
{
    /// <summary>
    /// Draws crisp multi-metric profiler sparklines with subtle gridlines, area fill,
    /// and red vertical spike markers (zero texture re-allocation per tick).
    /// </summary>
    internal static class DebugGraphRenderer
    {
        public static void Redraw(RawImage image, float[] values, bool[] spikes, Color lineColor)
        {
            if (image == null || !(image.texture is Texture2D tex) || values == null || values.Length == 0)
                return;

            int w = tex.width;
            int h = tex.height;
            var pixels = new Color32[w * h];
            Color32 bg = DebugUIFactory.InputBgColor;
            Color32 grid = new Color32(34, 42, 58, 255);
            Color32 fill = new Color(lineColor.r, lineColor.g, lineColor.b, 0.22f);
            Color32 line32 = lineColor;
            Color32 spike32 = new Color32(230, 58, 62, 170);

            int midY = h / 2;
            for (int y = 0; y < h; y++)
            {
                Color32 rowCol = (y == midY) ? grid : bg;
                int offset = y * w;
                for (int x = 0; x < w; x++) pixels[offset + x] = rowCol;
            }

            float min = values[0], max = values[0];
            for (int i = 1; i < values.Length; i++)
            {
                if (values[i] < min) min = values[i];
                if (values[i] > max) max = values[i];
            }
            float range = Mathf.Max(4f, max - min);

            int prevX = 0, prevY = 0;
            for (int i = 0; i < values.Length; i++)
            {
                int x = values.Length <= 1 ? 0 : Mathf.RoundToInt((w - 1f) * i / (values.Length - 1f));
                int y = Mathf.RoundToInt(Mathf.Lerp(2f, h - 3f, (values[i] - min) / range));

                // Red vertical spike marker
                if (spikes != null && i < spikes.Length && spikes[i])
                {
                    for (int sy = 0; sy < h; sy++)
                        pixels[sy * w + x] = Blend(pixels[sy * w + x], spike32);
                }

                // Subtle fill under point
                for (int fy = 1; fy < y; fy++)
                    pixels[fy * w + x] = Blend(pixels[fy * w + x], fill);

                if (i > 0) DrawLine(pixels, w, h, prevX, prevY, x, y, line32);
                prevX = x; prevY = y;
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, false);
        }

        private static void DrawLine(Color32[] pixels, int w, int h, int x0, int y0, int x1, int y1, Color32 col)
        {
            int steps = Mathf.Max(1, Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0)));
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                int x = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t));
                int y = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
                if (x >= 0 && x < w && y >= 0 && y < h)
                {
                    pixels[y * w + x] = col;
                    if (y + 1 < h) pixels[(y + 1) * w + x] = col;
                }
            }
        }

        private static Color32 Blend(Color32 dst, Color32 src)
        {
            float a = src.a / 255f;
            float inv = 1f - a;
            return new Color32(
                (byte)(src.r * a + dst.r * inv),
                (byte)(src.g * a + dst.g * inv),
                (byte)(src.b * a + dst.b * inv),
                255);
        }
    }
}
#endif
