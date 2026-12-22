using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class PickAndPlaceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    // The board test fixture with pad 2 moved to 1.6 (pads centred at 0.4) and the outline starting at 2 1.
    private Board Load()
    {
        var text = (string)typeof(BoardTests).GetField("Text", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        text = text.Replace("<smd name=\"2\" x=\"0.8\"", "<smd name=\"2\" x=\"1.6\"")
            .Replace("<wire x1=\"0\" y1=\"0\" x2=\"50\" y2=\"0\" width=\"0\" layer=\"20\"/>", "<wire x1=\"2\" y1=\"1\" x2=\"50\" y2=\"1\" width=\"0\" layer=\"20\"/>");
        var path = Path.Combine(_folder, "t.brd");
        File.WriteAllText(path, text);
        return BoardDocument.Load(path).Board;
    }

    [Fact]
    public void Each_part_is_at_the_middle_of_its_pads_with_its_side()
    {
        var rows = PickAndPlace.Build(Load());
        Assert.Equal(2, rows.Count);
        var r1 = rows.Single(r => r.Part == "R1");
        Assert.Equal((10.4, 10.0, false, true), (Math.Round(r1.X, 6), Math.Round(r1.Y, 6), r1.Bottom, r1.Smd));
        // On the bottom the package is mirrored: the middle moves to the left.
        var r2 = rows.Single(r => r.Part == "R2");
        Assert.Equal((29.6, true), (Math.Round(r2.X, 6), r2.Bottom));
        Assert.Equal("R2", rows[^1].Part);   // top first, then bottom

        var origins = PickAndPlace.Build(Load(), padCentre: false, fromBoardCorner: true);
        Assert.Equal((8.0, 9.0), (Math.Round(origins[0].X, 6), Math.Round(origins[0].Y, 6)));
    }

    [Fact]
    public void Parts_not_fitted_are_left_out_and_the_files_are_written()
    {
        var board = Load();
        board.Elements["R1"].Populate = false;
        var rows = PickAndPlace.Build(board);
        Assert.Equal(["R2"], rows.Select(r => r.Part));

        var csv = PickAndPlace.ToCsv(rows);
        Assert.Equal("Designator;Value;Package;X (mm);Y (mm);Rotation;Side;Type\r\nR2;1k;R0603;29.6000;10.0000;0;Bottom;SMD\r\n", csv);
        Assert.Equal("", PickAndPlace.ToMount(rows, bottom: false));
        Assert.Equal("R2 29.60 10.00 0 1k R0603\n", PickAndPlace.ToMount(rows, bottom: true));
    }
}
