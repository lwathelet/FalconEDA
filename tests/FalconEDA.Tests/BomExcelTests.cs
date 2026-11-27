using System.IO.Compression;
using System.Xml.Linq;
using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.Tests;

public class BomExcelTests
{
    [Fact]
    public void The_bom_is_written_as_a_workbook_with_numbers_and_a_filter()
    {
        var rows = new List<BomRow>
        {
            new("10K", "R-EU_R0402", "R0402", "RC0402", "001", false, ["R2", "R10"]),
            new("1n", "C-EU_C0402", "C0402", "", "", true, ["C6"]),
        };
        using var stream = new MemoryStream();
        BomExcel.Write(rows, stream, "Bill of materials: TEST");

        stream.Position = 0;
        using var zip = new ZipArchive(stream);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
        var sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var cells = sheet.Descendants(m + "c").ToDictionary(c => (string)c.Attribute("r")!, c => c);
        Assert.Equal("2", cells["A4"].Element(m + "v")!.Value);
        Assert.Equal("R2, R10", cells["H4"].Value);
        Assert.Equal("DNP", cells["G5"].Value);
        Assert.Equal("A3:H5", (string)sheet.Descendants(m + "autoFilter").Single().Attribute("ref")!);
    }

    [Fact]
    public void Bom_with_an_xlsx_name_writes_excel()
    {
        var editor = new Editor();
        editor.Load(FalconEDA.IO.EagleSchematicReader.Read(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
        var path = Path.Combine(Path.GetTempPath(), $"falcon-bom-{Guid.NewGuid():N}.xlsx");
        try
        {
            CommandExecutor.Execute(editor, CommandParser.Parse($"BOM '{path}';")[0]);
            using var zip = ZipFile.OpenRead(path);
            Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
