using System;
using System.Collections.Generic;

namespace NHCI.PdfEngine.Native
{
    /// <summary>One drawable unit after shaping: the code point whose glyph is drawn and the source text it stands for.</summary>
    internal readonly struct ShapedCluster
    {
        public ShapedCluster(int codePoint, int sourceStart, int sourceLength)
        {
            CodePoint = codePoint;
            SourceStart = sourceStart;
            SourceLength = sourceLength;
        }

        public int CodePoint { get; }
        public int SourceStart { get; }
        public int SourceLength { get; }
    }

    /// <summary>
    /// Arabic contextual shaping without an OpenType engine: the Unicode joining rules pick the isolated / final / initial /
    /// medial form of each letter and the matching code point of the Arabic Presentation Forms-B block (U+FE70-FEFC) is drawn
    /// (lam-alef becomes one ligature glyph). A letter whose form is missing from the font falls back to its base code point.
    /// Marks (tashkeel) keep their own glyph and do not break joining.
    /// </summary>
    internal static class ArabicShaper
    {
        // joining: D = dual joining, R = right joining (joins to the letter before it only), U = non joining.
        // forms: isolated, final, initial, medial (0 = the form does not exist).
        private readonly struct Letter
        {
            public Letter(char type, int isolated, int final, int initial = 0, int medial = 0)
            {
                Type = type;
                Isolated = isolated;
                Final = final;
                Initial = initial;
                Medial = medial;
            }

            public char Type { get; }
            public int Isolated { get; }
            public int Final { get; }
            public int Initial { get; }
            public int Medial { get; }
        }

        private static readonly Dictionary<int, Letter> Letters = new Dictionary<int, Letter>
        {
            [0x0621] = new Letter('U', 0xFE80, 0),
            [0x0622] = new Letter('R', 0xFE81, 0xFE82),
            [0x0623] = new Letter('R', 0xFE83, 0xFE84),
            [0x0624] = new Letter('R', 0xFE85, 0xFE86),
            [0x0625] = new Letter('R', 0xFE87, 0xFE88),
            [0x0626] = new Letter('D', 0xFE89, 0xFE8A, 0xFE8B, 0xFE8C),
            [0x0627] = new Letter('R', 0xFE8D, 0xFE8E),
            [0x0628] = new Letter('D', 0xFE8F, 0xFE90, 0xFE91, 0xFE92),
            [0x0629] = new Letter('R', 0xFE93, 0xFE94),
            [0x062A] = new Letter('D', 0xFE95, 0xFE96, 0xFE97, 0xFE98),
            [0x062B] = new Letter('D', 0xFE99, 0xFE9A, 0xFE9B, 0xFE9C),
            [0x062C] = new Letter('D', 0xFE9D, 0xFE9E, 0xFE9F, 0xFEA0),
            [0x062D] = new Letter('D', 0xFEA1, 0xFEA2, 0xFEA3, 0xFEA4),
            [0x062E] = new Letter('D', 0xFEA5, 0xFEA6, 0xFEA7, 0xFEA8),
            [0x062F] = new Letter('R', 0xFEA9, 0xFEAA),
            [0x0630] = new Letter('R', 0xFEAB, 0xFEAC),
            [0x0631] = new Letter('R', 0xFEAD, 0xFEAE),
            [0x0632] = new Letter('R', 0xFEAF, 0xFEB0),
            [0x0633] = new Letter('D', 0xFEB1, 0xFEB2, 0xFEB3, 0xFEB4),
            [0x0634] = new Letter('D', 0xFEB5, 0xFEB6, 0xFEB7, 0xFEB8),
            [0x0635] = new Letter('D', 0xFEB9, 0xFEBA, 0xFEBB, 0xFEBC),
            [0x0636] = new Letter('D', 0xFEBD, 0xFEBE, 0xFEBF, 0xFEC0),
            [0x0637] = new Letter('D', 0xFEC1, 0xFEC2, 0xFEC3, 0xFEC4),
            [0x0638] = new Letter('D', 0xFEC5, 0xFEC6, 0xFEC7, 0xFEC8),
            [0x0639] = new Letter('D', 0xFEC9, 0xFECA, 0xFECB, 0xFECC),
            [0x063A] = new Letter('D', 0xFECD, 0xFECE, 0xFECF, 0xFED0),
            [0x0640] = new Letter('D', 0x0640, 0x0640, 0x0640, 0x0640),   // tatweel
            [0x0641] = new Letter('D', 0xFED1, 0xFED2, 0xFED3, 0xFED4),
            [0x0642] = new Letter('D', 0xFED5, 0xFED6, 0xFED7, 0xFED8),
            [0x0643] = new Letter('D', 0xFED9, 0xFEDA, 0xFEDB, 0xFEDC),
            [0x0644] = new Letter('D', 0xFEDD, 0xFEDE, 0xFEDF, 0xFEE0),
            [0x0645] = new Letter('D', 0xFEE1, 0xFEE2, 0xFEE3, 0xFEE4),
            [0x0646] = new Letter('D', 0xFEE5, 0xFEE6, 0xFEE7, 0xFEE8),
            [0x0647] = new Letter('D', 0xFEE9, 0xFEEA, 0xFEEB, 0xFEEC),
            [0x0648] = new Letter('R', 0xFEED, 0xFEEE),
            [0x0649] = new Letter('R', 0xFEEF, 0xFEF0),
            [0x064A] = new Letter('D', 0xFEF1, 0xFEF2, 0xFEF3, 0xFEF4),

            // Persian / Urdu letters (Presentation Forms-A)
            [0x067E] = new Letter('D', 0xFB56, 0xFB57, 0xFB58, 0xFB59),   // peh
            [0x0686] = new Letter('D', 0xFB7A, 0xFB7B, 0xFB7C, 0xFB7D),   // tcheh
            [0x0698] = new Letter('R', 0xFB8A, 0xFB8B),                   // jeh
            [0x06A9] = new Letter('D', 0xFB8E, 0xFB8F, 0xFB90, 0xFB91),   // keheh
            [0x06AF] = new Letter('D', 0xFB92, 0xFB93, 0xFB94, 0xFB95),   // gaf
            [0x06CC] = new Letter('D', 0xFBFC, 0xFBFD, 0xFBFE, 0xFBFF),   // farsi yeh
        };

