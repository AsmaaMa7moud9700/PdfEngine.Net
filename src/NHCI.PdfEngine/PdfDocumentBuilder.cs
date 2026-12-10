using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NHCI.PdfEngine.Native;

namespace NHCI.PdfEngine
{
    /// <summary>
    /// Lays out one report template and writes it with our own PDF engine (Native). The templates are generated from the
    /// former RDLC designs, so the layout model is the one they use: a stack of "bands", each holding
    /// absolutely positioned boxes (text, lines, rectangles, images) and/or flowing tables that repeat
    /// their header row on every page. Coordinates in this class are "top-down" points measured from the
    /// top-left of the sheet; <see cref="PdfY"/> converts to PDF space.
    /// </summary>
    internal sealed partial class PdfDocumentBuilder
    {
        private const float Epsilon = 0.5f;

        private readonly string _html;
        private HtmlNode _root;
        private StyleSheet _sheet;
        private PageSetup _page;
        private FontCatalog _fonts;
        private PdfDocument _document;
        private PdfCanvas _canvas;

        private float _y;                 // top-down cursor on the current page
        private float _contentTop;
        private float _contentBottom;
        private float _headerHeight;
        private float _footerHeight;
        private List<HtmlNode> _headerBands = new List<HtmlNode>();
        private List<HtmlNode> _footerBands = new List<HtmlNode>();
        private readonly Dictionary<string, PdfImage> _images = new Dictionary<string, PdfImage>();

        private readonly PdfOutputOptions _output;

        public PdfDocumentBuilder(string html, PdfOutputOptions output = null)
        {
            _html = html ?? throw new ArgumentNullException(nameof(html));
            _output = output;
        }

        private int _totalPages;
        private int _pagesWritten;
        private bool _diagnose = true;
        private readonly List<string> _warnings = new List<string>();

        /// <summary>Renders the document; when it shows a running "page n of m" it is laid out twice so m is known.</summary>
        public byte[] Build()
        {
            byte[] first = BuildPass();
            ReportWarnings();
            if (_html.IndexOf("totalPages", StringComparison.Ordinal) < 0)
                return first;

            PdfDocumentBuilder second = new PdfDocumentBuilder(_html, _output) { _totalPages = _pagesWritten, _diagnose = false };
            return second.BuildPass();
        }

        private byte[] BuildPass()
        {
            _root = HtmlParser.Parse(_html);
            _sheet = new StyleSheet();
            _flowDocument = !_root.Descendants().Any(n => n.HasClass("band") || n.HasClass("rpt-header") || n.HasClass("rpt-footer") || n.HasClass("rpt-layout"));
            if (_flowDocument)
                _sheet.AddCss(FlowDocumentDefaults);

            foreach (HtmlNode style in _root.Descendants().Where(n => n.Tag == "style"))
                _sheet.AddCss(style.RawContent);

            _sheet.Apply(_root);
            _page = _sheet.Page;
            if (_flowDocument && _page.MarginLeft + _page.MarginRight + _page.MarginTop + _page.MarginBottom <= 0)
                _page.MarginTop = _page.MarginRight = _page.MarginBottom = _page.MarginLeft = 54f;

            if (_diagnose)
                Diagnose();
            _fonts = new FontCatalog(_sheet.FontFaces);

            _document = new PdfDocument();
            try
            {
                LayoutDocument();
            }
            finally
            {
                _pagesWritten = _document.Pages.Count;
            }

            return _document.Save(new PdfDocumentOptions
            {
                Title = DocumentTitle(),
                PdfA3B = _output?.PdfA3 ?? false,
                AttachedFile = _output?.AttachedFile,
                AttachedFileName = _output?.AttachedFileName,
                AttachedFileMimeType = _output?.AttachedFileMimeType,
                AttachedFileDescription = _output?.AttachedFileDescription
            });
        }

        private string DocumentTitle()
        {
            HtmlNode title = _root.Descendants().FirstOrDefault(n => n.Tag == "title");
            string text = title?.InnerText()?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }

        // ------------------------------------------------------------------ document flow

