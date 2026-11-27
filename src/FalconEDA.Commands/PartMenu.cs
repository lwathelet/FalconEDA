using FalconEDA.Core;

namespace FalconEDA.Commands;

/// <summary>
/// The menu shown on a right-click on a part when no command runs, as in Eagle: each entry runs its
/// command on that part only, then the editor goes back to having no command (MOVE once dropped).
/// </summary>
public static class PartMenu
{
    public static readonly IReadOnlyList<(string Label, string Command)> Items =
    [
        ("Attribute...", "ATTRIBUTE"),
        ("Copy", "COPY"),
        ("Delete", "DELETE"),
        ("Invoke", "INVOKE"),
        ("Mirror", "MIRROR"),
        ("Move", "MOVE"),
        ("Name...", "NAME"),
        ("Rotate", "ROTATE"),
        ("Show", "SHOW"),
        ("Smash", "SMASH"),
        ("Restore position", "REPOSITION"),
        ("Replace...", "REPLACE"),
        ("Value...", "VALUE"),
        ("Copy style", "PAINT"),
        ("Properties...", "INFO"),
    ];

    /// <summary>The part under <paramref name="p"/>, if any, for the menu's title.</summary>
    public static Instance? PartAt(Editor editor, Point p, double radius) => editor.Sheet.InstanceAt(p, radius);

    /// <summary>Runs <paramref name="command"/> on the part at <paramref name="p"/>. Returns the status text.</summary>
    public static string Run(Editor editor, string command, Point p, double radius)
    {
        if (editor.Sheet.InstanceAt(p, radius) is not { } instance)
            return "";

        // The command is for this part, not for the group.
        editor.Selection.Clear();
        var previous = editor.Tool;

        // REPLACE asks for the device; the part is selected so the answer replaces it.
        if (command == "REPLACE")
        {
            editor.Selection.Instances.Add(instance);
            editor.NotifyChanged();
            return CommandExecutor.Execute(editor, CommandParser.Parse("REPLACE")[0]);
        }

        if (command == "MOVE")
        {
            var carried = new Selection();
            carried.Instances.Add(instance);
            editor.SetTool(new MoveTool(editor, carried, editor.Grid.Snap(p)) { Done = () => editor.SetTool(previous) });
            return editor.Tool!.Prompt;
        }

        var status = CommandExecutor.Execute(editor, CommandParser.Parse(command)[0]);
        if (editor.Tool is { } tool && tool != previous)
        {
            // On the grid when that still hits the part, so a carried copy stays on the grid.
            var snapped = editor.Grid.Snap(p);
            var at = tool.SnapToGrid && editor.Sheet.InstanceAt(snapped, radius) == instance ? snapped : p;
            tool.Click(at, radius, 1);
            // COPY carries the copy and PAINT waits for targets; INVOKE swaps to placing the gate.
            // Everything else is done after this one click.
            if (editor.Tool == tool && command is not ("COPY" or "PAINT"))
                editor.SetTool(previous);
            // What the click did is reported through the editor (its message or the tool's prompt).
            return "";
        }
        return status;
    }
}
