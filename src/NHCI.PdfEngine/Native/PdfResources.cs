using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    internal readonly struct PdfColor
    {
        public PdfColor(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }

        public byte R { get; }
        public byte G { get; }
        public byte B { get; }

        public static PdfColor Black => new PdfColor(0, 0, 0);
        public static PdfColor White => new PdfColor(255, 255, 255);

        internal string Components =>
            PdfFile.Num(R / 255.0) + " " + PdfFile.Num(G / 255.0) + " " + PdfFile.Num(B / 255.0);
    }

    /// <summary>A decoded raster image ready to become an Image XObject (8 bits per component, DeviceGray or DeviceRGB).</summary>
    internal sealed class PdfImage
    {
        public int Width { get; init; }
        public int Height { get; init; }

        /// <summary>1 = DeviceGray, 3 = DeviceRGB.</summary>
        public int Components { get; init; } = 3;

        /// <summary>Raw samples, row by row, top to bottom (not used when <see cref="JpegData"/> is set).</summary>
        public byte[] Samples { get; init; }

        /// <summary>Optional 8-bit soft mask (one byte per pixel).</summary>
        public byte[] Alpha { get; init; }

        /// <summary>A baseline/progressive JPEG stored as-is (DCTDecode).</summary>
        public byte[] JpegData { get; init; }

        internal int ObjectNumber { get; set; }
        internal string Name { get; set; }
    }

    /// <summary>
    /// A TrueType font that will be embedded as a subset CIDFontType2 (Identity-H, glyph ids written directly). Glyph ids
    /// are recorded as they are drawn; <c>Use</c> remembers the Unicode text a glyph stands for so the
    /// ToUnicode map (copy/paste, search) is right even for shaped Arabic forms.
    /// </summary>
    internal sealed class PdfEmbeddedFont
    {
        private readonly Dictionary<int, string> _unicode = new Dictionary<int, string>();
        private readonly SortedSet<int> _used = new SortedSet<int>();

        public PdfEmbeddedFont(TrueTypeFont font)
        {
            Font = font ?? throw new ArgumentNullException(nameof(font));
        }

        public TrueTypeFont Font { get; }

        internal string Name { get; set; }
        internal int ObjectNumber { get; set; }
        internal IReadOnlyCollection<int> UsedGlyphs => _used;

        public void Use(int glyphId, string unicode = null)
        {
            _used.Add(glyphId);
            if (!string.IsNullOrEmpty(unicode) && !_unicode.ContainsKey(glyphId))
                _unicode[glyphId] = unicode;
        }

        /// <summary>Writes the font objects and returns the object number of the Type0 font dictionary.</summary>
        internal int Write(PdfFile file)
        {
            byte[] program = TrueTypeSubsetter.Subset(Font, _used);
            string tag = SubsetTag(program);
            string baseFont = tag + "+" + Font.PostScriptName;
            double scale = 1000.0 / Font.UnitsPerEm;

            int fontFile = file.AddStream("/Length1 " + program.Length.ToString(CultureInfo.InvariantCulture), program);

            string descriptor = "<< /Type /FontDescriptor /FontName " + PdfFile.Name(baseFont)
                + " /Flags " + (Font.ItalicAngle != 0 ? 4 + 64 : 4)
                + " /FontBBox [" + PdfFile.Num(Font.XMin * scale) + " " + PdfFile.Num(Font.YMin * scale) + " "
                + PdfFile.Num(Font.XMax * scale) + " " + PdfFile.Num(Font.YMax * scale) + "]"
                + " /ItalicAngle " + PdfFile.Num(Font.ItalicAngle)
                + " /Ascent " + PdfFile.Num(Font.Ascender * scale)
                + " /Descent " + PdfFile.Num(Font.Descender * scale)
                + " /CapHeight " + PdfFile.Num((Font.CapHeight > 0 ? Font.CapHeight : Font.Ascender * 0.7) * scale)
                + " /StemV 80 /FontFile2 " + fontFile + " 0 R >>";
            int descriptorObject = file.Add(descriptor);

            StringBuilder widths = new StringBuilder("[");
            foreach (int gid in _used)
                widths.Append(gid).Append(" [").Append(PdfFile.Num(Math.Round(Font.AdvanceUnits(gid) * scale))).Append("] ");
            widths.Append(']');

            int cidFont = file.Add("<< /Type /Font /Subtype /CIDFontType2 /BaseFont " + PdfFile.Name(baseFont)
                + " /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>"
                + " /FontDescriptor " + descriptorObject + " 0 R /DW 1000 /W " + widths + " /CIDToGIDMap /Identity >>");

            int toUnicode = file.AddStream(string.Empty, Encoding.ASCII.GetBytes(BuildToUnicode()));

            return file.Add("<< /Type /Font /Subtype /Type0 /BaseFont " + PdfFile.Name(baseFont)
                + " /Encoding /Identity-H /DescendantFonts [" + cidFont + " 0 R] /ToUnicode " + toUnicode + " 0 R >>");
        }

        private string SubsetTag(byte[] program)
        {
            byte[] hash = MD5.HashData(program);
            char[] tag = new char[6];
            for (int i = 0; i < 6; i++)
                tag[i] = (char)('A' + hash[i] % 26);

            return new string(tag);
        }

        private string BuildToUnicode()
        {
            StringBuilder cmap = new StringBuilder();
            cmap.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
            cmap.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
            cmap.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
            cmap.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

            List<KeyValuePair<int, string>> entries = _unicode.OrderBy(e => e.Key).ToList();
            for (int i = 0; i < entries.Count; i += 100)
            {
                List<KeyValuePair<int, string>> chunk = entries.Skip(i).Take(100).ToList();
                cmap.Append(chunk.Count).Append(" beginbfchar\n");
                foreach (KeyValuePair<int, string> entry in chunk)
                {
                    cmap.Append('<').Append(entry.Key.ToString("X4", CultureInfo.InvariantCulture)).Append("> <")
                        .Append(Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(entry.Value))).Append(">\n");
                }

                cmap.Append("endbfchar\n");
            }

            cmap.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
            return cmap.ToString();
        }
    }
}
