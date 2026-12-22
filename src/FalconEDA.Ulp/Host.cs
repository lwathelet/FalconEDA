namespace FalconEDA.Ulp;

/// <summary>
/// What a running ULP reaches outside itself: the design in the editor it was started from, files, the status line,
/// dialogs and settings. The app implements it; tests use a simple one.
/// </summary>
public interface IUlpHost
{
    /// <summary>The design objects of the editor the ULP runs in (null where there is none).</summary>
    UlpObject? Board { get; }
    UlpObject? Schematic { get; }
    UlpObject? Sheet { get; }
    UlpObject? Library { get; }
    UlpObject? DeviceSet { get; }
    UlpObject? Package { get; }
    UlpObject? Symbol { get; }

    /// <summary>The other half of the project (project.board / project.schematic), when open.</summary>
    UlpObject? ProjectBoard { get; }
    UlpObject? ProjectSchematic { get; }

    /// <summary>Where output() writes a file given without a folder: the design's folder.</summary>
    string WorkFolder { get; }

    /// <summary>The folders ULPs are looked for in (path_ulp[]), after the ULP's own folder.</summary>
    IReadOnlyList<string> UlpFolders { get; }

    /// <summary>From the including file and the name in #include, the included file's path (or null).</summary>
    string? FindInclude(string fromFile, string name);

    /// <summary>status(): a line in the status bar.</summary>
    void Status(string text);

    /// <summary>printf() with no output() open.</summary>
    void Print(string text);

    /// <summary>dlgMessageBox(): shows the text with the buttons; returns the index of the button chosen (-1: closed).</summary>
    int MessageBox(string text, string icon, IReadOnlyList<string> buttons);

    /// <summary>Shows a dialog built by dlgDialog() and runs it until it is accepted or rejected; returns its result.</summary>
    int ShowDialog(DlgDialog dialog);

    /// <summary>dlgFileOpen/dlgFileSave/dlgDirectory: a path, or "" when cancelled.</summary>
    string PickFile(string kind, string title, string start, string filter);

    /// <summary>cfgget/cfgset: settings kept between runs.</summary>
    string ConfigGet(string name);
    void ConfigSet(string name, string value);

    /// <summary>system(): runs a program, after asking the user; returns its exit code (-1 if not run).</summary>
    int System(string command);

    /// <summary>Whether an object is in the editor's group (ingroup()).</summary>
    bool InGroup(UlpObject item);

    /// <summary>variant(): the assembly variant ULP data is in ("" the default).</summary>
    string GetVariant() => "";

    /// <summary>setvariant(): the variant for the rest of the run; false when there is no such variant.</summary>
    bool SetVariant(string name) => false;
}

/// <summary>
/// An object of the design as a ULP sees it (UL_BOARD, UL_ELEMENT...): data members read by name, loop members that
/// go through the objects it holds, and members indexed by a name (E.attribute["VALUE"]).
/// </summary>
public abstract class UlpObject
{
    /// <summary>The object type's name, e.g. UL_ELEMENT.</summary>
    public abstract string TypeName { get; }

    public virtual bool IsValid => true;

    /// <summary>A data member; an unknown one is an error.</summary>
    public abstract object? Get(string member);

    /// <summary>A loop member's objects (B.elements(E)); <paramref name="args"/> are any values after the variable.</summary>
    public virtual IEnumerable<object?> Loop(string member, IReadOnlyList<object?> args) =>
        throw new UlpException($"{TypeName} has no loop member {member}().");

    /// <summary>A member that takes an index, such as diameter[layer] or attribute["NAME"].</summary>
    public virtual bool TryGetIndexed(string member, object? key, out object? value)
    {
        value = null;
        return false;
    }

    /// <summary>An object used with [ ]: by default an error.</summary>
    public virtual object? Index(string key) => throw new UlpException($"{TypeName} cannot be indexed.");

    /// <summary>What the object is underneath (a Core object), for ingroup() and the like.</summary>
    public virtual object? Source => null;

    public override bool Equals(object? obj) => obj is UlpObject other && Source is not null && ReferenceEquals(Source, other.Source);
    public override int GetHashCode() => Source?.GetHashCode() ?? base.GetHashCode();
}

/// <summary>
/// A UL_ object made of named members, each worked out when read: the way most object types are written here.
/// </summary>
public class UlpRecord(string typeName, object? source = null) : UlpObject
{
    private readonly Dictionary<string, Func<object?>> _members = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<IReadOnlyList<object?>, IEnumerable<object?>>> _loops = new(StringComparer.Ordinal);
    private Func<string, object?>? _index;
    private readonly Dictionary<string, Func<object?, object?>> _indexed = new(StringComparer.Ordinal);

    public override string TypeName { get; } = typeName;
    public override object? Source { get; } = source;

    public UlpRecord Member(string name, Func<object?> value)
    {
        _members[name] = value;
        return this;
    }

    public UlpRecord LoopMember(string name, Func<IEnumerable<object?>> items)
    {
        _loops[name] = _ => items();
        return this;
    }

    public UlpRecord LoopMember(string name, Func<IReadOnlyList<object?>, IEnumerable<object?>> items)
    {
        _loops[name] = items;
        return this;
    }

    /// <summary>A member read with an index: diameter[layer], attribute["NAME"].</summary>
    public UlpRecord IndexedMember(string name, Func<object?, object?> value)
    {
        _indexed[name] = value;
        return this;
    }

    public override bool TryGetIndexed(string member, object? key, out object? value)
    {
        if (_indexed.TryGetValue(member, out var get))
        {
            value = get(key);
            return true;
        }
        value = null;
        return false;
    }

    public UlpRecord Indexed(Func<string, object?> index)
    {
        _index = index;
        return this;
    }

    public override object? Get(string member) => _members.TryGetValue(member, out var value)
        ? value()
        : _indexed.TryGetValue(member, out var indexed) ? indexed(null)
        : throw new UlpException($"{TypeName} has no member {member}.");

    public override IEnumerable<object?> Loop(string member, IReadOnlyList<object?> args) => _loops.TryGetValue(member, out var items)
        ? items(args)
        : throw new UlpException($"{TypeName} has no loop member {member}().");

    public override object? Index(string key) => _index is not null ? _index(key) : base.Index(key);

    public bool Has(string member) => _members.ContainsKey(member);
}
