namespace FalconEDA.Core;

/// <summary>A placed package on the board (Eagle's &lt;element&gt;). A mirrored rotation (MR90) puts it on the bottom.</summary>
public sealed class Element
{
    public required string Name { get; set; }
    public required string LibraryKey { get; set; }
    public required string Package { get; set; }
    public string Value { get; set; } = "";
    public required Point Position { get; set; }
    public Rotation Rotation { get; set; }
    public bool Locked { get; set; }
    public bool Smashed { get; set; }

    /// <summary>Fitted in the assembly variant the board was saved in (Eagle's populate); an unfitted part's silkscreen is left out.</summary>
    public bool Populate { get; set; } = true;

    /// <summary>Its texts (name, value...) where they were moved to (smashed), in board coordinates.</summary>
    public List<PlacedAttribute> Attributes { get; } = new();

    /// <summary>What this element was read from (the board's XML).</summary>
    public object? Source { get; set; }

    public bool IsBottom => Rotation.Mirror;
    public Transform Transform => new(Position, Rotation);
}

/// <summary>A via: a plated hole joining copper layers <see cref="From"/> to <see cref="To"/> (1-16 is through all).</summary>
public sealed class Via
{
    public required Point Position { get; set; }
    public double Drill { get; set; }

    /// <summary>The copper diameter; 0 lets the design rules decide.</summary>
    public double Diameter { get; set; }
    public int From { get; init; } = 1;
    public int To { get; init; } = 16;

    /// <summary>The copper's shape: round, square or octagon.</summary>
    public PadShape Shape { get; set; } = PadShape.Round;
    public object? Source { get; set; }

    public double ShownDiameter => Diameter > 0 ? Diameter : Drill + 2 * Math.Max(0.25 * Drill, 0.1524);
    public bool Joins(int layer) => layer >= From && layer <= To;

    public Via Clone() => (Via)MemberwiseClone();
}

/// <summary>A signal (a net on the board): the pads it connects, and its tracks, vias and copper polygons.</summary>
public sealed class Signal
{
    public required string Name { get; set; }
    public int Class { get; set; }
    public List<(string Element, string Pad)> Contacts { get; } = new();
    public List<Wire> Wires { get; } = new();
    public List<Via> Vias { get; } = new();
    public List<Polygon> Polygons { get; } = new();
    public object? Source { get; set; }
}

/// <summary>A board: its outline and drawing, placed elements, signals, the libraries of the packages used.</summary>
public sealed partial class Board
{
    public string Name { get; set; } = "untitled";

    /// <summary>The assembly variants the board was saved with, and the one it is in ("": the default).</summary>
    public List<string> Variants { get; } = new();
    public string CurrentVariant { get; set; } = "";
    public List<Layer> Layers { get; } = new();
    public Graphics Plain { get; } = new();
    public List<Hole> Holes { get; } = new();
    public Dictionary<string, Library> Libraries { get; } = new();
    public Dictionary<string, Element> Elements { get; } = new(StringComparer.Ordinal);
    public List<Signal> Signals { get; } = new();
    public List<NetClass> NetClasses { get; } = [new NetClass(0, "default")];
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Parts the schematic took off the board, by name: if the part comes back (UNDO of the delete in the
    /// schematic), it returns as it was, in its place, rather than as a new part beside the board.
    /// </summary>
    public Dictionary<string, Element> Removed { get; } = new(StringComparer.Ordinal);

    /// <summary>The board's design rules (Eagle's &lt;designrules&gt;), for pad sizes, polygons, DRC and CAM.</summary>
    public DesignRules Rules { get; } = new();

    /// <summary>
    /// DRC findings accepted as intended (Eagle's &lt;errors&gt;&lt;approved hash="code,layer,checksum"/&gt;):
    /// those approved in Eagle, and those approved here.
    /// </summary>
    public List<string> ApprovedErrors { get; } = new();

    /// <summary>The copper polygons as poured (RATSNEST), each as areas with holes; empty until poured.</summary>
    public Dictionary<Polygon, IReadOnlyList<Polygon>> Poured { get; } = new();

    /// <summary>The package an element places, or null when the board's libraries lack it.</summary>
    public Package? PackageOf(Element element) =>
        Libraries.GetValueOrDefault(element.LibraryKey)?.Packages.GetValueOrDefault(element.Package);

    /// <summary>Top and bottom counterparts: what a part on the bottom has on layer 16 it has on layer 1 in its package.</summary>
    public static int Flip(int layer) => layer switch
    {
        1 => 16, 16 => 1,
        // Inner layers stay as they are, as in Eagle: a part on the bottom keeps its layer 2 copper on layer 2.

        21 => 22, 22 => 21, 23 => 24, 24 => 23, 25 => 26, 26 => 25, 27 => 28, 28 => 27,
        29 => 30, 30 => 29, 31 => 32, 32 => 31, 33 => 34, 34 => 33, 35 => 36, 36 => 35,
        37 => 38, 38 => 37, 39 => 40, 40 => 39, 41 => 42, 42 => 41, 51 => 52, 52 => 51,
        _ => layer,
    };

    /// <summary>
    /// Where each pad and SMD of each element is on the board, the copper layers it is on (all for a through-hole
    /// pad, top or bottom for an SMD) and its size, for the ratsnest and drawing.
    /// </summary>
    public IEnumerable<(string Element, string Pad, Point At, int Layer, double Reach)> PadPositions()
    {
        foreach (var element in Elements.Values)
        {
            if (PackageOf(element) is not { } package)
                continue;
            var transform = element.Transform;
            foreach (var pad in package.Pads)
                yield return (element.Name, pad.Name, transform.Apply(pad.Position), 0, pad.ShownDiameter / 2);
            foreach (var smd in package.Smds)
                yield return (element.Name, smd.Name, transform.Apply(smd.Position), element.IsBottom ? Flip(smd.Layer) : smd.Layer,
                    Math.Max(smd.Width, smd.Height) / 2);
        }
    }
}
