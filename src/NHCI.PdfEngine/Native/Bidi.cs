using System;
using System.Collections.Generic;
using System.Linq;

namespace NHCI.PdfEngine.Native
{
    internal enum BidiClass : byte
    {
        L, R, AL, EN, ES, ET, AN, CS, NSM, BN, B, S, WS, ON, LRE, LRO, RLE, RLO, PDF, LRI, RLI, FSI, PDI
    }

    internal enum BaseDirection
    {
        LeftToRight,
        RightToLeft,
        /// <summary>The first strong character decides (CSS <c>dir="auto"</c>).</summary>
        Auto
    }

    /// <summary>The outcome of running the bidi algorithm over one paragraph.</summary>
    internal sealed class BidiResult
    {
        internal BidiResult(byte paragraphLevel, byte[] levels, BidiClass[] originalClasses)
        {
            ParagraphLevel = paragraphLevel;
            Levels = levels;
            OriginalClasses = originalClasses;
        }

        public byte ParagraphLevel { get; }

        /// <summary>The resolved embedding level of every UTF-16 code unit of the paragraph (rules X1-I2).</summary>
        public byte[] Levels { get; }

        internal BidiClass[] OriginalClasses { get; }
    }

    /// <summary>
    /// The Unicode Bidirectional Algorithm (UAX #9): explicit embeddings, overrides and isolates (X1-X10), weak types (W1-W7),
    /// paired brackets and neutrals (N0-N2), implicit levels (I1-I2), line-end whitespace (L1) and visual reordering (L2).
    /// Written for the report text (Arabic, Latin, digits, punctuation); characters outside the scripts it knows are treated as
    /// strong left-to-right letters when they are letters and as neutrals otherwise.
    /// </summary>
    internal static class Bidi
    {
        private const int MaxDepth = 125;

        // ------------------------------------------------------------------ character classes

