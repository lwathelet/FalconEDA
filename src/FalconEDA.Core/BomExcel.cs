using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace FalconEDA.Core;

/// <summary>
/// Writes the bill of materials as an Excel workbook (.xlsx): a header in bold that stays in view, a filter on
/// every column, quantities as numbers, column widths to fit, DNP lines in grey, and the schematic's name and the
/// date above the table. Written directly in the Office Open XML format, so nothing else is needed to make it.
/// </summary>
public static class BomExcel
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    // Cell styles (see the styles part): 0 normal, 1 bold header, 2 grey (DNP), 3 bold title.
    private const int Normal = 0, Header = 1, Grey = 2, Title = 3;

    public static void Write(IReadOnlyList<BomRow> rows, Stream stream, string title)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        void Part(string path, XDocument document)
        {
            using var entry = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
            using var writer = System.Xml.XmlWriter.Create(entry, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false) });
            document.Save(writer);
        }

        Part("[Content_Types].xml", new XDocument(new XElement(ContentTypes + "Types",
            new XElement(ContentTypes + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypes + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ContentTypes + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(ContentTypes + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")),
            new XElement(ContentTypes + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")))));

        Part("_rels/.rels", new XDocument(new XElement(PackageRelationships + "Relationships",
            new XElement(PackageRelationships + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"), new XAttribute("Target", "xl/workbook.xml")))));

        Part("xl/_rels/workbook.xml.rels", new XDocument(new XElement(PackageRelationships + "Relationships",
            new XElement(PackageRelationships + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"), new XAttribute("Target", "worksheets/sheet1.xml")),
            new XElement(PackageRelationships + "Relationship", new XAttribute("Id", "rId2"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"), new XAttribute("Target", "styles.xml")))));

        // The table starts on row 3, under the title; the filter covers it.
        const int headerRow = 3;
        var lastRow = headerRow + rows.Count;
        var lastColumn = ColumnName(Bom.Columns.Length - 1);
        Part("xl/workbook.xml", new XDocument(new XElement(Main + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", Relationships),
            new XElement(Main + "sheets", new XElement(Main + "sheet", new XAttribute("name", "BOM"), new XAttribute("sheetId", 1), new XAttribute(Relationships + "id", "rId1"))),
            new XElement(Main + "definedNames", new XElement(Main + "definedName",
                new XAttribute("name", "_xlnm._FilterDatabase"), new XAttribute("localSheetId", 0), new XAttribute("hidden", 1),
                $"BOM!$A${headerRow}:${lastColumn}${lastRow}")))));

        Part("xl/styles.xml", new XDocument(new XElement(Main + "styleSheet",
            new XElement(Main + "fonts", new XAttribute("count", 3),
                Font(bold: false, color: null), Font(bold: true, color: null), Font(bold: false, color: "FF808080")),
            new XElement(Main + "fills", new XAttribute("count", 3),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "none"))),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "gray125"))),
                new XElement(Main + "fill", new XElement(Main + "patternFill", new XAttribute("patternType", "solid"),
                    new XElement(Main + "fgColor", new XAttribute("rgb", "FFE9ECEF")), new XElement(Main + "bgColor", new XAttribute("indexed", 64))))),
            new XElement(Main + "borders", new XAttribute("count", 2),
                new XElement(Main + "border", new XElement(Main + "left"), new XElement(Main + "right"), new XElement(Main + "top"), new XElement(Main + "bottom"), new XElement(Main + "diagonal")),
                new XElement(Main + "border", new XElement(Main + "left"), new XElement(Main + "right"), new XElement(Main + "top"),
                    new XElement(Main + "bottom", new XAttribute("style", "thin"), new XElement(Main + "color", new XAttribute("auto", 1))), new XElement(Main + "diagonal"))),
            new XElement(Main + "cellStyleXfs", new XAttribute("count", 1), Xf(0, 0, 0)),
            new XElement(Main + "cellXfs", new XAttribute("count", 4),
                Xf(0, 0, 0), Xf(1, 2, 1), Xf(2, 0, 0), Xf(1, 0, 0)),
            new XElement(Main + "cellStyles", new XAttribute("count", 1),
                new XElement(Main + "cellStyle", new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0))))));

        // Columns as wide as their longest text (Excel's unit is about one character), within reason.
        var table = new[] { Bom.Columns }.Concat(rows.Select(Bom.Fields)).ToList();
        var widths = Enumerable.Range(0, Bom.Columns.Length)
            .Select(c => Math.Clamp(table.Max(r => r[c].Length) + 2, 6, c == Bom.Columns.Length - 1 ? 80 : 40))
            .ToList();

        var sheetRows = new List<XElement>
        {
            Row(1, [Text(1, 0, title, Title)]),
            Row(2, [Text(2, 0, $"{rows.Count} line(s), {rows.Sum(r => r.Quantity)} part(s), {DateTime.Now:yyyy-MM-dd HH:mm}", Normal)]),
            Row(headerRow, Bom.Columns.Select((name, c) => Text(headerRow, c, name, Header)).ToList()),
        };
        for (var i = 0; i < rows.Count; i++)
        {
            var r = headerRow + 1 + i;
            var style = rows[i].Dnp ? Grey : Normal;
            var fields = Bom.Fields(rows[i]);
            var cells = new List<XElement> { NumberCell(r, 0, rows[i].Quantity, style) };
            cells.AddRange(fields.Skip(1).Select((f, c) => Text(r, c + 1, f, style)));
            sheetRows.Add(Row(r, cells));
        }

        Part("xl/worksheets/sheet1.xml", new XDocument(new XElement(Main + "worksheet",
            new XAttribute(XNamespace.Xmlns + "r", Relationships),
            new XElement(Main + "dimension", new XAttribute("ref", $"A1:{lastColumn}{lastRow}")),
            new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Main + "pane", new XAttribute("ySplit", headerRow), new XAttribute("topLeftCell", $"A{headerRow + 1}"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")))),
            new XElement(Main + "cols", widths.Select((w, c) => new XElement(Main + "col",
                new XAttribute("min", c + 1), new XAttribute("max", c + 1), new XAttribute("width", w), new XAttribute("customWidth", 1)))),
            new XElement(Main + "sheetData", sheetRows),
            new XElement(Main + "autoFilter", new XAttribute("ref", $"A{headerRow}:{lastColumn}{lastRow}")))));
    }

    private static XElement Font(bool bold, string? color) => new(Main + "font",
        bold ? new XElement(Main + "b") : null,
        new XElement(Main + "sz", new XAttribute("val", 11)),
        color is null ? null : new XElement(Main + "color", new XAttribute("rgb", color)),
        new XElement(Main + "name", new XAttribute("val", "Calibri")));

    private static XElement Xf(int font, int fill, int border) => new(Main + "xf",
        new XAttribute("numFmtId", 0), new XAttribute("fontId", font), new XAttribute("fillId", fill), new XAttribute("borderId", border),
        font != 0 ? new XAttribute("applyFont", 1) : null, fill != 0 ? new XAttribute("applyFill", 1) : null, border != 0 ? new XAttribute("applyBorder", 1) : null);

    private static XElement Row(int number, IEnumerable<XElement> cells) => new(Main + "row", new XAttribute("r", number), cells);

    private static string ColumnName(int index) => ((char)('A' + index)).ToString();

    private static XElement Text(int row, int column, string text, int style) => new(Main + "c",
        new XAttribute("r", $"{ColumnName(column)}{row}"), new XAttribute("t", "inlineStr"), style == 0 ? null : new XAttribute("s", style),
        new XElement(Main + "is", new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text)));

    private static XElement NumberCell(int row, int column, double value, int style) => new(Main + "c",
        new XAttribute("r", $"{ColumnName(column)}{row}"), style == 0 ? null : new XAttribute("s", style),
        new XElement(Main + "v", value.ToString(CultureInfo.InvariantCulture)));
}
