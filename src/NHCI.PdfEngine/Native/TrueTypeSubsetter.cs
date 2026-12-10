using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    /// <summary>
    /// Builds an embeddable TrueType subset: glyph ids are kept (so the PDF can address glyphs by their original id)
    /// but the outline data of every glyph that is not used is dropped, which shrinks a 300 KB Arabic face to a few KB.
    /// Composite glyphs pull in the glyphs they are built from.
    /// </summary>
    internal static class TrueTypeSubsetter
    {
        // Tables a CID-keyed TrueType program needs (cmap/name/post are not used for Identity-H CID fonts), plus
        // the hinting programs the glyph instructions refer to.
        private static readonly string[] CopiedTables = { "cvt ", "fpgm", "head", "hhea", "hmtx", "maxp", "prep" };

        public static byte[] Subset(TrueTypeFont font, IEnumerable<int> usedGlyphs)
        {
            HashSet<int> keep = Closure(font, usedGlyphs);

            // glyf + long loca
            using MemoryStream glyf = new MemoryStream();
            uint[] loca = new uint[font.NumGlyphs + 1];
            for (int gid = 0; gid < font.NumGlyphs; gid++)
            {
                loca[gid] = (uint)glyf.Length;
                if (keep.Contains(gid))
                {
                    ReadOnlySpan<byte> data = font.GlyphData(gid);
                    glyf.Write(data);
                    while (glyf.Length % 4 != 0)
                        glyf.WriteByte(0);
                }
            }

            loca[font.NumGlyphs] = (uint)glyf.Length;
            byte[] locaBytes = new byte[loca.Length * 4];
            for (int i = 0; i < loca.Length; i++)
                WriteU32(locaBytes, i * 4, loca[i]);

            SortedDictionary<string, byte[]> tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["glyf"] = glyf.ToArray(),
                ["loca"] = locaBytes
            };

            foreach (string tag in CopiedTables)
            {
                if (font.TryGetTable(tag, out ReadOnlySpan<byte> table))
                    tables[tag] = table.ToArray();
            }

            if (!tables.TryGetValue("head", out byte[] head))
                throw new InvalidOperationException("The font has no head table.");

            WriteU32(head, 8, 0);          // checkSumAdjustment, patched below
            head[50] = 0;                  // indexToLocFormat = 1 (long offsets)
            head[51] = 1;

            return Assemble(tables);
        }

        /// <summary>The used glyphs plus .notdef (glyph 0) plus, recursively, every component of a composite glyph.</summary>
        internal static HashSet<int> Closure(TrueTypeFont font, IEnumerable<int> usedGlyphs)
        {
            HashSet<int> keep = new HashSet<int> { 0 };
            Stack<int> pending = new Stack<int>(usedGlyphs.Where(g => g >= 0 && g < font.NumGlyphs));
            while (pending.Count > 0)
            {
                int gid = pending.Pop();
                if (!keep.Add(gid) && gid != 0)
                    continue;

                foreach (int component in Components(font.GlyphData(gid)))
                {
                    if (component < font.NumGlyphs && !keep.Contains(component))
                        pending.Push(component);
                }
            }

            return keep;
        }

        private static IEnumerable<int> Components(ReadOnlySpan<byte> glyph)
        {
            List<int> result = new List<int>();
            if (glyph.Length < 10 || (short)((glyph[0] << 8) | glyph[1]) >= 0)
                return result;   // simple glyph

            int offset = 10;
            while (offset + 4 <= glyph.Length)
            {
                int flags = (glyph[offset] << 8) | glyph[offset + 1];
                result.Add((glyph[offset + 2] << 8) | glyph[offset + 3]);
                offset += 4;
                offset += (flags & 0x0001) != 0 ? 4 : 2;          // ARG_1_AND_2_ARE_WORDS
                if ((flags & 0x0008) != 0) offset += 2;           // WE_HAVE_A_SCALE
                else if ((flags & 0x0040) != 0) offset += 4;      // WE_HAVE_AN_X_AND_Y_SCALE
                else if ((flags & 0x0080) != 0) offset += 8;      // WE_HAVE_A_TWO_BY_TWO
                if ((flags & 0x0020) == 0)                        // MORE_COMPONENTS
                    break;
            }

            return result;
        }

        private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
        {
            int count = tables.Count;
            int directoryLength = 12 + count * 16;
            int searchRange = 16;
            int entrySelector = 0;
            while (searchRange * 2 <= count * 16)
            {
                searchRange *= 2;
                entrySelector++;
            }

            int rangeShift = count * 16 - searchRange;

            using MemoryStream output = new MemoryStream();
            byte[] header = new byte[directoryLength];
            WriteU32(header, 0, 0x00010000);
            WriteU16(header, 4, count);
            WriteU16(header, 6, searchRange);
            WriteU16(header, 8, entrySelector);
            WriteU16(header, 10, rangeShift);

            int offset = directoryLength;
            int record = 12;
            int headOffset = -1;
            foreach (KeyValuePair<string, byte[]> table in tables)
            {
                Encoding.ASCII.GetBytes(table.Key, 0, 4, header, record);
                WriteU32(header, record + 4, Checksum(table.Value));
                WriteU32(header, record + 8, (uint)offset);
                WriteU32(header, record + 12, (uint)table.Value.Length);
                if (table.Key == "head")
                    headOffset = offset;

                offset += (table.Value.Length + 3) & ~3;
                record += 16;
            }

            output.Write(header);
            foreach (byte[] table in tables.Values)
            {
                output.Write(table);
                for (int pad = table.Length; (pad & 3) != 0; pad++)
                    output.WriteByte(0);
            }

            byte[] file = output.ToArray();
            if (headOffset >= 0)
                WriteU32(file, headOffset + 8, 0xB1B0AFBA - Checksum(file));

            return file;
        }

        private static uint Checksum(byte[] data)
        {
            uint sum = 0;
            for (int i = 0; i < data.Length; i += 4)
            {
                uint word = 0;
                for (int b = 0; b < 4; b++)
                    word = (word << 8) | (i + b < data.Length ? data[i + b] : (byte)0);

                sum += word;
            }

            return sum;
        }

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
