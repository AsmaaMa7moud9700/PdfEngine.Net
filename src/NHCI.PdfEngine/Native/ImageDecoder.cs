using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace NHCI.PdfEngine.Native
{
    /// <summary>
    /// Decodes the picture formats the templates embed. PNG is decoded to 8-bit RGB samples plus an optional alpha plane
    /// (so the PDF gets a soft mask); JPEG is passed through untouched and only its size / component count is read.
    /// </summary>
    internal static class ImageDecoder
    {
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        // Adam7: x start, y start, x step, y step per pass.
        private static readonly int[][] Adam7 =
        {
            new[] { 0, 0, 8, 8 }, new[] { 4, 0, 8, 8 }, new[] { 0, 4, 4, 8 }, new[] { 2, 0, 4, 4 },
            new[] { 0, 2, 2, 4 }, new[] { 1, 0, 2, 2 }, new[] { 0, 1, 1, 2 }
        };

        /// <summary>Returns null when the bytes are neither a PNG nor a (RGB / grey) JPEG.</summary>
        public static PdfImage Decode(byte[] data)
        {
            if (data is null || data.Length < 12)
                return null;

            if (StartsWith(data, PngSignature))
                return DecodePng(data);

            if (data[0] == 0xFF && data[1] == 0xD8)
                return DecodeJpeg(data);

            return null;
        }

        // ------------------------------------------------------------------ PNG

        private static PdfImage DecodePng(byte[] data)
        {
            int width = 0, height = 0, bitDepth = 0, colorType = 0, interlace = 0;
            byte[] palette = null, transparency = null;
            using MemoryStream idat = new MemoryStream();

            int offset = 8;
            while (offset + 8 <= data.Length)
            {
                int length = ReadInt(data, offset);
                string type = System.Text.Encoding.ASCII.GetString(data, offset + 4, 4);
                int body = offset + 8;
                if (length < 0 || body + length > data.Length)
                    return null;

                switch (type)
                {
                    case "IHDR":
                        width = ReadInt(data, body);
                        height = ReadInt(data, body + 4);
                        bitDepth = data[body + 8];
                        colorType = data[body + 9];
                        interlace = data[body + 12];
                        break;
                    case "PLTE":
                        palette = Slice(data, body, length);
                        break;
                    case "tRNS":
                        transparency = Slice(data, body, length);
                        break;
                    case "IDAT":
                        idat.Write(data, body, length);
                        break;
                }

                if (type == "IEND")
                    break;

                offset = body + length + 4;   // data + CRC
            }

            if (width <= 0 || height <= 0 || width > 20000 || height > 20000)
                return null;

            int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
            if (channels == 0 || (colorType == 3 && palette is null))
                return null;

            byte[] raw;
            idat.Position = 0;
            using (ZLibStream zlib = new ZLibStream(idat, CompressionMode.Decompress))
            using (MemoryStream inflated = new MemoryStream())
            {
                zlib.CopyTo(inflated);
                raw = inflated.ToArray();
            }

            bool hasAlpha = colorType == 4 || colorType == 6 || transparency != null;
            byte[] rgb = new byte[width * height * 3];
            byte[] alpha = hasAlpha ? new byte[width * height] : null;

            int[][] passes = interlace == 1 ? Adam7 : new[] { new[] { 0, 0, 1, 1 } };
            int position = 0;
            foreach (int[] pass in passes)
            {
                int passWidth = (width - pass[0] + pass[2] - 1) / pass[2];
                int passHeight = (height - pass[1] + pass[3] - 1) / pass[3];
                if (passWidth <= 0 || passHeight <= 0)
                    continue;

                int rowBytes = (passWidth * channels * bitDepth + 7) / 8;
                int bytesPerPixel = Math.Max(1, channels * bitDepth / 8);
                byte[] previous = new byte[rowBytes];
                byte[] current = new byte[rowBytes];

                for (int row = 0; row < passHeight; row++)
                {
                    if (position + 1 + rowBytes > raw.Length)
                        return null;

                    int filter = raw[position++];
                    Array.Copy(raw, position, current, 0, rowBytes);
                    position += rowBytes;
                    Unfilter(filter, current, previous, bytesPerPixel);

                    int y = pass[1] + row * pass[3];
                    for (int column = 0; column < passWidth; column++)
                    {
                        int x = pass[0] + column * pass[2];
                        WritePixel(current, column, bitDepth, colorType, palette, transparency, rgb, alpha, (y * width + x));
                    }

                    byte[] swap = previous;
                    previous = current;
                    current = swap;
                }
            }

            return new PdfImage { Width = width, Height = height, Components = 3, Samples = rgb, Alpha = alpha };
        }

        private static void Unfilter(int filter, byte[] row, byte[] previous, int bytesPerPixel)
        {
            for (int i = 0; i < row.Length; i++)
            {
                int left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
                int up = previous[i];
                int upLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                int add = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => 0
                };

                row[i] = (byte)(row[i] + add);
            }
        }

        private static int Paeth(int a, int b, int c)
        {
            int p = a + b - c;
            int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }

        private static void WritePixel(byte[] row, int column, int bitDepth, int colorType, byte[] palette, byte[] transparency,
            byte[] rgb, byte[] alpha, int pixelIndex)
        {
            int o = pixelIndex * 3;
            switch (colorType)
            {
                case 0: // grey
                {
                    int sample = Sample(row, column, bitDepth, 1, 0, out int raw);
                    rgb[o] = rgb[o + 1] = rgb[o + 2] = (byte)sample;
                    if (alpha != null)
                        alpha[pixelIndex] = (byte)(transparency != null && transparency.Length >= 2 && raw == ((transparency[0] << 8) | transparency[1]) ? 0 : 255);
                    break;
                }
                case 2: // RGB
                {
                    int r = Sample(row, column, bitDepth, 3, 0, out int rr);
                    int g = Sample(row, column, bitDepth, 3, 1, out int rg);
                    int b = Sample(row, column, bitDepth, 3, 2, out int rb);
                    rgb[o] = (byte)r; rgb[o + 1] = (byte)g; rgb[o + 2] = (byte)b;
                    if (alpha != null)
                    {
                        bool transparent = transparency != null && transparency.Length >= 6
                            && rr == ((transparency[0] << 8) | transparency[1]) && rg == ((transparency[2] << 8) | transparency[3])
                            && rb == ((transparency[4] << 8) | transparency[5]);
                        alpha[pixelIndex] = (byte)(transparent ? 0 : 255);
                    }
                    break;
                }
                case 3: // palette
                {
                    int index = SampleRaw(row, column, bitDepth, 1, 0);
                    int p = index * 3;
                    if (p + 2 < palette.Length)
                    {
                        rgb[o] = palette[p]; rgb[o + 1] = palette[p + 1]; rgb[o + 2] = palette[p + 2];
                    }

                    if (alpha != null)
                        alpha[pixelIndex] = transparency != null && index < transparency.Length ? transparency[index] : (byte)255;
                    break;
                }
                case 4: // grey + alpha
                {
                    int grey = Sample(row, column, bitDepth, 2, 0, out _);
                    rgb[o] = rgb[o + 1] = rgb[o + 2] = (byte)grey;
                    alpha[pixelIndex] = (byte)Sample(row, column, bitDepth, 2, 1, out _);
                    break;
                }
                case 6: // RGBA
                {
                    rgb[o] = (byte)Sample(row, column, bitDepth, 4, 0, out _);
                    rgb[o + 1] = (byte)Sample(row, column, bitDepth, 4, 1, out _);
                    rgb[o + 2] = (byte)Sample(row, column, bitDepth, 4, 2, out _);
                    alpha[pixelIndex] = (byte)Sample(row, column, bitDepth, 4, 3, out _);
                    break;
                }
            }
        }

        /// <summary>A sample scaled to 0..255; <paramref name="raw"/> is the value at the file's own bit depth.</summary>
        private static int Sample(byte[] row, int column, int bitDepth, int channels, int channel, out int raw)
        {
            raw = SampleRaw(row, column, bitDepth, channels, channel);
            return bitDepth == 8 ? raw : bitDepth == 16 ? raw >> 8 : raw * 255 / ((1 << bitDepth) - 1);
        }

        private static int SampleRaw(byte[] row, int column, int bitDepth, int channels, int channel)
        {
            int index = column * channels + channel;
            switch (bitDepth)
            {
                case 8: return row[index];
                case 16: return (row[index * 2] << 8) | row[index * 2 + 1];
                default:
                {
                    int bit = index * bitDepth;
                    int shift = 8 - bitDepth - (bit & 7);
                    return (row[bit >> 3] >> shift) & ((1 << bitDepth) - 1);
                }
            }
        }

        // ------------------------------------------------------------------ JPEG

        private static PdfImage DecodeJpeg(byte[] data)
        {
            int i = 2;
            while (i + 9 < data.Length)
            {
                if (data[i] != 0xFF)
                {
                    i++;
                    continue;
                }

                int marker = data[i + 1];
                if (marker == 0xFF || marker == 0x00 || (marker >= 0xD0 && marker <= 0xD9) || marker == 0x01)
                {
                    i += marker == 0xFF ? 1 : 2;
                    continue;
                }

                int length = (data[i + 2] << 8) | data[i + 3];
                bool startOfFrame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                if (startOfFrame)
                {
                    int height = (data[i + 5] << 8) | data[i + 6];
                    int width = (data[i + 7] << 8) | data[i + 8];
                    int components = data[i + 9];
                    if (components != 1 && components != 3)
                        return null;   // CMYK / unusual JPEGs are not embedded

                    return new PdfImage { Width = width, Height = height, Components = components, JpegData = data };
                }

                i += 2 + length;
            }

            return null;
        }

        // ------------------------------------------------------------------ helpers

        private static bool StartsWith(byte[] data, byte[] prefix)
        {
            for (int i = 0; i < prefix.Length; i++)
            {
                if (data[i] != prefix[i])
                    return false;
            }

            return true;
        }

        private static int ReadInt(byte[] data, int offset) =>
            (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

        private static byte[] Slice(byte[] data, int offset, int length)
        {
            byte[] result = new byte[length];
            Array.Copy(data, offset, result, 0, length);
            return result;
        }
    }
}
