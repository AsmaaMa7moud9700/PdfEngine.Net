using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NHCI.PdfEngine.Native;

namespace NHCI.PdfEngine
{
    /// <summary>Parsing helpers for the CSS values the report templates use (lengths, colours, borders).</summary>
    internal static class Css
    {
        public const float PointsPerInch = 72f;

        private static readonly Dictionary<string, PdfColor> NamedColors = new Dictionary<string, PdfColor>(StringComparer.OrdinalIgnoreCase)
        {
            ["black"] = new PdfColor(0, 0, 0),
            ["white"] = new PdfColor(255, 255, 255),
            ["red"] = new PdfColor(255, 0, 0),
            ["green"] = new PdfColor(0, 128, 0),
            ["blue"] = new PdfColor(0, 0, 255),
            ["yellow"] = new PdfColor(255, 255, 0),
            ["orange"] = new PdfColor(255, 165, 0),
            ["gray"] = new PdfColor(128, 128, 128),
            ["grey"] = new PdfColor(128, 128, 128),
            ["lightgray"] = new PdfColor(211, 211, 211),
            ["lightgrey"] = new PdfColor(211, 211, 211),
            ["darkgray"] = new PdfColor(169, 169, 169),
            ["darkgrey"] = new PdfColor(169, 169, 169),
            ["dimgray"] = new PdfColor(105, 105, 105),
            ["dimgrey"] = new PdfColor(105, 105, 105),
            ["silver"] = new PdfColor(192, 192, 192),
            ["gainsboro"] = new PdfColor(220, 220, 220),
            ["whitesmoke"] = new PdfColor(245, 245, 245),
            ["darkblue"] = new PdfColor(0, 0, 139),
            ["navy"] = new PdfColor(0, 0, 128),
            ["darkgreen"] = new PdfColor(0, 100, 0),
            ["darkred"] = new PdfColor(139, 0, 0),
            ["maroon"] = new PdfColor(128, 0, 0),
            ["lightblue"] = new PdfColor(173, 216, 230),
            ["lightgreen"] = new PdfColor(144, 238, 144),
            ["lightyellow"] = new PdfColor(255, 255, 224),
            ["teal"] = new PdfColor(0, 128, 128),
            ["purple"] = new PdfColor(128, 0, 128),
            ["brown"] = new PdfColor(165, 42, 42),
        };

