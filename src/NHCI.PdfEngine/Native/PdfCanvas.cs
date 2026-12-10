using System;
using System.Collections.Generic;
using System.Text;

namespace NHCI.PdfEngine.Native
{
    /// <summary>
    /// Records the drawing operators of one page in PDF coordinates (origin at the bottom-left, y up, points).
    /// Everything a page uses (fonts, images, shadings) is registered with the page so its resource dictionary can be written.
    /// </summary>
    internal sealed class PdfCanvas
    {
        // Bezier circle approximation constant.
        private const double Kappa = 0.5522847498;

        private readonly StringBuilder _content = new StringBuilder();
        private readonly PdfPage _page;

        internal PdfCanvas(PdfPage page)
        {
            _page = page;
        }

        internal string Content => _content.ToString();

        // ------------------------------------------------------------------ state

        public void Save() => Op("q");
        public void Restore() => Op("Q");

        public void Transform(double a, double b, double c, double d, double e, double f) =>
            Op(Num(a) + " " + Num(b) + " " + Num(c) + " " + Num(d) + " " + Num(e) + " " + Num(f) + " cm");

        public void FillColor(PdfColor color) => Op(color.Components + " rg");
        public void StrokeColor(PdfColor color) => Op(color.Components + " RG");
        public void LineWidth(double width) => Op(Num(width) + " w");
        public void LineCap(int cap) => Op(cap + " J");
        public void LineJoin(int join) => Op(join + " j");

        public void Dash(double on, double off, double phase = 0) =>
            Op("[" + Num(on) + " " + Num(off) + "] " + Num(phase) + " d");

        public void SolidLine() => Op("[] 0 d");

        // ------------------------------------------------------------------ paths

        public void MoveTo(double x, double y) => Op(Num(x) + " " + Num(y) + " m");
        public void LineTo(double x, double y) => Op(Num(x) + " " + Num(y) + " l");

        public void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3) =>
            Op(Num(x1) + " " + Num(y1) + " " + Num(x2) + " " + Num(y2) + " " + Num(x3) + " " + Num(y3) + " c");

        public void ClosePath() => Op("h");
        public void Rectangle(double x, double y, double w, double h) => Op(Num(x) + " " + Num(y) + " " + Num(w) + " " + Num(h) + " re");

        public void RoundedRectangle(double x, double y, double w, double h, double radius)
        {
            double r = Math.Max(0, Math.Min(radius, Math.Min(w, h) / 2));
            if (r <= 0)
            {
                Rectangle(x, y, w, h);
                return;
            }

            double k = r * Kappa;
            MoveTo(x + r, y);
            LineTo(x + w - r, y);
            CurveTo(x + w - r + k, y, x + w, y + r - k, x + w, y + r);
            LineTo(x + w, y + h - r);
            CurveTo(x + w, y + h - r + k, x + w - r + k, y + h, x + w - r, y + h);
            LineTo(x + r, y + h);
            CurveTo(x + r - k, y + h, x, y + h - r + k, x, y + h - r);
            LineTo(x, y + r);
            CurveTo(x, y + r - k, x + r - k, y, x + r, y);
            ClosePath();
        }

        public void Fill() => Op("f");
        public void Stroke() => Op("S");
        public void FillAndStroke() => Op("B");
        public void EndPath() => Op("n");
        public void Clip() => Op("W n");

        // ------------------------------------------------------------------ images and gradients

        /// <summary>Draws the image into the box (x, y) .. (x + w, y + h) (PDF coordinates, y up).</summary>
        public void DrawImage(PdfImage image, double x, double y, double w, double h)
        {
            string name = _page.UseImage(image);
            Save();
            Transform(w, 0, 0, h, x, y);
            Op(PdfFile.Name(name) + " Do");
            Restore();
        }

        /// <summary>Fills a rectangle with a two-colour axial gradient running from (x0, y0) to (x1, y1).</summary>
        public void FillAxialGradient(double x, double y, double w, double h,
            double x0, double y0, double x1, double y1, PdfColor from, PdfColor to)
        {
            string name = _page.AddShading(x0, y0, x1, y1, from, to);
            Save();
            Rectangle(x, y, w, h);
            Clip();
            Op(PdfFile.Name(name) + " sh");
            Restore();
        }

        // ------------------------------------------------------------------ text

        /// <summary>
        /// Draws a run of glyphs with their baseline origin at (x, y). Advances come from the font's own widths, so the
        /// glyph ids are written as one string. <paramref name="unicode"/> (optional, one entry per glyph) feeds the
        /// ToUnicode map.
        /// </summary>
        public void DrawGlyphs(PdfEmbeddedFont font, double size, double x, double y, IReadOnlyList<int> glyphs,
            PdfColor color, bool syntheticBold = false, bool syntheticItalic = false, IReadOnlyList<string> unicode = null)
        {
            if (glyphs.Count == 0)
                return;

            string name = _page.UseFont(font);
            StringBuilder hex = new StringBuilder(glyphs.Count * 4 + 2);
            hex.Append('<');
            for (int i = 0; i < glyphs.Count; i++)
            {
                font.Use(glyphs[i], unicode != null && i < unicode.Count ? unicode[i] : null);
                hex.Append(glyphs[i].ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
            }

            hex.Append('>');

            Save();
            FillColor(color);
            if (syntheticBold)
            {
                StrokeColor(color);
                LineWidth(size / 30.0);
                Op("2 Tr");
            }

            Op("BT");
            Op(PdfFile.Name(name) + " " + Num(size) + " Tf");
            Op("1 0 " + Num(syntheticItalic ? 0.2126 : 0) + " 1 " + Num(x) + " " + Num(y) + " Tm");
            Op(hex + " Tj");
            Op("ET");
            Restore();
        }

        private void Op(string text) => _content.Append(text).Append('\n');

        private static string Num(double value) => PdfFile.Num(value);
    }
}
