using System.Globalization;
using System.Text;

namespace FalconEDA.Ulp;

/// <summary>A variable: its type and value (a value assigned is converted to the type).</summary>
public sealed class Var
{
    public Var(UlpType type, object? value = null)
    {
        Type = type;
        Value = value ?? Values.Default(type);
    }

    public UlpType Type { get; }

    // A string grown with += is kept in a builder until it is read, so building a long text stays fast.
    private object? _value;
    private System.Text.StringBuilder? _builder;

    public object? Value
    {
        get
        {
            if (_builder is not null)
            {
                _value = _builder.ToString();
                _builder = null;
            }
            return _value;
        }
        private set
        {
            _builder = null;
            _value = value;
        }
    }

    public void Set(object? value) => Value = Values.Convert(value, Type);

    /// <summary>s += text for a string variable.</summary>
    internal void Append(string text)
    {
        if (_builder is null)
        {
            _builder = new System.Text.StringBuilder((string?)_value ?? "", Math.Max(16, ((string?)_value)?.Length * 2 ?? 16));
        }
        _builder.Append(text);
    }

    /// <summary>For a by-reference builtin argument: sets the value as it is (arrays are filled in place).</summary>
    internal void SetRaw(object? value) => Value = value;
}

/// <summary>An array: grows when written past its end; reading past the end gives the type's empty value.</summary>
public sealed class UlpArray
{
    public UlpArray(UlpType elementType, IEnumerable<object?>? items = null)
    {
        ElementType = elementType;
        Items = items?.ToList() ?? new List<object?>();
    }

    public UlpType ElementType { get; }
    public List<object?> Items { get; }
    public int Count => Items.Count;

    public object? Get(int index) => index >= 0 && index < Items.Count ? Items[index] : Values.Default(ElementType);

    public void Set(int index, object? value)
    {
        if (index < 0)
            throw new UlpException($"Array index {index} is below 0.");
        if (index > 10_000_000)
            throw new UlpException($"Array index {index} is too large.");
        while (Items.Count <= index)
            Items.Add(Values.Default(ElementType));
        Items[index] = Values.Convert(value, ElementType);
    }

    public UlpArray Copy() => new(ElementType, Items.Select(i => i is UlpArray a ? a.Copy() : i));
}

/// <summary>Something that can be assigned to: a variable, an array element, a character of a string.</summary>
public interface ILValue
{
    object? Get();
    void Set(object? value);
}

internal sealed class VarRef(Var v) : ILValue
{
    public Var Var { get; } = v;
    public object? Get() => Var.Value;
    public void Set(object? value) => Var.Set(value);
}

internal sealed class ElementRef(UlpArray array, int index) : ILValue
{
    public object? Get() => array.Get(index);
    public void Set(object? value) => array.Set(index, value);
}

internal sealed class CharRef(ILValue text, int index) : ILValue
{
    public object? Get()
    {
        var s = (string?)text.Get() ?? "";
        return new UlpChar(index >= 0 && index < s.Length ? s[index] & 0xFFFF : 0);
    }

    public void Set(object? value)
    {
        var s = (string?)text.Get() ?? "";
        var code = Values.ToInt(value);
        if (index < 0 || index > s.Length)
            return;
        // A 0 put into a string cuts it there, as in C.
        if (code == 0)
            text.Set(s[..index]);
        else if (index == s.Length)
            text.Set(s + (char)code);
        else
            text.Set(s[..index] + (char)code + s[(index + 1)..]);
    }
}

/// <summary>The value rules of the language: defaults, conversions, truth, arithmetic.</summary>
public static class Values
{
    public static object? Default(UlpType type) => type.Dimensions > 0
        ? new UlpArray(type.Element)
        : type.Base switch
        {
            BaseType.Char => new UlpChar(0),
            BaseType.Int => 0,
            BaseType.Real => 0.0,
            BaseType.String => "",
            _ => null,
        };

    public static object? Convert(object? value, UlpType type)
    {
        if (type.Dimensions > 0)
            return value is UlpArray a ? a : new UlpArray(type.Element);
        return type.Base switch
        {
            BaseType.Char => new UlpChar(ToInt(value) & 0xFF),
            BaseType.Int => ToInt(value),
            BaseType.Real => ToReal(value),
            BaseType.String => value switch
            {
                string s => s,
                UlpChar c => c.Code == 0 ? "" : ((char)c.Code).ToString(),
                int i => i == 0 ? "" : ((char)i).ToString(),
                null => "",
                _ => ToText(value),
            },
            _ => value,
        };
    }