        private void LayoutDocument()
        {
            HtmlNode body = _root.Descendants().FirstOrDefault(n => n.Tag == "body") ?? _root;
            HtmlNode layout = body.Descendants().FirstOrDefault(n => n.HasClass("rpt-layout"));

            if (layout != null)
            {
                HtmlNode thead = layout.Elements().FirstOrDefault(n => n.Tag == "thead");
                HtmlNode tfoot = layout.Elements().FirstOrDefault(n => n.Tag == "tfoot");
                if (thead != null)
                    CollectBands(thead, _headerBands);
                if (tfoot != null)
                    CollectBands(tfoot, _footerBands);
            }

            _headerHeight = _headerBands.Sum(BandHeight);
            _footerHeight = _footerBands.Sum(BandHeight);

            if (_flowDocument)
            {
                BeginPage();
                LayoutFlowNode(body);
                return;
            }

            HtmlNode bodyRoot = body.Descendants().FirstOrDefault(n => n.HasClass("rpt-body")) ?? body;
            List<HtmlNode> bands = new List<HtmlNode>();
            CollectBands(bodyRoot, bands);

            BeginPage();
            foreach (HtmlNode band in bands)
                PlaceBand(band);
        }

        private static void CollectBands(HtmlNode node, List<HtmlNode> bands)
        {
            foreach (HtmlNode child in node.Elements())
            {
                if (child.HasClass("band") || child.HasClass("rpt-header") || child.HasClass("rpt-footer"))
                    bands.Add(child);
                else if (child.Tag != "table" || !child.HasClass("tx"))
                    CollectBands(child, bands);
            }
        }

        private float PdfY(float topDown) => _page.Height - topDown;

        private void BeginPage()
        {
            _canvas = _document.AddPage(_page.Width, _page.Height).Canvas;

            _contentTop = _page.MarginTop + _headerHeight;
            _contentBottom = _page.Height - _page.MarginBottom - _footerHeight;

            float x = _page.MarginLeft;
            float top = _page.MarginTop;
            foreach (HtmlNode band in _headerBands)
            {
                DrawBandContents(band, x, top);
                top += BandHeight(band);
            }

            float footerTop = _page.Height - _page.MarginBottom - _footerHeight;
            foreach (HtmlNode band in _footerBands)
            {
                DrawBandContents(band, x, footerTop);
                footerTop += BandHeight(band);
            }

            _y = _contentTop;
        }

        private void NewPage() => BeginPage();

        // ------------------------------------------------------------------ bands

        private static bool IsAbsolute(HtmlNode node) => node.Get("position") == "absolute";

        private float BandHeight(HtmlNode band)
        {
            float declared = Css.Length(band.Get("height"));
            if (declared <= 0)
                declared = Css.Length(band.Get("min-height"));

            if (declared > 0)
                return declared;

            float bottom = 0;
            foreach (HtmlNode child in band.Elements().Where(IsAbsolute))
                bottom = Math.Max(bottom, Css.Length(child.Get("top")) + Css.Length(child.Get("height")));

            return bottom;
        }

        /// <summary>The lowest edge of the band's absolutely positioned content (0 when it has none).</summary>
        private static float ContentExtent(HtmlNode band)
        {
            float bottom = 0;
            foreach (HtmlNode child in band.Elements().Where(IsAbsolute))
                bottom = Math.Max(bottom, Css.Length(child.Get("top")) + Css.Length(child.Get("height")));

            return bottom;
        }

        private void PlaceBand(HtmlNode band)
        {
            string breakBefore = band.Get("break-before");
            if ((band.HasClass("pb") || breakBefore == "page") && _y > _contentTop + Epsilon)
                NewPage();

            List<HtmlNode> flow = band.Elements().Where(e => !IsAbsolute(e)).ToList();
            float declared = BandHeight(band);

            if (!flow.Any())
            {
                // Only the part of the band that actually holds something has to fit; a browser lets the empty
                // tail of a fixed-height band run past the bottom margin without starting another page.
                float extent = Math.Min(declared, ContentExtent(band));
                if (_y + extent > _contentBottom + Epsilon && _y > _contentTop + Epsilon)
                    NewPage();

                DrawBandContents(band, _page.MarginLeft, _y);
                _y += declared;
                return;
            }

            float startY = _y;
            int pageBefore = _document.Pages.Count;

            // Absolutely positioned decoration of a flowing band sits at the band's start.
            DrawAbsoluteChildren(band, _page.MarginLeft, _y);

            foreach (HtmlNode child in flow)
            {
                if (child.Tag == "table")
                    LayoutTable(child, _page.MarginLeft);
                else
                    LayoutFlowBlock(child, _page.MarginLeft);
            }

            if (_document.Pages.Count == pageBefore)
                _y = Math.Max(_y, startY + declared);
        }

        private void DrawBandContents(HtmlNode band, float originX, float originY)
        {
            DrawAbsoluteChildren(band, originX, originY);
        }

        private void DrawAbsoluteChildren(HtmlNode band, float originX, float originY)
        {
            IEnumerable<HtmlNode> ordered = band.Elements()
                .Where(IsAbsolute)
                .Select((node, index) => new { node, index, z = ZIndex(node) })
                .OrderBy(a => a.z)
                .ThenBy(a => a.index)
                .Select(a => a.node);

            foreach (HtmlNode child in ordered)
                DrawBox(child, originX, originY);
        }