        /// <summary>Parses a length (in, pt, px, mm, cm, pc) into points. A bare 0 is accepted.</summary>
        public static bool TryLength(string value, out float points)
        {
            points = 0;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            value = value.Trim().ToLowerInvariant();
            if (value == "0")
                return true;

            int unitStart = value.Length;
            while (unitStart > 0 && char.IsLetter(value[unitStart - 1]))
                unitStart--;

            if (unitStart == 0 || !float.TryParse(value.Substring(0, unitStart), NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                return false;

            switch (value.Substring(unitStart))
            {
                case "pt": points = number; return true;
                case "in": points = number * PointsPerInch; return true;
                case "px": points = number * 0.75f; return true;
                case "mm": points = number * PointsPerInch / 25.4f; return true;
                case "cm": points = number * PointsPerInch / 2.54f; return true;
                case "pc": points = number * 12f; return true;
                case "": points = number * 0.75f; return true;
                default: return false;
            }
        }

        public static float Length(string value, float fallback = 0f) => TryLength(value, out float pts) ? pts : fallback;

        /// <summary>Parses a colour (#rgb, #rrggbb, rgb(), a named colour). Null for transparent / unknown.</summary>
        public static PdfColor? Color(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            value = value.Trim();
            if (value.StartsWith("#", StringComparison.Ordinal))
            {
                string hex = value.Substring(1);
                if (hex.Length == 3)
                    hex = string.Concat(hex.Select(c => new string(c, 2)));

                if (hex.Length >= 6 && int.TryParse(hex.Substring(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                    return new PdfColor((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

                return null;
            }

            if (value.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            {
                MatchCollection parts = Regex.Matches(value, @"[0-9.]+");
                if (parts.Count >= 3)
                {
                    int Channel(int index) => (int)Math.Max(0, Math.Min(255, float.Parse(parts[index].Value, CultureInfo.InvariantCulture)));
                    return new PdfColor((byte)Channel(0), (byte)Channel(1), (byte)Channel(2));
                }

                return null;
            }

            return NamedColors.TryGetValue(value, out PdfColor named) ? named : (PdfColor?)null;
        }

        public static bool IsColorToken(string token) => Color(token) != null || string.Equals(token, "transparent", StringComparison.OrdinalIgnoreCase);

        /// <summary>One border side: width in points (0 = none), line style and colour.</summary>
        public sealed class BorderSide
        {
            public float Width;
            public string LineStyle = "none";
            public PdfColor? Color;

            public bool Visible => Width > 0 && LineStyle != "none" && LineStyle != "hidden" && Color != null;
        }

        public static BorderSide ParseBorder(string value)
        {
            BorderSide side = new BorderSide { Color = new PdfColor(0, 0, 0) };
            if (string.IsNullOrWhiteSpace(value))
                return side;

            bool hasWidth = false;
            foreach (string token in SplitTopLevel(value, ' '))
            {
                if (TryLength(token, out float width))
                {
                    side.Width = width;
                    hasWidth = true;
                }
                else if (token == "thin") { side.Width = 0.75f; hasWidth = true; }
                else if (token == "medium") { side.Width = 2.25f; hasWidth = true; }
                else if (token == "thick") { side.Width = 3.75f; hasWidth = true; }
                else if (token == "solid" || token == "dotted" || token == "dashed" || token == "double" || token == "none" || token == "hidden")
                    side.LineStyle = token;
                else if (string.Equals(token, "transparent", StringComparison.OrdinalIgnoreCase))
                    side.Color = null;
                else
                {
                    PdfColor? color = Color(token);
                    if (color != null)
                        side.Color = color;
                }
            }

            if (!hasWidth && side.LineStyle != "none")
                side.Width = 2.25f;

            return side;
        }

        /// <summary>Splits on a separator that is outside parentheses and quotes, dropping empty tokens.</summary>
        public static List<string> SplitTopLevel(string value, char separator)
        {
            List<string> parts = new List<string>();
            int depth = 0;
            char quote = '\0';
            StringBuilder current = new StringBuilder();

            foreach (char c in value)
            {
                if (quote != '\0')
                {
                    current.Append(c);
                    if (c == quote)
                        quote = '\0';
                    continue;
                }

                if (c == '"' || c == '\'')
                {
                    quote = c;
                    current.Append(c);
                }
                else if (c == '(')
                {
                    depth++;
                    current.Append(c);
                }
                else if (c == ')')
                {
                    depth = Math.Max(0, depth - 1);
                    current.Append(c);
                }
                else if (depth == 0 && (c == separator || (separator == ' ' && char.IsWhiteSpace(c))))
                {
                    if (current.Length > 0)
                    {
                        parts.Add(current.ToString());
                        current.Clear();
                    }
                }
                else
                {
                    current.Append(c);
                }
            }

            if (current.Length > 0)
                parts.Add(current.ToString());

            return parts;
        }

        public static Dictionary<string, string> ParseDeclarations(string block)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(block))
                return result;

            foreach (string declaration in SplitTopLevel(block, ';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon <= 0)
                    continue;

                string name = declaration.Substring(0, colon).Trim().ToLowerInvariant();
                string value = declaration.Substring(colon + 1).Trim();
                int important = value.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
                if (important >= 0)
                    value = value.Substring(0, important).Trim();

                if (name.Length > 0)
                    result[name] = value;
            }

            return result;
        }

        /// <summary>Expands a 1 to 4 value box shorthand (padding / margin) into top, right, bottom, left.</summary>
        public static float[] BoxValues(string value)
        {
            List<string> tokens = SplitTopLevel(value ?? string.Empty, ' ');
            float[] v = tokens.Select(t => Length(t)).ToArray();
            switch (v.Length)
            {
                case 0: return new float[4];
                case 1: return new[] { v[0], v[0], v[0], v[0] };
                case 2: return new[] { v[0], v[1], v[0], v[1] };
                case 3: return new[] { v[0], v[1], v[2], v[1] };
                default: return new[] { v[0], v[1], v[2], v[3] };
            }
        }
    }

    /// <summary>The @page rule: sheet size and margins, all in points.</summary>
    internal sealed class PageSetup
    {
        public float Width = 595.28f;   // A4
        public float Height = 841.89f;
        public float MarginTop;
        public float MarginRight;
        public float MarginBottom;
        public float MarginLeft;
    }

    /// <summary>An @font-face with an inlined data URI.</summary>
    internal sealed class FontFaceRule
    {
        public string Family;
        public int Weight = 400;
        public bool Italic;
        public byte[] Data;
    }

    /// <summary>
    /// A deliberately small CSS engine: tag / class / id / universal selectors with descendant and child
    /// combinators (anything with pseudo-classes, attributes or sibling combinators is ignored), @page,
    /// @font-face (data URIs) and @media print. That is all the generated report templates need.
    /// </summary>
    internal sealed class StyleSheet
    {
        private sealed class Compound
        {
            public string Tag;
            public string Id;
            public readonly List<string> Classes = new List<string>();
            public string CombinatorToPrevious = " ";   // relation to the compound on its left
        }

        private sealed class Selector
        {
            public readonly List<Compound> Chain = new List<Compound>();
            public int Specificity;
        }

        private sealed class Rule
        {
            public Selector Selector;
            public List<KeyValuePair<string, string>> Declarations;
            public int Order;
        }

        private static readonly Regex CompoundPattern = new Regex(@"^(?<tag>[a-zA-Z][a-zA-Z0-9]*|\*)?(?<rest>(?:[.#][A-Za-z0-9_-]+)*)$", RegexOptions.Compiled);
        private static readonly Regex DataUrl = new Regex(@"url\(\s*['""]?data:[^;,]*;base64,(?<data>[A-Za-z0-9+/=\s]+)['""]?\s*\)", RegexOptions.Compiled);

        private static readonly HashSet<string> Inherited = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "color", "font-family", "font-size", "font-weight", "font-style", "text-align", "direction",
            "line-height", "white-space", "visibility", "text-transform", "letter-spacing"
        };

        private readonly List<Rule> _rules = new List<Rule>();
        private int _order;

        public PageSetup Page { get; } = new PageSetup();
        public List<FontFaceRule> FontFaces { get; } = new List<FontFaceRule>();

        public void AddCss(string css)
        {
            if (string.IsNullOrWhiteSpace(css))
                return;

            css = StripComments(css);
            int i = 0;

            while (i < css.Length)
            {
                int open = css.IndexOf('{', i);
                if (open < 0)
                    break;

                int close = FindClosingBrace(css, open);
                string prelude = css.Substring(i, open - i).Trim();
                string body = css.Substring(open + 1, close - open - 1);
                i = close + 1;

                if (prelude.StartsWith("@page", StringComparison.OrdinalIgnoreCase))
                    ApplyPage(Css.ParseDeclarations(body));
                else if (prelude.StartsWith("@font-face", StringComparison.OrdinalIgnoreCase))
                    AddFontFace(body);
                else if (prelude.StartsWith("@media", StringComparison.OrdinalIgnoreCase))
                {
                    string query = prelude.Substring(6).ToLowerInvariant();
                    if (!query.Contains("screen") || query.Contains("print"))
                        AddCss(body);
                }
                else if (!prelude.StartsWith("@", StringComparison.Ordinal))
                    AddRule(prelude, body);
            }
        }

        private static string StripComments(string css)
        {
            if (!css.Contains("/*"))
                return css;

            StringBuilder sb = new StringBuilder(css.Length);
            int i = 0;
            while (i < css.Length)
            {
                int start = css.IndexOf("/*", i, StringComparison.Ordinal);
                if (start < 0)
                {
                    sb.Append(css, i, css.Length - i);
                    break;
                }

                sb.Append(css, i, start - i);
                int end = css.IndexOf("*/", start + 2, StringComparison.Ordinal);
                i = end < 0 ? css.Length : end + 2;
            }

            return sb.ToString();
        }

        private static int FindClosingBrace(string css, int open)
        {
            int depth = 0;
            for (int i = open; i < css.Length; i++)
            {
                if (css[i] == '{')
                    depth++;
                else if (css[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                        return i;
                }
            }

            return css.Length - 1;
        }

        private void ApplyPage(Dictionary<string, string> declarations)
        {
            if (declarations.TryGetValue("size", out string size))
            {
                List<string> tokens = Css.SplitTopLevel(size, ' ');
                if (tokens.Count >= 2 && Css.TryLength(tokens[0], out float w) && Css.TryLength(tokens[1], out float h))
                {
                    Page.Width = w;
                    Page.Height = h;
                }
                else if (tokens.Count >= 1)
                {
                    float shortSide = 0, longSide = 0;
                    switch (tokens[0].ToLowerInvariant())
                    {
                        case "a4": shortSide = 595.28f; longSide = 841.89f; break;
                        case "a3": shortSide = 841.89f; longSide = 1190.55f; break;
                        case "a5": shortSide = 419.53f; longSide = 595.28f; break;
                        case "letter": shortSide = 612f; longSide = 792f; break;
                        case "legal": shortSide = 612f; longSide = 1008f; break;
                    }

                    if (shortSide > 0)
                    {
                        bool landscape = tokens.Any(t => t.Equals("landscape", StringComparison.OrdinalIgnoreCase));
                        Page.Width = landscape ? longSide : shortSide;
                        Page.Height = landscape ? shortSide : longSide;
                    }
                }
            }

            if (declarations.TryGetValue("margin", out string margin))
            {
                float[] m = Css.BoxValues(margin);
                Page.MarginTop = m[0];
                Page.MarginRight = m[1];
                Page.MarginBottom = m[2];
                Page.MarginLeft = m[3];
            }
        }

        private void AddFontFace(string body)
        {
            // The src value holds a (huge) base64 payload; pull it out before the generic declaration split.
            Match data = DataUrl.Match(body);
            string withoutSrc = data.Success ? body.Remove(data.Index, data.Length) : body;
            Dictionary<string, string> declarations = Css.ParseDeclarations(withoutSrc);

            if (!data.Success || !declarations.TryGetValue("font-family", out string family))
                return;

            FontFaceRule face = new FontFaceRule { Family = family.Trim().Trim('"', '\'') };

            if (declarations.TryGetValue("font-weight", out string weight))
            {
                if (weight.Equals("bold", StringComparison.OrdinalIgnoreCase))
                    face.Weight = 700;
                else if (int.TryParse(weight, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numeric))
                    face.Weight = numeric;
            }

            if (declarations.TryGetValue("font-style", out string style))
                face.Italic = style.Equals("italic", StringComparison.OrdinalIgnoreCase) || style.Equals("oblique", StringComparison.OrdinalIgnoreCase);

            try
            {
                face.Data = Convert.FromBase64String(Regex.Replace(data.Groups["data"].Value, @"\s+", string.Empty));
            }
            catch (FormatException)
            {
                return;
            }

            FontFaces.Add(face);
        }

        private void AddRule(string selectorList, string body)
        {
            List<KeyValuePair<string, string>> declarations = ExpandDeclarations(Css.ParseDeclarations(body));
            if (declarations.Count == 0)
                return;

            foreach (string text in Css.SplitTopLevel(selectorList, ','))
            {
                Selector selector = ParseSelector(text.Trim());
                if (selector != null)
                    _rules.Add(new Rule { Selector = selector, Declarations = declarations, Order = _order++ });
            }
        }

        private static Selector ParseSelector(string text)
        {
            if (text.Length == 0 || text.IndexOfAny(new[] { ':', '[', '+', '~', '@' }) >= 0)
                return null;

            Selector selector = new Selector();
            string combinator = " ";

            foreach (string token in Regex.Split(text.Replace(">", " > "), @"\s+").Where(t => t.Length > 0))
            {
                if (token == ">")
                {
                    combinator = ">";
                    continue;
                }

                Match m = CompoundPattern.Match(token);
                if (!m.Success)
                    return null;

                Compound compound = new Compound { CombinatorToPrevious = combinator };
                if (m.Groups["tag"].Success && m.Groups["tag"].Value != "*")
                {
                    compound.Tag = m.Groups["tag"].Value.ToLowerInvariant();
                    selector.Specificity += 1;
                }

                foreach (Match part in Regex.Matches(m.Groups["rest"].Value, @"([.#])([A-Za-z0-9_-]+)"))
                {
                    if (part.Groups[1].Value == "#")
                    {
                        compound.Id = part.Groups[2].Value;
                        selector.Specificity += 100;
                    }
                    else
                    {
                        compound.Classes.Add(part.Groups[2].Value);
                        selector.Specificity += 10;
                    }
                }

                selector.Chain.Add(compound);
                combinator = " ";
            }

            return selector.Chain.Count == 0 ? null : selector;
        }

        private static bool Matches(HtmlNode node, Compound compound)
        {
            if (compound.Tag != null && node.Tag != compound.Tag)
                return false;

            if (compound.Id != null && node.Attr("id") != compound.Id)
                return false;

            foreach (string cssClass in compound.Classes)
            {
                if (!node.HasClass(cssClass))
                    return false;
            }

            return true;
        }

        private static bool Matches(HtmlNode node, Selector selector)
        {
            int index = selector.Chain.Count - 1;
            if (!Matches(node, selector.Chain[index]))
                return false;

            return MatchesAncestors(node, selector, index);
        }

        private static bool MatchesAncestors(HtmlNode node, Selector selector, int index)
        {
            if (index == 0)
                return true;

            string combinator = selector.Chain[index].CombinatorToPrevious;
            Compound previous = selector.Chain[index - 1];

            if (combinator == ">")
            {
                HtmlNode parent = node.Parent;
                return parent != null && Matches(parent, previous) && MatchesAncestors(parent, selector, index - 1);
            }

            for (HtmlNode ancestor = node.Parent; ancestor != null; ancestor = ancestor.Parent)
            {
                if (Matches(ancestor, previous) && MatchesAncestors(ancestor, selector, index - 1))
                    return true;
            }

            return false;
        }

        /// <summary>Expands the shorthands the renderer reads (padding, margin, border, background) into their longhands.</summary>
        private static List<KeyValuePair<string, string>> ExpandDeclarations(Dictionary<string, string> declarations)
        {
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            string[] sides = { "top", "right", "bottom", "left" };

            foreach (KeyValuePair<string, string> declaration in declarations)
            {
                string name = declaration.Key;
                string value = declaration.Value;

                if (name == "padding" || name == "margin")
                {
                    float[] box = Css.BoxValues(value);
                    for (int i = 0; i < 4; i++)
                        result.Add(new KeyValuePair<string, string>(name + "-" + sides[i], box[i].ToString("0.###", CultureInfo.InvariantCulture) + "pt"));
                }
                else if (name == "border")
                {
                    foreach (string side in sides)
                        result.Add(new KeyValuePair<string, string>("border-" + side, value));
                }
                else if (name == "border-width" || name == "border-color" || name == "border-style")
                {
                    // Rare in these templates; applied to all four sides by merging into the side value later.
                    result.Add(declaration);
                }
                else if (name == "background")
                {
                    List<string> tokens = Css.SplitTopLevel(value, ' ');
                    string color = tokens.FirstOrDefault(Css.IsColorToken);
                    result.Add(new KeyValuePair<string, string>("background-color", color ?? "transparent"));

                    string image = tokens.FirstOrDefault(t => t.StartsWith("url(", StringComparison.OrdinalIgnoreCase));
                    if (image != null)
                        result.Add(new KeyValuePair<string, string>("background-image", image));

                    string gradient = tokens.FirstOrDefault(t => t.StartsWith("linear-gradient(", StringComparison.OrdinalIgnoreCase));
                    if (gradient != null)
                        result.Add(new KeyValuePair<string, string>("background-gradient", gradient));
                }
                else
                {
                    result.Add(declaration);
                }
            }

            return result;
        }

        /// <summary>Computes the style of every element: matching rules by specificity and order, then the inline style, with inherited properties folded in.</summary>
        public void Apply(HtmlNode root)
        {
            ApplyNode(root, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        private void ApplyNode(HtmlNode node, Dictionary<string, string> parentStyle)
        {
            Dictionary<string, string> style = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> inherited in parentStyle)
            {
                if (Inherited.Contains(inherited.Key))
                    style[inherited.Key] = inherited.Value;
            }

            if (node.Tag != null && node.Tag != "#root")
            {
                // Browser defaults the templates rely on.
                switch (node.Tag)
                {
                    case "th": style["font-weight"] = "bold"; style["text-align"] = "center"; break;
                    case "b":
                    case "strong": style["font-weight"] = "bold"; break;
                    case "i":
                    case "em": style["font-style"] = "italic"; break;
                }

                foreach (Rule rule in _rules
                    .Where(r => Matches(node, r.Selector))
                    .OrderBy(r => r.Selector.Specificity)
                    .ThenBy(r => r.Order))
                {
                    foreach (KeyValuePair<string, string> declaration in rule.Declarations)
                        SetDeclaration(style, parentStyle, declaration.Key, declaration.Value);
                }

                string inline = node.Attr("style");
                if (!string.IsNullOrWhiteSpace(inline))
                {
                    foreach (KeyValuePair<string, string> declaration in ExpandDeclarations(Css.ParseDeclarations(inline)))
                        SetDeclaration(style, parentStyle, declaration.Key, declaration.Value);
                }

                string dir = node.Attr("dir");
                if (!string.IsNullOrEmpty(dir) && !dir.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    style["direction"] = dir.ToLowerInvariant();
            }

            node.Style = style;

            foreach (HtmlNode child in node.Children)
            {
                if (!child.IsText)
                    ApplyNode(child, style);
            }
        }

        private static void SetDeclaration(Dictionary<string, string> style, Dictionary<string, string> parentStyle, string name, string value)
        {
            if (name == "font-size")
            {
                // em and % are relative to the parent's size.
                string trimmed = value.Trim().ToLowerInvariant();
                float parentSize = Css.Length(parentStyle.TryGetValue("font-size", out string ps) ? ps : null, 12f);
                if (trimmed.EndsWith("em", StringComparison.Ordinal) && float.TryParse(trimmed.Substring(0, trimmed.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float em))
                    value = (parentSize * em).ToString("0.###", CultureInfo.InvariantCulture) + "pt";
                else if (trimmed.EndsWith("%", StringComparison.Ordinal) && float.TryParse(trimmed.Substring(0, trimmed.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
                    value = (parentSize * pct / 100f).ToString("0.###", CultureInfo.InvariantCulture) + "pt";
            }

            style[name] = value;
        }
    }
}
