using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NHCI.PdfEngine.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests.Native
{
    internal static class TestFonts
    {
        /// <summary>A font copied next to the test binaries (Fonts/ folder of this project).</summary>
        public static byte[] Repo(string fileName) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", fileName));

        public static TrueTypeFont Plex() => TrueTypeFont.Load(Repo("IBMPlexSansArabic-Medium.ttf"));

        public static TrueTypeFont Cairo() => TrueTypeFont.Load(Repo("Cairo-Medium-BF643384ef5d193.ttf"));
    }

    public class NativePdfWriterTests
    {
        [Fact]
        public void TrueTypeFont_reads_metrics_and_the_unicode_cmap()
        {
            TrueTypeFont plex = TestFonts.Plex();

            plex.UnitsPerEm.ShouldBeGreaterThan(0);
            plex.NumGlyphs.ShouldBeGreaterThan(100);
            plex.PostScriptName.ShouldContain("Plex");
            plex.EmbeddingAllowed.ShouldBeTrue();
            plex.GlyphId('A').ShouldBeGreaterThan(0);
            plex.HasGlyph(0x0628).ShouldBeTrue();      // beh
            plex.HasGlyph(0xFE91).ShouldBeTrue();      // beh, initial form
            plex.AdvanceUnits(plex.GlyphId('A')).ShouldBeGreaterThan(0);
            plex.Advance(plex.GlyphId('A'), 10).ShouldBeInRange(3f, 9f);
            plex.GlyphId(0x10FFFE).ShouldBe(0);
        }

        [Fact]
        public void Subsetter_keeps_the_used_glyphs_and_drops_the_rest()
        {
            TrueTypeFont plex = TestFonts.Plex();
            int a = plex.GlyphId('A');
            int beh = plex.GlyphId(0xFE91);

            byte[] subset = TrueTypeSubsetter.Subset(plex, new[] { a, beh });
            TrueTypeFont reloaded = TrueTypeFont.Load(subset);

            subset.Length.ShouldBeLessThan(plex.FileLength / 4);
            reloaded.NumGlyphs.ShouldBe(plex.NumGlyphs);
            reloaded.AdvanceUnits(a).ShouldBe(plex.AdvanceUnits(a));
            // the subset pads each glyph to a 4-byte boundary, so compare the original length only
            reloaded.GlyphData(a).Slice(0, plex.GlyphData(a).Length).ToArray().ShouldBe(plex.GlyphData(a).ToArray());
            reloaded.GlyphData(beh).Slice(0, plex.GlyphData(beh).Length).ToArray().ShouldBe(plex.GlyphData(beh).ToArray());
            reloaded.GlyphData(plex.GlyphId('B')).Length.ShouldBe(0);   // not used -> emptied
        }

        [Fact]
        public void Subsetter_includes_the_components_of_a_composite_glyph()
        {
            TrueTypeFont plex = TestFonts.Plex();
            int composite = Enumerable.Range(0x00C0, 0x40)
                .Select(plex.GlyphId)
                .FirstOrDefault(g => g > 0 && plex.GlyphData(g).Length > 2 && (plex.GlyphData(g)[0] & 0x80) != 0);
            if (composite == 0)
                return;   // this font draws its accented letters as simple outlines

            TrueTypeSubsetter.Closure(plex, new[] { composite }).Count.ShouldBeGreaterThan(2);
        }

        [Fact]
        public void Document_writes_a_structurally_valid_pdf_with_an_embedded_font_subset()
        {
            TrueTypeFont plex = TestFonts.Plex();
            PdfDocument document = new PdfDocument();
            PdfEmbeddedFont font = document.GetFont(plex);
            PdfPage page = document.AddPage(300, 200);
            PdfCanvas canvas = page.Canvas;

            canvas.FillColor(new PdfColor(0x01, 0x9C, 0x6C));
            canvas.Rectangle(10, 150, 100, 30);
            canvas.Fill();
            canvas.StrokeColor(PdfColor.Black);
            canvas.LineWidth(1);
            canvas.Dash(3, 2);
            canvas.MoveTo(10, 140);
            canvas.LineTo(290, 140);
            canvas.Stroke();
            canvas.RoundedRectangle(120, 150, 80, 30, 10);
            canvas.Stroke();
            canvas.FillAxialGradient(210, 150, 80, 30, 210, 180, 210, 150, new PdfColor(235, 248, 245), PdfColor.White);
            canvas.DrawGlyphs(font, 20, 20, 100, new[] { plex.GlyphId('A'), plex.GlyphId('B'), plex.GlyphId('C') }, PdfColor.Black,
                unicode: new[] { "A", "B", "C" });

            byte[] bytes = document.Save(new PdfDocumentOptions { Title = "Test title \u0627\u062E\u062A\u0628\u0627\u0631" });
            MiniPdf pdf = MiniPdf.Parse(bytes);

            pdf.Header.ShouldBe("%PDF-1.7");
            int catalog = pdf.RootObject;
            pdf.Dictionary(catalog).ShouldContain("/Type /Catalog");

            int type0 = pdf.Find("/Subtype /Type0").Single();
            int cid = pdf.Reference(type0, "/DescendantFonts");
            pdf.Dictionary(cid).ShouldContain("/CIDFontType2");
            int descriptor = pdf.Reference(cid, "/FontDescriptor");
            int fontFile = pdf.Reference(descriptor, "/FontFile2");
            byte[] program = pdf.Stream(fontFile);
            program.Length.ShouldBeLessThan(plex.FileLength / 4);
            TrueTypeFont.Load(program).NumGlyphs.ShouldBe(plex.NumGlyphs);

            Regex.IsMatch(pdf.Dictionary(type0), @"/BaseFont /[A-Z]{6}\+IBMPlex").ShouldBeTrue();
            pdf.StreamText(pdf.Reference(type0, "/ToUnicode")).ShouldContain("beginbfchar");

            int pageObject = pdf.Find("/Type /Page ").Single();
            pdf.Dictionary(pageObject).ShouldContain("/MediaBox [0 0 300 200]");
            string content = pdf.StreamText(pdf.Reference(pageObject, "/Contents"));
            content.ShouldContain("re\n");
            content.ShouldContain("[3 2] 0 d");
            content.ShouldContain("BT");
            content.ShouldContain("Tj");
            content.ShouldContain(" sh");

            string dumpDirectory = Environment.GetEnvironmentVariable("PDFENGINE_DUMP");
            if (!string.IsNullOrEmpty(dumpDirectory))
            {
                Directory.CreateDirectory(dumpDirectory);
                File.WriteAllBytes(Path.Combine(dumpDirectory, "p1-basic.pdf"), bytes);
            }
        }

        [Fact]
        public void Document_without_pages_still_produces_one_page()
        {
            MiniPdf pdf = MiniPdf.Parse(new PdfDocument().Save());

            pdf.Find("/Type /Page ").Count().ShouldBe(1);
        }
    }
}
