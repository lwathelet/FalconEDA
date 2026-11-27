namespace FalconEDA.Core;

/// <summary>
/// Eagle's overbar markup: an exclamation mark starts a bar over the text, the next one ends it, and the
/// end of a line ends it too ("!CE", "!HOLD!/IO3"). A backslash before it ("\!") shows the mark itself.
/// </summary>
public static class Overbar
{
    /// <summary>The text as shown, without the marks, and the parts of it that have a bar over them.</summary>
    public static (string Text, IReadOnlyList<(int Start, int Length)> Bars) Parse(string text)
    {
        if (!text.Contains('!'))
            return (text, Array.Empty<(int, int)>());

        var shown = new System.Text.StringBuilder(text.Length);
        var bars = new List<(int, int)>();
        int? start = null;

        void End()
        {
            if (start is { } s && shown.Length > s)
                bars.Add((s, shown.Length - s));
            start = null;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && text[i + 1] == '!')
            {
                shown.Append('!');
                i++;
            }
            else if (c == '!')
            {
                if (start is null)
                    start = shown.Length;
                else
                    End();
            }
            else if (c == '\n')
            {
                End();
                shown.Append(c);
            }
            else
            {
                shown.Append(c);
            }
        }
        End();
        return (shown.ToString(), bars);
    }

    /// <summary>The text as shown, without the overbar marks.</summary>
    public static string Strip(string text) => text.Contains('!') ? Parse(text).Text : text;
}
