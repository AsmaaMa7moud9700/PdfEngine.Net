using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NHCI.PdfEngine.Native;

namespace NHCI.PdfEngine
{
    /// <summary>One paragraph of a text box or cell: its styled runs plus how it is aligned and spaced.</summary>
    internal sealed class ParagraphModel
    {
        public readonly List<TextRunSpec> Runs = new List<TextRunSpec>();
        public BaseDirection Direction = BaseDirection.LeftToRight;
        public BaseDirection FallbackDirection = BaseDirection.LeftToRight;
        public TextAlign Align = TextAlign.Left;
        public float MarginTop;
        public float MarginBottom;

        /// <summary>Line box height of the tallest run, and the distance from the top of the line to its baseline.</summary>
        public float LineHeight;
        public float BaselineOffset;

        // the last layout, reused when the same paragraph is measured and then drawn at the same width
        internal float CachedWidth = -1;
        internal TextLayoutResult CachedLayout;
    }

    internal sealed partial class PdfDocumentBuilder
    {
        private const int TabSize = 8;

        private static readonly HashSet<string> BlockTags = new HashSet<string>
        {
            "p", "div", "h1", "h2", "h3", "h4", "h5", "h6", "li", "ul", "ol", "table", "section", "header", "footer"
        };

        private readonly Dictionary<string, ResolvedFont> _resolvedFonts = new Dictionary<string, ResolvedFont>();
        private readonly Dictionary<string, IReadOnlyList<PdfEmbeddedFont>> _fallbacks = new Dictionary<string, IReadOnlyList<PdfEmbeddedFont>>();

        // ------------------------------------------------------------------ building paragraphs

        /// <summary>Collects the text blocks of a box or cell: every p (or block div) in order; loose inline content becomes its own paragraph.</summary>
        private List<ParagraphModel> CollectParagraphs(HtmlNode container)
        {
            List<ParagraphModel> result = new List<ParagraphModel>();
            List<HtmlNode> inlineGroup = new List<HtmlNode>();

            void FlushInline()
            {
                if (inlineGroup.Count == 0)
                    return;

                ParagraphModel loose = BuildParagraph(container, inlineGroup);
                if (loose != null)
                    result.Add(loose);
                inlineGroup.Clear();
            }

            foreach (HtmlNode child in container.Children)
            {
                if (child.IsText)
                {
                    inlineGroup.Add(child);
                    continue;
                }

                if (child.Tag != "#root" && IsAbsolute(child))
                {
                    // Absolutely positioned boxes are painted on their own (DrawAbsoluteChildren), not as part of this flow.
                    FlushInline();
                    continue;
                }

                if (child.Tag == "p" || child.Tag == "h1" || child.Tag == "h2" || child.Tag == "h3" || child.Tag == "h4" || child.Tag == "h5" || child.Tag == "h6" || child.Tag == "li")
                {
                    FlushInline();
                    ParagraphModel paragraph = BuildParagraph(child, child.Children);
                    if (paragraph != null)
                        result.Add(paragraph);
                }
                else if (BlockTags.Contains(child.Tag))
                {
                    FlushInline();
                    if (child.Tag != "table")
                        result.AddRange(CollectParagraphs(child));
                }
                else if (child.Tag == "img" || child.Tag == "svg")
                {
                    // Images are painted elsewhere.
                }
                else
                {
                    inlineGroup.Add(child);
                }
            }

            FlushInline();
            return result;
        }

