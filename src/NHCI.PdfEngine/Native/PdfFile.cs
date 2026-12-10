using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    /// <summary>
    /// The lowest PDF layer: a table of numbered objects written out with a cross-reference table. It knows nothing
    /// about pages or fonts; callers hand it already-formatted object text and raw (optionally Flate-compressed) streams.
    /// </summary>
    internal sealed class PdfFile
    {
        private static readonly Encoding Latin1 = Encoding.Latin1;
        private readonly List<byte[]> _objects = new List<byte[]>();

        /// <summary>Reserves an object number to be filled in later (needed for forward references such as /Parent).</summary>
        public int Reserve()
        {
            _objects.Add(null);
            return _objects.Count;
        }

        public int Add(string body)
        {
            int number = Reserve();
            Set(number, body);
            return number;
        }

        public void Set(int number, string body) => _objects[number - 1] = Latin1.GetBytes(body);

        /// <summary>Adds a stream object. <paramref name="dictionaryEntries"/> are the extra entries (no /Length, no /Filter).</summary>
        public int AddStream(string dictionaryEntries, byte[] data, bool deflate = true)
        {
            int number = Reserve();
            SetStream(number, dictionaryEntries, data, deflate);
            return number;
        }

        public void SetStream(int number, string dictionaryEntries, byte[] data, bool deflate = true)
        {
            byte[] payload = deflate ? Deflate(data) : data;
            string head = "<< " + dictionaryEntries + " /Length " + payload.Length.ToString(CultureInfo.InvariantCulture)
                          + (deflate ? " /Filter /FlateDecode" : string.Empty) + " >>\nstream\n";

            using MemoryStream stream = new MemoryStream(head.Length + payload.Length + 12);
            stream.Write(Latin1.GetBytes(head));
            stream.Write(payload);
            stream.Write(Latin1.GetBytes("\nendstream"));
            _objects[number - 1] = stream.ToArray();
        }

        /// <summary>Writes the file. <paramref name="id"/> is the 16-byte document id (both halves of /ID).</summary>
        public byte[] ToArray(int root, int info, byte[] id)
        {
            using MemoryStream output = new MemoryStream();
            output.Write(Latin1.GetBytes("%PDF-1.7\n%"));
            output.Write(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n' });

            long[] offsets = new long[_objects.Count];
            for (int i = 0; i < _objects.Count; i++)
            {
                if (_objects[i] is null)
                    throw new InvalidOperationException("PDF object " + (i + 1) + " was reserved but never written.");

                offsets[i] = output.Position;
                output.Write(Latin1.GetBytes((i + 1).ToString(CultureInfo.InvariantCulture) + " 0 obj\n"));
                output.Write(_objects[i]);
                output.Write(Latin1.GetBytes("\nendobj\n"));
            }

            long xref = output.Position;
            StringBuilder table = new StringBuilder();
            table.Append("xref\n0 ").Append(_objects.Count + 1).Append('\n');
            table.Append("0000000000 65535 f \n");
            foreach (long offset in offsets)
                table.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");

            string hexId = Convert.ToHexString(id);
            table.Append("trailer\n<< /Size ").Append(_objects.Count + 1)
                 .Append(" /Root ").Append(root).Append(" 0 R");
            if (info > 0)
                table.Append(" /Info ").Append(info).Append(" 0 R");
            table.Append(" /ID [<").Append(hexId).Append("> <").Append(hexId).Append(">] >>\nstartxref\n")
                 .Append(xref.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");

            output.Write(Latin1.GetBytes(table.ToString()));
            return output.ToArray();
        }

        // ------------------------------------------------------------------ formatting helpers

        /// <summary>A PDF number: invariant culture, at most 4 decimals, no exponent.</summary>
        public static string Num(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                value = 0;

            string text = Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }

        /// <summary>A PDF text string: a literal for ASCII, UTF-16BE (with BOM) hex for everything else.</summary>
        public static string TextString(string value)
        {
            bool ascii = true;
            foreach (char c in value)
            {
                if (c < 32 || c > 126)
                {
                    ascii = false;
                    break;
                }
            }

            if (ascii)
                return "(" + value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";

            byte[] bytes = Encoding.BigEndianUnicode.GetBytes(value);
            return "<FEFF" + Convert.ToHexString(bytes) + ">";
        }

        public static string Name(string value)
        {
            StringBuilder sb = new StringBuilder("/");
            foreach (char c in value)
            {
                if (c > ' ' && c < 127 && "#()<>[]{}/%".IndexOf(c) < 0)
                    sb.Append(c);
                else
                    sb.Append('#').Append(((int)c & 0xFF).ToString("X2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        internal static byte[] Deflate(byte[] data)
        {
            using MemoryStream output = new MemoryStream();
            using (ZLibStream zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(data, 0, data.Length);

            return output.ToArray();
        }
    }
}
