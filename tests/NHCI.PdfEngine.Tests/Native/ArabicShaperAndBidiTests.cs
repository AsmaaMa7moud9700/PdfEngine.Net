using System;
using System.Linq;
using NHCI.PdfEngine.Native;
using Shouldly;
using Xunit;

namespace NHCI.PdfEngine.Tests.Native
{
    public class ArabicShaperTests
    {
        private static int[] Shape(string text, Func<int, int, bool> hasGlyph = null) =>
            ArabicShaper.Shape(text, hasGlyph ?? ((i, c) => true)).Select(s => s.CodePoint).ToArray();

        [Fact]
        public void A_dual_joining_word_gets_initial_medial_and_final_forms()
        {
            // beh yeh teh
            Shape("\u0628\u064A\u062A").ShouldBe(new[] { 0xFE91, 0xFEF4, 0xFE96 });
        }

        [Fact]
        public void Right_joining_letters_do_not_connect_to_the_next_letter()
        {
            // feh alef teh waw reh teh-marbuta ("invoice"): alef, waw and reh cut the word
            Shape("\u0641\u0627\u062A\u0648\u0631\u0629").ShouldBe(new[] { 0xFED3, 0xFE8E, 0xFE97, 0xFEEE, 0xFEAD, 0xFE93 });
        }

        [Fact]
        public void An_isolated_letter_uses_its_isolated_form()
        {
            Shape("\u0627").ShouldBe(new[] { 0xFE8D });
            Shape("\u0628").ShouldBe(new[] { 0xFE8F });
        }

        [Fact]
        public void Lam_alef_becomes_one_ligature_cluster_covering_both_characters()
        {
            ArabicShaper.Shape("\u0644\u0627", (i, c) => true).ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                c => c.CodePoint.ShouldBe(0xFEFB),
                c => c.SourceStart.ShouldBe(0),
                c => c.SourceLength.ShouldBe(2));

            // joined to the previous letter the ligature takes its final form
            Shape("\u0628\u0644\u0627").ShouldBe(new[] { 0xFE91, 0xFEFC });
        }

        [Fact]
        public void Marks_keep_their_glyph_and_do_not_break_joining()
        {
            // beh fatha beh
            Shape("\u0628\u064E\u0628").ShouldBe(new[] { 0xFE91, 0x064E, 0xFE90 });
        }

        [Fact]
        public void Zero_width_non_joiner_cuts_a_connection()
        {
            Shape("\u0628\u200C\u0628").ShouldBe(new[] { 0xFE8F, 0x200C, 0xFE8F });
        }

        [Fact]
        public void A_missing_presentation_form_falls_back_to_the_base_letter()
        {
            Shape("\u0628\u064A\u062A", (i, c) => c < 0xFE00).ShouldBe(new[] { 0x0628, 0x064A, 0x062A });
        }

