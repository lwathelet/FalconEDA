using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.Tests;

public class WireJoinTests
{
    private static Wire W(double x1, double y1, double x2, double y2, double width = 0.2, int layer = 1) =>
        new() { From = new Point(x1, y1), To = new Point(x2, y2), Width = width, Layer = layer };

    [Fact]
    public void Two_wires_in_one_line_become_one()
    {
        var wires = new List<Wire> { W(0, 0, 5, 0), W(10, 0, 5, 0) };
        var gone = WireJoin.Join(wires, [new Point(5, 0)]);
        Assert.Single(gone);
        var wire = Assert.Single(wires);
        Assert.Equal((new Point(0, 0), new Point(10, 0)), (wire.From, wire.To));
    }

    [Fact]
    public void A_bend_a_third_wire_another_width_or_something_at_the_point_keeps_them_apart()
    {
        Assert.Empty(WireJoin.Join([W(0, 0, 5, 0), W(5, 0, 5, 5)], [new Point(5, 0)]));
        Assert.Empty(WireJoin.Join([W(0, 0, 5, 0), W(5, 0, 10, 0), W(5, 0, 5, 5)], [new Point(5, 0)]));
        Assert.Empty(WireJoin.Join([W(0, 0, 5, 0), W(5, 0, 10, 0, width: 0.3)], [new Point(5, 0)]));
        Assert.Empty(WireJoin.Join([W(0, 0, 5, 0), W(5, 0, 10, 0)], [new Point(5, 0)], (_, _) => true));
        // Doubling back is not a straight line.
        Assert.Empty(WireJoin.Join([W(0, 0, 5, 0), W(5, 0, 2, 0)], [new Point(5, 0)]));
        // Other layers do not count against it.
        Assert.Single(WireJoin.Join([W(0, 0, 5, 0), W(5, 0, 10, 0), W(5, 0, 5, 5, layer: 16)], [new Point(5, 0)]));
    }

    [Fact]
    public void Settings_copy_over_into_the_object_the_editors_hold()
    {
        var held = new EditorOptions();
        var changed = held.Clone();
        changed.Beep = false;
        changed.SnapLength = 1;
        changed.MinTextPixels = 7;
        held.CopyFrom(changed);
        Assert.Equal((false, 1.0, 7), (held.Beep, held.SnapLength, held.MinTextPixels));
        Assert.Equal(BoardMarks.All, held.BoardMarks());
        held.Drills = false;
        Assert.Equal(BoardMarks.All & ~BoardMarks.Drills, held.BoardMarks());
    }
}
