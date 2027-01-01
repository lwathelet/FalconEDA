using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using FalconEDA.Commands;
using FalconEDA.Core;

namespace FalconEDA.App.Views;

/// <summary>
/// The CHANGE button's menu, as Eagle's wrench: each property with its usual values. Choosing one runs CHANGE with
/// it, which then changes the group or the objects clicked next. Lengths are listed in mm and given to the command
/// in the grid's unit.
/// </summary>
public static class ChangeMenu
{
    public static MenuFlyout Build(Editor editor, Action<string> run)
    {
        var flyout = new MenuFlyout();
        // Built when opened, so it matches what is being edited (schematic, symbol, package) and its layers.
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            foreach (var item in Items(editor, run))
                flyout.Items.Add(item);
        };
        return flyout;
    }

    private static IEnumerable<object> Items(Editor editor, Action<string> run)
    {
        string Mm(double mm) => (mm / editor.Grid.Unit.ToMm()).ToString("0.######", CultureInfo.InvariantCulture);
        static string Show(double mm) => mm.ToString("0.###", CultureInfo.InvariantCulture) + " mm";

        MenuItem Leaf(string header, string command)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => run(command);
            return item;
        }
        MenuItem Branch(string header, IEnumerable<(string Header, string Command)> leaves)
        {
            var item = new MenuItem { Header = header };
            foreach (var (h, c) in leaves)
                item.Items.Add(Leaf(h, c));
            return item;
        }
        IEnumerable<(string, string)> Lengths(string property, params double[] mm) => mm.Select(v => (Show(v), $"CHANGE {property} {Mm(v)}"));
        IEnumerable<(string, string)> Words(string property, IEnumerable<string> words) => words.Select(w => (w, $"CHANGE {property} {w.ToUpperInvariant()}"));

        var sheet = editor.Sheet;
        var layers = sheet.IsPackage
            ? editor.Schematic.Layers.Where(l => l.Number is >= 1 and <= 52 or >= 100)
            : editor.Schematic.Layers.Where(Schematic.IsSchematicLayer);
        yield return Branch("Layer", layers.Select(l => ($"{l.Number} {l.Name}", $"CHANGE LAYER {l.Number}")));
        yield return Branch("Width", Lengths("WIDTH", 0.1016, 0.127, 0.1524, 0.2032, 0.254, 0.4064, 0.6096, 0.8128, 1.016));
        yield return Branch("Style", Words("STYLE", CommandExecutor.LineStylesForChange));
        yield return Branch("Size", Lengths("SIZE", 0.8128, 1.016, 1.27, 1.524, 1.778, 2.1844, 2.54, 3.81));
        yield return Leaf("Text...", "CHANGE TEXT");
        yield return Branch("Font", Words("FONT", ["vector", "proportional", "fixed"]));
        yield return Branch("Ratio", new[] { 4, 6, 8, 10, 12, 15, 20 }.Select(r => ($"{r} %", $"CHANGE RATIO {r}")));
        yield return Branch("Align", Words("ALIGN", CommandExecutor.AlignNames));
        yield return Branch("Dimension line", Lengths("DLINE", 0.1016, 0.127, 0.1524, 0.254));
        yield return Branch("Dimension unit", Words("DUNIT", ["mm", "mil", "inch", "mic"]));

        if (sheet.IsSymbol)
        {
            yield return new Separator();
            yield return Branch("Direction", Words("DIRECTION", PinOptions.Directions));
            yield return Branch("Function", Words("FUNCTION", PinOptions.Functions));
            yield return Branch("Length", Words("LENGTH", PinOptions.Lengths));
            yield return Branch("Visible", Words("VISIBLE", PinOptions.Visibles));
            yield return Branch("Swaplevel", Enumerable.Range(0, 5).Select(i => (i.ToString(CultureInfo.InvariantCulture), $"CHANGE SWAPLEVEL {i}")));
        }
        else if (sheet.IsPackage)
        {
            yield return new Separator();
            yield return Branch("Shape", Words("SHAPE", PadOptions.Shapes));
            yield return Branch("Diameter", new[] { ("auto", "CHANGE DIAMETER AUTO") }.Concat(Lengths("DIAMETER", 1.016, 1.27, 1.4224, 1.6764, 1.9304, 2.54, 3.175)));
            yield return Branch("Drill", Lengths("DRILL", 0.4, 0.6, 0.8, 0.9, 1.0, 1.1, 1.3, 1.6, 2.0, 3.2));
            yield return Branch("SMD", new[] { (0.6, 0.6), (0.8, 0.8), (1.0, 1.1), (1.27, 0.635), (1.5, 1.3), (2.0, 1.2) }
                .Select(s => ($"{Show(s.Item1)} x {Show(s.Item2)}", $"CHANGE SMD {Mm(s.Item1)} {Mm(s.Item2)}")));
            yield return Branch("Roundness", new[] { 0, 25, 50, 100 }.Select(r => ($"{r} %", $"CHANGE ROUNDNESS {r}")));
        }
        else
        {
            yield return new Separator();
            yield return Branch("Class", editor.Schematic.NetClasses.Select(c => (c.ToString(), $"CHANGE CLASS {c.Number}")));
            yield return Branch("Xref", Words("XREF", ["on", "off"]));
            yield return Branch("Display", Words("DISPLAY", ["off", "value", "name", "both"]));
            yield return Leaf("Package...", "CHANGE PACKAGE");
            yield return Leaf("Technology...", "CHANGE TECHNOLOGY");
            yield return Branch("BOM", Words("BOM", ["on", "off"]));
            yield return Branch("DNP", Words("DNP", ["on", "off"]));
        }
    }
}
