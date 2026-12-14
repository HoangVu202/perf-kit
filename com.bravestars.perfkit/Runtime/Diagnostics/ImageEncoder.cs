using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Bravestars.Perf
{
    /// <summary>
    /// Keeps screenshots small: the long side is limited (aspect ratio kept) and images are written as JPG.
    /// Everything here works on plain RGBA32 arrays and can run off the main thread.
    /// </summary>
    internal static class ImageEncoder
    {
        /// <summary>Size whose long side is at most <paramref name="maxSide"/>, same aspect ratio, never upscaled.</summary>
        public static void FitInside(int width, int height, int maxSide, out int fitWidth, out int fitHeight)
        {
            var longSide = Math.Max(width, height);
            if (maxSide <= 0 || longSide <= maxSide)
            {
                fitWidth = width;
                fitHeight = height;
                return;
            }
            var scale = (double)maxSide / longSide;
            fitWidth = Math.Max(1, (int)Math.Round(width * scale));
            fitHeight = Math.Max(1, (int)Math.Round(height * scale));
        }

        /// <summary>Box-filter downscale of RGBA32 pixels; returns the input when it already fits.</summary>
        public static byte[] Downscale(byte[] rgba, int width, int height, int maxSide, out int newWidth, out int newHeight)
        {
            FitInside(width, height, maxSide, out newWidth, out newHeight);
            if (newWidth == width && newHeight == height)
                return rgba;

            var result = new byte[newWidth * newHeight * 4];
            for (var y = 0; y < newHeight; y++)
            {
                var y0 = (int)((long)y * height / newHeight);
                var y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * height / newHeight));
                for (var x = 0; x < newWidth; x++)
                {
                    var x0 = (int)((long)x * width / newWidth);
                    var x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * width / newWidth));
                    int r = 0, g = 0, b = 0, a = 0;
                    for (var sy = y0; sy < y1; sy++)
                    {
                        var row = sy * width;
                        for (var sx = x0; sx < x1; sx++)
                        {
                            var i = (row + sx) * 4;
                            r += rgba[i];
                            g += rgba[i + 1];
                            b += rgba[i + 2];
                            a += rgba[i + 3];
                        }
                    }
                    var n = (y1 - y0) * (x1 - x0);
                    var o = (y * newWidth + x) * 4;
                    result[o] = (byte)(r / n);
                    result[o + 1] = (byte)(g / n);
                    result[o + 2] = (byte)(b / n);
                    result[o + 3] = (byte)(a / n);
                }
            }
            return result;
        }

        /// <summary>
        /// RGBA32 rows in Unity order (bottom row first) to JPG, falling back to PNG if the JPG encoder fails.
        /// Returns the file extension used (".jpg" or ".png").
        /// </summary>
        public static string Encode(byte[] rgba, int width, int height, int quality, out byte[] bytes)
        {
            try
            {
                bytes = ImageConversion.EncodeArrayToJPG(rgba, GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height, 0,
                    Mathf.Clamp(quality, 1, 100));
                if (bytes != null && bytes.Length > 0)
                    return ".jpg";
            }
            catch (Exception)
            {
                // fall through to the managed PNG encoder
            }
            bytes = PngWriter.Encode(rgba, width, height, bottomUp: true);
            return ".png";
        }
    }
}
