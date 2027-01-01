namespace FalconEDA.Commands;

/// <summary>
/// How the editors behave and what they show, as each user sets it (Options, Settings): kept with the user's
/// settings, not in the drawings, and shared by every open schematic and board.
/// </summary>
public sealed class EditorOptions
{
    /// <summary>A short sound when a command fails.</summary>
    public bool Beep { get; set; } = true;

    /// <summary>ADD refuses a part with a package whose pins are not all given a pad.</summary>
    public bool CheckConnects { get; set; } = true;

    /// <summary>Two wires left in one straight line by MOVE, ROUTE or SPLIT become one.</summary>
    public bool Optimize { get; set; } = true;

    /// <summary>Board: copper changed since the board was opened is checked against the design rules as you work.</summary>
    public bool LiveDrc { get; set; } = true;

    /// <summary>RATSNEST pours the polygons as well.</summary>
    public bool RatsnestPours { get; set; } = true;

    /// <summary>Board: each pad's name written in it.</summary>
    public bool PadNames { get; set; } = true;

    /// <summary>Board: each pad's signal written in it.</summary>
    public bool PadSignals { get; set; } = true;

    /// <summary>Board: the signal's name written along its tracks.</summary>
    public bool TrackSignals { get; set; } = true;

    /// <summary>Board: the layers a via joins (1-16) written in it.</summary>
    public bool ViaSpans { get; set; } = true;

    /// <summary>Board: the drilled holes of pads and vias drawn.</summary>
    public bool Drills { get; set; } = true;

    /// <summary>NET ends by itself when a click lands on a pin or another net.</summary>
    public bool AutoEndNet { get; set; } = true;

    /// <summary>NET sets a junction dot where it ends on a point with two or more net wires or pins already.</summary>
    public bool AutoJunction { get; set; } = true;

    /// <summary>When a route starts, its width and via drill are set from the signal's net class and the design rules.</summary>
    public bool AutoRouteWidth { get; set; }

    /// <summary>Texts smaller than this many pixels on screen are not drawn.</summary>
    public int MinTextPixels { get; set; } = 3;

    /// <summary>Grid lines are drawn at least this many pixels apart: closer, every 2nd, 4th... is left out.</summary>
    public int MinGridPixels { get; set; } = 10;

    /// <summary>How far ROUTE reaches to snap onto a pad, via or track off the grid, in mm.</summary>
    public double SnapLength { get; set; } = 0.508;

    /// <summary>The attributes a technology usually has, separated by spaces; the TECHNOLOGY window's Default attributes adds them.</summary>
    public string DefaultAttributes { get; set; } = "BREF MNF PACKAGE REF VAL";

    /// <summary><see cref="DefaultAttributes"/> as names, in capitals, once each.</summary>
    public IReadOnlyList<string> DefaultAttributeNames() =>
        DefaultAttributes.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(n => n.ToUpperInvariant()).Distinct().ToList();

    public EditorOptions Clone() => (EditorOptions)MemberwiseClone();

    /// <summary>Takes every setting of <paramref name="other"/>, so that editors holding this object follow.</summary>
    public void CopyFrom(EditorOptions other)
    {
        foreach (var property in typeof(EditorOptions).GetProperties())
        {
            if (property.CanWrite)
                property.SetValue(this, property.GetValue(other));
        }
    }

    /// <summary>The board marks these options ask to show.</summary>
    public Core.BoardMarks BoardMarks() =>
        (PadNames ? Core.BoardMarks.PadNames : 0) | (PadSignals ? Core.BoardMarks.PadSignals : 0)
        | (TrackSignals ? Core.BoardMarks.TrackSignals : 0) | (ViaSpans ? Core.BoardMarks.ViaSpans : 0)
        | (Drills ? Core.BoardMarks.Drills : 0);
}
