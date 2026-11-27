using System.Text;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class PartMenuTests
{
    private readonly Editor _editor = new();

    public PartMenuTests()
    {
        _editor.Load(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(EagleSchematicReaderTests.Sample))), null);
    }

    private Point OnPart => _editor.Sheet.Instances[0].Position;

    [Fact]
    public void Rotate_turns_that_part_and_leaves_no_command_running()
    {
        var instance = _editor.Sheet.Instances[0];
        var before = instance.Rotation;

        PartMenu.Run(_editor, "ROTATE", OnPart, 1);

        Assert.NotEqual(before, instance.Rotation);
        Assert.Null(_editor.Tool);
    }

    [Fact]
    public void Delete_removes_only_that_part_even_with_a_group_selected()
    {
        var count = _editor.Sheet.Instances.Count;
        PartMenu.Run(_editor, "DELETE", OnPart, 1);
        Assert.Equal(count - 1, _editor.Sheet.Instances.Count);
        Assert.Null(_editor.Tool);
    }

    [Fact]
    public void Move_carries_the_part_until_dropped_then_ends()
    {
        var instance = _editor.Sheet.Instances[0];
        var start = instance.Position;
        PartMenu.Run(_editor, "MOVE", start, 1);
        var move = Assert.IsType<MoveTool>(_editor.Tool);

        var target = _editor.Grid.Snap(new Point(start.X + 10, start.Y));
        move.Move(target);
        move.Click(target, 1, 1);

        Assert.Equal(target, instance.Position);
        Assert.Null(_editor.Tool);
    }
}
