using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // REPLACE device[@library] [part...]: the parts named, or those of the group, or the parts clicked next use
    // that device, keeping name, place and connections (as Eagle's REPLACE). REPLACE alone opens the parts browser.
    private static string Replace(Editor editor, Command command)
    {
        if (command.Arguments.Count == 0)
        {
            editor.RequestReplaceDialog();
            return "REPLACE: choose the new device.";
        }
        var spec = ArgumentText(command.Arguments[0]);
        var (library, deviceSet, device, technology) = FindDevice(editor, spec);
        var shown = $"{deviceSet.Name}{device}";

        string ReplaceParts(IReadOnlyList<string> parts)
        {
            editor.Checkpoint(allSheets: true);
            var lost = new List<string>();
            foreach (var part in parts)
                lost.AddRange(editor.Schematic.ReplaceDevice(part, library, deviceSet, device, technology).Select(p => $"{part} {p}"));
            editor.Selection.Clear();
            editor.NotifyChanged();
            return $"{string.Join(", ", parts)} now {shown}"
                + (lost.Count == 0 ? "" : $"; not connected any more: {string.Join(", ", lost)}");
        }

        var named = command.Arguments.Skip(1).Select(a => FindPart(editor, ArgumentText(a)).Name).ToList();
        if (named.Count > 0)
            return ReplaceParts(named);

        var group = editor.Selection.Instances.Select(i => i.Part).Distinct().ToList();
        if (group.Count > 0)
            return ReplaceParts(group);

        return StartTool(editor, new PartClickTool(editor, $"REPLACE with {shown}: left-click the parts to replace. Esc ends.", instance =>
        {
            editor.Message = ReplaceParts([instance.Part]);
            editor.NotifyChanged();
        }));
    }
}