        public static BidiClass ClassOf(char c)
        {
            switch (c)
            {
                case '\u202A': return BidiClass.LRE;
                case '\u202B': return BidiClass.RLE;
                case '\u202C': return BidiClass.PDF;
                case '\u202D': return BidiClass.LRO;
                case '\u202E': return BidiClass.RLO;
                case '\u2066': return BidiClass.LRI;
                case '\u2067': return BidiClass.RLI;
                case '\u2068': return BidiClass.FSI;
                case '\u2069': return BidiClass.PDI;
                case '\u200E': return BidiClass.L;
                case '\u200F': return BidiClass.R;
                case '\u061C': return BidiClass.AL;
                case '\t': case '\u000B': case '\u001F': return BidiClass.S;
                case '\n': case '\r': case '\u001C': case '\u001D': case '\u001E': case '\u0085': case '\u2029': return BidiClass.B;
                case '\f': case ' ': case '\u1680': case '\u2028': case '\u205F': case '\u3000': return BidiClass.WS;
                case '+': case '-': return BidiClass.ES;
                case '#': case '$': case '%': case '\u00A2': case '\u00A3': case '\u00A4': case '\u00A5': case '\u00B0':
                case '\u00B1': case '\u066A': case '\u2030': case '\u2031': case '\u2032': case '\u2033': case '\u2034':
                    return BidiClass.ET;
                case ',': case '.': case '/': case ':': case '\u00A0': case '\u060C': case '\u202F': case '\u2044':
                    return BidiClass.CS;
            }

            if (c >= '0' && c <= '9') return BidiClass.EN;
            if (c >= '\u06F0' && c <= '\u06F9') return BidiClass.EN;
            if (c == '\u00B2' || c == '\u00B3' || c == '\u00B9') return BidiClass.EN;
            if (c >= '\uFF10' && c <= '\uFF19') return BidiClass.EN;
            if ((c >= '\u0660' && c <= '\u0669') || c == '\u066B' || c == '\u066C' || (c >= '\u0600' && c <= '\u0605') || c == '\u06DD')
                return BidiClass.AN;
            if (c <= '\u0008' || (c >= '\u000E' && c <= '\u001B') || (c >= '\u007F' && c <= '\u0084') || (c >= '\u0086' && c <= '\u009F')
                || c == '\u00AD' || (c >= '\u200B' && c <= '\u200D') || (c >= '\u2060' && c <= '\u2064') || c == '\uFEFF')
                return BidiClass.BN;
            if ((c >= '\u0300' && c <= '\u036F') || (c >= '\u064B' && c <= '\u065F') || c == '\u0670' || (c >= '\u0610' && c <= '\u061A')
                || (c >= '\u06D6' && c <= '\u06DC') || (c >= '\u06DF' && c <= '\u06E4') || c == '\u06E7' || c == '\u06E8'
                || (c >= '\u06EA' && c <= '\u06ED') || (c >= '\u0591' && c <= '\u05BD'))
                return BidiClass.NSM;
            if ((c >= '\u0590' && c <= '\u05FF') || (c >= '\u07C0' && c <= '\u085F') || (c >= '\uFB1D' && c <= '\uFB4F'))
                return BidiClass.R;
            if ((c >= '\u0600' && c <= '\u07BF') || (c >= '\u08A0' && c <= '\u08FF') || (c >= '\uFB50' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF'))
                return BidiClass.AL;
            if (char.IsSurrogate(c)) return BidiClass.ON;
            if (char.IsLetter(c)) return BidiClass.L;
            if (char.IsDigit(c)) return BidiClass.L;
            return BidiClass.ON;
        }

        /// <summary>Rules P2/P3: the level (0 or 1) given by the first strong character, or <paramref name="fallback"/>.</summary>
        public static byte FirstStrongLevel(string text, int start, int end, byte fallback)
        {
            int isolateDepth = 0;
            for (int i = start; i < end; i++)
            {
                BidiClass cls = ClassOf(text[i]);
                if (cls == BidiClass.LRI || cls == BidiClass.RLI || cls == BidiClass.FSI)
                    isolateDepth++;
                else if (cls == BidiClass.PDI && isolateDepth > 0)
                    isolateDepth--;
                else if (isolateDepth == 0)
                {
                    if (cls == BidiClass.L) return 0;
                    if (cls == BidiClass.R || cls == BidiClass.AL) return 1;
                }
            }

            return fallback;
        }

        // ------------------------------------------------------------------ the algorithm

        public static BidiResult Analyze(string text, BaseDirection direction)
        {
            int n = text.Length;
            BidiClass[] original = new BidiClass[n];
            for (int i = 0; i < n; i++)
                original[i] = ClassOf(text[i]);

            byte paragraphLevel = direction switch
            {
                BaseDirection.RightToLeft => (byte)1,
                BaseDirection.LeftToRight => (byte)0,
                _ => FirstStrongLevel(text, 0, n, 0)
            };

            byte[] levels = new byte[n];
            BidiClass[] types = (BidiClass[])original.Clone();
            bool[] removed = new bool[n];
            int[] matchingPdi = new int[n];
            int[] matchingInitiator = new int[n];
            MatchIsolates(types, matchingPdi, matchingInitiator);

            ResolveExplicit(text, types, levels, removed, paragraphLevel, matchingPdi);

            byte[] explicitLevels = (byte[])levels.Clone();
            // X10: isolating run sequences
            foreach (List<int> sequence in BuildSequences(levels, removed, types, matchingPdi, matchingInitiator))
                ResolveSequence(text, sequence, types, original, levels, explicitLevels, paragraphLevel);

            // levels of removed characters follow the previous character (or the paragraph)
            byte carry = paragraphLevel;
            for (int i = 0; i < n; i++)
            {
                if (removed[i])
                    levels[i] = carry;
                else
                    carry = levels[i];
            }

            // L1 on the whole paragraph: separators, and whitespace before them or the end, go to the paragraph level.
            ApplyL1(original, levels, 0, n, paragraphLevel);

            return new BidiResult(paragraphLevel, levels, original);
        }

        /// <summary>
        /// Visual order of the line [start, end): the logical indexes from the left edge to the right edge (rules L1 and L2).
        /// </summary>
        public static int[] ReorderLine(BidiResult result, int start, int end)
        {
            int count = end - start;
            if (count <= 0)
                return Array.Empty<int>();

            byte[] levels = new byte[count];
            Array.Copy(result.Levels, start, levels, 0, count);
            ApplyL1(result.OriginalClasses, levels, start, end, result.ParagraphLevel, local: true);

            int[] order = Enumerable.Range(start, count).ToArray();
            byte highest = levels.Max();
            byte lowestOdd = 255;
            foreach (byte level in levels)
            {
                if ((level & 1) == 1 && level < lowestOdd)
                    lowestOdd = level;
            }

            if (lowestOdd == 255)
                return order;

            for (int level = highest; level >= lowestOdd; level--)
            {
                int i = 0;
                while (i < count)
                {
                    if (levels[i] >= level)
                    {
                        int j = i;
                        while (j < count && levels[j] >= level) j++;
                        Array.Reverse(order, i, j - i);
                        Array.Reverse(levels, i, j - i);
                        i = j;
                    }
                    else
                    {
                        i++;
                    }
                }
            }

            return order;
        }

        /// <summary>L1 for a line (or the whole paragraph): S and B reset to the paragraph level, as does whitespace/isolate formatting before them or at the line end.</summary>
        private static void ApplyL1(BidiClass[] original, byte[] levels, int start, int end, byte paragraphLevel, bool local = false)
        {
            bool trailing = true;
            for (int i = end - 1; i >= start; i--)
            {
                int li = local ? i - start : i;
                BidiClass cls = original[i];
                if (cls == BidiClass.S || cls == BidiClass.B)
                {
                    levels[li] = paragraphLevel;
                    trailing = true;
                }
                else if (trailing && (cls == BidiClass.WS || cls == BidiClass.FSI || cls == BidiClass.LRI || cls == BidiClass.RLI || cls == BidiClass.PDI
                                      || cls == BidiClass.BN || cls == BidiClass.LRE || cls == BidiClass.RLE || cls == BidiClass.LRO
                                      || cls == BidiClass.RLO || cls == BidiClass.PDF))
                {
                    levels[li] = paragraphLevel;
                }
                else
                {
                    trailing = false;
                }
            }
        }

        // ------------------------------------------------------------------ X1-X8

        private static void MatchIsolates(BidiClass[] types, int[] matchingPdi, int[] matchingInitiator)
        {
            Array.Fill(matchingPdi, -1);
            Array.Fill(matchingInitiator, -1);
            Stack<int> open = new Stack<int>();
            for (int i = 0; i < types.Length; i++)
            {
                if (types[i] == BidiClass.LRI || types[i] == BidiClass.RLI || types[i] == BidiClass.FSI)
                {
                    open.Push(i);
                }
                else if (types[i] == BidiClass.PDI && open.Count > 0)
                {
                    int initiator = open.Pop();
                    matchingPdi[initiator] = i;
                    matchingInitiator[i] = initiator;
                }
            }
        }

        private struct Status
        {
            public byte Level;
            public BidiClass Override;   // ON = neutral, L or R
            public bool Isolate;
        }

        private static void ResolveExplicit(string text, BidiClass[] types, byte[] levels, bool[] removed, byte paragraphLevel, int[] matchingPdi)
        {
            List<Status> stack = new List<Status> { new Status { Level = paragraphLevel, Override = BidiClass.ON, Isolate = false } };
            int overflowIsolates = 0, overflowEmbeddings = 0, validIsolates = 0;

            for (int i = 0; i < types.Length; i++)
            {
                BidiClass t = types[i];
                Status top = stack[stack.Count - 1];

                switch (t)
                {
                    case BidiClass.RLE:
                    case BidiClass.LRE:
                    case BidiClass.RLO:
                    case BidiClass.LRO:
                    {
                        removed[i] = true;
                        levels[i] = top.Level;
                        bool rtl = t == BidiClass.RLE || t == BidiClass.RLO;
                        int next = rtl ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                        if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            stack.Add(new Status
                            {
                                Level = (byte)next,
                                Override = t == BidiClass.RLO ? BidiClass.R : t == BidiClass.LRO ? BidiClass.L : BidiClass.ON,
                                Isolate = false
                            });
                        }
                        else if (overflowIsolates == 0)
                        {
                            overflowEmbeddings++;
                        }

                        break;
                    }

                    case BidiClass.RLI:
                    case BidiClass.LRI:
                    case BidiClass.FSI:
                    {
                        levels[i] = top.Level;
                        if (top.Override != BidiClass.ON)
                            types[i] = top.Override;

                        bool rtl = t == BidiClass.RLI;
                        if (t == BidiClass.FSI)
                        {
                            int end = matchingPdi[i] >= 0 ? matchingPdi[i] : types.Length;
                            rtl = FirstStrongLevel(text, i + 1, end, 0) == 1;
                        }

                        int next = rtl ? (top.Level + 1) | 1 : (top.Level + 2) & ~1;
                        if (next <= MaxDepth && overflowIsolates == 0 && overflowEmbeddings == 0)
                        {
                            validIsolates++;
                            stack.Add(new Status { Level = (byte)next, Override = BidiClass.ON, Isolate = true });
                        }
                        else
                        {
                            overflowIsolates++;
                        }

                        break;
                    }

                    case BidiClass.PDI:
                    {
                        if (overflowIsolates > 0)
                        {
                            overflowIsolates--;
                        }
                        else if (validIsolates > 0)
                        {
                            overflowEmbeddings = 0;
                            while (!stack[stack.Count - 1].Isolate)
                                stack.RemoveAt(stack.Count - 1);

                            stack.RemoveAt(stack.Count - 1);
                            validIsolates--;
                        }

                        top = stack[stack.Count - 1];
                        levels[i] = top.Level;
                        if (top.Override != BidiClass.ON)
                            types[i] = top.Override;
                        break;
                    }

                    case BidiClass.PDF:
                    {
                        removed[i] = true;
                        levels[i] = top.Level;
                        if (overflowIsolates > 0)
                        {
                        }
                        else if (overflowEmbeddings > 0)
                        {
                            overflowEmbeddings--;
                        }
                        else if (!top.Isolate && stack.Count >= 2)
                        {
                            stack.RemoveAt(stack.Count - 1);
                        }

                        break;
                    }

                    case BidiClass.B:
                        levels[i] = paragraphLevel;
                        break;

                    case BidiClass.BN:
                        removed[i] = true;
                        levels[i] = top.Level;
                        break;

                    default:
                        levels[i] = top.Level;
                        if (top.Override != BidiClass.ON)
                            types[i] = top.Override;
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ X10

        private static IEnumerable<List<int>> BuildSequences(byte[] levels, bool[] removed, BidiClass[] types, int[] matchingPdi, int[] matchingInitiator)
        {
            // level runs over the characters that were not removed
            List<List<int>> runs = new List<List<int>>();
            List<int> current = null;
            byte currentLevel = 0;
            for (int i = 0; i < levels.Length; i++)
            {
                if (removed[i])
                    continue;

                if (current is null || levels[i] != currentLevel)
                {
                    current = new List<int>();
                    runs.Add(current);
                    currentLevel = levels[i];
                }

                current.Add(i);
            }

            Dictionary<int, List<int>> runStartingAt = runs.ToDictionary(r => r[0]);

            foreach (List<int> run in runs)
            {
                int first = run[0];
                bool startsWithMatchedPdi = matchingInitiator[first] >= 0;
                if (startsWithMatchedPdi)
                    continue;   // joined to the run holding its initiator

                List<int> sequence = new List<int>(run);
                List<int> last = run;
                while (true)
                {
                    int tail = last[last.Count - 1];
                    bool isInitiator = matchingPdi[tail] >= 0;
                    int pdi = isInitiator ? matchingPdi[tail] : -1;
                    if (pdi < 0 || !runStartingAt.TryGetValue(pdi, out List<int> next))
                        break;

                    sequence.AddRange(next);
                    last = next;
                }

                yield return sequence;
            }
        }

        // ------------------------------------------------------------------ W, N, I rules over one isolating run sequence

        private static void ResolveSequence(string text, List<int> sequence, BidiClass[] types, BidiClass[] original, byte[] levels, byte[] explicitLevels, byte paragraphLevel)
        {
            int length = sequence.Count;
            byte level = levels[sequence[0]];

            // sos / eos compare this sequence's level with the neighbouring characters' EXPLICIT levels (before any
            // sequence was resolved); an isolate initiator that ends the sequence has no matching PDI, so it compares
            // with the paragraph level.
            byte before = paragraphLevel;
            for (int i = sequence[0] - 1; i >= 0; i--)
            {
                if (!IsRemovedClass(original[i]))
                {
                    before = explicitLevels[i];
                    break;
                }
            }

            byte after = paragraphLevel;
            int lastIndex = sequence[length - 1];
            if (!IsIsolateInitiatorClass(original[lastIndex]))
            {
                for (int i = lastIndex + 1; i < explicitLevels.Length; i++)
                {
                    if (!IsRemovedClass(original[i]))
                    {
                        after = explicitLevels[i];
                        break;
                    }
                }
            }

            BidiClass sos = (Math.Max(before, level) & 1) == 1 ? BidiClass.R : BidiClass.L;
            BidiClass eos = (Math.Max(after, level) & 1) == 1 ? BidiClass.R : BidiClass.L;

            BidiClass[] t = new BidiClass[length];
            for (int i = 0; i < length; i++)
                t[i] = types[sequence[i]];

            // W1: NSM takes the type of the previous character
            for (int i = 0; i < length; i++)
            {
                if (t[i] != BidiClass.NSM)
                    continue;

                BidiClass previous = i == 0 ? sos : t[i - 1];
                t[i] = previous == BidiClass.LRI || previous == BidiClass.RLI || previous == BidiClass.FSI || previous == BidiClass.PDI ? BidiClass.ON : previous;
            }

            // W2: EN after AL becomes AN
            BidiClass lastStrong = sos;
            for (int i = 0; i < length; i++)
            {
                if (t[i] == BidiClass.L || t[i] == BidiClass.R || t[i] == BidiClass.AL)
                    lastStrong = t[i];
                else if (t[i] == BidiClass.EN && lastStrong == BidiClass.AL)
                    t[i] = BidiClass.AN;
            }

            // W3: AL becomes R
            for (int i = 0; i < length; i++)
            {
                if (t[i] == BidiClass.AL)
                    t[i] = BidiClass.R;
            }

            // W4: a single separator between two numbers of the same kind joins them
            for (int i = 1; i < length - 1; i++)
            {
                if (t[i] == BidiClass.ES && t[i - 1] == BidiClass.EN && t[i + 1] == BidiClass.EN)
                    t[i] = BidiClass.EN;
                else if (t[i] == BidiClass.CS && t[i - 1] == BidiClass.EN && t[i + 1] == BidiClass.EN)
                    t[i] = BidiClass.EN;
                else if (t[i] == BidiClass.CS && t[i - 1] == BidiClass.AN && t[i + 1] == BidiClass.AN)
                    t[i] = BidiClass.AN;
            }

            // W5: a run of ET next to an EN becomes EN
            for (int i = 0; i < length; i++)
            {
                if (t[i] != BidiClass.ET)
                    continue;

                int j = i;
                while (j < length && t[j] == BidiClass.ET) j++;
                bool adjacentEn = (i > 0 && t[i - 1] == BidiClass.EN) || (j < length && t[j] == BidiClass.EN);
                if (adjacentEn)
                {
                    for (int k = i; k < j; k++)
                        t[k] = BidiClass.EN;
                }

                i = j - 1;
            }

            // W6: leftover separators and terminators are neutral
            for (int i = 0; i < length; i++)
            {
                if (t[i] == BidiClass.ES || t[i] == BidiClass.ET || t[i] == BidiClass.CS)
                    t[i] = BidiClass.ON;
            }

            // W7: EN after L becomes L
            lastStrong = sos;
            for (int i = 0; i < length; i++)
            {
                if (t[i] == BidiClass.L || t[i] == BidiClass.R)
                    lastStrong = t[i];
                else if (t[i] == BidiClass.EN && lastStrong == BidiClass.L)
                    t[i] = BidiClass.L;
            }

            BidiClass embedding = (level & 1) == 1 ? BidiClass.R : BidiClass.L;

            ResolveBrackets(text, sequence, t, original, sos, embedding);

            // N1/N2: runs of neutrals take the surrounding direction, or the embedding direction
            for (int i = 0; i < length; i++)
            {
                if (!IsNeutral(t[i]))
                    continue;

                int j = i;
                while (j < length && IsNeutral(t[j])) j++;
                BidiClass leading = i == 0 ? sos : StrongOf(t[i - 1]);
                BidiClass trailing = j == length ? eos : StrongOf(t[j]);
                BidiClass resolved = leading == trailing ? leading : embedding;
                for (int k = i; k < j; k++)
                    t[k] = resolved;

                i = j - 1;
            }

            // I1/I2
            for (int i = 0; i < length; i++)
            {
                byte lv = level;
                if ((level & 1) == 0)
                {
                    if (t[i] == BidiClass.R) lv = (byte)(level + 1);
                    else if (t[i] == BidiClass.AN || t[i] == BidiClass.EN) lv = (byte)(level + 2);
                }
                else if (t[i] == BidiClass.L || t[i] == BidiClass.EN || t[i] == BidiClass.AN)
                {
                    lv = (byte)(level + 1);
                }

                levels[sequence[i]] = lv;
            }
        }

        private static bool IsRemovedClass(BidiClass c) =>
            c == BidiClass.BN || c == BidiClass.LRE || c == BidiClass.RLE || c == BidiClass.LRO || c == BidiClass.RLO || c == BidiClass.PDF;

        private static bool IsIsolateInitiatorClass(BidiClass c) =>
            c == BidiClass.LRI || c == BidiClass.RLI || c == BidiClass.FSI;

        private static bool IsNeutral(BidiClass c) =>
            c == BidiClass.B || c == BidiClass.S || c == BidiClass.WS || c == BidiClass.ON
            || c == BidiClass.FSI || c == BidiClass.LRI || c == BidiClass.RLI || c == BidiClass.PDI;

        /// <summary>Strong direction a resolved type counts as for N1: EN and AN act as R.</summary>
        private static BidiClass StrongOf(BidiClass c) => c == BidiClass.L ? BidiClass.L : BidiClass.R;

        // ------------------------------------------------------------------ N0 (paired brackets)

        private static int PairedBracket(char c)
        {
            switch (c)
            {
                case '(': return ')';
                case '[': return ']';
                case '{': return '}';
                case '\u2329': return '\u232A';
                case '\u3008': return '\u3009';
                default: return 0;
            }
        }

        private static bool IsClosingBracket(char c) => c == ')' || c == ']' || c == '}' || c == '\u232A' || c == '\u3009';

        private static void ResolveBrackets(string text, List<int> sequence, BidiClass[] t, BidiClass[] original, BidiClass sos, BidiClass embedding)
        {
            int length = sequence.Count;
            List<(int Open, int Close)> pairs = new List<(int, int)>();
            List<(int Index, int Closing)> stack = new List<(int, int)>();

            for (int i = 0; i < length; i++)
            {
                if (t[i] != BidiClass.ON)
                    continue;

                char c = text[sequence[i]];
                int closing = PairedBracket(c);
                if (closing != 0)
                {
                    if (stack.Count == 63)
                        break;

                    stack.Add((i, closing));
                }
                else if (IsClosingBracket(c))
                {
                    for (int s = stack.Count - 1; s >= 0; s--)
                    {
                        if (stack[s].Closing == c)
                        {
                            pairs.Add((stack[s].Index, i));
                            stack.RemoveRange(s, stack.Count - s);
                            break;
                        }
                    }
                }
            }

            pairs.Sort((a, b) => a.Open.CompareTo(b.Open));
            BidiClass opposite = embedding == BidiClass.L ? BidiClass.R : BidiClass.L;

            foreach ((int open, int close) in pairs)
            {
                bool foundEmbedding = false, foundOpposite = false;
                for (int i = open + 1; i < close; i++)
                {
                    BidiClass strong = t[i] == BidiClass.L ? BidiClass.L : (t[i] == BidiClass.R || t[i] == BidiClass.EN || t[i] == BidiClass.AN) ? BidiClass.R : BidiClass.ON;
                    if (strong == BidiClass.ON)
                        continue;

                    if (strong == embedding) foundEmbedding = true;
                    else foundOpposite = true;
                }

                BidiClass? resolved = null;
                if (foundEmbedding)
                {
                    resolved = embedding;
                }
                else if (foundOpposite)
                {
                    BidiClass context = sos;
                    for (int i = open - 1; i >= 0; i--)
                    {
                        BidiClass strong = t[i] == BidiClass.L ? BidiClass.L : (t[i] == BidiClass.R || t[i] == BidiClass.EN || t[i] == BidiClass.AN) ? BidiClass.R : BidiClass.ON;
                        if (strong != BidiClass.ON)
                        {
                            context = strong;
                            break;
                        }
                    }

                    resolved = context == opposite ? opposite : embedding;
                }

                if (resolved is null)
                    continue;

                t[open] = resolved.Value;
                t[close] = resolved.Value;

                // characters that were NSM right after a bracket follow it
                for (int i = open + 1; i < length && original[sequence[i]] == BidiClass.NSM; i++)
                    t[i] = resolved.Value;
                for (int i = close + 1; i < length && original[sequence[i]] == BidiClass.NSM; i++)
                    t[i] = resolved.Value;
            }
        }

        // ------------------------------------------------------------------ mirroring (L4)

        /// <summary>The code point to draw for a character resolved to an odd (right-to-left) level.</summary>
        public static int Mirror(int c)
        {
            switch (c)
            {
                case '(': return ')';
                case ')': return '(';
                case '[': return ']';
                case ']': return '[';
                case '{': return '}';
                case '}': return '{';
                case '<': return '>';
                case '>': return '<';
                case '\u00AB': return '\u00BB';
                case '\u00BB': return '\u00AB';
                case '\u2039': return '\u203A';
                case '\u203A': return '\u2039';
                case '\u2329': return '\u232A';
                case '\u232A': return '\u2329';
                default: return c;
            }
        }
    }
}
