using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FalconEDA.Ulp;

public sealed partial class Interpreter
{
    /// <summary>Eagle's internal unit: 1/320000 mm.</summary>
    public const double UnitsPerMm = 320000;

    private string _fileError = "";

    private void DeclareConstants()
    {
        void Int(string name, int value) => _globals.Declare(name, UlpType.Int, value);
        void Real(string name, double value) => _globals.Declare(name, UlpType.Real, value);
        void Text(string name, string value) => _globals.Declare(name, UlpType.String, value);
        Int("EAGLE_VERSION", 9);
        Int("EAGLE_RELEASE", 4);
        Text("EAGLE_SIGNATURE", "FalconEDA (EAGLE 9.4 compatible User Language)");
        Text("EAGLE_PATH", Environment.ProcessPath ?? "");
        Text("EAGLE_DIR", AppContext.BaseDirectory.TrimEnd('\\', '/').Replace('\\', '/'));
        Text("EAGLE_HOME", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/'));
        Text("eagle_epf", "");
        Text("OS_SIGNATURE", OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Mac" : "Linux");
        Real("REAL_EPSILON", 2.220446049250313e-16);
        Real("REAL_MAX", double.MaxValue);
        Real("REAL_MIN", 2.2250738585072014e-308);
        Int("INT_MAX", int.MaxValue);
        Int("INT_MIN", int.MinValue);
        Real("PI", Math.PI);
        Text("usage", Usage);
        var folders = new[] { Path.GetDirectoryName(ProgramPath) ?? "" }.Concat(Host.UlpFolders).Select(f => f.Replace('\\', '/')).ToList();
        _globals.Declare("path_ulp", new UlpType(BaseType.String, Dimensions: 1), new UlpArray(UlpType.String, folders));
        foreach (var name in new[] { "path_lbr", "path_dru", "path_scr", "path_cam", "path_epf", "used_libraries" })
            _globals.Declare(name, new UlpType(BaseType.String, Dimensions: 1), new UlpArray(UlpType.String, [Host.WorkFolder.Replace('\\', '/')]));
        Constants.Declare(this);
    }

    internal void DeclareConstant(string name, int value) => _globals.Declare(name, UlpType.Int, value);
    internal void DeclareConstant(string name, string value) => _globals.Declare(name, UlpType.String, value);

    // Names that are not variables: board, schematic... used as a test, and project.
    private bool NamedValue(string name, out object? value)
    {
        value = name switch
        {
            "board" => Host.Board is null ? 0 : 1,
            "schematic" => Host.Schematic is null ? 0 : 1,
            "sheet" => Host.Sheet is null ? 0 : 1,
            "library" => Host.Library is null ? 0 : 1,
            "deviceset" => Host.DeviceSet is null ? 0 : 1,
            "package" or "footprint" => Host.Package is null ? 0 : 1,
            "symbol" => Host.Symbol is null ? 0 : 1,
            "module" => 0,
            "project" => new UlpRecord("UL_PROJECT")
                .Member("board", () => Host.ProjectBoard is null ? 0 : 1)
                .Member("schematic", () => Host.ProjectSchematic is null ? 0 : 1)
                .LoopMember("board", () => Host.ProjectBoard is null ? [] : new object?[] { Host.ProjectBoard })
                .LoopMember("schematic", () => Host.ProjectSchematic is null ? [] : new object?[] { Host.ProjectSchematic }),
            _ => (object?)null,
        };
        if (value is not null)
            return true;
        return false;
    }

    // ----- Builtin functions and statements -----

    private object? Builtin(CallExpr call, Scope scope)
    {
        var a = call.Args;
        object? Arg(int i) => i < a.Count ? Eval(a[i], scope) : null;
        string Str(int i) => Values.ToText(Arg(i));
        int Int(int i) => Values.ToInt(Arg(i));
        double Real(int i) => Values.ToReal(Arg(i));
        int Ch(int i) => Values.ToInt(Arg(i));

        switch (call.Name)
        {
            // Context statements.
            case "board": return Context(call, scope, Host.Board, "UL_BOARD", "board");
            case "schematic": return Context(call, scope, Host.Schematic, "UL_SCHEMATIC", "schematic");
            case "sheet": return Context(call, scope, Host.Sheet, "UL_SHEET", "sheet");
            case "library": return Context(call, scope, Host.Library, "UL_LIBRARY", "library");
            case "deviceset": return Context(call, scope, Host.DeviceSet, "UL_DEVICESET", "device set");
            case "package" or "footprint": return Context(call, scope, Host.Package, "UL_PACKAGE", "package");
            case "symbol": return Context(call, scope, Host.Symbol, "UL_SYMBOL", "symbol");
            case "module": return 0;
            case "output":
                Output(Str(0), a.Count > 1 ? Str(1) : "wt", call.Body, scope);
                return 0;

            // Characters.
            case "isalnum": return char.IsLetterOrDigit((char)Ch(0)) && Ch(0) < 128 ? 1 : 0;
            case "isalpha": return Ch(0) < 128 && char.IsLetter((char)Ch(0)) ? 1 : 0;
            case "iscntrl": return Ch(0) < 32 || Ch(0) == 127 ? 1 : 0;
            case "isdigit": return Ch(0) is >= '0' and <= '9' ? 1 : 0;
            case "isgraph": return Ch(0) is > 32 and < 127 ? 1 : 0;
            case "islower": return Ch(0) is >= 'a' and <= 'z' ? 1 : 0;
            case "isprint": return Ch(0) is >= 32 and < 127 ? 1 : 0;
            case "ispunct": return Ch(0) is > 32 and < 127 && !char.IsLetterOrDigit((char)Ch(0)) ? 1 : 0;
            case "isspace": return Ch(0) is ' ' or '\t' or '\n' or '\r' or '\f' or '\v' ? 1 : 0;
            case "isupper": return Ch(0) is >= 'A' and <= 'Z' ? 1 : 0;
            case "isxdigit": return Uri.IsHexDigit((char)Ch(0)) ? 1 : 0;
            case "tolower": return new UlpChar(Ch(0) is >= 'A' and <= 'Z' ? Ch(0) + 32 : Ch(0) & 0xFF);
            case "toupper": return new UlpChar(Ch(0) is >= 'a' and <= 'z' ? Ch(0) - 32 : Ch(0) & 0xFF);

            // Files.
            case "fileerror": { var had = _fileError.Length > 0 ? 1 : 0; _fileError = ""; return had; }
            case "fileglob": return FileGlob(call, scope);
            case "filedir": return FileDir(Str(0));
            case "fileext": { var s = Str(0); var name = FileName(s); var dot = name.LastIndexOf('.'); return dot < 0 ? "" : name[dot..]; }
            case "filename": return FileName(Str(0));
            case "filesetext":
            {
                var s = Str(0);
                var name = FileName(s);
                var dot = name.LastIndexOf('.');
                return (dot < 0 ? s : s[..(s.Length - name.Length + dot)]) + Str(1);
            }
            case "filesize": { var p = Str(0); if (p.Trim().Length == 0) return 0; var f = new FileInfo(Resolve(p)); return f.Exists ? (int)Math.Min(f.Length, int.MaxValue) : 0; }
            case "filetime": { var p = Str(0); if (p.Trim().Length == 0) return 0; var f = new FileInfo(Resolve(p)); return f.Exists ? (int)new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds() : 0; }
            case "fileread": return FileRead(call, scope);

            // Mathematics.
            case "abs": { var v = Arg(0); return v is double d ? Math.Abs(d) : v is UlpChar c ? c : Math.Abs(Values.ToInt(v)); }
            case "max" or "min":
            {
                var x = Arg(0);
                var y = Arg(1);
                var bigger = Values.Truth(Operate(">", x, y));
                var pick = call.Name == "max" ? (bigger ? x : y) : (bigger ? y : x);
                return x is double || y is double ? Values.ToReal(pick) : pick;
            }
            case "ceil": return Math.Ceiling(Real(0));
            case "floor": return Math.Floor(Real(0));
            case "frac": { var r = Real(0); return r - Math.Truncate(r); }
            case "round":
                return a.Count > 1 ? Math.Round(Real(0), Int(1), MidpointRounding.AwayFromZero) : Math.Round(Real(0), MidpointRounding.AwayFromZero);
            case "trunc": return Math.Truncate(Real(0));
            case "acos": return Math.Acos(Real(0));
            case "asin": return Math.Asin(Real(0));
            case "atan": return Math.Atan(Real(0));
            case "cos": return Math.Cos(Real(0));
            case "sin": return Math.Sin(Real(0));
            case "tan": return Math.Tan(Real(0));
            case "exp": return Math.Exp(Real(0));
            case "log": return Math.Log(Real(0));
            case "log10": return Math.Log10(Real(0));
            case "pow": return Math.Pow(Real(0), Real(1));
            case "sqrt": return Math.Sqrt(Real(0));

            // Miscellaneous.
            case "cfgget": { var v = Host.ConfigGet(Str(0)); return v.Length == 0 && a.Count > 1 ? Str(1) : v; }
            case "cfgset": Host.ConfigSet(Str(0), Str(1)); return null;
            case "country": return RegionInfo.CurrentRegion.TwoLetterISORegionName;
            case "language": return "en";
            case "exit":
            {
                var v = Arg(0);
                throw v is string command ? new UlpExit(-1, command) : new UlpExit(Values.ToInt(v), null);
            }
            case "fdlsignature": return "";
            case "lookup": return Lookup(call, scope);
            case "palette": return Palette(Int(0), a.Count > 1 ? Int(1) : -1);
            case "sleep": Thread.Sleep(Math.Clamp(Int(0), 0, 3600) * 1000); return null;
            case "sort": Sort(call, scope); return null;
            case "status": Host.Status(Str(0)); return null;
            case "system": return Host.System(Str(0));
            case "u2inch": return Real(0) / UnitsPerMm / 25.4;
            case "u2mic": return Real(0) / UnitsPerMm * 1000;
            case "u2mil": return Real(0) / UnitsPerMm / 0.0254;
            case "u2mm": return Real(0) / UnitsPerMm;
            case "inch2u": return Values.ToInt(Math.Round(Real(0) * 25.4 * UnitsPerMm));
            case "mic2u": return Values.ToInt(Math.Round(Real(0) / 1000 * UnitsPerMm));
            case "mil2u": return Values.ToInt(Math.Round(Real(0) * 0.0254 * UnitsPerMm));
            case "mm2u": return Values.ToInt(Math.Round(Real(0) * UnitsPerMm));
            case "neterror": return "No network access from ULPs in FalconEDA.";
            case "netget" or "netpost": return -1;

            // Printing.
            case "printf":
            {
                var text = Format(Str(0), a.Skip(1).Select(x => Eval(x, scope)).ToList());
                if (CurrentOutput is { } writer)
                    writer.Write(text);
                else
                    Host.Print(text);
                return text.Length;
            }
            case "sprintf":
            {
                var text = Format(Str(1), a.Skip(2).Select(x => Eval(x, scope)).ToList());
                LValue(a[0], scope).Set(text);
                return text.Length;
            }

            // Strings.
            case "strchr": return IndexOf(Str(0), ((char)Ch(1)).ToString(), a.Count > 2 ? Int(2) : 0);
            case "strrchr": return LastIndexOf(Str(0), ((char)Ch(1)).ToString(), a.Count > 2 ? Int(2) : int.MaxValue);
            case "strstr": return IndexOf(Str(0), Str(1), a.Count > 2 ? Int(2) : 0);
            case "strrstr": return LastIndexOf(Str(0), Str(1), a.Count > 2 ? Int(2) : int.MaxValue);
            case "strjoin":
            {
                var array = Arg(0) as UlpArray;
                var sep = ((char)Ch(1)).ToString();
                return array is null ? "" : string.Join(sep, array.Items.Select(Values.ToText));
            }
            case "strlen": return Str(0).Length;
            case "strlwr": return Str(0).ToLowerInvariant();
            case "strupr": return Str(0).ToUpperInvariant();
            case "strsplit":
            {
                var text = Str(1);
                var sep = (char)Ch(2);
                var parts = text.Split(sep);
                var array = new UlpArray(UlpType.String, parts);
                SetArray(a[0], scope, array);
                return parts.Length;
            }
            case "strsub":
            {
                var s = Str(0);
                var start = Int(1);
                if (start < 0 || start >= s.Length)
                    return "";
                var length = a.Count > 2 ? Int(2) : s.Length - start;
                return length <= 0 ? "" : s.Substring(start, Math.Min(length, s.Length - start));
            }
            case "strtod": return ParseReal(Str(0));
            case "strtol": return ParseInt(Str(0));
            case "strxstr": return RegexFind(call, scope);
            case "urnbase": { var s = Str(0); var slash = s.LastIndexOf('/'); return slash < 0 ? s : s[..slash]; }
            case "urnversion": { var s = Str(0); var slash = s.LastIndexOf('/'); return slash < 0 ? -1 : ParseInt(s[(slash + 1)..]); }

            // Time.
            case "time": return (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            case "timems": return (int)(Environment.TickCount64 & int.MaxValue);
            case "t2day": return Local(Int(0)).Day;
            case "t2dayofweek": return (int)Local(Int(0)).DayOfWeek;
            case "t2hour": return Local(Int(0)).Hour;
            case "t2minute": return Local(Int(0)).Minute;
            case "t2month": return Local(Int(0)).Month - 1;
            case "t2second": return Local(Int(0)).Second;
            case "t2year": return Local(Int(0)).Year;
            case "t2string": return TimeText(Int(0), a.Count > 1 ? Str(1) : null);

            // Groups and variants.
            case "ingroup": return Arg(0) is UlpObject o && Host.InGroup(o) ? 1 : 0;
            case "setgroup" or "clrgroup": return null;
            case "setvariant": return Host.SetVariant(Str(0)) ? 1 : 0;
            case "variant": return Host.GetVariant();

            // XML.
            case "xmlattribute": return Xml(Str(0), Str(1)) is { } e ? (string?)e.Attribute(Str(2)) ?? "" : "";
            case "xmlattributes":
            {
                var names = Xml(Str(1), Str(2))?.Attributes().Select(x => (object?)x.Name.LocalName).ToList() ?? [];
                SetArray(a[0], scope, new UlpArray(UlpType.String, names));
                return names.Count;
            }
            case "xmlelement": return Xml(Str(0), Str(1))?.ToString() ?? "";
            case "xmlelements":
            {
                var items = XmlAll(Str(1), Str(2)).Select(x => (object?)x.ToString()).ToList();
                SetArray(a[0], scope, new UlpArray(UlpType.String, items));
                return items.Count;
            }
            case "xmltags":
            {
                var tag = Str(2);
                var names = (tag.Length == 0 ? XmlRoot(Str(1)) is { } r ? [r] : [] : Xml(Str(1), tag)?.Elements().ToList() ?? [])
                    .Select(x => x.Name.LocalName).Distinct().Select(x => (object?)x).ToList();
                SetArray(a[0], scope, new UlpArray(UlpType.String, names));
                return names.Count;
            }
            case "xmltext": return Xml(Str(0), Str(1))?.Value ?? "";
        }
        if (DialogBuiltin(call, scope, out var result))
            return result;
        throw new UlpException($"Unknown function {call.Name}().", call.File, call.Line);
    }

    // board(B) { ... } and the like: runs the statement with the object, or ends the program when there is none.
    private object? Context(CallExpr call, Scope scope, UlpObject? value, string type, string what)
    {
        if (call.Args.Count == 0 && call.Body is null)
            return value is null ? 0 : 1;
        if (value is null)
            throw new UlpException($"This ULP needs a {what}; the editor it was started from has none.", call.File, call.Line);
        var name = call.Args.Count > 0 && call.Args[0] is NameExpr n ? n.Name : null;
        Escape(RunBody(call.Body, scope, name, new UlpType(BaseType.Object, type), value));
        return 0;
    }

    private void Output(string name, string mode, Stmt? body, Scope scope)
    {
        if (name.Trim().Length == 0)
            throw new UlpException("output() was given no file name.");
        var path = Resolve(name);
        var append = mode.LastIndexOfAny(['a', 'w']) is var k && k >= 0 && mode[k] == 'a';
        var binary = mode.LastIndexOfAny(['t', 'b']) is var m && m >= 0 && mode[m] == 'b';
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".brd" or ".sch" or ".lbr" && !mode.Contains('F'))
            throw new UlpException($"output() will not write over a design file ({Path.GetFileName(path)}).");
        StreamWriter writer;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            writer = new StreamWriter(path, append, binary ? Encoding.Latin1 : new UTF8Encoding(false));
            if (!binary)
                writer.NewLine = Environment.NewLine;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UlpException($"output(): {path} cannot be written ({ex.Message}).");
        }
        // Text mode: "\n" written becomes the system's line end, as C does.
        TextWriter target = binary ? writer : new NewLineWriter(writer);
        PushOutput(target);
        try
        {
            Escape(RunBody(body, scope, null, null, null));
        }
        finally
        {
            PopOutput();
        }
    }

    private sealed class NewLineWriter(StreamWriter inner) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;
        public override void Write(char value)
        {
            if (value == '\n')
                inner.Write(Environment.NewLine);
            else
                inner.Write(value);
        }

        public override void Write(string? value)
        {
            if (value is null)
                return;
            inner.Write(Environment.NewLine == "\n" ? value : value.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>A path as a ULP gives it: forward slashes, and relative to the design's folder.</summary>
    internal string Resolve(string path)
    {
        if (path.Length == 0)
            return path;
        path = path.Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(path) ? path : Path.Combine(Host.WorkFolder, path);
    }

    private static string FileName(string s)
    {
        var slash = s.LastIndexOfAny(['/', '\\']);
        return slash < 0 ? s : s[(slash + 1)..];
    }

    private static string FileDir(string s)
    {
        var slash = s.LastIndexOfAny(['/', '\\']);
        return slash < 0 ? "" : s[..(slash + 1)];
    }

    private void SetArray(Expr target, Scope scope, UlpArray array)
    {
        var lvalue = LValue(target, scope);
        if (lvalue.Get() is UlpArray existing)
        {
            existing.Items.Clear();
            foreach (var item in array.Items)
                existing.Items.Add(Values.Convert(item, existing.ElementType));
        }
        else
            lvalue.Set(array);
    }

    private int FileGlob(CallExpr call, Scope scope)
    {
        var pattern = Values.ToText(Eval(call.Args[1], scope)).Replace('\\', '/');
        var results = new List<object?>();
        try
        {
            var dirOnly = pattern.EndsWith('/');
            var slash = pattern.LastIndexOf('/', dirOnly ? pattern.Length - 2 : pattern.Length - 1);
            var folder = dirOnly ? pattern.TrimEnd('/') : slash < 0 ? "" : pattern[..slash];
            var mask = dirOnly ? "*" : slash < 0 ? pattern : pattern[(slash + 1)..];
            var where = Resolve(folder.Length == 0 ? "." : folder);
            if (Directory.Exists(where))
            {
                var prefix = dirOnly ? pattern : slash < 0 ? "" : pattern[..(slash + 1)];
                var dirs = Directory.GetDirectories(where, mask).Select(d => prefix + Path.GetFileName(d) + "/").Order(StringComparer.OrdinalIgnoreCase);
                var files = Directory.GetFiles(where, mask).Select(f => prefix + Path.GetFileName(f)).Order(StringComparer.OrdinalIgnoreCase);
                results.AddRange(dirs.Concat(files));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
        SetArray(call.Args[0], scope, new UlpArray(UlpType.String, results));
        return results.Count;
    }

    private int FileRead(CallExpr call, Scope scope)
    {
        var name = Values.ToText(Eval(call.Args[1], scope));
        var target = LValue(call.Args[0], scope);
        if (name.Trim().Length == 0)
        {
            _fileError = "No file name.";
            return -1;
        }
        var path = Resolve(name);
        try
        {
            switch (target.Get())
            {
                case UlpArray { ElementType.Base: BaseType.Char } chars:
                {
                    var bytes = File.ReadAllBytes(path);
                    chars.Items.Clear();
                    chars.Items.AddRange(bytes.Select(b => (object?)new UlpChar(b)));
                    return bytes.Length;
                }
                case UlpArray lines:
                {
                    var text = ReadText(path).Split('\n');
                    var list = text.Length > 0 && text[^1].Length == 0 ? text[..^1] : text;
                    lines.Items.Clear();
                    lines.Items.AddRange(list.Select(l => (object?)l.TrimEnd('\r')));
                    return list.Length;
                }
                default:
                {
                    var text = ReadText(path).Replace("\r\n", "\n");
                    target.Set(text);
                    return text.Length;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fileError = ex.Message;
            Host.Status($"fileread: {ex.Message}");
            return -1;
        }
    }

    private static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static int IndexOf(string s, string t, int start)
    {
        if (start < 0 || start > s.Length)
            return -1;
        return t.Length == 0 ? -1 : s.IndexOf(t, start, StringComparison.Ordinal);
    }

    private static int LastIndexOf(string s, string t, int start)
    {
        if (t.Length == 0 || s.Length == 0)
            return -1;
        start = Math.Min(start, s.Length - 1);
        if (start < 0)
            return -1;
        return s.LastIndexOf(t, start, StringComparison.Ordinal);
    }

    private int RegexFind(CallExpr call, Scope scope)
    {
        var s = Values.ToText(Eval(call.Args[0], scope));
        var pattern = Values.ToText(Eval(call.Args[1], scope));
        var start = call.Args.Count > 2 ? Values.ToInt(Eval(call.Args[2], scope)) : 0;
        if (start < 0 || start > s.Length)
            return -1;
        Match match;
        try
        {
            match = new Regex(pattern).Match(s, start);
        }
        catch (ArgumentException)
        {
            return -1;
        }
        if (call.Args.Count > 3)
            LValue(call.Args[3], scope).Set(match.Success ? match.Length : 0);
        return match.Success ? match.Index : -1;
    }

    internal static double ParseReal(string s)
    {
        var m = Regex.Match(s, @"^\s*[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?");
        return m.Success ? double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture) : 0;
    }

    internal static int ParseInt(string s)
    {
        var m = Regex.Match(s, @"^\s*([-+]?)(0[xX][0-9a-fA-F]+|0[0-7]*|[1-9]\d*)");
        if (!m.Success)
            return 0;
        var sign = m.Groups[1].Value == "-" ? -1 : 1;
        var digits = m.Groups[2].Value;
        long value = digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(digits[2..], 16)
            : digits.Length > 1 && digits[0] == '0' ? Convert.ToInt64(digits, 8)
            : long.TryParse(digits, out var d) ? d : long.MaxValue;
        return (int)Math.Clamp(sign * value, int.MinValue, int.MaxValue);
    }

    private string Lookup(CallExpr call, Scope scope)
    {
        if (Eval(call.Args[0], scope) is not UlpArray array || array.Count == 0)
            return "";
        var key = Values.ToText(Eval(call.Args[1], scope));
        var field = Eval(call.Args[2], scope);
        var separator = call.Args.Count > 3 ? (char)Values.ToInt(Eval(call.Args[3], scope)) : '\t';
        var header = Fields(Values.ToText(array.Items[0]), separator);
        int index;
        if (field is string name)
        {
            index = header.IndexOf(name);
            if (index < 0)
                return "";
            if (key.Length == 0)
                return header[index];
        }
        else
            index = Values.ToInt(field);
        foreach (var record in array.Items.Select(Values.ToText))
        {
            var fields = Fields(record, separator);
            if (fields.Count > 0 && (key.Length == 0 || fields[0] == key))
                return index >= 0 && index < fields.Count ? fields[index] : "";
        }
        return "";
    }

    // Fields of a record; one in double quotes may hold the separator, "" inside it is one ".
    private static List<string> Fields(string record, char separator)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < record.Length; i++)
        {
            var c = record[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < record.Length && record[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (c == '"')
                    quoted = false;
                else
                    current.Append(c);
            }
            else if (c == '"' && current.Length == 0)
                quoted = true;
            else if (c == separator)
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
                current.Append(c);
        }
        fields.Add(current.ToString());
        return fields;
    }

    private void Sort(CallExpr call, Scope scope)
    {
        var n = Values.ToInt(Eval(call.Args[0], scope));
        var arrays = call.Args.Skip(1).Select(x => Eval(x, scope) as UlpArray ?? throw new UlpException("sort() wants arrays.")).ToList();
        if (arrays.Count == 0)
            return;
        n = Math.Max(0, n);
        int Compare(UlpArray array, int x, int y)
        {
            var p = array.Get(x);
            var q = array.Get(y);
            if (p is string s && q is string t)
                return array.ElementType.Numeric ? NumericCompare(s, t) : string.CompareOrdinal(s, t);
            return Values.ToReal(p).CompareTo(Values.ToReal(q));
        }
        if (arrays.Count == 1)
        {
            var array = arrays[0];
            var order = Enumerable.Range(0, n).ToList();
            order.Sort((x, y) => Compare(array, x, y) is var c && c != 0 ? c : x.CompareTo(y));
            var sorted = order.Select(array.Get).ToList();
            for (var i = 0; i < n; i++)
                array.Set(i, sorted[i]);
            return;
        }
        var index = arrays[0];
        var keys = arrays.Skip(1).ToList();
        var indices = Enumerable.Range(0, n).ToList();
        indices.Sort((x, y) =>
        {
            foreach (var key in keys)
            {
                var c = Compare(key, x, y);
                if (c != 0)
                    return c;
            }
            return x.CompareTo(y);
        });
        index.Items.Clear();
        foreach (var i in indices)
            index.Items.Add(i);
    }

    // "numeric" strings: a number at the end counts as a number, so IC2 comes before IC10.
    public static int NumericCompare(string a, string b)
    {
        var i = 0;
        var j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                var si = i;
                var sj = j;
                while (i < a.Length && char.IsDigit(a[i]))
                    i++;
                while (j < b.Length && char.IsDigit(b[j]))
                    j++;
                var x = a[si..i].TrimStart('0');
                var y = b[sj..j].TrimStart('0');
                if (x.Length != y.Length)
                    return x.Length.CompareTo(y.Length);
                var c = string.CompareOrdinal(x, y);
                if (c != 0)
                    return c;
                continue;
            }
            if (a[i] != b[j])
                return a[i].CompareTo(b[j]);
            i++;
            j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    private static int Palette(int index, int type)
    {
        // Eagle's default palette for a black background, as 0xaarrggbb; enough for ULPs that ask.
        uint[] colors =
        [
            0xFF000000, 0xFF23238D, 0xFF238D23, 0xFF238D8D, 0xFF8D2323, 0xFF8D238D, 0xFF8D8D23, 0xFF8D8D8D,
            0xFF272727, 0xFF0000B4, 0xFF00B400, 0xFF00B4B4, 0xFFB40000, 0xFFB400B4, 0xFFB4B400, 0xFFB4B4B4,
        ];
        if (index < 0)
            return type == 0 ? unchecked((int)0xFFFFFFFF) : unchecked((int)0xFF000000);
        return unchecked((int)colors[index % colors.Length]);
    }

    private static DateTime Local(int t) => DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime;

    private static string TimeText(int t, string? format)
    {
        if (format is null)
            return Local(t).ToString(CultureInfo.CurrentCulture);
        var utc = format.StartsWith('U');
        if (utc)
            format = format[1..];
        var time = utc ? DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime : Local(t);
        var ampm = format.Contains("AP") || format.Contains("ap");
        var result = new StringBuilder();
        var culture = CultureInfo.InvariantCulture;
        for (var i = 0; i < format.Length;)
        {
            var c = format[i];
            var run = 1;
            while (i + run < format.Length && format[i + run] == c)
                run++;
            string? piece = c switch
            {
                'd' => run switch { 1 => time.Day.ToString(culture), 2 => time.Day.ToString("00", culture), 3 => time.ToString("ddd", culture), _ => time.ToString("dddd", culture) },
                'M' => run switch { 1 => time.Month.ToString(culture), 2 => time.Month.ToString("00", culture), 3 => time.ToString("MMM", culture), _ => time.ToString("MMMM", culture) },
                'y' when run >= 4 => time.Year.ToString("0000", culture),
                'y' when run >= 2 => (time.Year % 100).ToString("00", culture),
                'h' => (ampm ? (time.Hour % 12 == 0 ? 12 : time.Hour % 12) : time.Hour).ToString(run >= 2 ? "00" : "0", culture),
                'm' => time.Minute.ToString(run >= 2 ? "00" : "0", culture),
                's' => time.Second.ToString(run >= 2 ? "00" : "0", culture),
                'z' => run >= 3 ? "000" : "0",
                _ => null,
            };
            if (piece is not null)
            {
                result.Append(piece);
                i += c == 'y' ? (run >= 4 ? 4 : 2) : c is 'd' or 'M' ? Math.Min(run, 4) : c == 'z' ? (run >= 3 ? 3 : 1) : Math.Min(run, 2);
                continue;
            }
            if ((c == 'A' && i + 1 < format.Length && format[i + 1] == 'P') || (c == 'a' && i + 1 < format.Length && format[i + 1] == 'p'))
            {
                var pm = time.Hour >= 12;
                result.Append(c == 'A' ? (pm ? "PM" : "AM") : (pm ? "pm" : "am"));
                i += 2;
                continue;
            }
            result.Append(c);
            i++;
        }
        return result.ToString();
    }

    private static XElement? XmlRoot(string xml)
    {
        try
        {
            return XDocument.Parse(xml).Root;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    private static IEnumerable<XElement> XmlAll(string xml, string tag)
    {
        var root = XmlRoot(xml);
        if (root is null)
            return [];
        var path = tag.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length == 0 || path[0] != root.Name.LocalName)
            return [];
        IEnumerable<XElement> level = [root];
        foreach (var step in path.Skip(1))
            level = level.SelectMany(e => e.Elements().Where(x => x.Name.LocalName == step));
        return level;
    }

    private static XElement? Xml(string xml, string tag) => XmlAll(xml, tag).FirstOrDefault();

    // ----- printf -----

    /// <summary>printf/sprintf formatting as C does it: %d %i %o %x %X %u %c %s %f %e %E %g %G %%, flags, width, precision.</summary>
    public static string Format(string format, IReadOnlyList<object?> args)
    {
        var result = new StringBuilder();
        var next = 0;
        object? Take() => next < args.Count ? args[next++] : null;
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c != '%')
            {
                result.Append(c);
                continue;
            }
            if (i + 1 < format.Length && format[i + 1] == '%')
            {
                result.Append('%');
                i++;
                continue;
            }
            var j = i + 1;
            var flags = "";
            while (j < format.Length && "-+ #0".Contains(format[j]))
                flags += format[j++];
            int? width = null;
            if (j < format.Length && format[j] == '*')
            {
                width = Values.ToInt(Take());
                j++;
            }
            else
            {
                var start = j;
                while (j < format.Length && char.IsDigit(format[j]))
                    j++;
                if (j > start)
                    width = int.Parse(format[start..j], CultureInfo.InvariantCulture);
            }
            int? precision = null;
            if (j < format.Length && format[j] == '.')
            {
                j++;
                if (j < format.Length && format[j] == '*')
                {
                    precision = Values.ToInt(Take());
                    j++;
                }
                else
                {
                    var start = j;
                    while (j < format.Length && char.IsDigit(format[j]))
                        j++;
                    precision = j > start ? int.Parse(format[start..j], CultureInfo.InvariantCulture) : 0;
                }
            }
            while (j < format.Length && "hlLqjzt".Contains(format[j]))
                j++;
            if (j >= format.Length)
            {
                result.Append(format[i..]);
                break;
            }
            var conversion = format[j];
            var piece = Convert1(conversion, flags, precision, Take());
            if (width is { } w)
            {
                if (w < 0)
                {
                    flags += "-";
                    w = -w;
                }
                if (piece.Length < w)
                {
                    if (flags.Contains('-'))
                        piece = piece.PadRight(w);
                    else if (flags.Contains('0') && conversion is not ('s' or 'c') && !(precision is not null && conversion is 'd' or 'i' or 'u' or 'x' or 'X' or 'o'))
                    {
                        var sign = piece.Length > 0 && piece[0] is '-' or '+' or ' ' ? piece[..1] : "";
                        var prefix = piece.StartsWith(sign + "0x", StringComparison.OrdinalIgnoreCase) ? piece.Substring(sign.Length, 2) : "";
                        var body = piece[(sign.Length + prefix.Length)..];
                        piece = sign + prefix + body.PadLeft(w - sign.Length - prefix.Length, '0');
                    }
                    else
                        piece = piece.PadLeft(w);
                }
            }
            result.Append(piece);
            i = j;
        }
        return result.ToString();
    }

    private static string Convert1(char conversion, string flags, int? precision, object? value)
    {
        var culture = CultureInfo.InvariantCulture;
        string Signed(string digits, bool negative) =>
            (negative ? "-" : flags.Contains('+') ? "+" : flags.Contains(' ') ? " " : "") + digits;
        switch (conversion)
        {
            case 'd' or 'i':
            {
                var n = (long)Values.ToInt(value);
                var digits = Math.Abs(n).ToString(culture);
                if (precision is { } p)
                    digits = p == 0 && n == 0 ? "" : digits.PadLeft(p, '0');
                return Signed(digits, n < 0);
            }
            case 'u':
            {
                var n = unchecked((uint)Values.ToInt(value));
                var digits = n.ToString(culture);
                return precision is { } p ? digits.PadLeft(p, '0') : digits;
            }
            case 'o' or 'x' or 'X':
            {
                var n = unchecked((uint)Values.ToInt(value));
                var digits = conversion == 'o' ? Convert.ToString(n, 8) : n.ToString(conversion == 'x' ? "x" : "X", culture);
                if (precision is { } p)
                    digits = digits.PadLeft(p, '0');
                if (flags.Contains('#') && n != 0)
                    digits = (conversion == 'o' ? "0" : conversion == 'x' ? "0x" : "0X") + digits;
                return digits;
            }
            case 'c':
                return value is string first ? (first.Length > 0 ? first[..1] : "") : ((char)Values.ToInt(value)).ToString();
            case 's':
            {
                var s = Values.ToText(value is UlpChar ch ? ch.ToString() : value);
                return precision is { } p && p < s.Length ? s[..p] : s;
            }
            case 'f' or 'F' or 'e' or 'E' or 'g' or 'G':
            {
                var d = Values.ToReal(value);
                var text = FormatReal(d, conversion, precision ?? 6, flags.Contains('#'));
                var negative = text.StartsWith('-');
                return Signed(negative ? text[1..] : text, negative);
            }
        }
        return "%" + conversion;
    }

    private static string FormatReal(double d, char conversion, int precision, bool alternate)
    {
        var culture = CultureInfo.InvariantCulture;
        if (double.IsNaN(d))
            return "nan";
        if (double.IsInfinity(d))
            return d < 0 ? "-inf" : "inf";
        switch (conversion)
        {
            case 'f' or 'F':
                return d.ToString("F" + precision, culture);
            case 'e' or 'E':
                return Exponent(d, precision, conversion == 'E');
            default:
            {
                var p = precision == 0 ? 1 : precision;
                if (d == 0)
                    return alternate ? 0.0.ToString("F" + (p - 1), culture) : "0";
                var exponent = (int)Math.Floor(Math.Log10(Math.Abs(d)));
                // Rounding may push it up a power of ten.
                var rounded = double.Parse(d.ToString("E" + (p - 1), culture), culture);
                exponent = rounded == 0 ? 0 : (int)Math.Floor(Math.Log10(Math.Abs(rounded)));
                string text;
                if (exponent < -4 || exponent >= p)
                    text = Exponent(d, p - 1, conversion == 'G');
                else
                    text = d.ToString("F" + Math.Max(0, p - 1 - exponent), culture);
                if (!alternate)
                {
                    var e = text.IndexOfAny(['e', 'E']);
                    var mantissa = e < 0 ? text : text[..e];
                    var tail = e < 0 ? "" : text[e..];
                    if (mantissa.Contains('.'))
                        mantissa = mantissa.TrimEnd('0').TrimEnd('.');
                    text = mantissa + tail;
                }
                return text;
            }
        }
    }

    private static string Exponent(double d, int precision, bool upper)
    {
        var text = d.ToString((upper ? "E" : "e") + precision, CultureInfo.InvariantCulture);
        // .NET writes e+006; C writes e+06.
        var e = text.IndexOfAny(['e', 'E']);
        var sign = text[e + 1];
        var digits = text[(e + 2)..].TrimStart('0');
        if (digits.Length < 2)
            digits = digits.PadLeft(2, '0');
        return text[..(e + 1)] + sign + digits;
    }
}
