using System;
using System.IO;
using System.Text;

namespace NHCI.PdfEngine.Tests
{
    /// <summary>Loads the sample HTML documents (Samples/*.html), filling the font and the table rows.</summary>
    internal static class SampleDocuments
    {
        public static string Html(string name, int rows = 70)
        {
            string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name + ".html"), Encoding.UTF8);
            bool arabic = name.EndsWith("-ar", StringComparison.Ordinal);

            StringBuilder body = new StringBuilder();
            for (int i = 1; i <= rows; i++)
            {
                string description = arabic ? "وحدة عقارية رقم " + i : "Service item number " + i;
                body.Append("<tr style=\"height:0.28in\">")
                    .Append(Cell(i.ToString(), "center")).Append(Cell(description, arabic ? "right" : "left"))
                    .Append(Cell("1", "center")).Append(Cell("1,000.00", "center")).Append(Cell("1,000.00", "center"))
                    .Append("</tr>");
            }

            string fontFace = "@font-face{font-family:Plex;src:url(data:font/ttf;base64,"
                + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "IBMPlexSansArabic-Medium.ttf"))) + ");}";
            return html.Replace("{{FONT_FACE}}", fontFace).Replace("{{ROWS}}", body.ToString());
        }

        private static string Cell(string text, string align) =>
            "<td style=\"border:1pt solid #CCCCCC;padding:2pt 2pt 2pt 2pt;\"><div class=\"ct\"><p dir=\"auto\" style=\"text-align:" + align + ";\">" + text + "</p></div></td>";
    }
}
