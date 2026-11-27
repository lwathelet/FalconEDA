using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // INVOKE: places a gate of a part with several gates that is not placed yet, as in Eagle.
    // INVOKE U1 B places gate B of U1; INVOKE U1 places its only missing gate, or asks which one;
    // INVOKE alone waits for a click on the part.
    private static string InvokeCommand(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case []:
                return StartTool(editor, new PartClickTool(editor, "INVOKE: left-click a part to place one of its other gates. Esc ends.",
                    instance => Invoke(editor, instance.Part, null)));
            case [var part]:
                return Invoke(editor, FindPart(editor, ArgumentText(part)).Name, null);
            case [var part, var gate]:
                return Invoke(editor, FindPart(editor, ArgumentText(part)).Name, ArgumentText(gate));
            default:
                throw new CommandException("INVOKE: use INVOKE, INVOKE U1 or INVOKE U1 B.");
        }
    }

    /// <summary>The gates of a part that are not placed on any sheet yet.</summary>
    public static IReadOnlyList<string> MissingGates(Editor editor, string partName)
    {
        var (_, deviceSet) = DeviceSetOf(editor, partName);
        var placed = editor.Schematic.Sheets.SelectMany(s => s.Instances).Where(i => i.Part == partName).Select(i => i.Gate).ToHashSet();
        return deviceSet.Gates.Keys.Where(g => !placed.Contains(g)).ToList();
    }

    private static (Library Library, DeviceSet DeviceSet) DeviceSetOf(Editor editor, string partName)
    {
        var part = FindPart(editor, partName);
        if (!editor.Schematic.Libraries.TryGetValue(part.LibraryKey, out var library)
            || !library.DeviceSets.TryGetValue(part.DeviceSet, out var deviceSet))
            throw new CommandException($"INVOKE: the library of {partName} is missing from the schematic.");
        return (library, deviceSet);
    }

    private static string Invoke(Editor editor, string partName, string? gateName)
    {
        var (library, deviceSet) = DeviceSetOf(editor, partName);
        var missing = MissingGates(editor, partName);
        if (gateName is null)
        {
            switch (missing.Count)
            {
                case 0:
                    return deviceSet.Gates.Count > 1 ? $"All gates of {partName} are placed." : $"{partName} has only one gate.";
                case 1:
                    gateName = missing[0];
                    break;
                default:
                    editor.RequestInvoke(partName, missing);
                    return "";
            }
        }

        var gate = deviceSet.Gates.Values.FirstOrDefault(g => g.Name.Equals(gateName, StringComparison.OrdinalIgnoreCase))
            ?? throw new CommandException($"INVOKE: {partName} has no gate {gateName}; it has {string.Join(", ", deviceSet.Gates.Keys)}.");
        if (!missing.Contains(gate.Name))
            throw new CommandException($"INVOKE: gate {gate.Name} of {partName} is already placed.");
        if (!library.Symbols.TryGetValue(gate.Symbol, out var symbol))
            throw new CommandException($"INVOKE: the symbol {gate.Symbol} of gate {gate.Name} is missing.");

        var tool = new InvokeTool(editor, partName, gate.Name, symbol);
        editor.SetTool(tool);
        return tool.Prompt;
    }
}

/// <summary>INVOKE: the gate follows the mouse; right-click turns it, a click places it.</summary>
public sealed class InvokeTool(Editor editor, string part, string gate, Symbol symbol) : ITool
{
    private Point _cursor;
    private Rotation _rotation;

    public string Prompt => $"INVOKE {part} gate {gate}: left-click to place it, right-click to rotate. Esc cancels.";
    public bool SnapToGrid => true;
    public IReadOnlyList<Wire> Preview => Symbols.Outline(symbol, new Transform(_cursor, _rotation)).ToList();

    public void Click(Point p, double pickRadius, int clickCount)
    {
        editor.Checkpoint();
        var instance = new Instance { Part = part, Gate = gate, Position = p, Rotation = _rotation, Smashed = true };
        instance.Attributes.AddRange(Symbols.SmashedAttributes(symbol, instance.Transform));
        editor.Sheet.Instances.Add(instance);
        editor.Sheet.Modified = true;
        editor.Sheet.RefreshPins(connectFreePins: true);
        editor.SetTool(null);
        editor.Message = $"Placed gate {gate} of {part}";
        editor.NotifyChanged();
    }

    public void Move(Point p) => _cursor = p;

    public void RightClick(Point p)
    {
        _rotation = _rotation.Rotated90();
        editor.NotifyChanged();
    }

    public void Cancel() => editor.SetTool(null);
}