    public static int ToInt(object? value) => value switch
    {
        int i => i,
        UlpChar c => c.Code,
        double d => double.IsNaN(d) ? 0 : d >= int.MaxValue ? int.MaxValue : d <= int.MinValue ? int.MinValue : (int)d,
        bool b => b ? 1 : 0,
        string s => s.Length > 0 ? 1 : 0,
        null => 0,
        _ => 1,
    };

    public static double ToReal(object? value) => value switch
    {
        double d => d,
        int i => i,
        UlpChar c => c.Code,
        null => 0,
        _ => ToInt(value),
    };

    public static bool Truth(object? value) => value switch
    {
        int i => i != 0,
        double d => d != 0,
        UlpChar c => c.Code != 0,
        string s => s.Length > 0,
        null => false,
        UlpObject o => o.IsValid,
        _ => true,
    };

    public static string ToText(object? value) => value switch
    {
        string s => s,
        UlpChar c => ((char)c.Code).ToString(),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        null => "",
        _ => value.ToString() ?? "",
    };

    public static bool IsNumber(object? v) => v is int or double or UlpChar;
}

/// <summary>How a statement ended: normally, or by break, continue or return.</summary>
internal enum Flow { Normal, Break, Continue, Return }

/// <summary>exit(): the program ends, with a number or a command for the editor.</summary>
public sealed class UlpExit(int code, string? command) : Exception("exit")
{
    public int Code { get; } = code;
    public string? Command { get; } = command;
}

/// <summary>A block's variables, inside the block around it.</summary>
public sealed class Scope(Scope? parent)
{
    private readonly Dictionary<string, Var> _vars = new(StringComparer.Ordinal);
    public Scope? Parent { get; } = parent;

    public Var? Find(string name)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s._vars.TryGetValue(name, out var v))
                return v;
        }
        return null;
    }

    public Var Declare(string name, UlpType type, object? value = null)
    {
        var v = new Var(type, value);
        _vars[name] = v;
        return v;
    }

    public void Bind(string name, Var v) => _vars[name] = v;
}

/// <summary>
/// Runs a ULP: definitions and statements in order (or main() when there is one). The world outside (the design,
/// files, dialogs, the editor) is reached through <see cref="IUlpHost"/>.
/// </summary>
public sealed partial class Interpreter
{
    private readonly Dictionary<string, FunctionDef> _functions = new(StringComparer.Ordinal);
    private readonly Scope _globals = new(null);
    private readonly Stack<TextWriter> _outputs = new();
    private object? _returned;
    private Flow _escape;
    private int _depth;
    private Node? _at;

    public Interpreter(IUlpHost host, string programPath, IReadOnlyList<string> arguments, string usage)
    {
        Host = host;
        ProgramPath = programPath;
        Usage = usage;
        var argv = new UlpArray(UlpType.String, new object?[] { programPath }.Concat(arguments));
        _globals.Declare("argv", new UlpType(BaseType.String, Dimensions: 1), argv);
        _globals.Declare("argc", UlpType.Int, argv.Count);
        DeclareConstants();
    }

    public IUlpHost Host { get; }
    public string ProgramPath { get; }
    public string Usage { get; }

    /// <summary>Reads and runs a ULP file. Returns the exit code and the command it hands to the editor, if any.</summary>
    public static (int Code, string? Command) RunFile(IUlpHost host, string path, IReadOnlyList<string> arguments)
    {
        var (tokens, usage) = Lexer.Read(path, host.FindInclude);
        var program = new Parser(tokens).ParseProgram();
        return new Interpreter(host, path, arguments, usage).Run(program);
    }

    public static (int Code, string? Command) RunText(IUlpHost host, string text, IReadOnlyList<string>? arguments = null)
    {
        var (tokens, usage) = Lexer.ReadText(text);
        var program = new Parser(tokens).ParseProgram();
        return new Interpreter(host, "program.ulp", arguments ?? [], usage).Run(program);
    }

    public (int Code, string? Command) Run(IReadOnlyList<Stmt> program)
    {
        try
        {
            foreach (var item in program)
            {
                if (item is FunctionDef f)
                {
                    _functions[f.Name] = f;
                    continue;
                }
                var flow = Exec(item, _globals);
                if (flow == Flow.Return)
                    return (Values.ToInt(_returned), null);
            }
            if (_functions.ContainsKey("main"))
                return (Values.ToInt(CallUser(_functions["main"], [], _globals)), null);
            return (0, null);
        }
        catch (UlpExit exit)
        {
            return (exit.Code, exit.Command);
        }
        catch (UlpException ex) when (ex.File is null && _at is not null)
        {
            throw new UlpException(ex.Message, _at.File, _at.Line);
        }
        catch (Exception ex) when (ex is not UlpException && _at is not null)
        {
            throw new UlpException(ex.Message, _at.File, _at.Line);
        }
        finally
        {
            while (_outputs.Count > 0)
                _outputs.Pop().Dispose();
        }
    }

