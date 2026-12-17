using System.Globalization;
using System.Xml;
using Broadside.Layout;

namespace Broadside.Office;

/// <summary>
/// Writes the tables of a layout tree as an Excel workbook (issue #674): each logical table (<see cref="LayoutTree.Tables"/>, its grid
/// from <see cref="LayoutTable.ToGrid"/>) as a worksheet or a block on its page's worksheet, header rows bold and frozen, spans
/// merged, numbers detected.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4.8.3 and §14.8.5.7; ISO/IEC 29500-1 §18 (SpreadsheetML). Cells are written as inline strings or numbers and never
/// as formulas. Bounded (ADR 0021): Excel's limits of 1,048,576 rows, 16,384 columns and 32,767 characters a cell, at most
/// <see cref="MaxSheets"/> worksheets and <see cref="MaxMerges"/> merged ranges a worksheet. Not thread-safe: one instance per export.
/// </remarks>
internal sealed class XlsxWriter
{
    public const int MaxRows = 1_048_576;
    public const int MaxColumns = 16_384;
    public const int MaxCellText = 32_767;
    public const int MaxSheets = 1_000;
    public const int MaxMerges = 4_000;

    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string WorksheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";

    // Cell formats: 0 general, 1 bold, 2 whole percent, 3 percent with two decimals; currency formats follow.
    private const int BoldStyle = 1;
    private const int FirstCurrencyStyle = 4;
    private const int FirstCustomFormat = 164;

    private readonly XlsxSaveOptions _options;
    private readonly ExportReport _report;
    private readonly NumberDetector? _numbers;
    private readonly List<string> _currencyFormats = [];
    private int _replaced;

    public XlsxWriter(LayoutTree tree, XlsxSaveOptions options, ExportReport report)
    {
        _options = options;
        _report = report;
        _numbers = options.DetectNumbers ? new NumberDetector(tree.Root.Language) : null;
    }

    public void Write(LayoutTree tree, Stream stream)
    {
        List<(string Name, List<LayoutTable> Tables)> sheets = Sheets(tree.Tables);
        using (var package = new OpcPackage(stream))
        {
            package.WriteContentTypes(
                [("rels", "application/vnd.openxmlformats-package.relationships+xml"), ("xml", "application/xml")],
                [
                    ("xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"),
                    .. sheets.Select(static (_, index) => ($"xl/worksheets/sheet{index + 1}.xml", WorksheetType)),
                    ("xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"),
                ]);
            package.WriteRelationships("_rels/.rels", [("rId1", OpcPackage.DocumentRelationshipsNamespace + "/officeDocument", "xl/workbook.xml", false)]);
            package.WriteXml("xl/workbook.xml", writer => Workbook(writer, sheets));
            package.WriteRelationships("xl/_rels/workbook.xml.rels",
            [
                .. sheets.Select(static (_, index) => ($"rId{index + 1}", OpcPackage.DocumentRelationshipsNamespace + "/worksheet", $"worksheets/sheet{index + 1}.xml", false)),
                ($"rId{sheets.Count + 1}", OpcPackage.DocumentRelationshipsNamespace + "/styles", "styles.xml", false),
            ]);
            for (int index = 0; index < sheets.Count; index++)
            {
                List<LayoutTable> tables = sheets[index].Tables;
                package.WriteXml($"xl/worksheets/sheet{index + 1}.xml", writer => Worksheet(writer, tables));
            }

            package.WriteXml("xl/styles.xml", Styles);
        }

        if (_replaced > 0)
        {
            _report.Add(OfficeDiagnostics.CharacterReplaced, "characters XML cannot carry replaced with U+FFFD", -1, _replaced);
        }
    }

    /// <summary>The column letters of a zero-based column index: A to Z, AA to ZZ, AAA to XFD.</summary>
    internal static string ColumnName(int column)
    {
        Span<char> letters = stackalloc char[3];
        int length = 0;
        for (int value = column + 1; value > 0; value = (value - 1) / 26)
        {
            letters[length++] = (char)('A' + ((value - 1) % 26));
        }

        letters[..length].Reverse();
        return new string(letters[..length]);
    }

