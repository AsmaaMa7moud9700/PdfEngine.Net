using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NHCI.PdfEngine
{
    internal sealed partial class PdfDocumentBuilder
    {
        private sealed class CellLayout
        {
            public HtmlNode Node;
            public float Offset;    // distance from the table's left edge
            public float Width;
            public float ContentHeight;
            public List<ParagraphModel> Paragraphs;
        }

        private sealed class RowLayout
        {
            public HtmlNode Node;
            public float Height;
            public List<CellLayout> Cells = new List<CellLayout>();
        }

        /// <summary>
        /// Lays out a fixed-layout table at the cursor. Rows never split across pages; when a row does not fit,
        /// a new page starts and the table's thead rows are repeated first.
        /// </summary>
        private void LayoutTable(HtmlNode table, float baseX)
        {
            float x = baseX + Css.Length(table.Get("margin-left"));
            List<float> columns = ColumnWidths(table);

            HtmlNode thead = table.Elements().FirstOrDefault(n => n.Tag == "thead");
            HtmlNode tfoot = table.Elements().FirstOrDefault(n => n.Tag == "tfoot");
            List<HtmlNode> bodyRows = new List<HtmlNode>();
            foreach (HtmlNode child in table.Elements())
            {
                if (child.Tag == "tbody")
                    bodyRows.AddRange(child.Elements().Where(n => n.Tag == "tr"));
                else if (child.Tag == "tr")
                    bodyRows.Add(child);
            }

            List<RowLayout> head = thead == null ? new List<RowLayout>() : thead.Elements().Where(n => n.Tag == "tr").Select(r => MeasureRow(r, columns)).ToList();

            DrawRows(head, x);

            foreach (HtmlNode tr in bodyRows)
            {
                RowLayout row = MeasureRow(tr, columns);
                if (_y + row.Height > _contentBottom + Epsilon && _y > _contentTop + Epsilon)
                {
                    NewPage();
                    DrawRows(head, x);
                }

                DrawRow(row, x);
            }

            if (tfoot != null)
            {
                foreach (HtmlNode tr in tfoot.Elements().Where(n => n.Tag == "tr"))
                {
                    RowLayout row = MeasureRow(tr, columns);
                    if (_y + row.Height > _contentBottom + Epsilon && _y > _contentTop + Epsilon)
                    {
                        NewPage();
                        DrawRows(head, x);
                    }

                    DrawRow(row, x);
                }
            }
        }

        private List<float> ColumnWidths(HtmlNode table)
        {
            List<float> widths = new List<float>();
            HtmlNode group = table.Elements().FirstOrDefault(n => n.Tag == "colgroup");
            IEnumerable<HtmlNode> cols = group != null ? group.Elements().Where(n => n.Tag == "col") : table.Elements().Where(n => n.Tag == "col");

            foreach (HtmlNode col in cols)
            {
                int span = int.TryParse(col.Attr("span"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) && s > 0 ? s : 1;
                for (int i = 0; i < span; i++)
                    widths.Add(Css.Length(col.Get("width")));
            }

            if (widths.Count > 0 && widths.All(w => w > 0))
                return widths;

            // No usable colgroup: share the table width (or the page) equally between the first row's columns.
            HtmlNode firstRow = table.Descendants().FirstOrDefault(n => n.Tag == "tr");
            int count = firstRow == null ? 1 : Math.Max(1, firstRow.Elements().Where(n => n.Tag == "td" || n.Tag == "th").Sum(CellSpan));
            float total = Css.Length(table.Get("width"), _page.Width - _page.MarginLeft - _page.MarginRight);
            return Enumerable.Repeat(total / count, count).ToList();
        }

        private static int CellSpan(HtmlNode cell) =>
            int.TryParse(cell.Attr("colspan"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int span) && span > 0 ? span : 1;

        private RowLayout MeasureRow(HtmlNode tr, List<float> columns)
        {
            RowLayout row = new RowLayout { Node = tr };
            float offset = 0;
            int column = 0;
            float height = Css.Length(tr.Get("height"));

            foreach (HtmlNode cell in tr.Elements().Where(n => n.Tag == "td" || n.Tag == "th"))
            {
                int span = CellSpan(cell);
                float width = 0;
                for (int i = 0; i < span; i++)
                    width += column + i < columns.Count ? columns[column + i] : 0;

                float[] pad = Padding(cell);
                float contentWidth = Math.Max(1f, width - pad[1] - pad[3]);
                List<ParagraphModel> paragraphs = CollectParagraphs(cell);
                float textHeight = MeasureParagraphs(paragraphs, contentWidth);

                HtmlNode image = cell.Descendants().FirstOrDefault(n => n.Tag == "img");
                if (image != null && paragraphs.Count == 0)
                    textHeight = Css.Length(image.Get("height"));

                float borders = (BorderOf(cell, "top").Visible ? BorderOf(cell, "top").Width : 0)
                                + (BorderOf(cell, "bottom").Visible ? BorderOf(cell, "bottom").Width : 0);

                CellLayout layout = new CellLayout
                {
                    Node = cell,
                    Offset = offset,
                    Width = width,
                    Paragraphs = paragraphs,
                    ContentHeight = textHeight
                };

                row.Cells.Add(layout);
                height = Math.Max(height, textHeight + pad[0] + pad[2] + borders / 2f);

                offset += width;
                column += span;
            }

            row.Height = height;
            return row;
        }

        private void DrawRows(List<RowLayout> rows, float x)
        {
            foreach (RowLayout row in rows)
                DrawRow(row, x);
        }

        private void DrawRow(RowLayout row, float x)
        {
            float top = _y;
            float rowWidth = row.Cells.Sum(c => c.Width);
            PaintBackground(row.Node, x, top, rowWidth, row.Height);

            foreach (CellLayout cell in row.Cells)
            {
                float cx = x + cell.Offset;
                PaintBackground(cell.Node, cx, top, cell.Width, row.Height);
                PaintBorders(cell.Node, cx, top, cell.Width, row.Height, collapsed: true);

                float[] pad = Padding(cell.Node);
                float available = row.Height - pad[0] - pad[2];
                float offset = 0;
                string vertical = cell.Node.Get("vertical-align") ?? "top";
                if (vertical == "middle")
                    offset = Math.Max(0f, (available - cell.ContentHeight) / 2f);
                else if (vertical == "bottom")
                    offset = Math.Max(0f, available - cell.ContentHeight);

                HtmlNode image = cell.Node.Descendants().FirstOrDefault(n => n.Tag == "img");
                if (image != null && cell.Paragraphs.Count == 0)
                {
                    DrawImage(image, cx + pad[3], top + pad[0] + offset, Css.Length(image.Get("width"), cell.Width - pad[1] - pad[3]), cell.ContentHeight);
                    continue;
                }

                DrawParagraphs(cell.Paragraphs, cx + pad[3], top + pad[0] + offset, Math.Max(1f, cell.Width - pad[1] - pad[3]));
            }

            _y += row.Height;
        }
    }
}
