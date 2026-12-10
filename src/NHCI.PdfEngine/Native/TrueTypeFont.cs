using System;
using System.Collections.Generic;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    /// <summary>
    /// A TrueType (glyf outline) font read straight from its bytes: metrics, the Unicode cmap and the glyph data the
    /// PDF writer needs to embed a subset. OpenType/CFF fonts are rejected (none of the report fonts uses them).
    /// Instances are immutable after <see cref="Load"/> and safe to share between threads.
    /// </summary>
    internal sealed class TrueTypeFont
    {
        private readonly byte[] _data;
        private readonly Dictionary<string, (int Offset, int Length)> _tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        private readonly Dictionary<int, ushort> _cmap = new Dictionary<int, ushort>();
        private readonly int _hmtxOffset;
        private readonly int _locaOffset;
        private readonly int _glyfOffset;
        private readonly int _glyfLength;
        private readonly bool _longLoca;

        private TrueTypeFont(byte[] data)
        {
            _data = data;

            int directory = 0;
            string sfnt = Tag(0);
            if (sfnt == "ttcf")
                directory = (int)U32(12);   // first face of a collection

            string version = Tag(directory);
            if (version == "OTTO")
                throw new NotSupportedException("OpenType fonts with CFF outlines are not supported.");

            int tableCount = U16(directory + 4);
            for (int i = 0; i < tableCount; i++)
            {
                int record = directory + 12 + i * 16;
                _tables[Tag(record)] = ((int)U32(record + 8), (int)U32(record + 12));
            }

            int head = Required("head");
            UnitsPerEm = U16(head + 18);
            _longLoca = S16(head + 50) != 0;
            XMin = S16(head + 36);
            YMin = S16(head + 38);
            XMax = S16(head + 40);
            YMax = S16(head + 42);
            MacStyle = U16(head + 44);

            int hhea = Required("hhea");
            Ascender = S16(hhea + 4);
            Descender = S16(hhea + 6);
            LineGap = S16(hhea + 8);
            NumHMetrics = U16(hhea + 34);

            NumGlyphs = U16(Required("maxp") + 4);
            _hmtxOffset = Required("hmtx");
            _locaOffset = Required("loca");
            (_glyfOffset, _glyfLength) = _tables.TryGetValue("glyf", out var glyf)
                ? glyf
                : throw new NotSupportedException("The font has no glyf table.");

            if (_tables.TryGetValue("OS/2", out var os2))
            {
                WeightClass = U16(os2.Offset + 4);
                FsType = U16(os2.Offset + 8);
                int selection = U16(os2.Offset + 62);
                UseTypoMetrics = (selection & 0x80) != 0;
                TypoAscender = S16(os2.Offset + 68);
                TypoDescender = S16(os2.Offset + 70);
                WinAscent = U16(os2.Offset + 74);
                WinDescent = U16(os2.Offset + 76);
                if (U16(os2.Offset) >= 2 && os2.Length >= 90)
                    CapHeight = S16(os2.Offset + 88);
            }

            if (_tables.TryGetValue("post", out var post))
                ItalicAngle = S32(post.Offset + 4) / 65536.0;

            PostScriptName = ReadPostScriptName();
            ReadCmap();
        }

        public static TrueTypeFont Load(byte[] data)
        {
            if (data is null || data.Length < 12)
                throw new ArgumentException("Not a TrueType font.", nameof(data));

            return new TrueTypeFont(data);
        }

        public int UnitsPerEm { get; }
        public int NumGlyphs { get; }
        public int NumHMetrics { get; }
        public short Ascender { get; }
        public short Descender { get; }
        public short LineGap { get; }
        public short XMin { get; }
        public short YMin { get; }
        public short XMax { get; }
        public short YMax { get; }
        public int MacStyle { get; }
        public int WeightClass { get; } = 400;
        public int FsType { get; }
        public bool UseTypoMetrics { get; }
        public short TypoAscender { get; }
        public short TypoDescender { get; }
        public int WinAscent { get; }
        public int WinDescent { get; }
        public short CapHeight { get; }
        public double ItalicAngle { get; }
        public string PostScriptName { get; }

        /// <summary>Embedding is not allowed when the font's licence bits say "restricted" (OS/2 fsType bit 1).</summary>
        public bool EmbeddingAllowed => (FsType & 0x0002) == 0;

        public int GlyphId(int codePoint) => _cmap.TryGetValue(codePoint, out ushort gid) ? gid : 0;

        public bool HasGlyph(int codePoint) => _cmap.ContainsKey(codePoint);

        /// <summary>Horizontal advance of a glyph in font units.</summary>
        public int AdvanceUnits(int glyphId)
        {
            if (glyphId < 0 || glyphId >= NumGlyphs)
                glyphId = 0;

            int index = glyphId < NumHMetrics ? glyphId : NumHMetrics - 1;
            return U16(_hmtxOffset + index * 4);
        }

        public float Advance(int glyphId, float fontSize) => AdvanceUnits(glyphId) * fontSize / UnitsPerEm;

        /// <summary>The glyph's outline bytes (empty for blank glyphs such as the space).</summary>
        internal ReadOnlySpan<byte> GlyphData(int glyphId)
        {
            if (glyphId < 0 || glyphId >= NumGlyphs)
                return ReadOnlySpan<byte>.Empty;

            long start = LocaEntry(glyphId);
            long end = LocaEntry(glyphId + 1);
            if (end <= start || start < 0 || end > _glyfLength)
                return ReadOnlySpan<byte>.Empty;

            return new ReadOnlySpan<byte>(_data, _glyfOffset + (int)start, (int)(end - start));
        }

        internal bool TryGetTable(string tag, out ReadOnlySpan<byte> table)
        {
            if (_tables.TryGetValue(tag, out var entry) && entry.Offset >= 0 && entry.Offset + entry.Length <= _data.Length)
            {
                table = new ReadOnlySpan<byte>(_data, entry.Offset, entry.Length);
                return true;
            }

            table = ReadOnlySpan<byte>.Empty;
            return false;
        }

        internal bool LongLoca => _longLoca;
        internal int FileLength => _data.Length;

        // ------------------------------------------------------------------ parsing

        private long LocaEntry(int index) => _longLoca ? U32(_locaOffset + index * 4) : U16(_locaOffset + index * 2) * 2L;

        private int Required(string tag) =>
            _tables.TryGetValue(tag, out var entry) ? entry.Offset : throw new NotSupportedException("The font has no '" + tag + "' table.");

        private string ReadPostScriptName()
        {
            if (_tables.TryGetValue("name", out var name))
            {
                int count = U16(name.Offset + 2);
                int storage = name.Offset + U16(name.Offset + 4);
                for (int i = 0; i < count; i++)
                {
                    int record = name.Offset + 6 + i * 12;
                    int platform = U16(record), nameId = U16(record + 6), length = U16(record + 8), offset = U16(record + 10);
                    if (nameId != 6 || storage + offset + length > _data.Length)
                        continue;

                    string value = platform == 3 || platform == 0
                        ? Encoding.BigEndianUnicode.GetString(_data, storage + offset, length)
                        : Encoding.ASCII.GetString(_data, storage + offset, length);

                    StringBuilder clean = new StringBuilder();
                    foreach (char c in value)
                    {
                        if (c > ' ' && c < 127 && "[](){}<>/%".IndexOf(c) < 0)
                            clean.Append(c);
                    }

                    if (clean.Length > 0)
                        return clean.ToString();
                }
            }

            return "EmbeddedFont";
        }

        private void ReadCmap()
        {
            if (!_tables.TryGetValue("cmap", out var cmap))
                return;

            int subtables = U16(cmap.Offset + 2);
            // Unicode (3,10) and (3,1)/(0,x) tables; later ones only fill code points an earlier one lacked.
            var ordered = new List<(int Priority, int Offset)>();
            for (int i = 0; i < subtables; i++)
            {
                int record = cmap.Offset + 4 + i * 8;
                int platform = U16(record), encoding = U16(record + 2);
                int offset = cmap.Offset + (int)U32(record + 4);
                int priority = platform == 3 && encoding == 10 ? 0 : platform == 3 && encoding == 1 ? 1 : platform == 0 ? 2 : -1;
                if (priority >= 0)
                    ordered.Add((priority, offset));
            }

            ordered.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            foreach (var table in ordered)
            {
                switch (U16(table.Offset))
                {
                    case 4: ReadFormat4(table.Offset); break;
                    case 12: ReadFormat12(table.Offset); break;
                }
            }
        }

        private void ReadFormat4(int offset)
        {
            int segCount = U16(offset + 6) / 2;
            int ends = offset + 14;
            int starts = ends + segCount * 2 + 2;
            int deltas = starts + segCount * 2;
            int rangeOffsets = deltas + segCount * 2;

            for (int s = 0; s < segCount; s++)
            {
                int end = U16(ends + s * 2);
                int start = U16(starts + s * 2);
                if (start > end || (start == 0xFFFF))
                    continue;

                int delta = U16(deltas + s * 2);
                int rangeOffset = U16(rangeOffsets + s * 2);
                for (int c = start; c <= end; c++)
                {
                    int gid;
                    if (rangeOffset == 0)
                    {
                        gid = (c + delta) & 0xFFFF;
                    }
                    else
                    {
                        int glyphAddress = rangeOffsets + s * 2 + rangeOffset + (c - start) * 2;
                        if (glyphAddress + 2 > _data.Length)
                            continue;

                        gid = U16(glyphAddress);
                        if (gid != 0)
                            gid = (gid + delta) & 0xFFFF;
                    }

                    if (gid != 0 && gid < NumGlyphs && !_cmap.ContainsKey(c))
                        _cmap[c] = (ushort)gid;
                }
            }
        }

        private void ReadFormat12(int offset)
        {
            long groups = U32(offset + 12);
            for (long g = 0; g < groups; g++)
            {
                int record = offset + 16 + (int)g * 12;
                long start = U32(record), end = U32(record + 4), firstGlyph = U32(record + 8);
                for (long c = start; c <= end && c <= 0x10FFFF; c++)
                {
                    long gid = firstGlyph + (c - start);
                    if (gid != 0 && gid < NumGlyphs && !_cmap.ContainsKey((int)c))
                        _cmap[(int)c] = (ushort)gid;
                }
            }
        }

        // ------------------------------------------------------------------ big-endian readers

        private string Tag(int offset) => Encoding.ASCII.GetString(_data, offset, 4);
        private int U16(int offset) => (_data[offset] << 8) | _data[offset + 1];
        private short S16(int offset) => (short)U16(offset);
        private long U32(int offset) => ((long)_data[offset] << 24) | ((long)_data[offset + 1] << 16) | ((long)_data[offset + 2] << 8) | _data[offset + 3];
        private int S32(int offset) => (int)U32(offset);
    }
}
