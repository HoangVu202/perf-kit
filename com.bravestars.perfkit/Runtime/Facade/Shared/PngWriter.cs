// Shared between the Unity package and the perfkit CLI tests (linked as source). No UnityEngine usage allowed here.
#nullable disable
using System;
using System.IO;
using System.IO.Compression;

namespace Bravestars.Perf
{
    /// <summary>
    /// Minimal RGBA8 PNG encoder. Pure C# so the ANR watchdog thread can write screenshots while the main thread
    /// (and with it Texture2D.EncodeToPNG) is frozen.
    /// </summary>
    public static class PngWriter
    {
        static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        static readonly uint[] CrcTable = BuildCrcTable();

        /// <param name="rgba">width * height * 4 bytes.</param>
        /// <param name="bottomUp">True when the first row in <paramref name="rgba"/> is the bottom of the image (GPU readback order).</param>
        public static byte[] Encode(byte[] rgba, int width, int height, bool bottomUp)
        {
            if (rgba == null) throw new ArgumentNullException(nameof(rgba));
            if (width <= 0 || height <= 0 || rgba.Length < width * height * 4)
                throw new ArgumentException("Pixel buffer does not match the image size.");

            using (var output = new MemoryStream())
            {
                output.Write(Signature, 0, Signature.Length);

                var header = new byte[13];
                WriteUInt32BE(header, 0, (uint)width);
                WriteUInt32BE(header, 4, (uint)height);
                header[8] = 8; // bit depth
                header[9] = 6; // colour type RGBA
                WriteChunk(output, "IHDR", header, header.Length);

                var idat = Compress(rgba, width, height, bottomUp);
                WriteChunk(output, "IDAT", idat, idat.Length);
                WriteChunk(output, "IEND", Array.Empty<byte>(), 0);
                return output.ToArray();
            }
        }

        static byte[] Compress(byte[] rgba, int width, int height, bool bottomUp)
        {
            var stride = width * 4;
            uint a = 1, b = 0; // adler32 over the uncompressed scanlines

            using (var zlib = new MemoryStream())
            {
                zlib.WriteByte(0x78); // deflate, 32K window
                zlib.WriteByte(0x01); // fastest, checksum-valid header
                using (var deflate = new DeflateStream(zlib, CompressionLevel.Fastest, leaveOpen: true))
                {
                    var row = new byte[stride + 1]; // filter byte 0 (none) + pixels
                    for (var y = 0; y < height; y++)
                    {
                        var source = bottomUp ? height - 1 - y : y;
                        Buffer.BlockCopy(rgba, source * stride, row, 1, stride);
                        deflate.Write(row, 0, row.Length);
                        for (var i = 0; i < row.Length; i++)
                        {
                            a = (a + row[i]) % 65521;
                            b = (b + a) % 65521;
                        }
                    }
                }

                var adler = (b << 16) | a;
                zlib.WriteByte((byte)(adler >> 24));
                zlib.WriteByte((byte)(adler >> 16));
                zlib.WriteByte((byte)(adler >> 8));
                zlib.WriteByte((byte)adler);
                return zlib.ToArray();
            }
        }

        static void WriteChunk(Stream output, string type, byte[] data, int length)
        {
            var lengthBytes = new byte[4];
            WriteUInt32BE(lengthBytes, 0, (uint)length);
            output.Write(lengthBytes, 0, 4);

            var typeBytes = new[] { (byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3] };
            output.Write(typeBytes, 0, 4);
            output.Write(data, 0, length);

            var crc = UpdateCrc(0xFFFFFFFFu, typeBytes, 4);
            crc = UpdateCrc(crc, data, length) ^ 0xFFFFFFFFu;
            var crcBytes = new byte[4];
            WriteUInt32BE(crcBytes, 0, crc);
            output.Write(crcBytes, 0, 4);
        }

        static uint UpdateCrc(uint crc, byte[] data, int length)
        {
            for (var i = 0; i < length; i++)
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        static void WriteUInt32BE(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }
    }
}
