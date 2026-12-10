using System;
using System.IO;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    /// <summary>
    /// A small ICC v2 display profile for sRGB, generated in code so the PDF/A OutputIntent never depends on a profile file
    /// being installed on the server. The colorants are the D50-adapted sRGB primaries and the tone curve is the sRGB
    /// transfer function sampled at 1024 points (the layout of the profile Microsoft and HP published as "sRGB IEC61966-2.1").
    /// </summary>
    internal static class SrgbIccProfile
    {
        private const int CurvePoints = 1024;

        public static byte[] Build()
        {
            byte[] description = DescriptionTag("sRGB IEC61966-2.1");
            byte[] whitePoint = XyzTag(0.9642, 1.0, 0.8249);
            byte[] copyright = TextTag("No copyright, use freely");
            byte[] red = XyzTag(0.4360747, 0.2225045, 0.0139322);
            byte[] green = XyzTag(0.3850649, 0.7168786, 0.0971045);
            byte[] blue = XyzTag(0.1430804, 0.0606169, 0.7141733);
            byte[] curve = CurveTag();

            // (signature, data) in file order; the three TRC tags share one block
            (string Signature, byte[] Data)[] tags =
            {
                ("desc", description), ("wtpt", whitePoint), ("cprt", copyright),
                ("rXYZ", red), ("gXYZ", green), ("bXYZ", blue),
                ("rTRC", curve), ("gTRC", curve), ("bTRC", curve)
            };

            int tableLength = 4 + tags.Length * 12;
            int offset = 128 + tableLength;
            int[] offsets = new int[tags.Length];
            int[] lengths = new int[tags.Length];
            using MemoryStream data = new MemoryStream();
            for (int i = 0; i < tags.Length; i++)
            {
                // identical blocks are written once
                int shared = -1;
                for (int j = 0; j < i; j++)
                {
                    if (ReferenceEquals(tags[j].Data, tags[i].Data))
                    {
                        shared = j;
                        break;
                    }
                }

                if (shared >= 0)
                {
                    offsets[i] = offsets[shared];
                    lengths[i] = lengths[shared];
                    continue;
                }

                offsets[i] = offset + (int)data.Length;
                lengths[i] = tags[i].Data.Length;
                data.Write(tags[i].Data);
                while (data.Length % 4 != 0)
                    data.WriteByte(0);
            }

            int total = offset + (int)data.Length;
            byte[] profile = new byte[total];

            // header
            WriteU32(profile, 0, (uint)total);
            WriteU32(profile, 8, 0x02100000);                 // version 2.1.0
            WriteAscii(profile, 12, "mntr");                  // display device profile
            WriteAscii(profile, 16, "RGB ");
            WriteAscii(profile, 20, "XYZ ");
            WriteU16(profile, 24, 2026); WriteU16(profile, 26, 1); WriteU16(profile, 28, 1);   // 2026-01-01 00:00:00
            WriteAscii(profile, 36, "acsp");
            WriteAscii(profile, 40, "MSFT");
            WriteU32(profile, 68, 0x0000F6D6);                // illuminant D50
            WriteU32(profile, 72, 0x00010000);
            WriteU32(profile, 76, 0x0000D32D);

            // tag table
            WriteU32(profile, 128, (uint)tags.Length);
            for (int i = 0; i < tags.Length; i++)
            {
                int entry = 132 + i * 12;
                WriteAscii(profile, entry, tags[i].Signature);
                WriteU32(profile, entry + 4, (uint)offsets[i]);
                WriteU32(profile, entry + 8, (uint)lengths[i]);
            }

            data.ToArray().CopyTo(profile, offset);
            return profile;
        }

        private static byte[] DescriptionTag(string text)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(text);
            // textDescriptionType: ascii count + ascii, empty unicode and scriptcode blocks (the last is 67 bytes)
            byte[] tag = new byte[12 + ascii.Length + 1 + 4 + 4 + 2 + 1 + 67];
            WriteAscii(tag, 0, "desc");
            WriteU32(tag, 8, (uint)(ascii.Length + 1));
            ascii.CopyTo(tag, 12);
            return tag;
        }

        private static byte[] TextTag(string text)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(text);
            byte[] tag = new byte[8 + ascii.Length + 1];
            WriteAscii(tag, 0, "text");
            ascii.CopyTo(tag, 8);
            return tag;
        }

        private static byte[] XyzTag(double x, double y, double z)
        {
            byte[] tag = new byte[20];
            WriteAscii(tag, 0, "XYZ ");
            WriteU32(tag, 8, S15Fixed16(x));
            WriteU32(tag, 12, S15Fixed16(y));
            WriteU32(tag, 16, S15Fixed16(z));
            return tag;
        }

        private static byte[] CurveTag()
        {
            byte[] tag = new byte[12 + CurvePoints * 2];
            WriteAscii(tag, 0, "curv");
            WriteU32(tag, 8, CurvePoints);
            for (int i = 0; i < CurvePoints; i++)
            {
                double x = i / (double)(CurvePoints - 1);
                double linear = x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
                WriteU16(tag, 12 + i * 2, (int)Math.Round(linear * 65535));
            }

            return tag;
        }

        private static uint S15Fixed16(double value) => (uint)(int)Math.Round(value * 65536.0);

        private static void WriteAscii(byte[] buffer, int offset, string text) => Encoding.ASCII.GetBytes(text, 0, text.Length, buffer, offset);

        private static void WriteU16(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value >> 8);
            buffer[offset + 1] = (byte)value;
        }

        private static void WriteU32(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }
    }
}