        // lam + alef ligatures: alef code point -> (isolated, final) lam-alef code points
        private static readonly Dictionary<int, (int Isolated, int Final)> LamAlef = new Dictionary<int, (int, int)>
        {
            [0x0622] = (0xFEF5, 0xFEF6),
            [0x0623] = (0xFEF7, 0xFEF8),
            [0x0625] = (0xFEF9, 0xFEFA),
            [0x0627] = (0xFEFB, 0xFEFC),
        };

        public static bool IsArabic(int c) =>
            (c >= 0x0600 && c <= 0x06FF) || (c >= 0x0750 && c <= 0x077F) || (c >= 0x08A0 && c <= 0x08FF)
            || (c >= 0xFB50 && c <= 0xFDFF) || (c >= 0xFE70 && c <= 0xFEFF);

        public static bool NeedsShaping(string text)
        {
            foreach (char c in text)
            {
                if (IsArabic(c))
                    return true;
            }

            return false;
        }

        /// <summary>Combining marks that sit on a base letter and do not interrupt the joining of its neighbours.</summary>
        public static bool IsMark(int c) =>
            (c >= 0x064B && c <= 0x065F) || c == 0x0670 || (c >= 0x0610 && c <= 0x061A) || (c >= 0x06D6 && c <= 0x06DC)
            || (c >= 0x06DF && c <= 0x06E4) || c == 0x06E7 || c == 0x06E8 || (c >= 0x06EA && c <= 0x06ED) || c == 0x200D;

        /// <summary>
        /// Shapes <paramref name="text"/> in logical order. <paramref name="hasGlyph"/> tells whether the font that will draw
        /// the character at the given index can draw a code point; it lets the shaper fall back to a base letter.
        /// </summary>
        public static List<ShapedCluster> Shape(string text, Func<int, int, bool> hasGlyph)
        {
            List<ShapedCluster> output = new List<ShapedCluster>(text.Length);
            int[] code = new int[text.Length];
            for (int i = 0; i < text.Length; i++)
                code[i] = text[i];

            for (int i = 0; i < text.Length; i++)
            {
                int c = code[i];

                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    output.Add(new ShapedCluster(char.ConvertToUtf32(text[i], text[i + 1]), i, 2));
                    i++;
                    continue;
                }

                if (!Letters.TryGetValue(c, out Letter letter))
                {
                    output.Add(new ShapedCluster(c, i, 1));
                    continue;
                }

                bool joinsPrevious = letter.Type != 'U' && ConnectsForward(code, PreviousBase(code, i));
                int next = NextBase(code, i);

                // lam + alef: one ligature glyph (marks between them are rare and stay unligated)
                if (c == 0x0644 && next == i + 1 && next < code.Length && LamAlef.TryGetValue(code[next], out var ligature))
                {
                    int form = joinsPrevious ? ligature.Final : ligature.Isolated;
                    if (hasGlyph(i, form))
                    {
                        output.Add(new ShapedCluster(form, i, 2));
                        i++;
                        continue;
                    }
                }

                bool joinsNext = letter.Type == 'D' && ConnectsBackward(code, next);
                int formCode = joinsPrevious && joinsNext ? letter.Medial
                    : joinsPrevious ? letter.Final
                    : joinsNext ? letter.Initial
                    : letter.Isolated;

                if (formCode == 0)
                    formCode = letter.Final != 0 && joinsPrevious ? letter.Final : letter.Isolated;
                if (formCode == 0 || !hasGlyph(i, formCode))
                    formCode = hasGlyph(i, c) ? c : formCode;

                output.Add(new ShapedCluster(formCode == 0 ? c : formCode, i, 1));
            }

            return output;
        }

        /// <summary>Index of the nearest preceding character that is not a mark, or -1.</summary>
        private static int PreviousBase(int[] code, int index)
        {
            for (int i = index - 1; i >= 0; i--)
            {
                if (!IsMark(code[i]) || code[i] == 0x200D)
                    return i;
            }

            return -1;
        }

        private static int NextBase(int[] code, int index)
        {
            for (int i = index + 1; i < code.Length; i++)
            {
                if (!IsMark(code[i]) || code[i] == 0x200D)
                    return i;
            }

            return code.Length;
        }

        /// <summary>True when the character at <paramref name="index"/> reaches forward to the next letter (dual-joining or ZWJ).</summary>
        private static bool ConnectsForward(int[] code, int index)
        {
            if (index < 0)
                return false;

            if (code[index] == 0x200D)
                return true;

            return Letters.TryGetValue(code[index], out Letter letter) && letter.Type == 'D';
        }

        /// <summary>True when the character at <paramref name="index"/> accepts a connection from the letter before it.</summary>
        private static bool ConnectsBackward(int[] code, int index)
        {
            if (index >= code.Length)
                return false;

            if (code[index] == 0x200D)
                return true;

            return Letters.TryGetValue(code[index], out Letter letter) && (letter.Type == 'D' || letter.Type == 'R');
        }
    }
}
