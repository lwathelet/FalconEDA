using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // CLASS opens the net classes; CLASS n picks the class new nets get; CLASS n 'name' [width drill] defines or
    // renames class n (width and drill in the grid's unit).
    private static string ClassCommand(Editor editor, Command command)
    {
        var classes = editor.Schematic.NetClasses;
        switch (command.Arguments)
        {
            case []:
                editor.RequestClassDialog();
                return "CLASS: the net classes.";
            case [NumberArgument number]:
            {
                var picked = classes.FirstOrDefault(c => c.Number == (int)number.Value)
                    ?? throw new CommandException($"CLASS: there is no class {(int)number.Value}; define it with CLASS {(int)number.Value} 'name'.");
                editor.NetClass = picked.Number;
                editor.NotifyChanged();
                return $"New nets get class {picked}";
            }
            case [NumberArgument number, var name, ..]:
            {
                var n = (int)number.Value;
                if (n is < 0 or > 7)
                    throw new CommandException("CLASS: classes are numbered 0 to 7.");
                var unit = editor.Grid.Unit.ToMm();
                var width = command.Arguments.Count > 2 && command.Arguments[2] is NumberArgument w ? w.Value * unit : classes.FirstOrDefault(c => c.Number == n)?.Width ?? 0;
                var drill = command.Arguments.Count > 3 && command.Arguments[3] is NumberArgument d ? d.Value * unit : classes.FirstOrDefault(c => c.Number == n)?.Drill ?? 0;
                SetNetClasses(editor, classes.Where(c => c.Number != n).Append(new NetClass(n, ArgumentText(name), width, drill)).OrderBy(c => c.Number).ToList());
                return $"Class {n} {ArgumentText(name)}";
            }
            default:
                throw new CommandException("CLASS: use CLASS, CLASS n, or CLASS n 'name' [width drill].");
        }
    }

    /// <summary>The schematic's net classes, as the classes window or CLASS sets them. Class 0 always stays.</summary>
    public static void SetNetClasses(Editor editor, IReadOnlyList<NetClass> classes)
    {
        var list = editor.Schematic.NetClasses;
        if (list.SequenceEqual(classes))
            return;
        if (classes.All(c => c.Number != 0))
            throw new CommandException("CLASS: class 0 cannot be removed.");
        var used = editor.Schematic.Sheets.SelectMany(s => s.Nets).Select(n => n.Class).Distinct().Where(n => classes.All(c => c.Number != n)).ToList();
        if (used.Count > 0)
            throw new CommandException($"CLASS: class {string.Join(", ", used)} is used by nets; change them first (CHANGE CLASS).");
        list.Clear();
        list.AddRange(classes);
        if (list.All(c => c.Number != editor.NetClass))
            editor.NetClass = 0;
        editor.Schematic.PartsModified = true;
        editor.NotifyChanged();
    }

    // LAYER opens the layer setup; LAYER n makes n the layer to draw on; LAYER n 'name' creates or renames it;
    // LAYER -n deletes a user layer (100 and up) nothing is drawn on.
    private static string LayerCommand(Editor editor, Command command)
    {
        var layers = editor.Schematic.Layers;
        switch (command.Arguments)
        {
            case []:
                editor.RequestLayerDialog();
                return "LAYER: the layers.";
            case [NumberArgument { Value: < 0 } negative]:
            {
                var n = -(int)negative.Value;
                if (n < 100)
                    throw new CommandException("LAYER: only user layers (100 and up) can be deleted.");
                if (layers.FirstOrDefault(l => l.Number == n) is not { } layer)
                    throw new CommandException($"LAYER: there is no layer {n}.");
                if (LayerUsed(editor.Schematic, n))
                    throw new CommandException($"LAYER: something is drawn on layer {n}; delete or move it first.");
                layers.Remove(layer);
                editor.Schematic.PartsModified = true;
                editor.NotifyChanged();
                return $"Layer {n} deleted";
            }
            case [NumberArgument number]:
            {
                var layer = layers.FirstOrDefault(l => l.Number == (int)number.Value)
                    ?? throw new CommandException($"LAYER: there is no layer {(int)number.Value}; create it with LAYER {(int)number.Value} 'name'.");
                editor.ActiveLayer = layer.Number;
                editor.NotifyChanged();
                return $"Drawing on layer {layer}";
            }
            case [NumberArgument number, var name]:
            {
                var n = (int)number.Value;
                var text = ArgumentText(name).Trim();
                if (text.Length == 0)
                    throw new CommandException("LAYER: the layer needs a name.");
                if (layers.FirstOrDefault(l => l.Number == n) is { } existing)
                {
                    existing.Name = text;
                }
                else
                {
                    if (n is < 100 or > 255)
                        throw new CommandException("LAYER: new layers are numbered 100 to 255.");
                    var index = layers.FindIndex(l => l.Number > n);
                    layers.Insert(index < 0 ? layers.Count : index, new Layer { Number = n, Name = text, Color = 7, Fill = 1 });
                }
                editor.Schematic.PartsModified = true;
                editor.NotifyChanged();
                return $"Layer {n} {text}";
            }
            default:
                throw new CommandException("LAYER: use LAYER, LAYER n, LAYER n 'name' or LAYER -n.");
        }
    }

    /// <summary>Whether anything on any sheet, or in the schematic's libraries, is drawn on the layer.</summary>
    public static bool LayerUsed(Schematic schematic, int layer)
    {
        bool InGraphics(Graphics g) =>
            g.Wires.Any(w => w.Layer == layer) || g.Circles.Any(c => c.Layer == layer) || g.Polygons.Any(p => p.Layer == layer)
            || g.Rectangles.Any(r => r.Layer == layer) || g.Texts.Any(t => t.Layer == layer);
        return schematic.Sheets.Any(s => InGraphics(s.Plain) || s.Nets.Any(n => n.Labels.Any(l => l.Layer == layer))
                   || s.Instances.Any(i => i.Attributes.Any(a => a.Layer == layer)))
               || schematic.Libraries.Values.Any(l => l.Symbols.Values.Any(s => InGraphics(s.Graphics)));
    }

    // MARK (x y) sets the reference point; MARK alone takes the next click; MARK OFF removes it. With a mark the
    // coordinates show also relative to it (R) and polar (P), and typed coordinates can be (R dx dy) or (P r angle).
    private static string MarkCommand(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case [CoordinateArgument c]:
                editor.SetMark(ToMm(editor, c.Value));
                return "Mark set";
            case [WordArgument { Value: var w }] when w.Equals("OFF", StringComparison.OrdinalIgnoreCase):
                editor.SetMark(null);
                return "Mark removed";
            case []:
                return StartTool(editor, new ClickTool(editor, "MARK: left-click the reference point. MARK OFF removes it. Esc ends.", true, (p, _) =>
                {
                    editor.SetMark(p);
                    editor.SetTool(null);
                }));
            default:
                throw new CommandException("MARK: use MARK, MARK (x y) or MARK OFF.");
        }
    }

    // ASSIGN opens the key assignments; ASSIGN key 'command' assigns, ASSIGN key '' clears. Keys are written as
    // Eagle does (F7, CS+A for Ctrl+Shift+A, A+N for Alt+N) or as the Assign window shows them (Shift+Ctrl+A).
    private static string AssignCommand(Editor editor, Command command)
    {
        switch (command.Arguments)
        {
            case []:
                editor.RequestAssign(null, null);
                return "ASSIGN: the key assignments.";
            case [var key, var text]:
            {
                var name = KeyName(ArgumentText(key));
                var assigned = ArgumentText(text).Trim().TrimEnd(';').Trim();
                editor.RequestAssign(name, assigned);
                return assigned.Length == 0 ? $"{name} cleared" : $"{name}: {assigned}";
            }
            default:
                throw new CommandException("ASSIGN: use ASSIGN, or ASSIGN key 'command' (e.g. ASSIGN F7 'MOVE').");
        }
    }

    /// <summary>A key in the Assign window's notation: CS+A becomes Shift+Ctrl+A, A+N Alt+N, f7 F7.</summary>
    public static string KeyName(string key)
    {
        key = key.Trim();
        var plus = key.LastIndexOf('+');
        var modifiers = plus < 0 ? "" : key[..plus].ToUpperInvariant();
        var main = (plus < 0 ? key : key[(plus + 1)..]).ToUpperInvariant();
        if (main.Length == 0)
            throw new CommandException($"ASSIGN: {key} is not a key.");
        bool shift, ctrl, alt;
        if (modifiers.Contains("SHIFT") || modifiers.Contains("CTRL") || modifiers.Contains("ALT"))
            (shift, ctrl, alt) = (modifiers.Contains("SHIFT"), modifiers.Contains("CTRL"), modifiers.Contains("ALT"));
        else
            (shift, ctrl, alt) = (modifiers.Contains('S'), modifiers.Contains('C') || modifiers.Contains('M'), modifiers.Contains('A'));
        if (!shift && !ctrl && !alt && !(main.StartsWith('F') && main.Length > 1 && main[1..].All(char.IsDigit)))
            throw new CommandException($"ASSIGN: a letter needs Ctrl or Alt (e.g. C+{main}); only function keys can be used alone.");
        return (shift ? "Shift+" : "") + (ctrl ? "Ctrl+" : "") + (alt ? "Alt+" : "") + main;
    }
}