        private static int ZIndex(HtmlNode node) =>
            int.TryParse(node.Get("z-index"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int z) ? z : 0;

        /// <summary>A non-table, non-absolute child of a band: laid out as one block of text at the cursor.</summary>
        private void LayoutFlowBlock(HtmlNode block, float originX)
        {
            List<ParagraphModel> paragraphs = CollectParagraphs(block);
            float width = Css.Length(block.Get("width"), _page.Width - _page.MarginLeft - _page.MarginRight);
            foreach (ParagraphModel paragraph in paragraphs)
            {
                TextLayoutResult layout = LayoutParagraph(paragraph, width);
                float h = layout.Height;
                if (_y + h > _contentBottom + Epsilon && _y > _contentTop + Epsilon)
                    NewPage();

                TextLayouter.Paint(_canvas, layout, originX, PdfY(_y));
                _y += h;
            }
        }

        // ------------------------------------------------------------------ boxes

        private void DrawBox(HtmlNode box, float originX, float originY)
        {
            float x = originX + Css.Length(box.Get("left"));
            float y = originY + Css.Length(box.Get("top"));
            float w = Css.Length(box.Get("width"));
            float h = Css.Length(box.Get("height"));

            if (box.Tag == "svg")
            {
                DrawSvg(box, x, y, w, h);
                return;
            }

            float radius = Css.Length(box.Get("border-radius"));
            if (radius > 0)
            {
                PaintRounded(box, x, y, w, h, radius);
            }
            else
            {
                if (!PaintGradient(box, x, y, w, h))
                    PaintBackground(box, x, y, w, h);
                PaintBorders(box, x, y, w, h, collapsed: false);
            }

            // A box can hold further absolutely positioned boxes (a green rectangle carrying its captions):
            // they are positioned against this box, and are not part of its own text flow.
            DrawAbsoluteChildren(box, x, y);

            HtmlNode image = FindOwnImage(box);
            if (image != null)
            {
                DrawImage(image, x, y, w, h);
                return;
            }

            List<ParagraphModel> paragraphs = CollectParagraphs(box);
            if (paragraphs.Count == 0)
                return;

            float[] pad = Padding(box);
            float contentX = x + pad[3];
            float contentW = Math.Max(1f, w - pad[1] - pad[3]);
            float contentH = Math.Max(0f, h - pad[0] - pad[2]);

            float total = MeasureParagraphs(paragraphs, contentW);

            // flex-end / center can overflow upwards when the text is taller than the box, as in a browser.
            float offset = 0;
            string justify = box.Get("justify-content") ?? "flex-start";
            if (justify == "center")
                offset = (contentH - total) / 2f;
            else if (justify == "flex-end" || justify == "end")
                offset = contentH - total;

            DrawParagraphs(paragraphs, contentX, y + pad[0] + offset, contentW);
        }

        /// <summary>The first img of this box that does not belong to a nested absolutely positioned box.</summary>
        private static HtmlNode FindOwnImage(HtmlNode box)
        {
            foreach (HtmlNode child in box.Elements())
            {
                if (IsAbsolute(child))
                    continue;

                if (child.Tag == "img")
                    return child;

                HtmlNode nested = FindOwnImage(child);
                if (nested != null)
                    return nested;
            }

            return null;
        }

        private void PaintBackground(HtmlNode node, float x, float y, float w, float h)
        {
            PdfColor? color = Css.Color(node.Get("background-color"));
            if (color == null || w <= 0 || h <= 0)
                return;

            _canvas.Save();
            _canvas.FillColor(color.Value);
            _canvas.Rectangle(x, PdfY(y + h), w, h);
            _canvas.Fill();
            _canvas.Restore();
        }

        private static float[] Padding(HtmlNode node) => new[]
        {
            Css.Length(node.Get("padding-top")),
            Css.Length(node.Get("padding-right")),
            Css.Length(node.Get("padding-bottom")),
            Css.Length(node.Get("padding-left"))
        };

        private static Css.BorderSide BorderOf(HtmlNode node, string side) => Css.ParseBorder(node.Get("border-" + side));

        /// <summary>
        /// Draws the four borders. A normal box paints them inside its edge; in a collapsed table the line
        /// sits on the grid line shared with the neighbouring cell.
        /// </summary>
        private void PaintBorders(HtmlNode node, float x, float y, float w, float h, bool collapsed)
        {
            Css.BorderSide top = BorderOf(node, "top");
            Css.BorderSide right = BorderOf(node, "right");
            Css.BorderSide bottom = BorderOf(node, "bottom");
            Css.BorderSide left = BorderOf(node, "left");

            if (top.Visible)
            {
                float inset = collapsed ? 0 : top.Width / 2f;
                DrawLine(x, y + inset, x + w, y + inset, top);
            }

            if (bottom.Visible)
            {
                float inset = collapsed ? 0 : bottom.Width / 2f;
                DrawLine(x, y + h - inset, x + w, y + h - inset, bottom);
            }

            if (left.Visible)
            {
                float inset = collapsed ? 0 : left.Width / 2f;
                DrawLine(x + inset, y, x + inset, y + h, left);
            }

            if (right.Visible)
            {
                float inset = collapsed ? 0 : right.Width / 2f;
                DrawLine(x + w - inset, y, x + w - inset, y + h, right);
            }
        }

        private void DrawLine(float x1, float y1, float x2, float y2, Css.BorderSide border)
        {
            _canvas.Save();
            _canvas.StrokeColor(border.Color.Value);
            _canvas.LineWidth(border.Width);

            if (border.LineStyle == "dotted")
            {
                _canvas.LineCap(1);   // round dots
                _canvas.Dash(0.01, border.Width * 2.0);
            }
            else if (border.LineStyle == "dashed")
            {
                _canvas.Dash(border.Width * 3.0, border.Width * 2.0);
            }

            _canvas.MoveTo(x1, PdfY(y1));
            _canvas.LineTo(x2, PdfY(y2));
            _canvas.Stroke();
            _canvas.Restore();
        }

        // ------------------------------------------------------------------ images

        private void DrawImage(HtmlNode imageNode, float x, float y, float w, float h)
        {
            string src = imageNode.Attr("src");
            PdfImage image = LoadImage(src);
            if (image == null || w <= 0 || h <= 0)
                return;

            float iw = image.Width;
            float ih = image.Height;
            if (iw <= 0 || ih <= 0)
                return;

            string fit = imageNode.Get("object-fit") ?? "fill";
            float drawW = w, drawH = h;

            if (fit == "contain" || fit == "scale-down")
            {
                float scale = Math.Min(w / iw, h / ih);
                if (fit == "scale-down")
                    scale = Math.Min(scale, 1f);
                drawW = iw * scale;
                drawH = ih * scale;
            }
            else if (fit == "cover")
            {
                float scale = Math.Max(w / iw, h / ih);
                drawW = iw * scale;
                drawH = ih * scale;
            }
            else if (fit == "none")
            {
                drawW = iw * 0.75f;
                drawH = ih * 0.75f;
            }

            float fx = 0.5f, fy = 0.5f;
            string position = imageNode.Get("object-position");
            if (!string.IsNullOrWhiteSpace(position))
                ParseObjectPosition(position, out fx, out fy);

            float px = x + (w - drawW) * fx;
            float py = y + (h - drawH) * fy;

            _canvas.DrawImage(image, px, PdfY(py + drawH), drawW, drawH);
        }

        private static void ParseObjectPosition(string value, out float fx, out float fy)
        {
            fx = 0.5f;
            fy = 0.5f;
            List<string> tokens = Css.SplitTopLevel(value.ToLowerInvariant(), ' ');
            bool xSet = false;

            foreach (string token in tokens)
            {
                switch (token)
                {
                    case "left": fx = 0f; xSet = true; break;
                    case "right": fx = 1f; xSet = true; break;
                    case "top": fy = 0f; break;
                    case "bottom": fy = 1f; break;
                    case "center": break;
                    default:
                        if (token.EndsWith("%", StringComparison.Ordinal) && float.TryParse(token.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
                        {
                            if (!xSet) { fx = pct / 100f; xSet = true; }
                            else fy = pct / 100f;
                        }

                        break;
                }
            }
        }

        private PdfImage LoadImage(string src)
        {
            if (string.IsNullOrWhiteSpace(src) || !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return null;

            if (_images.TryGetValue(src, out PdfImage cached))
                return cached;

            PdfImage image = null;
            int comma = src.IndexOf(',');
            if (comma > 0 && src.Substring(0, comma).IndexOf(";base64", StringComparison.OrdinalIgnoreCase) >= 0
                && src.IndexOf("svg", 0, comma, StringComparison.OrdinalIgnoreCase) < 0)
            {
                try
                {
                    image = ImageDecoder.Decode(Convert.FromBase64String(src.Substring(comma + 1)));
                }
                catch (Exception)
                {
                    // An undecodable picture is left out rather than failing the whole report.
                }
            }

            _images[src] = image;
            return image;
        }
    }
}