    // ----- Statements -----

    private Flow Exec(Stmt stmt, Scope scope)
    {
        _at = stmt;
        switch (stmt)
        {
            case ExprStmt { Expr: AssignExpr { Op: "+=", Target: NameExpr name } append }
                when scope.Find(name.Name) is { Type: { Base: BaseType.String, Dimensions: 0 } } textVar:
            {
                // s += text; on its own: appended in place (the value of the expression is not needed).
                var right = Eval(append.Value, scope);
                textVar.Append(right switch
                {
                    UlpChar c => c.Code == 0 ? "" : ((char)c.Code).ToString(),
                    int i => i == 0 ? "" : ((char)i).ToString(),
                    _ => Values.ToText(right),
                });
                return Flow.Normal;
            }
            case ExprStmt e:
            {
                Eval(e.Expr, scope);
                // A return or break inside the statement of a loop member or builtin statement goes on outwards.
                var escape = _escape;
                _escape = Flow.Normal;
                return escape;
            }
            case BlockStmt b:
                return ExecBlock(b.Items, new Scope(scope));
            case VarStmt v:
                Declare(v, scope);
                return Flow.Normal;
            case IfStmt i:
                if (Values.Truth(Eval(i.Test, scope)))
                    return Exec(i.Then, scope);
                return i.Else is null ? Flow.Normal : Exec(i.Else, scope);
            case WhileStmt w:
                while (Values.Truth(Eval(w.Test, scope)))
                {
                    var flow = Exec(w.Body, scope);
                    if (flow == Flow.Break)
                        break;
                    if (flow == Flow.Return)
                        return flow;
                }
                return Flow.Normal;
            case DoStmt d:
                do
                {
                    var flow = Exec(d.Body, scope);
                    if (flow == Flow.Break)
                        break;
                    if (flow == Flow.Return)
                        return flow;
                }
                while (Values.Truth(Eval(d.Test, scope)));
                return Flow.Normal;
            case ForStmt f:
            {
                // A variable defined in the for's start lives on in the enclosing block, as the manual says.
                if (f.Init is not null)
                    Exec(f.Init, scope);
                while (f.Test is null || Values.Truth(Eval(f.Test, scope)))
                {
                    var flow = Exec(f.Body, scope);
                    if (flow == Flow.Break)
                        break;
                    if (flow == Flow.Return)
                        return flow;
                    if (f.Step is not null)
                        Eval(f.Step, scope);
                }
                return Flow.Normal;
            }
            case SwitchStmt s:
                return ExecSwitch(s, scope);
            case CaseStmt:
            case EmptyStmt:
                return Flow.Normal;
            case BreakStmt:
                return Flow.Break;
            case ContinueStmt:
                return Flow.Continue;
            case ReturnStmt r:
                _returned = r.Value is null ? null : Eval(r.Value, scope);
                return Flow.Return;
            case EnumStmt en:
            {
                var next = 0;
                foreach (var (name, value) in en.Items)
                {
                    if (value is not null)
                        next = Values.ToInt(Eval(value, scope));
                    scope.Declare(name, UlpType.Int, next);
                    next++;
                }
                return Flow.Normal;
            }
            case FunctionDef fd:
                _functions[fd.Name] = fd;
                return Flow.Normal;
        }
        throw new UlpException($"Cannot run {stmt.GetType().Name}.");
    }

    private Flow ExecBlock(IReadOnlyList<Stmt> items, Scope scope)
    {
        foreach (var item in items)
        {
            var flow = Exec(item, scope);
            if (flow != Flow.Normal)
                return flow;
        }
        return Flow.Normal;
    }

