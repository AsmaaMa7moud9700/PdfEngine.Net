using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NHCI.PdfEngine
{
    internal sealed partial class PdfDocumentBuilder
    {
        /// <summary>True when the document has no bands: it is then laid out as a simple flowing document (headings, paragraphs, tables).</summary>
        private bool _flowDocument;

        private const string FlowDocumentDefaults =
            "h1{font-size:24pt;font-weight:bold;}h2{font-size:18pt;font-weight:bold;}h3{font-size:14pt;font-weight:bold;}" +
            "h4{font-size:12pt;font-weight:bold;}h5{font-size:10pt;font-weight:bold;}h6{font-size:9pt;font-weight:bold;}";

        private static readonly Regex ExternalFontFace = new Regex(@"@font-face\s*\{[^}]*url\(\s*['""]?(?!data:)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Finds HTML/CSS this engine does not honour, so the caller learns about it instead of getting a quietly different layout.</summary>
        private void Diagnose()
        {
            Dictionary<string, int> found = new Dictionary<string, int>();
            void Add(string problem)
            {
                found.TryGetValue(problem, out int count);
                found[problem] = count + 1;
            }

            if (_flowDocument)
                Add("no report bands found: laid out as a simple flowing document (headings, paragraphs, tables); absolute-positioned designs should use .band / .rpt-header / .rpt-footer");

            foreach (HtmlNode node in _root.Descendants().Where(n => !n.IsText))
            {
                string tag = "<" + node.Tag + ">";
                string display = node.Get("display");
                if (!IsAbsolute(node) && display != null && (display.Contains("flex") || display.Contains("grid")))
                    Add("display:" + display + " on " + tag + " is not supported (its children are laid out as normal flow)");

                string cssFloat = node.Get("float");
                if (cssFloat == "left" || cssFloat == "right")
                    Add("float:" + cssFloat + " on " + tag + " is not supported");

                string position = node.Get("position");
                if (position == "fixed" || position == "sticky")
                    Add("position:" + position + " on " + tag + " is not supported");

                if (node.Tag == "script")
                    Add("<script> is ignored (no JavaScript)");

                if (node.Tag == "img")
                {
                    string src = node.Attr("src");
                    if (src != null && !src.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        Add("external image '" + (src.Length > 60 ? src.Substring(0, 60) + "..." : src) + "' is not loaded; use a data: URI");
                }

                if (node.Tag == "style" && node.RawContent != null && ExternalFontFace.IsMatch(node.RawContent))
                    Add("@font-face with an external url() is not loaded; use a data: URI");
            }

            foreach (KeyValuePair<string, int> problem in found)
                _warnings.Add(problem.Value > 1 ? problem.Key + " (" + problem.Value + " elements)" : problem.Key);
        }

        private void ReportWarnings()
        {
            if (_output == null || _warnings.Count == 0)
                return;

            foreach (string warning in _warnings)
                _output.Warnings.Add(warning);

            // The flowing-document notice is informational; everything else means the layout will differ.
            List<string> serious = _warnings.Where(w => !w.StartsWith("no report bands", StringComparison.Ordinal)).ToList();
            if (_output.Strict && (serious.Count > 0 || _flowDocument))
                throw new UnsupportedHtmlException(_warnings);
        }

        /// <summary>Lays out a plain document top to bottom: tables as tables, everything else as blocks of text.</summary>
        private void LayoutFlowNode(HtmlNode node)
        {
            foreach (HtmlNode child in node.Elements())
            {
                if (child.Tag == "style" || child.Tag == "script" || child.Tag == "head" || child.Tag == "title" || child.Tag == "meta")
                    continue;

                if (child.Tag == "table")
                {
                    LayoutTable(child, _page.MarginLeft);
                    _y += 8f;
                }
                else if (child.Descendants().Any(d => d.Tag == "table"))
                {
                    LayoutFlowNode(child);
                }
                else
                {
                    float before = _y;
                    LayoutFlowBlock(child, _page.MarginLeft);
                    if (_y > before)
                        _y += 6f;
                }
            }
        }
    }
}