        private ParagraphModel BuildParagraph(HtmlNode host, IEnumerable<HtmlNode> inlineNodes)
        {
            bool preserve = (host.Get("white-space") ?? "normal").StartsWith("pre", StringComparison.OrdinalIgnoreCase);
            ParagraphModel paragraph = new ParagraphModel();

            foreach (HtmlNode node in inlineNodes)
                AppendRuns(node, host, paragraph.Runs, preserve);

            if (paragraph.Runs.Count == 0)
                return null;

            if (!preserve)
            {
                TextRunSpec first = paragraph.Runs[0];
                if (first.Image == null)
                    first.Text = first.Text.TrimStart();
                TextRunSpec last = paragraph.Runs[paragraph.Runs.Count - 1];
                if (last.Image == null)
                    last.Text = last.Text.TrimEnd();
                paragraph.Runs.RemoveAll(r => r.Image == null && r.Text.Length == 0);
                if (paragraph.Runs.Count == 0)
                    return null;
            }

            string text = string.Concat(paragraph.Runs.Select(r => r.Image != null ? "￼" : r.Text));
            bool hostRtl = host.Get("direction") == "rtl";
            paragraph.FallbackDirection = hostRtl ? BaseDirection.RightToLeft : BaseDirection.LeftToRight;

            bool rtl;
            if (string.Equals(host.Attr("dir"), "auto", StringComparison.OrdinalIgnoreCase))
            {
                paragraph.Direction = BaseDirection.Auto;
                rtl = Bidi.FirstStrongLevel(text, 0, text.Length, hostRtl ? (byte)1 : (byte)0) == 1;
            }
            else
            {
                paragraph.Direction = hostRtl ? BaseDirection.RightToLeft : BaseDirection.LeftToRight;
                rtl = hostRtl;
            }

            paragraph.Align = ResolveAlignment(host.Get("text-align") ?? "start", rtl);
            paragraph.MarginTop = Css.Length(host.Get("margin-top"));
            paragraph.MarginBottom = Css.Length(host.Get("margin-bottom"));

            TextRunSpec tallest = paragraph.Runs.OrderByDescending(r => r.Size).First();
            TrueTypeFont font = tallest.Font.Font;
            float scale = tallest.Size / font.UnitsPerEm;
            float ascent = font.Ascender * scale;
            float descent = Math.Abs(font.Descender) * scale;
            float gap = Math.Max(0, (int)font.LineGap) * scale;
            if (ascent <= 0)
            {
                ascent = tallest.Size * 0.905f;
                descent = tallest.Size * 0.212f;
            }

            float lineHeight = ascent + descent + gap;
            string declared = host.Get("line-height");
            if (!string.IsNullOrWhiteSpace(declared) && !declared.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                if (float.TryParse(declared, NumberStyles.Float, CultureInfo.InvariantCulture, out float factor))
                    lineHeight = factor * tallest.Size;
                else if (Css.TryLength(declared, out float explicitHeight))
                    lineHeight = explicitHeight;
            }

            paragraph.LineHeight = lineHeight;
            paragraph.BaselineOffset = (lineHeight - (ascent + descent)) / 2f + ascent;
            return paragraph;
        }

        private void AppendRuns(HtmlNode node, HtmlNode host, List<TextRunSpec> runs, bool preserve)
        {
            if (node.IsText)
            {
                string text = node.Text.Replace("\r\n", "\n").Replace('\r', '\n');
                if (!preserve)
                {
                    text = Regex.Replace(text, @"\s+", " ");
                    if (text == " " && runs.Count == 0)
                        return;
                }
                else if (text.Length == 0)
                {
                    return;
                }
                else
                {
                    text = ExpandTabs(text);
                }

                HtmlNode styleSource = node.Parent ?? host;
                runs.Add(MakeRun(text, styleSource));
                return;
            }

            if (node.Tag == "br")
            {
                runs.Add(MakeRun("\n", node));
                return;
            }

            // Running page counters, filled in at draw time (the footer is drawn once per page).
            if (node.HasClass("pageNumber"))
            {
                runs.Add(MakeRun(_document.Pages.Count.ToString(CultureInfo.InvariantCulture), node));
                return;
            }

            if (node.HasClass("totalPages"))
            {
                runs.Add(MakeRun(_totalPages > 0 ? _totalPages.ToString(CultureInfo.InvariantCulture) : string.Empty, node));
                return;
            }

            if (node.Tag == "img" || node.Tag == "span" || node.Tag == "i")
            {
                string source = node.Tag == "img" ? node.Attr("src") : ExtractDataUrl(node.Get("background-image"));
                PdfImage picture = LoadImage(source);
                float width = Css.Length(node.Get("width"));
                float height = Css.Length(node.Get("height"));
                if (picture != null && width > 0 && height > 0)
                {
                    TextRunSpec pictureRun = MakeRun(string.Empty, node);
                    pictureRun.Image = picture;
                    pictureRun.ImageWidth = width;
                    pictureRun.ImageHeight = height;
                    pictureRun.ImageOffsetY = Css.Length(node.Get("vertical-align"));
                    runs.Add(pictureRun);
                    return;
                }
            }

            if (node.Tag == "img" || node.Tag == "svg" || node.Tag == "template" || node.Tag == "style" || node.Tag == "script")
                return;

            foreach (HtmlNode child in node.Children)
                AppendRuns(child, host, runs, preserve);
        }

        /// <summary>white-space: pre / pre-wrap keep TABs; each advances to the next tab stop (tab-size 8, counted in characters).</summary>
        private static string ExpandTabs(string text)
        {
            if (text.IndexOf('\t') < 0)
                return text;

            StringBuilder sb = new StringBuilder(text.Length + 8);
            int column = 0;
            foreach (char c in text)
            {
                if (c == '\t')
                {
                    int spaces = TabSize - (column % TabSize);
                    sb.Append(' ', spaces);
                    column += spaces;
                }
                else
                {
                    sb.Append(c);
                    column = c == '\n' ? 0 : column + 1;
                }
            }

            return sb.ToString();
        }

