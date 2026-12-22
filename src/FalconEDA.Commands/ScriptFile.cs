using System.Text;

namespace FalconEDA.Commands;

/// <summary>One command of a script: the line it starts on, the editor section it is in (SCH, BRD... or "" for all), its text.</summary>
public sealed record ScriptStatement(int Line, string Section, string Text);

/// <summary>
/// Script files (.scr), as Eagle reads them: commands separated by ';' (a ';' inside '...' does not count), a line
/// ending in '\' goes on on the next, a line starting with '#' is a comment, and a line such as "BRD:" starts what is
/// only for that kind of editor (SCH, BRD, LBR, DEV, SYM, PAC) until the next such line.
/// </summary>
public static class ScriptFile
{
    /// <summary>A command line's words, a quoted one ('...' or "...") kept together without its quotes.</summary>
    public static List<string> Words(string text)
    {
        var words = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }
            if (text[i] is '\'' or '"')
            {
                var quote = text[i];
                var end = text.IndexOf(quote, i + 1);
                if (end < 0)
                    end = text.Length;
                words.Add(text[(i + 1)..end]);
                i = end + 1;
                continue;
            }
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
                i++;
            words.Add(text[start..i]);
        }
        return words;
    }

    private static readonly string[] Sections = ["SCH", "BRD", "LBR", "DEV", "SYM", "PAC"];

    /// <summary>The commands of a script's text, in order.</summary>
    public static List<ScriptStatement> Statements(string text)
    {
        var result = new List<ScriptStatement>();
        var section = "";
        var current = new StringBuilder();
        var start = 0;
        var inText = false;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var n = 0; n < lines.Length; n++)
        {
            var line = lines[n];
            var trimmed = line.Trim();
            if (current.Length == 0 && !inText)
            {
                if (trimmed.StartsWith('#'))
                    continue;
                if (trimmed.EndsWith(':') && Sections.Contains(trimmed[..^1].Trim().ToUpperInvariant()))
                {
                    section = trimmed[..^1].Trim().ToUpperInvariant();
                    continue;
                }
            }
            var goesOn = line.TrimEnd().EndsWith('\\') && !inText;
            if (goesOn)
                line = line.TrimEnd()[..^1];
            foreach (var c in line)
            {
                if (current.Length == 0 && !inText && char.IsWhiteSpace(c))
                    continue;
                // '#' where a command would start: a comment to the end of the line.
                if (current.Length == 0 && !inText && c == '#')
                    break;
                if (current.Length == 0)
                    start = n + 1;
                if (c == '\'')
                    inText = !inText;
                if (c == ';' && !inText)
                {
                    Add();
                    continue;
                }
                current.Append(c);
            }
            if (!goesOn && current.Length > 0)
                current.Append(inText ? '\n' : ' ');
        }
        Add();
        return result;

        void Add()
        {
            var statement = current.ToString().Trim();
            current.Clear();
            if (statement.Length > 0)
                result.Add(new ScriptStatement(start, section, statement));
        }
    }

    /// <summary>
    /// Finds a script or ULP by name: as given (with the extension added when it has none), next to the design, then
    /// in each folder in turn. Null if it is nowhere.
    /// </summary>
    public static string? Find(string name, string extension, string? designFolder, IEnumerable<string> folders)
    {
        name = name.Trim().Trim('\'', '"');
        if (name.Length == 0)
            return null;
        var withExtension = Path.HasExtension(name) ? name : name + extension;
        if (Path.IsPathRooted(withExtension))
            return File.Exists(withExtension) ? withExtension : null;
        var places = new List<string>();
        if (designFolder is not null)
            places.Add(designFolder);
        places.AddRange(folders);
        places.Add(Environment.CurrentDirectory);
        foreach (var folder in places.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            var path = Path.Combine(folder, withExtension);
            if (File.Exists(path))
                return Path.GetFullPath(path);
        }
        return null;
    }

    /// <summary>
    /// Runs a script: each command for this kind of editor (or for all) through <paramref name="execute"/>, which
    /// throws <see cref="CommandException"/> or <see cref="FormatException"/> when a command fails. As far as it can,
    /// it goes on past a failed command; what failed is told at the end.
    /// </summary>
    public static string Run(string path, string section, Func<string, string> execute) =>
        RunText(File.ReadAllText(path), Path.GetFileName(path), section, execute);

    /// <summary>Runs commands given as a script's text (what a ULP hands back with exit()).</summary>
    public static string RunText(string text, string name, string section, Func<string, string> execute)
    {
        if (++_depth > 16)
        {
            _depth--;
            throw new CommandException("SCRIPT: scripts call each other too deep.");
        }
        try
        {
            var statements = Statements(text).Where(s => s.Section.Length == 0 || s.Section == section).ToList();
            var failed = new List<string>();
            var said = "";
            foreach (var statement in statements)
            {
                try
                {
                    said = execute(statement.Text + ";");
                }
                catch (Exception ex) when (ex is CommandException or FormatException)
                {
                    failed.Add($"line {statement.Line}: {ex.Message}");
                }
            }
            if (failed.Count == 0)
                return string.IsNullOrEmpty(said) ? $"{name}: {statements.Count} commands run." : said;
            return $"{name}: {statements.Count - failed.Count} of {statements.Count} commands run; {failed.Count} failed ({failed[0]}" +
                (failed.Count > 1 ? ", ..." : "") + ").";
        }
        finally
        {
            _depth--;
        }
    }

    [ThreadStatic] private static int _depth;
}