    private Flow ExecSwitch(SwitchStmt s, Scope scope)
    {
        var value = Values.ToInt(Eval(s.Value, scope));
        var inner = new Scope(scope);
        var start = -1;
        for (var i = 0; i < s.Items.Count && start < 0; i++)
        {
            if (s.Items[i] is CaseStmt { Value: { } v } && Values.ToInt(Eval(v, inner)) == value)
                start = i;
        }
        if (start < 0)
            start = s.Items.ToList().FindIndex(x => x is CaseStmt { Value: null });
        if (start < 0)
            return Flow.Normal;
        for (var i = start; i < s.Items.Count; i++)
        {
            var flow = Exec(s.Items[i], inner);
            if (flow == Flow.Break)
                return Flow.Normal;
            if (flow != Flow.Normal)
                return flow;
        }
        return Flow.Normal;
    }

    private void Declare(VarStmt v, Scope scope)
    {
        foreach (var d in v.Items)
        {
            var type = v.Type with { Dimensions = v.Type.Dimensions + d.Dimensions };
            var variable = scope.Declare(d.Name, type);
            if (d.Init is InitList list)
                variable.Set(FromList(list, type, scope));
            else if (d.Init is not null)
            {
                var value = Eval(d.Init, scope);
                variable.Set(value is UlpArray a && type.Dimensions > 0 ? a.Copy() : value);
            }
        }
    }

    private UlpArray FromList(InitList list, UlpType type, Scope scope)
    {
        var element = type.Dimensions > 0 ? type.Element : type;
        return new UlpArray(element, list.Items.Select(item => item is InitList inner
            ? FromList(inner, element, scope)
            : Values.Convert(Eval((Expr)item, scope), element)));
    }

    // ----- Expressions -----

    internal object? Eval(Expr expr, Scope scope)
    {
        switch (expr)
        {
            case LiteralExpr l:
                return l.Value;
            case NameExpr n:
            {
                if (scope.Find(n.Name) is { } v)
                    return v.Value;
                if (NamedValue(n.Name, out var named))
                    return named;
                throw new UlpException($"Unknown name {n.Name}.", n.File, n.Line);
            }
            case UnaryExpr u:
            {
                var value = Eval(u.Operand, scope);
                return u.Op switch
                {
                    "!" => Values.Truth(value) ? 0 : 1,
                    "~" => ~Values.ToInt(value),
                    "-" => value is double d ? -d : unchecked(-Values.ToInt(value)),
                    _ => value is UlpChar c ? c.Code : value,
                };
            }
            case StepExpr s:
            {
                var target = LValue(s.Target, scope);
                var old = target.Get();
                var delta = s.Op == "++" ? 1 : -1;
                object? updated = old switch
                {
                    double d => d + delta,
                    UlpChar c => new UlpChar((c.Code + delta) & 0xFF),
                    _ => unchecked(Values.ToInt(old) + delta),
                };
                target.Set(updated);
                return s.Prefix ? target.Get() : old;
            }
            case BinaryExpr b:
                return b.Op switch
                {
                    "&&" => Values.Truth(Eval(b.Left, scope)) && Values.Truth(Eval(b.Right, scope)) ? 1 : 0,
                    "||" => Values.Truth(Eval(b.Left, scope)) || Values.Truth(Eval(b.Right, scope)) ? 1 : 0,
                    _ => Operate(b.Op, Eval(b.Left, scope), Eval(b.Right, scope)),
                };
            case ConditionalExpr c:
                return Values.Truth(Eval(c.Test, scope)) ? Eval(c.Then, scope) : Eval(c.Else, scope);
            case AssignExpr a:
            {
                var target = LValue(a.Target, scope);
                var value = Eval(a.Value, scope);
                if (a.Op != "=")
                    value = Operate(a.Op[..^1], target.Get(), value);
                else if (value is UlpArray array)
                    value = array.Copy();
                target.Set(value);
                return target.Get();
            }
            case CommaExpr c:
            {
                object? last = null;
                foreach (var item in c.Items)
                    last = Eval(item, scope);
                return last;
            }
            case CastExpr c:
            {
                var value = Eval(c.Operand, scope);
                return c.Type.Base switch
                {
                    BaseType.Int => Values.ToInt(value),
                    BaseType.Real => Values.ToReal(value),
                    BaseType.Char => new UlpChar(Values.ToInt(value) & 0xFF),
                    _ => Values.ToText(value),
                };
            }
            case IndexExpr i:
            {
                // A member indexed by a layer or a name: P.diameter[LAYER_TOP], E.attribute["VALUE"].
                if (i.Target is MemberExpr member && Eval(member.Target, scope) is UlpObject owner
                    && owner.TryGetIndexed(member.Member, Eval(i.Index, scope), out var indexed))
                    return indexed;
                var target = Eval(i.Target, scope);
                var index = Eval(i.Index, scope);
                return target switch
                {
                    UlpArray a => a.Get(Values.ToInt(index)),
                    string s => new UlpChar(Values.ToInt(index) is var k && k >= 0 && k < s.Length ? s[k] & 0xFFFF : 0),
                    UlpObject o => o.Index(Values.ToText(index)),
                    null => throw new UlpException("Index of an invalid object.", i.File, i.Line),
                    _ => throw new UlpException("Only arrays and strings have elements.", i.File, i.Line),
                };
            }
            case MemberExpr m:
            {
                var target = Eval(m.Target, scope);
                if (target is UlpObject o)
                    return o.Get(m.Member);
                throw new UlpException(target is null
                    ? $"The object is not valid (reading {m.Member})."
                    : $"Only objects have members ({m.Member}).", m.File, m.Line);
            }
            case CallExpr call:
                return Call(call, scope);
            case LoopExpr loop:
                RunLoop(loop, scope);
                return 0;
            case InitList list:
                return FromList(list, UlpType.String with { Dimensions = 1 }, scope);
        }
        throw new UlpException($"Cannot work out {expr.GetType().Name}.");
    }

