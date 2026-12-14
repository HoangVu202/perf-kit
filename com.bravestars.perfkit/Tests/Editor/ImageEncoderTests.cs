using NUnit.Framework;

namespace Bravestars.Perf.Tests
{
    public class ImageEncoderTests
    {
        [TestCase(1080, 2400, 720, 324, 720)]
        [TestCase(2400, 1080, 720, 720, 324)]
        [TestCase(500, 300, 720, 500, 300)]
        [TestCase(1080, 2400, 0, 1080, 2400)]
        public void FitInsideKeepsAspectAndNeverUpscales(int w, int h, int max, int expectedW, int expectedH)
        {
            ImageEncoder.FitInside(w, h, max, out var fw, out var fh);
            Assert.AreEqual(expectedW, fw);
            Assert.AreEqual(expectedH, fh);
        }

        [Test]
        public void DownscaleAveragesBlocks()
        {
            // 4x2 image: left half black, right half white -> 2x1 = one black, one white pixel.
            var pixels = new byte[4 * 2 * 4];
            for (var y = 0; y < 2; y++)
            for (var x = 2; x < 4; x++)
                for (var c = 0; c < 4; c++)
                    pixels[(y * 4 + x) * 4 + c] = 255;

            var small = ImageEncoder.Downscale(pixels, 4, 2, 2, out var w, out var h);
            Assert.AreEqual(2, w);
            Assert.AreEqual(1, h);
            Assert.AreEqual(0, small[0]);
            Assert.AreEqual(255, small[4]);
        }

        [Test]
        public void EncodesJpg()
        {
            var pixels = new byte[64 * 32 * 4];
            for (var i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)(i * 7);
            var extension = ImageEncoder.Encode(pixels, 64, 32, 70, out var bytes);
            Assert.AreEqual(".jpg", extension);
            Assert.AreEqual(0xFF, bytes[0]);
            Assert.AreEqual(0xD8, bytes[1]);
        }
    }
}
