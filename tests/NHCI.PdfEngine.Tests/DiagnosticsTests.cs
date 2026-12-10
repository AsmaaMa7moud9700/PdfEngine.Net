using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NHCI.PdfEngine.Tests.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests
{
    public class DiagnosticsTests
    {
        private static readonly HtmlPdfRenderer Renderer = new HtmlPdfRenderer();

        private const string FlowPage =
            "<html><head><title>Plain</title><style>p{margin:0}</style></head><body>" +
            "<h1>Main Title</h1><p>A paragraph of ordinary text.</p>" +
            "<p dir=\"rtl\">\u0641\u0642\u0631\u0629 \u0639\u0631\u0628\u064A\u0629 \u0639\u0627\u062F\u064A\u0629</p>" +
            "<table><tr><td>Cell A</td><td>Cell B</td></tr></table>" +
            "<div><h2>Second</h2><p>Inside a div.</p></div></body></html>";

        [Fact]
        public async Task A_band_template_produces_no_warnings()
        {
            foreach (string sample in new[] { "invoice-en", "invoice-ar" })
            {
                PdfOutputOptions options = new PdfOutputOptions();
                await Renderer.RenderAsync(SampleDocuments.Html(sample), options);
                options.Warnings.ShouldBeEmpty(sample);
            }
        }

        [Fact]
        public async Task A_plain_document_without_bands_is_laid_out_as_flowing_text_instead_of_a_blank_page()
        {
            PdfOutputOptions options = new PdfOutputOptions();

            byte[] pdf = await Renderer.RenderAsync(FlowPage, options);

            MiniPdf parsed = MiniPdf.Parse(pdf);
            string text = MiniPdfText.Text(parsed, 1);
            text.ShouldContain("Main Title");
            text.ShouldContain("A paragraph of ordinary text.");
            text.ShouldContain("Cell A");
            text.ShouldContain("Inside a div.");
            text.ShouldContain("\u0641");

            // headings are bigger than body text
            var pieces = MiniPdfText.Pieces(parsed, 1);
            pieces.First(p => p.Text.Contains("Main Title")).Size.ShouldBeGreaterThan(pieces.First(p => p.Text.Contains("ordinary")).Size);

            // top to bottom, in document order
            float title = pieces.First(p => p.Text.Contains("Main Title")).Y;
            float inner = pieces.First(p => p.Text.Contains("Inside a div.")).Y;
            title.ShouldBeGreaterThan(inner);

            options.Warnings.Single().ShouldContain("no report bands");
        }

        [Fact]
        public async Task A_long_plain_document_continues_on_more_pages()
        {
            string html = "<html><body>" + string.Concat(Enumerable.Range(1, 120).Select(i => "<p>Line number " + i + "</p>")) + "</body></html>";

            byte[] pdf = await Renderer.RenderAsync(html);

            MiniPdfText.PageCount(pdf).ShouldBeGreaterThan(1);
        }

        [Fact]
        public async Task Unsupported_css_and_external_resources_are_reported()
        {
            string html = "<html><head><style>@font-face{font-family:X;src:url(https://example.com/x.ttf)}</style></head><body>" +
                          "<div style=\"display:flex\"><p>a</p></div><div style=\"float:right\">b</div>" +
                          "<img src=\"https://example.com/logo.png\"><script>alert(1)</script></body></html>";
            PdfOutputOptions options = new PdfOutputOptions();

            await Renderer.RenderAsync(html, options);

            string all = string.Join("\n", options.Warnings);
            all.ShouldContain("display:flex");
            all.ShouldContain("float:right");
            all.ShouldContain("external image");
            all.ShouldContain("<script>");
            all.ShouldContain("@font-face with an external url()");
        }

        [Fact]
        public async Task Strict_mode_throws_with_the_list_of_problems()
        {
            PdfOutputOptions options = new PdfOutputOptions { Strict = true };

            UnsupportedHtmlException error = await Should.ThrowAsync<UnsupportedHtmlException>(
                () => Renderer.RenderAsync("<html><body><div style=\"display:grid\">x</div></body></html>", options));

            error.Problems.ShouldContain(p => p.Contains("display:grid"));
        }

        [Fact]
        public async Task Strict_mode_accepts_a_band_template()
        {
            byte[] pdf = await Renderer.RenderAsync(SampleDocuments.Html("invoice-ar"), new PdfOutputOptions { Strict = true });

            pdf.Length.ShouldBeGreaterThan(1000);
        }
    }
}