    internal ILValue LValue(Expr expr, Scope scope)
    {
        switch (expr)
        {
            case NameExpr n:
                return new VarRef(scope.Find(n.Name) ?? throw new UlpException($"Unknown name {n.Name}.", n.File, n.Line));
            case IndexExpr i:
            {
                var index = Values.ToInt(Eval(i.Index, scope));
                var target = LValue(i.Target, scope);
                return target.Get() switch
                {
                    UlpArray a => new ElementRef(a, index),
                    string => new CharRef(target, index),
                    _ => throw new UlpException("Only arrays and strings have elements.", i.File, i.Line),
                };
            }
            case CommaExpr { Items.Count: > 0 } c:
            {
                for (var k = 0; k < c.Items.Count - 1; k++)
                    Eval(c.Items[k], scope);
                return LValue(c.Items[^1], scope);
            }
        }
        throw new UlpException("This cannot be assigned to.", expr.File, expr.Line);
    }

    internal static object? Operate(string op, object? left, object? right)
    {
        // Strings: + joins (a char or number added is a character), comparisons are by text.
        if (left is string || right is string)
        {
            switch (op)
            {
                case "+":
                    return Values.ToText(left) + (right switch
                    {
                        UlpChar c => c.Code == 0 ? "" : ((char)c.Code).ToString(),
                        int i when left is string => i == 0 ? "" : ((char)i).ToString(),
                        _ => Values.ToText(right),
                    });
                case "==" or "!=" or "<" or "<=" or ">" or ">=":
                {
                    var compare = string.CompareOrdinal(Values.ToText(left), Values.ToText(right));
                    return Compare(op, compare) ? 1 : 0;
                }
            }
            throw new UlpException($"'{op}' does not work on strings.");
        }
        if (left is UlpObject || right is UlpObject || left is null || right is null)
        {
            if (op == "==" || op == "!=")
                return (Equals(left, right) == (op == "==")) ? 1 : 0;
            throw new UlpException($"'{op}' does not work on objects.");
        }
        if (left is double || right is double)
        {
            var a = Values.ToReal(left);
            var b = Values.ToReal(right);
            return op switch
            {
                "+" => a + b,
                "-" => a - b,
                "*" => a * b,
                "/" => b == 0 ? throw new UlpException("Division by zero.") : a / b,
                "%" => throw new UlpException("'%' works on whole numbers only."),
                "==" or "!=" or "<" or "<=" or ">" or ">=" => Compare(op, a.CompareTo(b)) ? 1 : 0,
                _ => OperateInt(op, Values.ToInt(a), Values.ToInt(b)),
            };
        }
        var result = OperateInt(op, Values.ToInt(left), Values.ToInt(right));
        // char with char stays char for arithmetic of the "larger" type rule.
        return left is UlpChar && right is UlpChar && op is "+" or "-" or "*" or "/" or "%" or "&" or "|" or "^" or "<<" or ">>"
            ? new UlpChar(Values.ToInt(result) & 0xFF)
            : result;
    }