    private static string Reference(int row, int column) => ColumnName(column) + (row + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>How many of the table's first rows are header rows: rows with cells, every one a header cell.</summary>
    private static int HeaderRows(LayoutTable table)
    {
        int count = 0;
        foreach (LayoutNode row in table.Children)
        {
            if (row.Kind != LayoutNodeKind.TableRow)
            {
                continue;
            }

            bool any = false;
            foreach (LayoutNode cell in row.Children)
            {
                if (cell is LayoutTableCell tableCell)
                {
                    if (!tableCell.IsHeader)
                    {
                        return count;
                    }

                    any = true;
                }
            }

            if (!any)
            {
                return count;
            }

            count++;
        }

        return count;
    }

    private List<(string Name, List<LayoutTable> Tables)> Sheets(IReadOnlyList<LayoutTable> tables)
    {
        var sheets = new List<(string Name, List<LayoutTable> Tables)>();
        if (_options.OneSheetPerTable)
        {
            for (int index = 0; index < tables.Count; index++)
            {
                sheets.Add(($"Table {(index + 1).ToString(CultureInfo.InvariantCulture)}", [tables[index]]));
            }
        }
        else
        {
            var byPage = new Dictionary<int, int>();
            foreach (LayoutTable table in tables)
            {
                int page = ExportReport.PageOf(table);
                if (!byPage.TryGetValue(page, out int sheet))
                {
                    sheet = sheets.Count;
                    byPage.Add(page, sheet);
                    sheets.Add((page < 0 ? "Tables" : $"Page {(page + 1).ToString(CultureInfo.InvariantCulture)}", []));
                }

                sheets[sheet].Tables.Add(table);
            }
        }

        if (sheets.Count > MaxSheets)
        {
            foreach ((string _, List<LayoutTable> dropped) in sheets.Skip(MaxSheets))
            {
                foreach (LayoutTable table in dropped)
                {
                    _report.Add(OfficeDiagnostics.LimitExceeded, "tables past the worksheet limit not written", ExportReport.PageOf(table));
                }
            }

            sheets.RemoveRange(MaxSheets, sheets.Count - MaxSheets);
        }

        if (sheets.Count == 0)
        {
            sheets.Add(("Sheet1", []));
        }

        return sheets;
    }

    private static void Workbook(XmlWriter writer, List<(string Name, List<LayoutTable> Tables)> sheets)
    {
        writer.WriteStartElement("workbook", Main);
        writer.WriteAttributeString("xmlns", "r", null, OpcPackage.DocumentRelationshipsNamespace);
        writer.WriteStartElement("sheets", Main);
        for (int index = 0; index < sheets.Count; index++)
        {
            writer.WriteStartElement("sheet", Main);
            writer.WriteAttributeString("name", sheets[index].Name);
            writer.WriteAttributeString("sheetId", (index + 1).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("id", OpcPackage.DocumentRelationshipsNamespace, $"rId{index + 1}");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private void Worksheet(XmlWriter writer, List<LayoutTable> tables)
    {
        // The grids first: the frozen pane comes before the rows, and the merged ranges after them.
        var blocks = new List<(LayoutTable Table, IReadOnlyList<IReadOnlyList<string>> Grid, int HeaderRows, int Top)>(tables.Count);
        int top = 0;
        foreach (LayoutTable table in tables)
        {
            if (top >= MaxRows)
            {
                _report.Add(OfficeDiagnostics.LimitExceeded, "tables past the worksheet row limit not written", ExportReport.PageOf(table));
                continue;
            }

            IReadOnlyList<IReadOnlyList<string>> grid = table.ToGrid();
            blocks.Add((table, grid, Math.Min(HeaderRows(table), grid.Count), top));
            top += grid.Count + 1;
        }

        writer.WriteStartElement("worksheet", Main);
        writer.WriteAttributeString("xmlns", "r", null, OpcPackage.DocumentRelationshipsNamespace);
        if (blocks.Count == 1 && blocks[0].HeaderRows > 0 && blocks[0].HeaderRows < blocks[0].Grid.Count)
        {
            int frozen = blocks[0].HeaderRows;
            writer.WriteStartElement("sheetViews", Main);
            writer.WriteStartElement("sheetView", Main);
            writer.WriteAttributeString("workbookViewId", "0");
            writer.WriteStartElement("pane", Main);
            writer.WriteAttributeString("ySplit", frozen.ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("topLeftCell", Reference(frozen, 0));
            writer.WriteAttributeString("activePane", "bottomLeft");
            writer.WriteAttributeString("state", "frozen");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        writer.WriteStartElement("sheetData", Main);
        var merges = new List<(int Top, int Left, int Bottom, int Right)>();
        foreach ((LayoutTable table, IReadOnlyList<IReadOnlyList<string>> grid, int headerRows, int first) in blocks)
        {
            Rows(writer, table, grid, headerRows, first);
            Merges(table, grid, first, merges);
        }

        writer.WriteEndElement();
        if (merges.Count > 0)
        {
            writer.WriteStartElement("mergeCells", Main);
            writer.WriteAttributeString("count", merges.Count.ToString(CultureInfo.InvariantCulture));
            foreach ((int mergeTop, int left, int bottom, int right) in merges)
            {
                writer.WriteStartElement("mergeCell", Main);
                writer.WriteAttributeString("ref", Reference(mergeTop, left) + ":" + Reference(bottom, right));
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private void Rows(XmlWriter writer, LayoutTable table, IReadOnlyList<IReadOnlyList<string>> grid, int headerRows, int first)
    {
        int page = ExportReport.PageOf(table);
        int rows = Math.Min(grid.Count, MaxRows - first);
        if (rows < grid.Count)
        {
            _report.Add(OfficeDiagnostics.LimitExceeded, "table rows past the worksheet row limit not written", page, grid.Count - rows);
        }

        for (int row = 0; row < rows; row++)
        {
            IReadOnlyList<string> fields = grid[row];
            int columns = Math.Min(fields.Count, MaxColumns);
            if (row == 0 && columns < fields.Count)
            {
                _report.Add(OfficeDiagnostics.LimitExceeded, "table columns past the worksheet column limit not written", page, fields.Count - columns);
            }

            writer.WriteStartElement("row", Main);
            writer.WriteAttributeString("r", (first + row + 1).ToString(CultureInfo.InvariantCulture));
            bool header = row < headerRows;
            for (int column = 0; column < columns; column++)
            {
                string text = fields[column];
                if (text.Length == 0)
                {
                    continue;
                }

                writer.WriteStartElement("c", Main);
                writer.WriteAttributeString("r", Reference(first + row, column));
                if (!header && _numbers is not null && _numbers.TryRead(text, out CellNumber number))
                {
                    int style = Style(number);
                    if (style != 0)
                    {
                        writer.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
                    }

                    writer.WriteElementString("v", Main, number.Value.ToString("R", CultureInfo.InvariantCulture));
                }
                else
                {
                    if (header)
                    {
                        writer.WriteAttributeString("s", BoldStyle.ToString(CultureInfo.InvariantCulture));
                    }

                    // An inline string: never a formula, whatever the text starts with.
                    writer.WriteAttributeString("t", "inlineStr");
                    if (text.Length > MaxCellText)
                    {
                        _report.Add(OfficeDiagnostics.LimitExceeded, "cell texts cut to 32,767 characters", page);
                        text = text[..(char.IsHighSurrogate(text[MaxCellText - 1]) ? MaxCellText - 1 : MaxCellText)];
                    }

                    writer.WriteStartElement("is", Main);
                    writer.WriteStartElement("t", Main);
                    if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
                    {
                        writer.WriteAttributeString("xml", "space", null, "preserve");
                    }

                    writer.WriteString(XmlText.Clean(text, ref _replaced));
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }
    }

    /// <summary>The merged ranges of the cells of the table's first part that span rows or columns, clipped to the grid; a range overlapping one before it is skipped.</summary>
    private void Merges(LayoutTable table, IReadOnlyList<IReadOnlyList<string>> grid, int first, List<(int Top, int Left, int Bottom, int Right)> merges)
    {
        int rows = Math.Min(grid.Count, MaxRows - first);
        int columns = grid.Count == 0 ? 0 : Math.Min(grid[0].Count, MaxColumns);
        int partRows = Math.Min(table.RowCount, rows);
        int start = merges.Count;
        foreach (LayoutNode row in table.Children)
        {
            foreach (LayoutNode node in row.Children)
            {
                if (node is not LayoutTableCell { Row: >= 0, Column: >= 0 } cell || (cell.RowSpan <= 1 && cell.ColumnSpan <= 1)
                    || cell.Row >= partRows || cell.Column >= columns)
                {
                    continue;
                }

                int bottom = Math.Min(cell.Row + cell.RowSpan, partRows) - 1;
                int right = (int)Math.Min((long)cell.Column + cell.ColumnSpan, columns) - 1;
                if (bottom == cell.Row && right == cell.Column)
                {
                    continue;
                }

                (int Top, int Left, int Bottom, int Right) range = (first + cell.Row, cell.Column, first + bottom, right);
                bool overlaps = false;
                for (int index = start; index < merges.Count && !overlaps; index++)
                {
                    (int t, int l, int b, int r) = merges[index];
                    overlaps = range.Top <= b && range.Bottom >= t && range.Left <= r && range.Right >= l;
                }

                if (overlaps)
                {
                    continue;
                }

                if (merges.Count >= MaxMerges)
                {
                    _report.Add(OfficeDiagnostics.LimitExceeded, "spanning cells past the merged-range limit left unmerged", ExportReport.PageOf(table));
                    return;
                }

                merges.Add(range);
            }
        }
    }

    private int Style(CellNumber number)
    {
        switch (number.Kind)
        {
            case CellNumberKind.Percent:
                return number.Decimals == 0 ? 2 : 3;
            case CellNumberKind.Currency:
                string symbol = "\"" + number.Symbol + "\"";
                string digits = "#,##0" + (number.Decimals > 0 ? "." + new string('0', Math.Min(number.Decimals, 10)) : string.Empty);
                string code = number.SymbolAfter ? digits + symbol : symbol + digits;
                int index = _currencyFormats.IndexOf(code);
                if (index < 0)
                {
                    index = _currencyFormats.Count;
                    _currencyFormats.Add(code);
                }

                return FirstCurrencyStyle + index;
            default:
                return 0;
        }
    }

    private void Styles(XmlWriter writer)
    {
        writer.WriteStartElement("styleSheet", Main);
        if (_currencyFormats.Count > 0)
        {
            writer.WriteStartElement("numFmts", Main);
            writer.WriteAttributeString("count", _currencyFormats.Count.ToString(CultureInfo.InvariantCulture));
            for (int index = 0; index < _currencyFormats.Count; index++)
            {
                writer.WriteStartElement("numFmt", Main);
                writer.WriteAttributeString("numFmtId", (FirstCustomFormat + index).ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("formatCode", XmlText.Clean(_currencyFormats[index], ref _replaced));
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteStartElement("fonts", Main);
        writer.WriteAttributeString("count", "2");
        Font(writer, bold: false);
        Font(writer, bold: true);
        writer.WriteEndElement();

        writer.WriteStartElement("fills", Main);
        writer.WriteAttributeString("count", "2");
        foreach (string pattern in (ReadOnlySpan<string>)["none", "gray125"])
        {
            writer.WriteStartElement("fill", Main);
            writer.WriteStartElement("patternFill", Main);
            writer.WriteAttributeString("patternType", pattern);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        writer.WriteEndElement();

        writer.WriteStartElement("borders", Main);
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("border", Main);
        foreach (string side in (ReadOnlySpan<string>)["left", "right", "top", "bottom", "diagonal"])
        {
            writer.WriteElementString(side, Main, string.Empty);
        }

        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteStartElement("cellStyleXfs", Main);
        writer.WriteAttributeString("count", "1");
        Format(writer, numberFormat: 0, font: 0, inStyle: false);
        writer.WriteEndElement();

        writer.WriteStartElement("cellXfs", Main);
        writer.WriteAttributeString("count", (FirstCurrencyStyle + _currencyFormats.Count).ToString(CultureInfo.InvariantCulture));
        Format(writer, numberFormat: 0, font: 0, inStyle: true);
        Format(writer, numberFormat: 0, font: 1, inStyle: true);
        Format(writer, numberFormat: 9, font: 0, inStyle: true);
        Format(writer, numberFormat: 10, font: 0, inStyle: true);
        for (int index = 0; index < _currencyFormats.Count; index++)
        {
            Format(writer, FirstCustomFormat + index, font: 0, inStyle: true);
        }

        writer.WriteEndElement();

        writer.WriteStartElement("cellStyles", Main);
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("cellStyle", Main);
        writer.WriteAttributeString("name", "Normal");
        writer.WriteAttributeString("xfId", "0");
        writer.WriteAttributeString("builtinId", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteEndElement();
    }

    private static void Font(XmlWriter writer, bool bold)
    {
        writer.WriteStartElement("font", Main);
        if (bold)
        {
            writer.WriteElementString("b", Main, string.Empty);
        }

        writer.WriteStartElement("sz", Main);
        writer.WriteAttributeString("val", "11");
        writer.WriteEndElement();
        writer.WriteStartElement("name", Main);
        writer.WriteAttributeString("val", "Calibri");
        writer.WriteEndElement();
        writer.WriteStartElement("family", Main);
        writer.WriteAttributeString("val", "2");
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void Format(XmlWriter writer, int numberFormat, int font, bool inStyle)
    {
        writer.WriteStartElement("xf", Main);
        writer.WriteAttributeString("numFmtId", numberFormat.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fontId", font.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fillId", "0");
        writer.WriteAttributeString("borderId", "0");
        if (inStyle)
        {
            writer.WriteAttributeString("xfId", "0");
            if (numberFormat != 0)
            {
                writer.WriteAttributeString("applyNumberFormat", "1");
            }

            if (font != 0)
            {
                writer.WriteAttributeString("applyFont", "1");
            }
        }

        writer.WriteEndElement();
    }
}
