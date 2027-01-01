namespace FalconEDA.Core;

public sealed class Symbol
{
    public required string Name { get; init; }

    /// <summary>What this symbol was read from (the file reader's XML), so it can be copied into another library.</summary>
    public object? Source { get; set; }
    public Graphics Graphics { get; } = new();
    public List<Pin> Pins { get; } = new();
}

/// <summary>One symbol of a device set; a device set with several gates is, for example, a quad op-amp.</summary>
/// <summary>How a device is named: device set, technology and package variant; a * in the set name is where the technology goes.</summary>
public static class DeviceNames
{
    public static string FullName(string deviceSet, string technology, string device) =>
        deviceSet.Contains('*') ? deviceSet.Replace("*", technology) + device : deviceSet + technology + device;
}

public sealed class Gate
{
    public required string Name { get; init; }
    public required string Symbol { get; init; }

    /// <summary>Eagle's add level: next, must, always, can or request. A "must" gate has to be placed.</summary>
    public string AddLevel { get; init; } = "next";
}

public sealed class Device
{
    public required string Name { get; init; }

    /// <summary>The package (footprint) name; empty for symbols without one, such as frames and supplies.</summary>
    public string Package { get; init; } = "";

    /// <summary>Pad names by (gate, pin).</summary>
    public Dictionary<(string Gate, string Pin), string> Connects { get; } = new();

    /// <summary>Attributes per technology, e.g. VAL = "120R" for technology "120R_".</summary>
    public Dictionary<string, Dictionary<string, string>> Technologies { get; } = new();
}

public sealed class DeviceSet
{
    public required string Name { get; init; }

    /// <summary>What this device set was read from (the file reader's XML), so it can be copied into another library.</summary>
    public object? Source { get; set; }
    public string Prefix { get; init; } = "";
    public bool UserValue { get; init; }
    public Dictionary<string, Gate> Gates { get; } = new();
    public Dictionary<string, Device> Devices { get; } = new();
}

public sealed class Library
{
    public required string Name { get; init; }
    public string Urn { get; init; } = "";
    public Dictionary<string, Symbol> Symbols { get; } = new();
    public Dictionary<string, DeviceSet> DeviceSets { get; } = new();
    public Dictionary<string, Package> Packages { get; } = new();

    /// <summary>
    /// What UPDATE took anew from the library file ("deviceset", "symbol" or "package" and the name): the schematic's
    /// copy of it is replaced by the file's when saved.
    /// </summary>
    public HashSet<(string Kind, string Name)> Updated { get; } = new();

    /// <summary>What this library was read from (the file reader's XML), so it can be written back unchanged.</summary>
    public object? Source { get; set; }

    /// <summary>The layers defined in the library file, so a schematic using its symbols can define them too.</summary>
    public List<Layer> Layers { get; } = new();

    /// <summary>Libraries in a schematic are identified by name and URN together.</summary>
    public static string Key(string name, string urn) => urn.Length == 0 ? name : $"{name}|{urn}";
}