        private static readonly Regex BackgroundUrl = new Regex("url\\(\\s*['\"]?(?<url>data:[^'\")]+)['\"]?\\s*\\)", RegexOptions.Compiled);

        private static string ExtractDataUrl(string cssValue)
        {
            if (string.IsNullOrEmpty(cssValue))
                return null;

            Match match = BackgroundUrl.Match(cssValue);
            return match.Success ? match.Groups["url"].Value : null;
        }

        private TextRunSpec MakeRun(string text, HtmlNode style)
        {
            string family = style.Get("font-family") ?? "Arial";
            int weight = ParseWeight(style.Get("font-weight"));
            string fontStyle = style.Get("font-style") ?? string.Empty;
            bool italic = fontStyle.StartsWith("italic", StringComparison.OrdinalIgnoreCase) || fontStyle.StartsWith("oblique", StringComparison.OrdinalIgnoreCase);
            float size = Css.Length(style.Get("font-size"), 12f);
            PdfColor color = Css.Color(style.Get("color")) ?? PdfColor.Black;

            ResolvedFont resolved = ResolveFont(family, weight, italic);
            return new TextRunSpec
            {
                Text = text,
                Font = _document.GetFont(resolved.Font),
                Fallbacks = FallbackFonts(weight, italic),
                Size = size,
                Color = color,
                SyntheticBold = resolved.SyntheticBold,
                SyntheticItalic = resolved.SyntheticItalic
            };
        }

        private ResolvedFont ResolveFont(string family, int weight, bool italic)
        {
            string key = family + "|" + weight + "|" + italic;
            if (!_resolvedFonts.TryGetValue(key, out ResolvedFont font))
            {
                font = _fonts.Resolve(family, weight, italic);
                _resolvedFonts[key] = font;
            }

            return font;
        }

        /// <summary>Fonts tried for characters the run's own font lacks: an Arabic-capable system font, when one is installed.</summary>
        private IReadOnlyList<PdfEmbeddedFont> FallbackFonts(int weight, bool italic)
        {
            string key = weight + "|" + italic;
            if (!_fallbacks.TryGetValue(key, out IReadOnlyList<PdfEmbeddedFont> list))
            {
                ResolvedFont arabic = _fonts.ResolveArabicFallback(weight, italic);
                list = arabic is null ? Array.Empty<PdfEmbeddedFont>() : new[] { _document.GetFont(arabic.Font) };
                _fallbacks[key] = list;
            }

            return list;
        }

        private static int ParseWeight(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return 400;

            switch (value.Trim().ToLowerInvariant())
            {
                case "bold":
                case "bolder": return 700;
                case "normal": return 400;
                case "lighter": return 300;
                default:
                    return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numeric) ? numeric : 400;
            }
        }

        private static TextAlign ResolveAlignment(string value, bool rtl)
        {
            switch (value.Trim().ToLowerInvariant())
            {
                case "left": return TextAlign.Left;
                case "right": return TextAlign.Right;
                case "center": return TextAlign.Center;
                case "justify": return TextAlign.Justify;
                case "end": return rtl ? TextAlign.Left : TextAlign.Right;
                default: return rtl ? TextAlign.Right : TextAlign.Left;
            }
        }

        // ------------------------------------------------------------------ measuring and drawing

        private TextLayoutResult LayoutParagraph(ParagraphModel paragraph, float width)
        {
            width = Math.Max(1f, width);
            if (paragraph.CachedLayout != null && Math.Abs(paragraph.CachedWidth - width) < 0.001f)
                return paragraph.CachedLayout;

            TextLayoutResult layout = TextLayouter.Layout(paragraph.Runs, width, new TextLayoutOptions
            {
                Direction = paragraph.Direction,
                FallbackDirection = paragraph.FallbackDirection,
                Align = paragraph.Align,
                LineHeight = paragraph.LineHeight,
                BaselineOffset = paragraph.BaselineOffset
            });

            paragraph.CachedWidth = width;
            paragraph.CachedLayout = layout;
            return layout;
        }

        private float MeasureParagraphs(List<ParagraphModel> paragraphs, float width)
        {
            float total = 0;
            foreach (ParagraphModel paragraph in paragraphs)
                total += paragraph.MarginTop + LayoutParagraph(paragraph, width).Height + paragraph.MarginBottom;

            return total;
        }

        private void DrawParagraphs(List<ParagraphModel> paragraphs, float x, float topY, float width)
        {
            float y = topY;
            foreach (ParagraphModel paragraph in paragraphs)
            {
                y += paragraph.MarginTop;
                TextLayoutResult layout = LayoutParagraph(paragraph, width);
                TextLayouter.Paint(_canvas, layout, x, PdfY(y));
                y += layout.Height + paragraph.MarginBottom;
            }
        }
    }
}