    private static object OperateInt(string op, int a, int b) => unchecked(op switch
    {
        "+" => a + b,
        "-" => a - b,
        "*" => a * b,
        "/" => b == 0 ? throw new UlpException("Division by zero.") : a / b,
        "%" => b == 0 ? throw new UlpException("Division by zero.") : a % b,
        "&" => a & b,
        "|" => a | b,
        "^" => a ^ b,
        "<<" => a << b,
        ">>" => a >> b,
        "==" => a == b ? 1 : 0,
        "!=" => a != b ? 1 : 0,
        "<" => a < b ? 1 : 0,
        "<=" => a <= b ? 1 : 0,
        ">" => a > b ? 1 : 0,
        ">=" => a >= b ? 1 : 0,
        _ => throw new UlpException($"Unknown operator {op}."),
    });

    private static bool Compare(string op, int compare) => op switch
    {
        "==" => compare == 0,
        "!=" => compare != 0,
        "<" => compare < 0,
        "<=" => compare <= 0,
        ">" => compare > 0,
        _ => compare >= 0,
    };

    // ----- Calls -----

    private object? Call(CallExpr call, Scope scope)
    {
        _at = call;
        if (_functions.TryGetValue(call.Name, out var function))
        {
            var args = new List<object?>();
            for (var i = 0; i < call.Args.Count; i++)
            {
                var parameter = i < function.Parameters.Count ? function.Parameters[i] : null;
                if (parameter is { ByReference: true } && parameter.Type.Dimensions == 0)
                    args.Add(LValue(call.Args[i], scope));
                else
                    args.Add(Eval(call.Args[i], scope));
            }
            var result = CallUser(function, args, scope);
            _at = call;
            return result;
        }
        return Builtin(call, scope);
    }

    internal object? CallUser(FunctionDef function, IReadOnlyList<object?> args, Scope caller)
    {
        if (++_depth > 2000)
            throw new UlpException($"{function.Name} calls itself too deep.");
        try
        {
            var scope = new Scope(_globals);
            for (var i = 0; i < function.Parameters.Count; i++)
            {
                var p = function.Parameters[i];
                var value = i < args.Count ? args[i] : null;
                if (value is ILValue reference)
                    scope.Bind(p.Name, reference is VarRef vr ? vr.Var : new Var(p.Type, reference.Get()));
                else if (value is UlpArray array && p.Type.Dimensions > 0)
                    scope.Bind(p.Name, new Var(p.Type, array)); // arrays are handed over as they are
                else
                    scope.Declare(p.Name, p.Type, Values.Convert(value, p.Type));
            }
            _returned = null;
            var outerEscape = _escape;
            _escape = Flow.Normal;
            var flow = ExecBlock(function.Body.Items, scope);
            var result = flow == Flow.Return ? _returned : null;
            _returned = null;
            _escape = outerEscape;
            return function.Type.Base == BaseType.Void ? null : Values.Convert(result, function.Type);
        }
        finally
        {
            _depth--;
        }
    }

    /// <summary>
    /// Runs a statement in a new block with one variable bound (builtin statements and loop members). A break,
    /// continue or return in it is passed on to the statement around (see <see cref="Escape"/>).
    /// </summary>
    internal Flow RunBody(Stmt? body, Scope scope, string? name, UlpType? type, object? value)
    {
        if (body is null)
            return Flow.Normal;
        var inner = new Scope(scope);
        if (name is not null)
            inner.Declare(name, type ?? new UlpType(BaseType.Object, "UL_OBJECT"), value);
        return Exec(body, inner);
    }

    /// <summary>A builtin statement's body ended by break, continue or return: the enclosing statement takes it on.</summary>
    internal void Escape(Flow flow)
    {
        if (flow != Flow.Normal)
            _escape = flow;
    }

    private void RunLoop(LoopExpr loop, Scope scope)
    {
        var target = Eval(loop.Target, scope) as UlpObject
            ?? throw new UlpException($"The object is not valid (looping {loop.Member}).", loop.File, loop.Line);
        if (loop.Args.Count == 0 || loop.Args[0] is not NameExpr variable)
            throw new UlpException($"{loop.Member}() wants a variable name.", loop.File, loop.Line);
        var extra = loop.Args.Skip(1).Select(a => Eval(a, scope)).ToList();
        foreach (var item in target.Loop(loop.Member, extra).ToList())
        {
            var flow = RunBody(loop.Body, scope, variable.Name, null, item);
            if (flow == Flow.Break)
                break;
            if (flow == Flow.Return)
            {
                // A return inside a loop member leaves the function.
                _escape = Flow.Return;
                return;
            }
        }
    }

    internal TextWriter? CurrentOutput => _outputs.Count > 0 ? _outputs.Peek() : null;
    internal void PushOutput(TextWriter writer) => _outputs.Push(writer);
    internal void PopOutput() => _outputs.Pop().Dispose();
}
