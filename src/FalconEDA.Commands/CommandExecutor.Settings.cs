using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // SET WIRE_BEND 0..5, as in Eagle: how NET and WIRE bend between clicks.
    private static string Set(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case [WordArgument { Value: var key }, NumberArgument { Value: var n }]
                when key.Equals("WIRE_BEND", StringComparison.OrdinalIgnoreCase):
                if (n is < 0 or > 5 || n != Math.Floor(n))
                    throw new CommandException("SET WIRE_BEND: use 0 to 5.");
                editor.Bend = (WireBend)(int)n;
                editor.NotifyChanged();
                return $"Wire bend {(int)n}";
            default:
                throw new CommandException("SET: use SET WIRE_BEND 0..5.");
        }
    }

    // DISPLAY ALL, DISPLAY NONE, DISPLAY 91 95 -96 (a minus hides), also by layer name, as in Eagle.
    private static string Display(Editor editor, Command command)
    {
        var layers = editor.Schematic.Layers;
        foreach (var argument in command.Arguments)
        {
            switch (argument)
            {
                case WordArgument { Value: var w } when w.Equals("ALL", StringComparison.OrdinalIgnoreCase):
                    layers.ForEach(l => l.Visible = true);
                    break;
                case WordArgument { Value: var w } when w.Equals("NONE", StringComparison.OrdinalIgnoreCase):
                    layers.ForEach(l => l.Visible = false);
                    break;
                case NumberArgument { Value: var n }:
                    Find(n < 0, l => l.Number == (int)Math.Abs(n), argument);
                    break;
                case WordArgument { Value: var w }:
                    var hide = w.StartsWith('-');
                    var name = w.TrimStart('-');
                    Find(hide, l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase), argument);
                    break;
                default:
                    throw Unexpected("DISPLAY", argument);
            }
        }

        void Find(bool hide, Func<Layer, bool> match, Argument argument)
        {
            var layer = layers.FirstOrDefault(match) ?? throw new CommandException($"DISPLAY: no layer {Describe(argument)}.");
            layer.Visible = !hide;
        }

        editor.NotifyChanged();
        return "Visible: " + string.Join(" ", layers.Where(l => l.Visible && l.Number >= 90).Select(l => l.Number));
    }

    private static string Describe(Argument argument) => argument switch
    {
        WordArgument w => w.Value,
        NumberArgument n => n.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => argument.ToString() ?? "",
    };
}
