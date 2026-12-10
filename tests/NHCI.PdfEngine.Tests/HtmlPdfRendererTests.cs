using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using NHCI.PdfEngine;
using NHCI.PdfEngine;
using NHCI.PdfEngine.Tests.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests
{
    public class HtmlPdfRendererTests
    {
        private static readonly HtmlPdfRenderer Renderer = new HtmlPdfRenderer();

        private const string SimplePage =
            "<!DOCTYPE html><html><head><style>@page{size:8.5in 11in;margin:1in 1in 1in 1in;}*{box-sizing:border-box;}" +
            "body{font-family:Arial,sans-serif;font-size:10pt;}.abs{position:absolute;}" +
            ".tb{position:absolute;display:flex;flex-direction:column;}.tb p{margin:0;white-space:pre-wrap;}" +
            "table.tx{border-collapse:collapse;table-layout:fixed;}</style></head><body><div class=\"rpt\"><table class=\"rpt-layout\"><tbody><tr><td class=\"rpt-cell\"><div class=\"rpt-body\">" +
            "<div class=\"band\" style=\"height:1in\">" +
            "<div class=\"tb\" style=\"left:0.5in;top:0.2in;width:2in;height:0.3in;padding:2pt 2pt 2pt 2pt;\"><p dir=\"auto\" style=\"text-align:left;\"><span style=\"font-size:12pt;font-weight:bold;\">Hello Report</span></p></div>" +
            "<div class=\"abs\" style=\"left:0.5in;top:0.8in;width:4in;height:0;border-top:1pt solid Black;\"></div>" +
            "</div></div></td></tr></tbody></table></div></body></html>";

        private static string ExtractText(byte[] pdf, int page = 1) => MiniPdfText.Text(MiniPdf.Parse(pdf), page);

        private static int PageCount(byte[] pdf) => MiniPdfText.PageCount(pdf);

        [Fact]
        public async Task Render_ProducesAPdfWithTheTemplateText()
        {
            byte[] pdf = await Renderer.RenderAsync(SimplePage);

            Encoding.ASCII.GetString(pdf, 0, 5).ShouldBe("%PDF-");
            PageCount(pdf).ShouldBe(1);
            ExtractText(pdf).ShouldContain("Hello Report");
        }

        [Fact]
        public async Task Render_UsesThePageSizeFromTheAtPageRule()
        {
            byte[] pdf = await Renderer.RenderAsync(SimplePage);

            (float width, float height) = MiniPdfText.PageSize(MiniPdf.Parse(pdf), 1);

            width.ShouldBe(612f, 0.5f);
            height.ShouldBe(792f, 0.5f);
        }

        [Fact]
        public async Task Render_PlacesTextAtTheAbsolutePosition()
        {
            byte[] pdf = await Renderer.RenderAsync(SimplePage);

            TextPiece piece = MiniPdfText.Pieces(MiniPdf.Parse(pdf), 1).First(p => p.Text.Contains("Hello"));

            // page margin 72 + left 0.5in (36) + padding 2pt
            piece.X.ShouldBe(72f + 36f + 2f, 1.5f);
            // top-down: margin 72 + top 0.2in (14.4) + padding 2 + a baseline about one ascent (~11pt) down
            float fromTop = 792f - piece.Y;
            fromTop.ShouldBeInRange(72f + 14.4f + 2f + 8f, 72f + 14.4f + 2f + 14f);
        }

        [Fact]
        public async Task Render_BreaksATableOverPagesAndRepeatsItsHeaderRow()
        {
            StringBuilder rows = new StringBuilder();
            for (int i = 0; i < 120; i++)
                rows.Append("<tr style=\"height:0.25in\"><td style=\"border-top:1pt solid LightGrey;padding:2pt 2pt 2pt 2pt;\"><div class=\"ct\"><p>Row " + i + "</p></div></td></tr>");

            string html = "<html><head><style>@page{size:8.5in 11in;margin:1in 1in 1in 1in;}.ct p{margin:0}table.tx{border-collapse:collapse;table-layout:fixed;}</style></head><body><div class=\"rpt-body\"><div class=\"band\" style=\"min-height:0.5in\">" +
                          "<table class=\"tx\" style=\"width:4in;\"><colgroup><col style=\"width:4in\"></colgroup><thead><tr style=\"height:0.25in\"><td><div class=\"ct\"><p>HEADER-ROW</p></div></td></tr></thead><tbody>" + rows + "</tbody></table></div></div></body></html>";

            byte[] pdf = await Renderer.RenderAsync(html);

            int pages = PageCount(pdf);
            pages.ShouldBeGreaterThan(1);
            for (int page = 1; page <= pages; page++)
                ExtractText(pdf, page).ShouldContain("HEADER-ROW", customMessage: "header missing on page " + page);
        }

        [Fact]
        public async Task Render_DrawsArabicTextWithAnEmbeddedFont()
        {
            byte[] arabic = await Renderer.RenderAsync(SimplePage.Replace("Hello Report", "\u062A\u0627\u0631\u064A\u062E \u0627\u0644\u0625\u0635\u062F\u0627\u0631"));
            byte[] blank = await Renderer.RenderAsync(SimplePage.Replace("Hello Report", " "));

            MiniPdf pdf = MiniPdf.Parse(arabic);
            pdf.StreamText(pdf.Reference(MiniPdfText.PageObjects(pdf)[0], "/Contents")).ShouldContain("Tj");

            // The text is searchable: the ToUnicode map gives back the original letters (in visual order).
            string text = ExtractText(arabic);
            text.ShouldContain("\u062A");
            text.ShouldContain("\u0627");

            // The Arabic glyphs are embedded: the file is clearly larger than the same page without them.
            arabic.Length.ShouldBeGreaterThan(blank.Length);
        }

        [Fact]
        public async Task Render_AlignsRightToLeftTextToTheRightWhenAskedPhysicallyRight()
        {
            string html = SimplePage.Replace("Hello Report", "\u062A\u0627\u0631\u064A\u062E").Replace("text-align:left;", "text-align:right;");

            byte[] pdf = await Renderer.RenderAsync(html);

            TextPiece piece = MiniPdfText.Pieces(MiniPdf.Parse(pdf), 1).Single();
            // The box spans 108pt .. 252pt (margin 72 + 36, 2in wide, 2pt padding); right-aligned text ends at its right edge.
            (piece.X + piece.Width).ShouldBe(252f - 2f, 1.0f);
        }

        [Theory]
        [InlineData("invoice-en")]
        [InlineData("invoice-ar")]
        public async Task The_sample_invoices_render_to_several_pages_with_a_running_footer(string sample)
        {
            byte[] pdf = await Renderer.RenderAsync(SampleDocuments.Html(sample));

            PageCount(pdf).ShouldBeGreaterThan(1);
            int pages = PageCount(pdf);
            // the running footer is on the last page ("Page n of m" / Arabic "\u0635\u0641\u062D\u0629 n \u0645\u0646 m"; no other text on the page has a \u0635)
            string last = ExtractText(pdf, pages);
            if (sample.EndsWith("-ar"))
                last.ShouldContain("\u0635");
            else
                last.ShouldContain("of " + pages);
        }
    }
}