        [Fact]
        public void Non_arabic_text_passes_through_including_surrogate_pairs()
        {
            string[] clusters = ArabicShaper.Shape("a\u0628\uD83D\uDE00b", (i, c) => true)
                .Select(s => s.CodePoint.ToString("X") + "@" + s.SourceStart + "+" + s.SourceLength).ToArray();

            clusters.ShouldBe(new[] { "61@0+1", "FE8F@1+1", "1F600@2+2", "62@4+1" });
        }
    }

    public class BidiTests
    {
        private const string Aleph = "\u05D0", Bet = "\u05D1", Gimel = "\u05D2";

        [Fact]
        public void Pure_ltr_text_stays_at_level_zero()
        {
            BidiResult r = Bidi.Analyze("abc 123", BaseDirection.LeftToRight);

            r.Levels.ShouldBe(new byte[] { 0, 0, 0, 0, 0, 0, 0 });
            Bidi.ReorderLine(r, 0, 7).ShouldBe(Enumerable.Range(0, 7).ToArray());
        }

        [Fact]
        public void Hebrew_inside_an_ltr_paragraph_is_reversed_in_place()
        {
            BidiResult r = Bidi.Analyze(Aleph + Bet + Gimel, BaseDirection.LeftToRight);

            r.Levels.ShouldBe(new byte[] { 1, 1, 1 });
            Bidi.ReorderLine(r, 0, 3).ShouldBe(new[] { 2, 1, 0 });
        }

        [Fact]
        public void A_neutral_between_ltr_and_rtl_text_takes_the_paragraph_direction()
        {
            // "abc <aleph><bet> def"
            BidiResult r = Bidi.Analyze("abc " + Aleph + Bet + " def", BaseDirection.LeftToRight);

            r.Levels.ShouldBe(new byte[] { 0, 0, 0, 0, 1, 1, 0, 0, 0, 0 });
            Bidi.ReorderLine(r, 0, 10).ShouldBe(new[] { 0, 1, 2, 3, 5, 4, 6, 7, 8, 9 });
        }

        [Fact]
        public void Latin_inside_an_rtl_paragraph_is_a_left_to_right_island()
        {
            BidiResult r = Bidi.Analyze(Aleph + Bet + " abc", BaseDirection.RightToLeft);

            r.Levels.ShouldBe(new byte[] { 1, 1, 1, 2, 2, 2 });
            // visual, left to right: a b c <space> bet aleph
            Bidi.ReorderLine(r, 0, 6).ShouldBe(new[] { 3, 4, 5, 2, 1, 0 });
        }

        [Fact]
        public void European_digits_in_rtl_text_keep_their_order()
        {
            BidiResult r = Bidi.Analyze(Aleph + Bet + " 123", BaseDirection.RightToLeft);

            r.Levels.ShouldBe(new byte[] { 1, 1, 1, 2, 2, 2 });
            Bidi.ReorderLine(r, 0, 6).ShouldBe(new[] { 3, 4, 5, 2, 1, 0 });
        }

        [Fact]
        public void Digits_after_an_arabic_letter_become_arabic_numbers_but_still_read_left_to_right()
        {
            BidiResult r = Bidi.Analyze("\u0627\u0628 12", BaseDirection.RightToLeft);

            r.Levels.ShouldBe(new byte[] { 1, 1, 1, 2, 2 });
            Bidi.ReorderLine(r, 0, 5).ShouldBe(new[] { 3, 4, 2, 1, 0 });
        }

        [Fact]
        public void A_left_to_right_override_keeps_arabic_indic_digits_and_the_slash_in_source_order()
        {
            // RTL paragraph: LRO 2026/12 PDF  -- the pattern the Farz templates use for dates
            string text = "\u202D\u0662\u0660\u0662\u0666/\u0661\u0662\u202C";
            BidiResult r = Bidi.Analyze(text, BaseDirection.RightToLeft);

            int[] content = Enumerable.Range(1, 7).ToArray();
            content.All(i => r.Levels[i] == 2).ShouldBeTrue();

            int[] visual = Bidi.ReorderLine(r, 0, text.Length).Where(i => i >= 1 && i <= 7).ToArray();
            visual.ShouldBe(content);   // left to right, in source order
        }

        [Fact]
        public void Without_the_override_arabic_indic_digits_in_an_rtl_paragraph_are_still_numbers_read_left_to_right()
        {
            BidiResult r = Bidi.Analyze("\u0662\u0660\u0662\u0666", BaseDirection.RightToLeft);

            r.Levels.ShouldBe(new byte[] { 2, 2, 2, 2 });
            Bidi.ReorderLine(r, 0, 4).ShouldBe(new[] { 0, 1, 2, 3 });
        }

        [Fact]
        public void Brackets_around_rtl_text_follow_the_rtl_direction()
        {
            BidiResult r = Bidi.Analyze("(" + Aleph + Bet + ")", BaseDirection.RightToLeft);

            r.Levels.ShouldBe(new byte[] { 1, 1, 1, 1 });
        }

        [Fact]
        public void Trailing_whitespace_goes_back_to_the_paragraph_level()
        {
            BidiResult r = Bidi.Analyze(Aleph + Bet + "  ", BaseDirection.LeftToRight);

            r.Levels.ShouldBe(new byte[] { 1, 1, 0, 0 });
            Bidi.ReorderLine(r, 0, 4).ShouldBe(new[] { 1, 0, 2, 3 });
        }

        [Fact]
        public void A_wrapped_line_reorders_only_its_own_characters()
        {
            BidiResult r = Bidi.Analyze(Aleph + Bet + " " + Gimel, BaseDirection.RightToLeft);

            // line 1 = first two letters, line 2 = the last one
            Bidi.ReorderLine(r, 0, 2).ShouldBe(new[] { 1, 0 });
            Bidi.ReorderLine(r, 3, 4).ShouldBe(new[] { 3 });
        }

        [Fact]
        public void First_strong_character_decides_for_dir_auto()
        {
            Bidi.FirstStrongLevel("123 \u0627\u0628", 0, 7, 0).ShouldBe((byte)1);
            Bidi.FirstStrongLevel("abc", 0, 3, 1).ShouldBe((byte)0);
            Bidi.FirstStrongLevel("  ", 0, 2, 1).ShouldBe((byte)1);   // no strong character -> fallback
            Bidi.Analyze("\u0627 abc", BaseDirection.Auto).ParagraphLevel.ShouldBe((byte)1);
            Bidi.Analyze("abc \u0627", BaseDirection.Auto).ParagraphLevel.ShouldBe((byte)0);
        }

        [Fact]
        public void An_isolate_keeps_its_content_out_of_the_surrounding_order()
        {
            // a RLI aleph PDI b   (LTR paragraph)
            BidiResult r = Bidi.Analyze("a\u2067" + Aleph + "\u2069b", BaseDirection.LeftToRight);

            r.Levels[2].ShouldBe((byte)1);
            r.Levels[0].ShouldBe((byte)0);
            r.Levels[4].ShouldBe((byte)0);
        }

        [Fact]
        public void Mirroring_swaps_the_paired_characters()
        {
            Bidi.Mirror('(').ShouldBe(')');
            Bidi.Mirror(']').ShouldBe('[');
            Bidi.Mirror('a').ShouldBe('a');
        }
    }
}
