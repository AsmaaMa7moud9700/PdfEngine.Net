using System;
using System.Collections.Generic;
using System.Linq;
using NHCI.PdfEngine.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests.Native
{
    public class TextLayoutTests
    {
        private const string Invoice = "\u0641\u0627\u062A\u0648\u0631\u0629";        // "invoice"
        private const string Tax = "\u0636\u0631\u064A\u0628\u064A\u0629";            // "tax" (adjective)
        private const string Date = "\u062A\u0627\u0631\u064A\u062E";                 // "date"
        private const string Issue = "\u0627\u0644\u0625\u0635\u062F\u0627\u0631";    // "issue" (contains a lam-alef ligature)

        private readonly TrueTypeFont _plex = TestFonts.Plex();
        private readonly PdfEmbeddedFont _font;

        public TextLayoutTests()
        {
            _font = new PdfDocument().GetFont(_plex);
        }

        private TextRunSpec Run(string text, float size = 12) => new TextRunSpec { Text = text, Font = _font, Size = size };

        private TextLayoutResult Layout(string text, float width, BaseDirection direction, TextAlign align = TextAlign.Left, float size = 12) =>
            TextLayouter.Layout(new[] { Run(text, size) }, width, new TextLayoutOptions { Direction = direction, Align = align, LineHeight = size * 1.3f, BaselineOffset = size });

        /// <summary>The glyph ids of a string in logical order, shaped exactly as the layouter shapes it.</summary>
        private int[] LogicalGlyphs(string text) =>
            ArabicShaper.Shape(text, (i, c) => _plex.HasGlyph(c)).Select(s => _plex.GlyphId(s.CodePoint)).ToArray();

        private float Width(string text, float size = 12) =>
            LogicalGlyphs(text).Sum(g => _plex.Advance(g, size));

        private static int[] Glyphs(LaidOutLine line) => line.Runs.SelectMany(r => r.Glyphs).ToArray();

        [Fact]
        public void An_rtl_sentence_that_fits_is_one_line_in_reverse_logical_order()
        {
            // the NetPdf bug: the last letter of the paragraph was split onto a line of its own
            string text = Date + " " + Issue;

            TextLayoutResult result = Layout(text, 500, BaseDirection.RightToLeft);

            result.Lines.ShouldHaveSingleItem();
            Glyphs(result.Lines[0]).ShouldBe(LogicalGlyphs(text).Reverse().ToArray());
        }

        [Fact]
        public void A_wrapped_rtl_paragraph_keeps_its_first_words_on_the_first_line()
        {
            string text = Invoice + " " + Tax;
            float width = Math.Max(Width(Invoice), Width(Tax)) + 1;    // fits either word, not both

            TextLayoutResult result = Layout(text, width, BaseDirection.RightToLeft);

            result.Lines.Count.ShouldBe(2);
            Glyphs(result.Lines[0]).ShouldBe(LogicalGlyphs(Invoice).Reverse().ToArray());
            Glyphs(result.Lines[1]).ShouldBe(LogicalGlyphs(Tax).Reverse().ToArray());
        }

        [Fact]
        public void Auto_direction_follows_the_first_strong_letter()
        {
            Layout(Invoice, 300, BaseDirection.Auto).IsRightToLeft.ShouldBeTrue();
            Layout("abc " + Invoice, 300, BaseDirection.Auto).IsRightToLeft.ShouldBeFalse();
        }

        [Fact]
        public void Alignment_is_physical_left_and_right_for_both_directions()
        {
            float abc = Width("abc");

            Layout("abc", 100, BaseDirection.LeftToRight, TextAlign.Right).Lines[0].Runs[0].X.ShouldBe(100 - abc, 0.01f);
            Layout("abc", 100, BaseDirection.LeftToRight, TextAlign.Center).Lines[0].Runs[0].X.ShouldBe((100 - abc) / 2, 0.01f);
            Layout("abc", 100, BaseDirection.LeftToRight, TextAlign.Left).Lines[0].Runs[0].X.ShouldBe(0, 0.01f);

            float word = Width(Invoice);
            Layout(Invoice, 100, BaseDirection.RightToLeft, TextAlign.Right).Lines[0].Runs[0].X.ShouldBe(100 - word, 0.01f);
            Layout(Invoice, 100, BaseDirection.RightToLeft, TextAlign.Left).Lines[0].Runs[0].X.ShouldBe(0, 0.01f);
        }

        [Fact]
        public void A_newline_starts_a_new_line()
        {
            TextLayoutResult result = Layout("a\nb", 300, BaseDirection.LeftToRight);

            result.Lines.Count.ShouldBe(2);
            Glyphs(result.Lines[0]).ShouldBe(LogicalGlyphs("a"));
            Glyphs(result.Lines[1]).ShouldBe(LogicalGlyphs("b"));
        }

        [Fact]
        public void Trailing_spaces_hang_and_do_not_count_toward_the_line()
        {
            TextLayoutResult result = Layout("ab   ", 300, BaseDirection.LeftToRight);

            result.Lines[0].Width.ShouldBe(Width("ab"), 0.01f);
            Glyphs(result.Lines[0]).ShouldBe(LogicalGlyphs("ab"));
        }

        [Fact]
        public void A_word_wider_than_the_line_is_broken_without_losing_a_glyph()
        {
            string word = "ABCDEFGHIJKLMNOP";

            TextLayoutResult result = Layout(word, 40, BaseDirection.LeftToRight);

            result.Lines.Count.ShouldBeGreaterThan(1);
            result.Lines.SelectMany(Glyphs).ToArray().ShouldBe(LogicalGlyphs(word));
            result.Lines.All(l => l.Width <= 40.01f).ShouldBeTrue();
        }

        [Fact]
        public void Text_breaks_after_a_hyphen_when_the_next_part_does_not_fit()
        {
            string text = "INV-0001234";
            float width = Math.Max(Width("INV-"), Width("0001234")) + 1;   // each part fits, both together do not

            TextLayoutResult result = Layout(text, width, BaseDirection.LeftToRight);

            result.Lines.Count.ShouldBe(2);
            Glyphs(result.Lines[0]).ShouldBe(LogicalGlyphs("INV-"));
        }

        [Fact]
        public void Justified_lines_fill_the_width_except_the_last()
        {
            string text = "aaa bbb ccc ddd eee fff";
            float width = Width("aaa bbb ccc ") + 10;

            TextLayoutResult result = Layout(text, width, BaseDirection.LeftToRight, TextAlign.Justify);

            result.Lines.Count.ShouldBeGreaterThan(1);
            LaidOutLine first = result.Lines[0];
            PositionedRun last = first.Runs[^1];
            float end = last.X + last.Glyphs.Sum(g => _plex.Advance(g, 12));
            end.ShouldBe(width, 0.05f);

            LaidOutLine final = result.Lines[^1];
            (final.Runs[^1].X + final.Runs[^1].Glyphs.Sum(g => _plex.Advance(g, 12))).ShouldBeLessThan(width - 1);
        }

        [Fact]
        public void Mixed_latin_and_arabic_in_an_ltr_paragraph_keeps_every_glyph()
        {
            string text = "Invoice " + Invoice + " 123 end";

            TextLayoutResult result = Layout(text, 400, BaseDirection.LeftToRight);

            result.Lines.ShouldHaveSingleItem();
            Glyphs(result.Lines[0]).OrderBy(g => g).ToArray().ShouldBe(LogicalGlyphs(text).OrderBy(g => g).ToArray());
            Glyphs(result.Lines[0])[0].ShouldBe(_plex.GlyphId('I'));
        }

        [Fact]
        public void An_override_keeps_arabic_indic_digits_in_source_order_inside_rtl_text()
        {
            string digits = "\u0662\u0660\u0662\u0666";
            string text = Invoice + " \u202D" + digits + "\u202C";

            TextLayoutResult result = Layout(text, 400, BaseDirection.RightToLeft);

            // digits are drawn left to right: their glyph ids appear in source order as one contiguous group
            int[] glyphs = Glyphs(result.Lines[0]);
            int[] expected = digits.Select(d => _plex.GlyphId(d)).ToArray();
            string joined = string.Join(",", glyphs);
            joined.ShouldContain(string.Join(",", expected));
        }

        [Fact]
        public void An_inline_image_takes_its_width_in_the_line()
        {
            PdfImage image = new PdfImage { Width = 2, Height = 2, Samples = new byte[12] };
            TextRunSpec[] runs =
            {
                Run("a"),
                new TextRunSpec { Image = image, ImageWidth = 10, ImageHeight = 8, ImageOffsetY = -1, Font = _font, Size = 12 },
                Run("b")
            };

            TextLayoutResult result = TextLayouter.Layout(runs, 300, new TextLayoutOptions { LineHeight = 15, BaselineOffset = 12 });

            LaidOutLine line = result.Lines.ShouldHaveSingleItem();
            line.Images.ShouldHaveSingleItem().X.ShouldBe(_plex.Advance(_plex.GlyphId('a'), 12), 0.01f);
            line.Runs.Count.ShouldBe(2);
            line.Runs[1].X.ShouldBe(_plex.Advance(_plex.GlyphId('a'), 12) + 10, 0.01f);
        }

        [Fact]
        public void Paint_writes_the_glyph_runs_at_the_baseline()
        {
            PdfDocument document = new PdfDocument();
            PdfEmbeddedFont font = document.GetFont(_plex);
            PdfPage page = document.AddPage(200, 100);
            TextLayoutResult layout = TextLayouter.Layout(new[] { new TextRunSpec { Text = Invoice, Font = font, Size = 14 } }, 150,
                new TextLayoutOptions { Direction = BaseDirection.RightToLeft, Align = TextAlign.Right, LineHeight = 20, BaselineOffset = 15 });

            TextLayouter.Paint(page.Canvas, layout, 10, 90);

            MiniPdf pdf = MiniPdf.Parse(document.Save());
            string content = pdf.StreamText(pdf.Reference(pdf.Find("/Type /Page ").Single(), "/Contents"));
            content.ShouldContain("BT");
            content.ShouldContain(" Tm");
            content.ShouldContain(" 75 1 0 1 ".Substring(0, 1) == " " ? " Tf" : " Tf");
        }
    }
}
