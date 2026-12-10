using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace NHCI.PdfEngine
{
    /// <summary>A node of the small DOM the PDF renderer works on: an element (Tag set) or a text run (Tag null).</summary>
    internal sealed class HtmlNode
    {
        public string Tag;
        public string Text;
        public string RawContent;
        public HtmlNode Parent;
        public readonly Dictionary<string, string> Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<HtmlNode> Children = new List<HtmlNode>();

        /// <summary>Computed style (inherited values folded in); filled by <see cref="StyleSheet.Apply"/>.</summary>
        public Dictionary<string, string> Style = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool IsText => Tag == null;

        public string Attr(string name) => Attributes.TryGetValue(name, out string value) ? value : null;

        public bool HasClass(string cssClass)
        {
            string value = Attr("class");
            if (string.IsNullOrEmpty(value))
                return false;

            return value.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Contains(cssClass, StringComparer.Ordinal);
        }

        public IEnumerable<HtmlNode> Elements() => Children.Where(c => !c.IsText);

        public IEnumerable<HtmlNode> Descendants()
        {
            foreach (HtmlNode child in Children)
            {
                yield return child;
                foreach (HtmlNode nested in child.Descendants())
                    yield return nested;
            }
        }

        public string InnerText()
        {
            if (IsText)
                return Text;

            StringBuilder sb = new StringBuilder();
            foreach (HtmlNode child in Children)
                sb.Append(child.InnerText());
            return sb.ToString();
        }

        public string Get(string property, string fallback = null) => Style.TryGetValue(property, out string v) ? v : fallback;
    }

    /// <summary>
    /// A tolerant HTML tokenizer. The report templates are generated and well formed, so this only has to
    /// cope with: comments, a doctype, void elements, raw-text elements (style, script, template, svg)
    /// and attribute values with or without quotes.
    /// </summary>
    internal static class HtmlParser
    {
        private static readonly HashSet<string> VoidTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "meta", "img", "col", "br", "link", "input", "hr", "base", "wbr", "source", "area", "param", "track"
        };

        private static readonly HashSet<string> RawTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "style", "script", "template", "svg"
        };

        public static HtmlNode Parse(string html)
        {
            HtmlNode root = new HtmlNode { Tag = "#root" };
            HtmlNode current = root;
            int i = 0;
            int n = html.Length;

            while (i < n)
            {
                if (html[i] == '<')
                {
                    if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
                    {
                        int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                        i = end < 0 ? n : end + 3;
                        continue;
                    }

                    if (i + 1 < n && (html[i + 1] == '!' || html[i + 1] == '?'))
                    {
                        int end = html.IndexOf('>', i);
                        i = end < 0 ? n : end + 1;
                        continue;
                    }

                    if (i + 1 < n && html[i + 1] == '/')
                    {
                        int end = html.IndexOf('>', i);
                        if (end < 0)
                            break;

                        string name = html.Substring(i + 2, end - i - 2).Trim().ToLowerInvariant();
                        for (HtmlNode walk = current; walk != null && walk != root; walk = walk.Parent)
                        {
                            if (walk.Tag == name)
                            {
                                current = walk.Parent;
                                break;
                            }
                        }

                        i = end + 1;
                        continue;
                    }

                    if (i + 1 < n && char.IsLetter(html[i + 1]))
                    {
                        i = ParseElement(html, i, ref current);
                        continue;
                    }
                }

                int next = html.IndexOf('<', i + 1);
                if (next < 0)
                    next = n;

                string text = html.Substring(i, next - i);
                AddText(current, text);
                i = next;
            }

            return root;
        }

        private static int ParseElement(string html, int start, ref HtmlNode current)
        {
            int n = html.Length;
            int i = start + 1;
            int nameStart = i;
            while (i < n && !char.IsWhiteSpace(html[i]) && html[i] != '>' && html[i] != '/')
                i++;

            HtmlNode node = new HtmlNode { Tag = html.Substring(nameStart, i - nameStart).ToLowerInvariant(), Parent = current };
            bool selfClosing = false;

            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(html[i]))
                    i++;

                if (i >= n)
                    break;

                if (html[i] == '>')
                {
                    i++;
                    break;
                }

                if (html[i] == '/')
                {
                    selfClosing = true;
                    i++;
                    continue;
                }

                int attrStart = i;
                while (i < n && !char.IsWhiteSpace(html[i]) && html[i] != '=' && html[i] != '>' && html[i] != '/')
                    i++;

                string attrName = html.Substring(attrStart, i - attrStart).ToLowerInvariant();
                string attrValue = string.Empty;

                while (i < n && char.IsWhiteSpace(html[i]))
                    i++;

                if (i < n && html[i] == '=')
                {
                    i++;
                    while (i < n && char.IsWhiteSpace(html[i]))
                        i++;

                    if (i < n && (html[i] == '"' || html[i] == '\''))
                    {
                        char quote = html[i];
                        int valueEnd = html.IndexOf(quote, i + 1);
                        if (valueEnd < 0)
                            valueEnd = n;
                        attrValue = html.Substring(i + 1, valueEnd - i - 1);
                        i = Math.Min(n, valueEnd + 1);
                    }
                    else
                    {
                        int valueStart = i;
                        while (i < n && !char.IsWhiteSpace(html[i]) && html[i] != '>')
                            i++;
                        attrValue = html.Substring(valueStart, i - valueStart);
                    }
                }

                if (attrName.Length > 0)
                    node.Attributes[attrName] = WebUtility.HtmlDecode(attrValue);
            }

            current.Children.Add(node);

            if (VoidTags.Contains(node.Tag) || selfClosing)
                return i;

            if (RawTags.Contains(node.Tag))
            {
                string closing = "</" + node.Tag;
                int end = html.IndexOf(closing, i, StringComparison.OrdinalIgnoreCase);
                if (end < 0)
                    end = n;

                node.RawContent = html.Substring(i, end - i);
                int close = html.IndexOf('>', end);
                return close < 0 ? n : close + 1;
            }

            current = node;
            return i;
        }

        private static void AddText(HtmlNode parent, string text)
        {
            if (text.Length == 0)
                return;

            parent.Children.Add(new HtmlNode { Text = WebUtility.HtmlDecode(text), Parent = parent });
        }
    }
}
