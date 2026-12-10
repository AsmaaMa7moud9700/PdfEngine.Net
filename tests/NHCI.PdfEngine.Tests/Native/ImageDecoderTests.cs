using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using NHCI.PdfEngine.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests.Native
{
    public class ImageDecoderTests
    {
        // ------------------------------------------------------------------ a tiny PNG encoder (test only)

        private static byte[] Png(int width, int height, int bitDepth, int colorType, byte[][] rows, int filter = 0,
            byte[] palette = null, byte[] transparency = null, int interlace = 0, byte[] preFilteredData = null)
        {
            using MemoryStream png = new MemoryStream();
            png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

            byte[] ihdr = new byte[13];
            WriteInt(ihdr, 0, width);
            WriteInt(ihdr, 4, height);
            ihdr[8] = (byte)bitDepth;
            ihdr[9] = (byte)colorType;
            ihdr[12] = (byte)interlace;
            Chunk(png, "IHDR", ihdr);
            if (palette != null) Chunk(png, "PLTE", palette);
            if (transparency != null) Chunk(png, "tRNS", transparency);

            byte[] scanlines = preFilteredData;
            if (scanlines is null)
            {
                using MemoryStream raw = new MemoryStream();
                byte[] previous = new byte[rows[0].Length];
                int bytesPerPixel = Math.Max(1, (colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, _ => 4 }) * bitDepth / 8);
                foreach (byte[] row in rows)
                {
                    raw.WriteByte((byte)filter);
                    for (int i = 0; i < row.Length; i++)
                    {
                        int left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
                        int up = previous[i];
                        int upLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                        int predictor = filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, 4 => Paeth(left, up, upLeft), _ => 0 };
                        raw.WriteByte((byte)(row[i] - predictor));
                    }

                    previous = row;
                }

                scanlines = raw.ToArray();
            }

            using MemoryStream compressed = new MemoryStream();
            using (ZLibStream zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(scanlines);

            Chunk(png, "IDAT", compressed.ToArray());
            Chunk(png, "IEND", Array.Empty<byte>());
            return png.ToArray();
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        private static void Chunk(Stream stream, string type, byte[] data)
        {
            byte[] length = new byte[4];
            WriteInt(length, 0, data.Length);
            stream.Write(length);
            stream.Write(System.Text.Encoding.ASCII.GetBytes(type));
            stream.Write(data);
            stream.Write(new byte[4]);   // CRC is not checked by the decoder
        }

        private static void WriteInt(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static readonly byte[][] Rgb3x2 =
        {
            new byte[] { 255, 0, 0,   0, 255, 0,   0, 0, 255 },
            new byte[] { 10, 20, 30,  40, 50, 60,  250, 240, 230 }
        };

        // ------------------------------------------------------------------ tests

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void Png_rgb_decodes_with_every_scanline_filter(int filter)
        {
            PdfImage image = ImageDecoder.Decode(Png(3, 2, 8, 2, Rgb3x2, filter));

            image.Width.ShouldBe(3);
            image.Height.ShouldBe(2);
            image.Alpha.ShouldBeNull();
            image.Samples.ShouldBe(Rgb3x2.SelectMany(r => r).ToArray());
        }

        [Fact]
        public void Png_rgba_splits_colour_and_alpha()
        {
            byte[][] rows = { new byte[] { 1, 2, 3, 255,  4, 5, 6, 128 } };

            PdfImage image = ImageDecoder.Decode(Png(2, 1, 8, 6, rows, filter: 4));

            image.Samples.ShouldBe(new byte[] { 1, 2, 3, 4, 5, 6 });
            image.Alpha.ShouldBe(new byte[] { 255, 128 });
        }

        [Fact]
        public void Png_palette_with_transparency_table()
        {
            byte[] palette = { 255, 0, 0,  0, 255, 0,  0, 0, 255,  9, 9, 9 };
            // 4-bit indices 0,1,2,3 in one row: 0x01 0x23
            byte[][] rows = { new byte[] { 0x01, 0x23 } };

            PdfImage image = ImageDecoder.Decode(Png(4, 1, 4, 3, rows, palette: palette, transparency: new byte[] { 255, 0, 128 }));

            image.Samples.ShouldBe(new byte[] { 255, 0, 0,  0, 255, 0,  0, 0, 255,  9, 9, 9 });
            image.Alpha.ShouldBe(new byte[] { 255, 0, 128, 255 });
        }

        [Fact]
        public void Png_grey_16_bit_keeps_the_high_byte()
        {
            byte[][] rows = { new byte[] { 0x12, 0x34,  0xFF, 0x00 } };

            PdfImage image = ImageDecoder.Decode(Png(2, 1, 16, 0, rows));

            image.Samples.ShouldBe(new byte[] { 0x12, 0x12, 0x12,  0xFF, 0xFF, 0xFF });
        }

        [Fact]
        public void Png_one_bit_grey_expands_to_black_and_white()
        {
            byte[][] rows = { new byte[] { 0b10100000 } };

            PdfImage image = ImageDecoder.Decode(Png(4, 1, 1, 0, rows));

            image.Samples.Take(12).ShouldBe(new byte[] { 255, 255, 255,  0, 0, 0,  255, 255, 255,  0, 0, 0 });
        }

        [Fact]
        public void Png_adam7_interlaced_image_is_reassembled()
        {
            const int width = 9, height = 9;
            byte[] pixels = new byte[width * height * 3];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = (byte)(i * 7);

            int[][] passes =
            {
                new[] { 0, 0, 8, 8 }, new[] { 4, 0, 8, 8 }, new[] { 0, 4, 4, 8 }, new[] { 2, 0, 4, 4 },
                new[] { 0, 2, 2, 4 }, new[] { 1, 0, 2, 2 }, new[] { 0, 1, 1, 2 }
            };

            using MemoryStream scan = new MemoryStream();
            foreach (int[] pass in passes)
            {
                int passWidth = (width - pass[0] + pass[2] - 1) / pass[2];
                int passHeight = (height - pass[1] + pass[3] - 1) / pass[3];
                if (passWidth <= 0 || passHeight <= 0)
                    continue;

                for (int row = 0; row < passHeight; row++)
                {
                    scan.WriteByte(0);
                    for (int column = 0; column < passWidth; column++)
                    {
                        int x = pass[0] + column * pass[2], y = pass[1] + row * pass[3];
                        scan.Write(pixels, (y * width + x) * 3, 3);
                    }
                }
            }

            PdfImage image = ImageDecoder.Decode(Png(width, height, 8, 2, null, interlace: 1, preFilteredData: scan.ToArray()));

            image.Samples.ShouldBe(pixels);
        }

        [Fact]
        public void Jpeg_is_passed_through_with_its_size()
        {
            // SOI, APP0-less, SOF0 (8 bit, 12 x 7, 3 components), then padding bytes.
            byte[] jpeg =
            {
                0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x07, 0x00, 0x0C, 0x03,
                0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01, 0xFF, 0xD9
            };

            PdfImage image = ImageDecoder.Decode(jpeg);

            image.Width.ShouldBe(12);
            image.Height.ShouldBe(7);
            image.Components.ShouldBe(3);
            image.JpegData.ShouldBeSameAs(jpeg);
        }

        [Fact]
        public void Unknown_bytes_return_null()
        {
            ImageDecoder.Decode(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }).ShouldBeNull();
        }
    }
}
