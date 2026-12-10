using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NHCI.PdfEngine.Tests.Native
{
    /// <summary>
    /// A minimal PDF reader for tests: it follows the cross-reference table exactly as a strict reader would, so a wrong
    /// offset, length or trailer fails here. It understands only what our writer produces (classic xref, no object streams).
    /// </summary>
    internal sealed class MiniPdf
    {
        private static readonly Encoding Latin1 = Encoding.Latin1;
        private readonly byte[] _bytes;
        private readonly Dictionary<int, (string Dictionary, int StreamStart, int StreamLength)> _objects = new Dictionary<int, (string, int, int)>();

        private MiniPdf(byte[] bytes)
        {
            _bytes = bytes;
        }

        public string Header { get; private set; }
        public string Trailer { get; private set; }
        public int Size { get; private set; }
        public IReadOnlyCollection<int> ObjectNumbers => _objects.Keys;

        public static MiniPdf Parse(byte[] bytes)
        {
            MiniPdf pdf = new MiniPdf(bytes);
            string text = Latin1.GetString(bytes);

            if (!text.StartsWith("%PDF-", StringComparison.Ordinal))
                throw new FormatException("Missing %PDF- header.");
            pdf.Header = text.Substring(0, text.IndexOf('\n'));

            if (!text.TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal))
                throw new FormatException("Missing %%EOF.");

            int startxref = text.LastIndexOf("startxref", StringComparison.Ordinal);
            if (startxref < 0)
                throw new FormatException("Missing startxref.");

            long xrefOffset = long.Parse(text.Substring(startxref + 9).Trim().Split('\n')[0], CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(text, (int)xrefOffset, "xref", 0, 4) != 0)
                throw new FormatException("startxref does not point at the xref table.");

            string[] lines = text.Substring((int)xrefOffset).Split('\n');
            string[] subsection = lines[1].Trim().Split(' ');
            int first = int.Parse(subsection[0], CultureInfo.InvariantCulture);
            int count = int.Parse(subsection[1], CultureInfo.InvariantCulture);
            if (first != 0)
                throw new FormatException("Expected a single xref subsection starting at 0.");

            for (int i = 0; i < count; i++)
            {
                string entry = lines[2 + i];
                if (entry.Length != 19 && entry.Length != 20)
                    throw new FormatException("xref entry " + i + " is not 20 bytes: '" + entry + "'");

                if (entry[17] != 'n')
                    continue;

                int offset = int.Parse(entry.Substring(0, 10), CultureInfo.InvariantCulture);
                pdf.ReadObject(text, i, offset);
            }

            int trailerAt = text.IndexOf("trailer", (int)xrefOffset, StringComparison.Ordinal);
            pdf.Trailer = text.Substring(trailerAt, startxref - trailerAt);
            pdf.Size = int.Parse(Regex.Match(pdf.Trailer, @"/Size (\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
            if (pdf.Size != count)
                throw new FormatException("/Size " + pdf.Size + " does not match the xref count " + count);

            return pdf;
        }

        private void ReadObject(string text, int number, int offset)
        {
            string header = number.ToString(CultureInfo.InvariantCulture) + " 0 obj\n";
            if (string.CompareOrdinal(text, offset, header, 0, header.Length) != 0)
                throw new FormatException("Object " + number + " is not at its xref offset " + offset);

            int bodyStart = offset + header.Length;
            int streamKeyword = text.IndexOf("stream\n", bodyStart, StringComparison.Ordinal);
            int endObj = text.IndexOf("\nendobj", bodyStart, StringComparison.Ordinal);

            Match length = Regex.Match(text.Substring(bodyStart, Math.Min(400, text.Length - bodyStart)), @"/Length (\d+)");
            if (streamKeyword >= 0 && streamKeyword < endObj && length.Success)
            {
                int len = int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture);
                int dataStart = streamKeyword + 7;
                if (string.CompareOrdinal(text, dataStart + len, "\nendstream", 0, 10) != 0)
                    throw new FormatException("Object " + number + ": /Length " + len + " does not end at endstream.");

                _objects[number] = (text.Substring(bodyStart, streamKeyword - bodyStart), dataStart, len);
                return;
            }

            _objects[number] = (text.Substring(bodyStart, endObj - bodyStart), -1, 0);
        }

        public string Dictionary(int number) => _objects[number].Dictionary;

        public bool IsStream(int number) => _objects[number].StreamStart >= 0;

        /// <summary>The stream's bytes, Flate-decoded when the dictionary says so.</summary>
        public byte[] Stream(int number)
        {
            var obj = _objects[number];
            byte[] raw = new byte[obj.StreamLength];
            Array.Copy(_bytes, obj.StreamStart, raw, 0, obj.StreamLength);
            if (!obj.Dictionary.Contains("/FlateDecode", StringComparison.Ordinal))
                return raw;

            using MemoryStream input = new MemoryStream(raw);
            using ZLibStream zlib = new ZLibStream(input, CompressionMode.Decompress);
            using MemoryStream output = new MemoryStream();
            zlib.CopyTo(output);
            return output.ToArray();
        }

        public string StreamText(int number) => Latin1.GetString(Stream(number));

        public IEnumerable<int> Find(string dictionaryContains) =>
            _objects.Where(o => o.Value.Dictionary.Contains(dictionaryContains, StringComparison.Ordinal)).Select(o => o.Key).OrderBy(k => k);

        /// <summary>The object number a "/Key n 0 R" entry of the given object points to.</summary>
        public int Reference(int number, string key)
        {
            Match m = Regex.Match(Dictionary(number), Regex.Escape(key) + @"\s*\[?\s*(\d+) 0 R");
            if (!m.Success)
                throw new KeyNotFoundException(key + " not found in object " + number);

            return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        public int RootObject => int.Parse(Regex.Match(Trailer, @"/Root (\d+) 0 R").Groups[1].Value, CultureInfo.InvariantCulture);
    }
}

namespace NHCI.PdfEngine.Tests.Native
{
    /// <summary>A run of glyphs as our writer emits it: the text (decoded through the font's ToUnicode map), its baseline origin and width.</summary>
    internal sealed class TextPiece
    {
        public string Text { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Size { get; init; }
        public float Width { get; init; }
    }

    /// <summary>Reads the text back out of a PDF written by our engine (BT / Tf / Tm / Tj sequences), for assertions.</summary>
    internal static class MiniPdfText
    {
        private static readonly System.Text.RegularExpressions.Regex TextOperation = new System.Text.RegularExpressions.Regex(
            @"BT\n/(?<font>\S+) (?<size>[0-9.]+) Tf\n1 0 (?<skew>[0-9.\-]+) 1 (?<x>[0-9.\-]+) (?<y>[0-9.\-]+) Tm\n<(?<hex>[0-9A-F]*)> Tj\nET");

        public static System.Collections.Generic.List<int> PageObjects(MiniPdf pdf)
        {
            int pagesRoot = pdf.Reference(pdf.RootObject, "/Pages");
            string kids = System.Text.RegularExpressions.Regex.Match(pdf.Dictionary(pagesRoot), @"/Kids \[(.*?)\]").Groups[1].Value;
            return System.Text.RegularExpressions.Regex.Matches(kids, @"(\d+) 0 R")
                .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        }

        public static int PageCount(byte[] bytes) => PageObjects(MiniPdf.Parse(bytes)).Count;

        public static (float Width, float Height) PageSize(MiniPdf pdf, int page)
        {
            var m = System.Text.RegularExpressions.Regex.Match(pdf.Dictionary(PageObjects(pdf)[page - 1]), @"/MediaBox \[0 0 ([0-9.]+) ([0-9.]+)\]");
            return (float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        }

        public static string Text(MiniPdf pdf, int page) => string.Join("\n", Pieces(pdf, page).Select(p => p.Text));

        public static System.Collections.Generic.List<TextPiece> Pieces(MiniPdf pdf, int page)
        {
            int pageObject = PageObjects(pdf)[page - 1];
            string content = pdf.StreamText(pdf.Reference(pageObject, "/Contents"));

            System.Collections.Generic.Dictionary<string, (System.Collections.Generic.Dictionary<int, string> Unicode, System.Collections.Generic.Dictionary<int, float> Widths)> fonts = new();
            foreach (System.Text.RegularExpressions.Match font in System.Text.RegularExpressions.Regex.Matches(pdf.Dictionary(pageObject), @"/(F\d+) (\d+) 0 R"))
            {
                int type0 = int.Parse(font.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                var unicode = new System.Collections.Generic.Dictionary<int, string>();
                foreach (System.Text.RegularExpressions.Match pair in System.Text.RegularExpressions.Regex.Matches(pdf.StreamText(pdf.Reference(type0, "/ToUnicode")), @"<([0-9A-F]{4})> <([0-9A-F]+)>"))
                    unicode[int.Parse(pair.Groups[1].Value, System.Globalization.NumberStyles.HexNumber)] = System.Text.Encoding.BigEndianUnicode.GetString(Convert.FromHexString(pair.Groups[2].Value));

                int cid = pdf.Reference(type0, "/DescendantFonts");
                var widths = new System.Collections.Generic.Dictionary<int, float>();
                foreach (System.Text.RegularExpressions.Match w in System.Text.RegularExpressions.Regex.Matches(pdf.Dictionary(cid), @"(\d+) \[([0-9.]+)\]"))
                    widths[int.Parse(w.Groups[1].Value)] = float.Parse(w.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);

                fonts[font.Groups[1].Value] = (unicode, widths);
            }

            var pieces = new System.Collections.Generic.List<TextPiece>();
            foreach (System.Text.RegularExpressions.Match op in TextOperation.Matches(content))
            {
                var font = fonts[op.Groups["font"].Value];
                float size = float.Parse(op.Groups["size"].Value, System.Globalization.CultureInfo.InvariantCulture);
                string hex = op.Groups["hex"].Value;
                var text = new System.Text.StringBuilder();
                float width = 0;
                for (int i = 0; i + 4 <= hex.Length; i += 4)
                {
                    int gid = int.Parse(hex.Substring(i, 4), System.Globalization.NumberStyles.HexNumber);
                    text.Append(font.Unicode.TryGetValue(gid, out string s) ? s : "?");
                    width += (font.Widths.TryGetValue(gid, out float w) ? w : 1000f) * size / 1000f;
                }

                pieces.Add(new TextPiece
                {
                    Text = text.ToString(),
                    X = float.Parse(op.Groups["x"].Value, System.Globalization.CultureInfo.InvariantCulture),
                    Y = float.Parse(op.Groups["y"].Value, System.Globalization.CultureInfo.InvariantCulture),
                    Size = size,
                    Width = width
                });
            }

            return pieces;
        }
    }
}
