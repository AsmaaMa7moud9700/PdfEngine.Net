using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    internal enum TextAlign
    {
        Left,
        Right,
        Center,
        Justify
    }

    /// <summary>A stretch of text (or one inline picture) drawn with one font, size and colour.</summary>
    internal sealed class TextRunSpec
    {
        public string Text { get; set; } = string.Empty;
        public PdfEmbeddedFont Font { get; set; }

        /// <summary>Fonts tried, in order, for characters the main font has no glyph for.</summary>
        public IReadOnlyList<PdfEmbeddedFont> Fallbacks { get; set; } = Array.Empty<PdfEmbeddedFont>();

        public float Size { get; set; } = 12;
        public PdfColor Color { get; set; } = PdfColor.Black;
        public bool SyntheticBold { get; set; }
        public bool SyntheticItalic { get; set; }

        /// <summary>When set the run is an inline picture (its <see cref="Text"/> is ignored).</summary>
        public PdfImage Image { get; set; }
        public float ImageWidth { get; set; }
        public float ImageHeight { get; set; }

        /// <summary>Vertical offset of the picture's bottom from the baseline (negative = below).</summary>
        public float ImageOffsetY { get; set; }
    }

    internal sealed class TextLayoutOptions
    {
        public BaseDirection Direction { get; set; } = BaseDirection.LeftToRight;

        /// <summary>Used when <see cref="Direction"/> is Auto and the text has no strong character.</summary>
        public BaseDirection FallbackDirection { get; set; } = BaseDirection.LeftToRight;

        public TextAlign Align { get; set; } = TextAlign.Left;
        public float LineHeight { get; set; }
        public float BaselineOffset { get; set; }
    }

    /// <summary>Glyphs of one visual run on a line, ready for <see cref="PdfCanvas.DrawGlyphs"/>.</summary>
    internal sealed class PositionedRun
    {
        public PdfEmbeddedFont Font { get; set; }
        public float Size { get; set; }
        public PdfColor Color { get; set; }
        public bool SyntheticBold { get; set; }
        public bool SyntheticItalic { get; set; }
        public float X { get; set; }
        public List<int> Glyphs { get; } = new List<int>();
        public List<string> Unicode { get; } = new List<string>();
    }

    internal sealed class PositionedImage
    {
        public PdfImage Image { get; set; }
        public float X { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public float OffsetY { get; set; }
    }

    internal sealed class LaidOutLine
    {
        public List<PositionedRun> Runs { get; } = new List<PositionedRun>();
        public List<PositionedImage> Images { get; } = new List<PositionedImage>();

        /// <summary>Width of the drawn content (trailing spaces excluded).</summary>
        public float Width { get; set; }
    }

    internal sealed class TextLayoutResult
    {
        public List<LaidOutLine> Lines { get; } = new List<LaidOutLine>();
        public float LineHeight { get; set; }
        public float BaselineOffset { get; set; }
        public float Height => Lines.Count * LineHeight;
        public float Width { get; set; }
        public bool IsRightToLeft { get; set; }
    }

    /// <summary>
    /// Lays a paragraph out: shaping (Arabic), line breaking in LOGICAL order, then per-line visual reordering (UAX #9)
    /// and alignment. Breaking in logical order is what keeps the first words of an RTL paragraph on the first line.
    /// </summary>
    internal static class TextLayouter
    {
        private sealed class Item
        {
            public PdfEmbeddedFont Font;
            public int GlyphId;
            public float Advance;
            public int SourceStart;
            public int SourceLength;
            public string Unicode;
            public bool IsSpace;
            public bool IsMark;
            public bool Invisible;
            public bool BreakAfter;
            public bool ForcedBreak;
            public bool NoBreakBefore;
            public byte Level;
            public TextRunSpec Run;
            public bool IsImage;
        }

        public static TextLayoutResult Layout(IReadOnlyList<TextRunSpec> runs, float width, TextLayoutOptions options)
        {
            if (width < 1)
                width = 1;

            StringBuilder full = new StringBuilder();
            List<int> runStart = new List<int>();
            foreach (TextRunSpec run in runs)
            {
                runStart.Add(full.Length);
                full.Append(run.Image != null ? "\uFFFC" : run.Text);
            }

            string text = full.ToString();
            BaseDirection direction = options.Direction;
            if (direction == BaseDirection.Auto)
                direction = Bidi.FirstStrongLevel(text, 0, text.Length, options.FallbackDirection == BaseDirection.RightToLeft ? (byte)1 : (byte)0) == 1
                    ? BaseDirection.RightToLeft
                    : BaseDirection.LeftToRight;

            BidiResult bidi = Bidi.Analyze(text, direction);
            bool rtl = bidi.ParagraphLevel == 1;

            int RunIndexOf(int charIndex)
            {
                int lo = 0, hi = runStart.Count - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (runStart[mid] <= charIndex) lo = mid; else hi = mid - 1;
                }

                return lo;
            }

            List<ShapedCluster> clusters = ArabicShaper.Shape(text, (index, codePoint) => RunHasGlyph(runs[RunIndexOf(index)], codePoint));
            List<Item> items = BuildItems(text, clusters, runs, RunIndexOf, bidi);
            MarkBreaks(text, items);

            TextLayoutResult result = new TextLayoutResult
            {
                LineHeight = options.LineHeight,
                BaselineOffset = options.BaselineOffset,
                Width = width,
                IsRightToLeft = rtl
            };

            // ---- break into lines (logical order)
            int lineStart = 0;
            while (lineStart < items.Count)
            {
                int lineEnd = FindLineEnd(items, lineStart, width, out bool forced);
                result.Lines.Add(BuildLine(items, lineStart, lineEnd, bidi, width, options.Align, forced, lineEnd >= items.Count));
                lineStart = lineEnd;
            }

            return result;
        }

        private static bool RunHasGlyph(TextRunSpec run, int codePoint)
        {
            if (run.Font is null)
                return true;

            if (run.Font.Font.HasGlyph(codePoint))
                return true;

            foreach (PdfEmbeddedFont fallback in run.Fallbacks)
            {
                if (fallback.Font.HasGlyph(codePoint))
                    return true;
            }

            return false;
        }

        private static bool IsInvisible(int codePoint) =>
            (codePoint >= 0x200B && codePoint <= 0x200F) || (codePoint >= 0x202A && codePoint <= 0x202E)
            || (codePoint >= 0x2060 && codePoint <= 0x2069) || codePoint == 0xFEFF || codePoint == 0x00AD || codePoint == 0x061C;

        private static List<Item> BuildItems(string text, List<ShapedCluster> clusters, IReadOnlyList<TextRunSpec> runs,
            Func<int, int> runIndexOf, BidiResult bidi)
        {
            List<Item> items = new List<Item>(clusters.Count);
            foreach (ShapedCluster cluster in clusters)
            {
                TextRunSpec run = runs[runIndexOf(cluster.SourceStart)];
                byte level = bidi.Levels[cluster.SourceStart];
                int codePoint = cluster.CodePoint;
                string source = text.Substring(cluster.SourceStart, cluster.SourceLength);

                Item item = new Item
                {
                    SourceStart = cluster.SourceStart,
                    SourceLength = cluster.SourceLength,
                    Unicode = source,
                    Level = level,
                    Run = run
                };

                if (run.Image != null)
                {
                    item.IsImage = true;
                    item.Advance = run.ImageWidth;
                    items.Add(item);
                    continue;
                }

                char first = source[0];
                if (first == '\n')
                {
                    item.ForcedBreak = true;
                    item.Invisible = true;
                    items.Add(item);
                    continue;
                }

                item.IsSpace = first == ' ' || first == '\t' || first == '\u2003' || first == '\u2002' || first == '\u2009';
                item.IsMark = ArabicShaper.IsMark(codePoint) && codePoint != 0x200D;
                item.Invisible = IsInvisible(codePoint);

                if (item.Invisible || run.Font is null)
                {
                    item.Invisible = true;
                    items.Add(item);
                    continue;
                }

                if ((level & 1) == 1 && cluster.SourceLength == 1)
                    codePoint = Bidi.Mirror(codePoint);

                PdfEmbeddedFont font = ResolveFont(run, codePoint, out int glyph);
                if (item.IsSpace && glyph == 0)
                    glyph = font.Font.GlyphId(' ');

                item.Font = font;
                item.GlyphId = glyph;
                item.Advance = font.Font.Advance(glyph, run.Size);
                items.Add(item);
            }

            return items;
        }

        private static PdfEmbeddedFont ResolveFont(TextRunSpec run, int codePoint, out int glyph)
        {
            glyph = run.Font.Font.GlyphId(codePoint);
            if (glyph != 0)
                return run.Font;

            foreach (PdfEmbeddedFont fallback in run.Fallbacks)
            {
                glyph = fallback.Font.GlyphId(codePoint);
                if (glyph != 0)
                    return fallback;
            }

            glyph = 0;   // .notdef of the main font
            return run.Font;
        }

        /// <summary>Marks where a line may end: after a space, after a hyphen that is followed by a letter or digit.</summary>
        private static void MarkBreaks(string text, List<Item> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item.IsSpace && item.Unicode[0] != '\u00A0')
                {
                    item.BreakAfter = true;
                }
                else if (!item.IsImage && (item.Unicode[0] == '-' || item.Unicode[0] == '\u2010') && i + 1 < items.Count)
                {
                    char next = items[i + 1].Unicode[0];
                    if (char.IsLetterOrDigit(next))
                        item.BreakAfter = true;
                }

                if (item.IsMark && i > 0)
                    item.NoBreakBefore = true;
            }
        }

        /// <summary>Greedy line fill: the end index (exclusive) of the line that starts at <paramref name="start"/>.</summary>
        private static int FindLineEnd(List<Item> items, int start, float width, out bool forced)
        {
            forced = false;
            float used = 0;          // width of the glyphs placed so far, trailing spaces excluded
            float pendingSpaces = 0; // width of spaces after the last non-space item
            int lastBreak = -1;      // index AFTER which a break is allowed (line would end at lastBreak + 1)

            for (int i = start; i < items.Count; i++)
            {
                Item item = items[i];
                if (item.ForcedBreak)
                {
                    forced = true;
                    return i + 1;
                }

                if (item.IsSpace)
                {
                    pendingSpaces += item.Advance;
                    if (item.BreakAfter)
                        lastBreak = i;
                    continue;
                }

                float widthWithItem = used + pendingSpaces + item.Advance;
                if (widthWithItem > width + 0.01f && i > start && !item.NoBreakBefore)
                {
                    if (lastBreak >= start)
                        return lastBreak + 1;

                    // no opportunity inside the word: break before this glyph (overflow-wrap: break-word)
                    return i;
                }

                used = widthWithItem;
                pendingSpaces = 0;
                if (item.BreakAfter)
                    lastBreak = i;
            }

            return items.Count;
        }

        private static LaidOutLine BuildLine(List<Item> items, int start, int end, BidiResult bidi, float width, TextAlign align,
            bool forcedBreak, bool isLast)
        {
            // trailing spaces (and the forced-break character) hang outside the line
            int contentEnd = end;
            while (contentEnd > start && (items[contentEnd - 1].IsSpace || items[contentEnd - 1].ForcedBreak))
                contentEnd--;

            LaidOutLine line = new LaidOutLine();
            if (contentEnd <= start)
                return line;

            // visual order of the characters of this line, then of the clusters
            int firstChar = items[start].SourceStart;
            int lastChar = items[contentEnd - 1].SourceStart + items[contentEnd - 1].SourceLength;
            int[] visualChars = Bidi.ReorderLine(bidi, firstChar, lastChar);

            Dictionary<int, int> clusterOfChar = new Dictionary<int, int>();
            for (int i = start; i < contentEnd; i++)
            {
                for (int c = 0; c < items[i].SourceLength; c++)
                    clusterOfChar[items[i].SourceStart + c] = i;
            }

            List<Item> visual = new List<Item>(contentEnd - start);
            HashSet<int> emitted = new HashSet<int>();
            foreach (int c in visualChars)
            {
                if (clusterOfChar.TryGetValue(c, out int cluster) && emitted.Add(cluster))
                    visual.Add(items[cluster]);
            }

            float lineWidth = visual.Sum(v => v.Advance);
            line.Width = lineWidth;

            // alignment (physical left/right as in CSS)
            float x = 0;
            float extraPerSpace = 0;
            switch (align)
            {
                case TextAlign.Right: x = width - lineWidth; break;
                case TextAlign.Center: x = (width - lineWidth) / 2f; break;
                case TextAlign.Justify:
                    int spaces = visual.Count(v => v.IsSpace);
                    if (!isLast && !forcedBreak && spaces > 0 && lineWidth < width)
                        extraPerSpace = (width - lineWidth) / spaces;
                    break;
            }

            PositionedRun current = null;
            foreach (Item item in visual)
            {
                if (item.IsImage)
                {
                    line.Images.Add(new PositionedImage { Image = item.Run.Image, X = x, Width = item.Run.ImageWidth, Height = item.Run.ImageHeight, OffsetY = item.Run.ImageOffsetY });
                    x += item.Advance;
                    current = null;
                    continue;
                }

                if (item.Invisible || item.Font is null)
                {
                    current = null;
                    continue;
                }

                TextRunSpec run = item.Run;
                bool continues = current != null && current.Font == item.Font && current.Size == run.Size && current.Color.Equals(run.Color)
                                 && current.SyntheticBold == run.SyntheticBold && current.SyntheticItalic == run.SyntheticItalic;
                if (!continues)
                {
                    current = new PositionedRun
                    {
                        Font = item.Font,
                        Size = run.Size,
                        Color = run.Color,
                        SyntheticBold = run.SyntheticBold,
                        SyntheticItalic = run.SyntheticItalic,
                        X = x
                    };
                    line.Runs.Add(current);
                }

                current.Glyphs.Add(item.GlyphId);
                current.Unicode.Add(item.Unicode);
                x += item.Advance;

                if (item.IsSpace && extraPerSpace > 0)
                {
                    x += extraPerSpace;
                    current = null;   // the next run starts after the widened space
                }
            }

            return line;
        }

        /// <summary>Draws the laid-out paragraph with its top-left corner at (<paramref name="x"/>, <paramref name="topY"/>) in PDF coordinates.</summary>
        public static void Paint(PdfCanvas canvas, TextLayoutResult layout, float x, float topY)
        {
            for (int i = 0; i < layout.Lines.Count; i++)
            {
                LaidOutLine line = layout.Lines[i];
                float baseline = topY - i * layout.LineHeight - layout.BaselineOffset;

                foreach (PositionedRun run in line.Runs)
                {
                    canvas.DrawGlyphs(run.Font, run.Size, x + run.X, baseline, run.Glyphs, run.Color, run.SyntheticBold, run.SyntheticItalic, run.Unicode);
                }

                foreach (PositionedImage image in line.Images)
                    canvas.DrawImage(image.Image, x + image.X, baseline + image.OffsetY, image.Width, image.Height);
            }
        }
    }
}
