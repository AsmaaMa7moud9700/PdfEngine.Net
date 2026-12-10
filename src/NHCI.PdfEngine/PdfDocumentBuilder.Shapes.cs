using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using NHCI.PdfEngine.Native;

namespace NHCI.PdfEngine
{
    internal sealed partial class PdfDocumentBuilder
    {
        private static readonly Regex GradientColor = new Regex(@"#[0-9a-fA-F]{3,8}|rgb\([^)]*\)", RegexOptions.Compiled);
        private static readonly Regex SvgPathTag = new Regex(@"<path\s+(?<attrs>[^>]*?)/?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SvgAttribute = new Regex("(?<name>[\\w-]+)\\s*=\\s*\"(?<value>[^\"]*)\"", RegexOptions.Compiled);
        private static readonly Regex SvgToken = new Regex(@"[MLmlZz]|-?\d*\.?\d+", RegexOptions.Compiled);

        /// <summary>A top-to-bottom linear-gradient background, approximated by a two-colour axial shading (first and last stop).</summary>
        private bool PaintGradient(HtmlNode node, float x, float y, float w, float h)
        {
            string gradient = node.Get("background-gradient");
            if (string.IsNullOrEmpty(gradient) || w <= 0 || h <= 0)
                return false;

            MatchCollection colors = GradientColor.Matches(gradient);
            if (colors.Count < 2)
                return false;

            PdfColor? from = Css.Color(colors[0].Value);
            PdfColor? to = Css.Color(colors[colors.Count - 1].Value);
            if (from == null || to == null)
                return false;

            _canvas.FillAxialGradient(x, PdfY(y + h), w, h, x, PdfY(y), x, PdfY(y + h), from.Value, to.Value);
            return true;
        }

        /// <summary>A box with a uniform border and border-radius (the status pill).</summary>
        private void PaintRounded(HtmlNode node, float x, float y, float w, float h, float radius)
        {
            radius = Math.Min(radius, Math.Min(w, h) / 2f);
            PdfColor? fill = Css.Color(node.Get("background-color"));
            Css.BorderSide border = BorderOf(node, "top");
            float inset = border.Visible ? border.Width / 2f : 0f;

            _canvas.Save();
            _canvas.RoundedRectangle(x + inset, PdfY(y + h) + inset, w - 2 * inset, h - 2 * inset, Math.Max(0f, radius - inset));

            if (fill != null && border.Visible)
            {
                _canvas.FillColor(fill.Value);
                _canvas.StrokeColor(border.Color.Value);
                _canvas.LineWidth(border.Width);
                _canvas.FillAndStroke();
            }
            else if (fill != null)
            {
                _canvas.FillColor(fill.Value);
                _canvas.Fill();
            }
            else if (border.Visible)
            {
                _canvas.StrokeColor(border.Color.Value);
                _canvas.LineWidth(border.Width);
                _canvas.Stroke();
            }
            else
            {
                _canvas.EndPath();
            }

            _canvas.Restore();
        }

        /// <summary>The few stroked paths (M / L / l) the templates use for icons, scaled from the viewBox into the box.</summary>
        private void DrawSvg(HtmlNode svg, float x, float y, float w, float h)
        {
            if (string.IsNullOrEmpty(svg.RawContent) || w <= 0 || h <= 0)
                return;

            float viewW = 24f, viewH = 24f;
            string viewBox = svg.Attr("viewbox");
            if (!string.IsNullOrWhiteSpace(viewBox))
            {
                string[] parts = viewBox.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 4)
                {
                    viewW = float.Parse(parts[2], CultureInfo.InvariantCulture);
                    viewH = float.Parse(parts[3], CultureInfo.InvariantCulture);
                }
            }

            float sx = w / viewW, sy = h / viewH;

            foreach (Match path in SvgPathTag.Matches(svg.RawContent))
            {
                Dictionary<string, string> attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match a in SvgAttribute.Matches(path.Groups["attrs"].Value))
                    attrs[a.Groups["name"].Value] = a.Groups["value"].Value;

                if (!attrs.TryGetValue("d", out string d))
                    continue;

                PdfColor? stroke = attrs.TryGetValue("stroke", out string strokeValue) ? Css.Color(strokeValue) : null;
                if (stroke == null)
                    continue;

                float strokeWidth = attrs.TryGetValue("stroke-width", out string sw) ? float.Parse(sw, CultureInfo.InvariantCulture) * Math.Min(sx, sy) : 1f;

                _canvas.Save();
                _canvas.StrokeColor(stroke.Value);
                _canvas.LineWidth(strokeWidth);
                _canvas.LineCap(1);
                _canvas.LineJoin(1);

                List<string> tokens = new List<string>();
                foreach (Match t in SvgToken.Matches(d))
                    tokens.Add(t.Value);

                float cx = 0, cy = 0;
                char command = 'M';
                for (int i = 0; i < tokens.Count;)
                {
                    if (char.IsLetter(tokens[i][0]))
                    {
                        command = tokens[i][0];
                        i++;
                        if (command == 'Z' || command == 'z')
                        {
                            _canvas.ClosePath();
                            continue;
                        }
                    }

                    if (i + 1 >= tokens.Count)
                        break;

                    float px = float.Parse(tokens[i], CultureInfo.InvariantCulture);
                    float py = float.Parse(tokens[i + 1], CultureInfo.InvariantCulture);
                    i += 2;

                    bool relative = char.IsLower(command);
                    cx = relative ? cx + px : px;
                    cy = relative ? cy + py : py;

                    float ox = x + cx * sx, oy = PdfY(y + cy * sy);
                    if (char.ToUpperInvariant(command) == 'M')
                    {
                        _canvas.MoveTo(ox, oy);
                        command = relative ? 'l' : 'L';
                    }
                    else
                    {
                        _canvas.LineTo(ox, oy);
                    }
                }

                _canvas.Stroke();
                _canvas.Restore();
            }
        }
    }
}
