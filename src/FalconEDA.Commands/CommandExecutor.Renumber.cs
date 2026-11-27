using System.Globalization;
using FalconEDA.Core;

namespace FalconEDA.Commands;

public static partial class CommandExecutor
{
    // RENUMBER [ROWS|COLUMNS] [SHEET 100|1000] [START n] [prefix...]: parts numbered in order of position, sheet
    // by sheet (see Renumber). RENUMBER alone opens the window with a preview.
    private static string RenumberCommand(Editor editor, Command command)
    {
        if (command.Arguments.Count == 0)
        {
            editor.RequestRenumberDialog();
            return "RENUMBER: choose the order.";
        }
        var options = new RenumberOptions();
        var prefixes = new List<string>();
        for (var i = 0; i < command.Arguments.Count; i++)
        {
            var word = ArgumentText(command.Arguments[i]).ToUpperInvariant();
            int Next() => i + 1 < command.Arguments.Count && command.Arguments[i + 1] is NumberArgument n
                ? (int)n.Value : throw new CommandException($"RENUMBER {word}: a number is needed.");
            switch (word)
            {
                case "ROWS": options = options with { Rows = true }; break;
                case "COLUMNS": options = options with { Rows = false }; break;
                case "SHEET": options = options with { SheetStep = Next() }; i++; break;
                case "START": options = options with { Start = Next() }; i++; break;
                case "": throw Unexpected("RENUMBER", command.Arguments[i]);
                default: prefixes.Add(word); break;
            }
        }
        return ApplyRenumber(editor, options with { Prefixes = prefixes });
    }

    /// <summary>Renumbers as one step to undo; returns what was done.</summary>
    public static string ApplyRenumber(Editor editor, RenumberOptions options)
    {
        var plan = Renumber.Plan(editor.Schematic, options);
        if (plan.Count == 0)
            return "RENUMBER: the parts are already numbered in this order.";
        editor.Checkpoint(allSheets: true);
        try
        {
            Renumber.Apply(editor.Schematic, plan);
        }
        catch (InvalidOperationException ex)
        {
            editor.RevertCheckpoint();
            throw new CommandException("RENUMBER: " + ex.Message);
        }
        editor.Schematic.PartsModified = true;
        foreach (var sheet in editor.Schematic.Sheets)
            sheet.Modified = true;
        editor.NotifyChanged();
        return $"RENUMBER: {plan.Count} part(s) renamed";
    }
}
