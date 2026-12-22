using System.Globalization;
using System.Text;

namespace FalconEDA.Ulp;

/// <summary>A mistake in a ULP's text or at run time, with the file and line it is on.</summary>
public sealed class UlpException(string message, string? file = null, int line = 0) : Exception(message)
{
    public string? File { get; } = file;
    public int Line { get; } = line;

    public override string ToString() => File is null ? Message : $"{Path.GetFileName(File)}, line {Line}: {Message}";
}

public enum TokenKind { Name, Int, Real, Char, String, Symbol, End }

public sealed record Token(TokenKind Kind, string Text, object? Value, string File, int Line);

/// <summary>
/// Reads a ULP's text into tokens: comments go, a backslash before a line's end joins the lines, #include brings in
/// another file once, #usage gives the program's description and #require is noted.
/// </summary>
public sealed class Lexer
{
    private readonly List<Token> _tokens = new();
    private readonly HashSet<string> _included = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, string, string?> _findInclude;

    /// <summary>The text of #usage, the parts joined.</summary>
    public string Usage { get; private set; } = "";

    private Lexer(Func<string, string, string?> findInclude) => _findInclude = findInclude;

    /// <param name="findInclude">From the including file and the name in #include, the file's path (or null).</param>
    public static (List<Token> Tokens, string Usage) Read(string path, Func<string, string, string?> findInclude)
    {
        var lexer = new Lexer(findInclude);
        lexer.ReadFile(path, 0, main: true);
        lexer._tokens.Add(new Token(TokenKind.End, "", null, path, 0));
        return (lexer._tokens, lexer.Usage);
    }

    public static (List<Token> Tokens, string Usage) ReadText(string text, string name = "program.ulp")
    {
        var lexer = new Lexer((_, _) => null);
        lexer.ReadText(text, name, 0, main: true);
        lexer._tokens.Add(new Token(TokenKind.End, "", null, name, 0));
        return (lexer._tokens, lexer.Usage);
    }

    private void ReadFile(string path, int depth, bool main)
    {
        if (!_included.Add(Path.GetFullPath(path)))
            return;
        if (depth > 10)
            throw new UlpException("#include goes deeper than 10 files.", path);
        // ULPs are mostly Latin-1 (Eagle's own are); UTF-8 when it is clearly that.
        var bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(bytes);
        }
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        ReadText(text, path, depth, main);
    }

    private void ReadText(string text, string file, int depth, bool main)
    {
        var i = 0;
        var line = 1;
        var atLineStart = true;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
                i++;
                atLineStart = true;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '\\' && i + 1 < text.Length && (text[i + 1] == '\n' || text[i + 1] == '\r'))
            {
                i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n')
                    i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                line += text.AsSpan(i, end - i).Count('\n');
                i = end;
                continue;
            }
            if (c == '#' && atLineStart)
            {
                i = Directive(text, i, file, ref line, depth, main);
                continue;
            }
            atLineStart = false;
            var start = i;
            if (char.IsLetter(c) || c == '_')
            {
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    i++;
                Add(TokenKind.Name, text[start..i], null, file, line);
            }
            else if (char.IsDigit(c) || (c == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
                i = Number(text, i, file, line);
            else if (c == '"')
            {
                var value = Quoted(text, ref i, '"', file, ref line);
                // Strings written next to each other are one string.
                if (_tokens.Count > 0 && _tokens[^1].Kind == TokenKind.String && _tokens[^1].File == file && !_joinBlocked)
                    _tokens[^1] = _tokens[^1] with { Value = (string)_tokens[^1].Value! + value, Text = "\"" };
                else
                    Add(TokenKind.String, "\"", value, file, line);
                _joinBlocked = false;
                continue;
            }
            else if (c == '\'')
            {
                var value = Quoted(text, ref i, '\'', file, ref line);
                Add(TokenKind.Char, "'", value.Length > 0 ? (int)(value[0] & 0xFF) : 0, file, line);
            }
            else
            {
                var symbol = Symbols.FirstOrDefault(s => string.CompareOrdinal(text, i, s, 0, s.Length) == 0)
                    ?? throw new UlpException($"Unexpected character '{c}'.", file, line);
                i += symbol.Length;
                Add(TokenKind.Symbol, symbol, null, file, line);
            }
        }
    }

    private bool _joinBlocked;

    private void Add(TokenKind kind, string text, object? value, string file, int line)
    {
        _tokens.Add(new Token(kind, text, value, file, line));
        _joinBlocked = false;
    }

    private static readonly string[] Symbols =
    [
        "<<=", ">>=", "++", "--", "<<", ">>", "<=", ">=", "==", "!=", "&&", "||", "+=", "-=", "*=", "/=", "%=", "&=", "^=", "|=",
        "+", "-", "*", "/", "%", "<", ">", "=", "!", "~", "&", "^", "|", "?", ":", ",", ";", "(", ")", "[", "]", "{", "}", ".",
    ];

    private int Number(string text, int i, string file, int line)
    {
        var start = i;
        if (text[i] == '0' && i + 1 < text.Length && (text[i + 1] == 'x' || text[i + 1] == 'X'))
        {
            i += 2;
            while (i < text.Length && Uri.IsHexDigit(text[i]))
                i++;
            Add(TokenKind.Int, text[start..i], (int)Convert.ToUInt32(text[(start + 2)..i], 16), file, line);
            return i;
        }
        while (i < text.Length && char.IsDigit(text[i]))
            i++;
        var isReal = false;
        if (i < text.Length && text[i] == '.')
        {
            isReal = true;
            i++;
            while (i < text.Length && char.IsDigit(text[i]))
                i++;
        }
        if (i < text.Length && (text[i] == 'e' || text[i] == 'E')
            && (i + 1 < text.Length && (char.IsDigit(text[i + 1]) || ((text[i + 1] == '+' || text[i + 1] == '-') && i + 2 < text.Length && char.IsDigit(text[i + 2])))))
        {
            isReal = true;
            i += 2;
            while (i < text.Length && char.IsDigit(text[i]))
                i++;
        }
        var number = text[start..i];
        if (isReal)
            Add(TokenKind.Real, number, double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture), file, line);
        else if (number.Length > 1 && number[0] == '0' && number.All(d => d is >= '0' and <= '7'))
            Add(TokenKind.Int, number, (int)Convert.ToUInt32(number, 8), file, line);
        else
            Add(TokenKind.Int, number, (int)ulong.Parse(number, CultureInfo.InvariantCulture), file, line);
        return i;
    }

    private static string Quoted(string text, ref int i, char quote, string file, ref int line)
    {
        var result = new StringBuilder();
        i++;
        while (true)
        {
            if (i >= text.Length)
                throw new UlpException("A quoted text has no end.", file, line);
            var c = text[i];
            if (c == quote)
            {
                i++;
                return result.ToString();
            }
            if (c == '\n')
                line++;
            if (c != '\\')
            {
                result.Append(c);
                i++;
                continue;
            }
            i++;
            if (i >= text.Length)
                break;
            c = text[i];
            switch (c)
            {
                case '\r' when i + 1 < text.Length && text[i + 1] == '\n':
                    i += 2;
                    line++;
                    continue;
                case '\n':
                    i++;
                    line++;
                    continue;
                case 'a': result.Append('\a'); i++; break;
                case 'b': result.Append('\b'); i++; break;
                case 'f': result.Append('\f'); i++; break;
                case 'n': result.Append('\n'); i++; break;
                case 'r': result.Append('\r'); i++; break;
                case 't': result.Append('\t'); i++; break;
                case 'v': result.Append('\v'); i++; break;
                case 'x':
                {
                    i++;
                    var start = i;
                    while (i < text.Length && i - start < 2 && Uri.IsHexDigit(text[i]))
                        i++;
                    result.Append(start == i ? 'x' : (char)Convert.ToInt32(text[start..i], 16));
                    break;
                }
                case >= '0' and <= '7':
                {
                    var start = i;
                    while (i < text.Length && i - start < 3 && text[i] is >= '0' and <= '7')
                        i++;
                    result.Append((char)Convert.ToInt32(text[start..i], 8));
                    break;
                }
                default:
                    result.Append(c);
                    i++;
                    break;
            }
        }
        return result.ToString();
    }

    private int Directive(string text, int i, string file, ref int line, int depth, bool main)
    {
        var end = i;
        while (end < text.Length && text[end] != '\n')
            end++;
        var head = text[i..end].TrimEnd('\r');
        if (head.StartsWith("#include", StringComparison.Ordinal))
        {
            var name = head["#include".Length..].Trim().Trim('"', '<', '>');
            var path = _findInclude(file, name) ?? throw new UlpException($"#include: there is no file {name}.", file, line);
            ReadFile(path, depth + 1, main: false);
            _joinBlocked = true;
            return end;
        }
        if (head.StartsWith("#usage", StringComparison.Ordinal))
        {
            // The texts may go on over several lines: read string tokens up to the first that is not followed by more.
            var j = i + "#usage".Length;
            var parts = new List<string>();
            var current = new StringBuilder();
            while (true)
            {
                while (j < text.Length)
                {
                    if (char.IsWhiteSpace(text[j]) || (text[j] == '\\' && j + 1 < text.Length && (text[j + 1] == '\n' || text[j + 1] == '\r')))
                    {
                        if (text[j] == '\n')
                            line++;
                        j++;
                    }
                    else if (text[j] == '/' && j + 1 < text.Length && text[j + 1] == '/')
                    {
                        while (j < text.Length && text[j] != '\n')
                            j++;
                    }
                    else if (text[j] == '/' && j + 1 < text.Length && text[j + 1] == '*')
                    {
                        var close = text.IndexOf("*/", j + 2, StringComparison.Ordinal);
                        close = close < 0 ? text.Length : close + 2;
                        line += text.AsSpan(j, close - j).Count('\n');
                        j = close;
                    }
                    else
                        break;
                }
                if (j < text.Length && text[j] == '"')
                {
                    current.Append(Quoted(text, ref j, '"', file, ref line));
                    continue;
                }
                if (j < text.Length && text[j] == ',')
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    j++;
                    continue;
                }
                break;
            }
            parts.Add(current.ToString());
            if (main)
                Usage = PickLanguage(parts);
            return j;
        }
        // #require and anything else: the rest of the line is not read.
        return end;
    }

    // "en: ..." / "de: ..." texts: the English one, or the first.
    private static string PickLanguage(List<string> parts)
    {
        var english = parts.FirstOrDefault(p => p.StartsWith("en:", StringComparison.OrdinalIgnoreCase));
        var text = english ?? parts[0];
        if (text.Length > 3 && text[2] == ':' && char.IsLetter(text[0]) && char.IsLetter(text[1]))
            text = text[3..].TrimStart();
        return text;
    }
}

// ----- The syntax tree -----

public enum BaseType { Void, Char, Int, Real, String, Object }

/// <summary>A type: char, int, real, string or an object type (UL_...), possibly an array of those.</summary>
public sealed record UlpType(BaseType Base, string? ObjectName = null, int Dimensions = 0, bool Numeric = false)
{
    public static readonly UlpType Int = new(BaseType.Int);
    public static readonly UlpType Real = new(BaseType.Real);
    public static readonly UlpType Char = new(BaseType.Char);
    public static readonly UlpType String = new(BaseType.String);
    public static readonly UlpType Void = new(BaseType.Void);

    public UlpType Element => this with { Dimensions = Dimensions - 1 };
    public override string ToString() => (Base == BaseType.Object ? ObjectName! : Base.ToString().ToLowerInvariant()) + string.Concat(Enumerable.Repeat("[]", Dimensions));
}

public abstract record Node
{
    public string File { get; init; } = "";
    public int Line { get; init; }
}

public abstract record Expr : Node;
public sealed record LiteralExpr(object Value) : Expr;
public sealed record NameExpr(string Name) : Expr;
public sealed record UnaryExpr(string Op, Expr Operand) : Expr;
public sealed record StepExpr(string Op, Expr Target, bool Prefix) : Expr;
public sealed record BinaryExpr(string Op, Expr Left, Expr Right) : Expr;
public sealed record ConditionalExpr(Expr Test, Expr Then, Expr Else) : Expr;
public sealed record AssignExpr(string Op, Expr Target, Expr Value) : Expr;
public sealed record CommaExpr(IReadOnlyList<Expr> Items) : Expr;
public sealed record CastExpr(UlpType Type, Expr Operand) : Expr;
public sealed record MemberExpr(Expr Target, string Member) : Expr;
public sealed record IndexExpr(Expr Target, Expr Index) : Expr;

/// <summary>A call of a function (user or builtin), with the statement that follows it for those that take one.</summary>
public sealed record CallExpr(string Name, IReadOnlyList<Expr> Args) : Expr
{
    public Stmt? Body { get; set; }
}

/// <summary>A loop member such as B.elements(E), with the statement run for each object.</summary>
public sealed record LoopExpr(Expr Target, string Member, IReadOnlyList<Expr> Args) : Expr
{
    public Stmt? Body { get; set; }
}

public sealed record InitList(IReadOnlyList<object> Items) : Expr;

public abstract record Stmt : Node;
public sealed record BlockStmt(IReadOnlyList<Stmt> Items) : Stmt;
public sealed record ExprStmt(Expr Expr) : Stmt;
public sealed record EmptyStmt : Stmt;
public sealed record Declarator(string Name, int Dimensions, Expr? Init, IReadOnlyList<Expr?> Sizes);
public sealed record VarStmt(UlpType Type, IReadOnlyList<Declarator> Items) : Stmt;
public sealed record EnumStmt(IReadOnlyList<(string Name, Expr? Value)> Items) : Stmt;
public sealed record IfStmt(Expr Test, Stmt Then, Stmt? Else) : Stmt;
public sealed record WhileStmt(Expr Test, Stmt Body) : Stmt;
public sealed record DoStmt(Stmt Body, Expr Test) : Stmt;
public sealed record ForStmt(Stmt? Init, Expr? Test, Expr? Step, Stmt Body) : Stmt;
public sealed record SwitchStmt(Expr Value, IReadOnlyList<Stmt> Items) : Stmt;
public sealed record CaseStmt(Expr? Value) : Stmt;
public sealed record BreakStmt : Stmt;
public sealed record ContinueStmt : Stmt;
public sealed record ReturnStmt(Expr? Value) : Stmt;

public sealed record Parameter(UlpType Type, string Name, bool ByReference);
public sealed record FunctionDef(UlpType Type, string Name, IReadOnlyList<Parameter> Parameters, BlockStmt Body) : Stmt;

/// <summary>Turns tokens into the syntax tree of a ULP: definitions and statements, in order.</summary>
public sealed class Parser
{
    private readonly List<Token> _tokens;
    private int _at;

    public Parser(List<Token> tokens) => _tokens = tokens;

    private static readonly HashSet<string> TypeWords = ["char", "int", "real", "string", "void", "numeric"];
    private static readonly HashSet<string> Keywords =
        ["break", "case", "char", "continue", "default", "do", "else", "enum", "for", "if", "int", "numeric", "real", "return", "string", "switch", "void", "while"];

    /// <summary>Builtins that are followed by a statement (or a block) run in their context.</summary>
    public static readonly HashSet<string> BodyBuiltins =
    [
        "board", "schematic", "library", "sheet", "deviceset", "package", "symbol", "module", "output", "project",
        "dlgDialog", "dlgGroup", "dlgHBoxLayout", "dlgVBoxLayout", "dlgGridLayout", "dlgTabWidget", "dlgTabPage", "dlgCell",
        "dlgPushButton", "dlgCheckBox", "dlgRadioButton", "dlgListView", "dlgListBox", "dlgComboBox", "dlgStringEdit",
        "dlgIntEdit", "dlgRealEdit", "dlgSpinBox", "dlgTextEdit", "dlgButtonGroup", "dlgSlider", "dlgXMLEdit",
    ];

    // Layouts that may be written without parentheses: dlgHBoxLayout { ... }.
    private static readonly HashSet<string> BareBuiltins = ["dlgHBoxLayout", "dlgVBoxLayout", "dlgGridLayout", "dlgTabWidget", "dlgStretch", "dlgSpacing"];

    private Token Peek(int ahead = 0) => _tokens[Math.Min(_at + ahead, _tokens.Count - 1)];
    private Token Next() => _tokens[_at < _tokens.Count - 1 ? _at++ : _at];
    private bool Is(string symbol, int ahead = 0) => Peek(ahead) is { Kind: TokenKind.Symbol } t && t.Text == symbol;
    private bool IsWord(string word, int ahead = 0) => Peek(ahead) is { Kind: TokenKind.Name } t && t.Text == word;

    private bool Accept(string symbol)
    {
        if (!Is(symbol))
            return false;
        _at++;
        return true;
    }

    private Token Expect(string symbol)
    {
        if (!Is(symbol))
            throw Error($"'{symbol}' expected, found '{Describe(Peek())}'.");
        return Next();
    }

    private string ExpectName()
    {
        if (Peek().Kind != TokenKind.Name)
            throw Error($"A name expected, found '{Describe(Peek())}'.");
        return Next().Text;
    }

    private static string Describe(Token t) => t.Kind switch
    {
        TokenKind.End => "end of file",
        TokenKind.String => "\"" + t.Value + "\"",
        _ => t.Text,
    };

    private UlpException Error(string message) => new(message, Peek().File, Peek().Line);

    private T At<T>(T node, Token token) where T : Node => node with { File = token.File, Line = token.Line };

    public List<Stmt> ParseProgram()
    {
        var items = new List<Stmt>();
        while (Peek().Kind != TokenKind.End)
            items.Add(TopLevel());
        return items;
    }

    private Stmt TopLevel()
    {
        // A function: type name ( ... ) { ... }
        if (StartsType(out var length) && Peek(length).Kind == TokenKind.Name && Is("(", length + 1) && !IsBuiltinStatementStart())
        {
            var start = Peek();
            var type = ParseType();
            var name = ExpectName();
            Expect("(");
            var parameters = new List<Parameter>();
            if (!(IsWord("void") && Is(")", 1)) && !Is(")"))
            {
                do
                {
                    var ptype = ParseType();
                    var byReference = Accept("&");
                    var pname = ExpectName();
                    var dims = 0;
                    while (Accept("["))
                    {
                        Expect("]");
                        dims++;
                    }
                    parameters.Add(new Parameter(ptype with { Dimensions = ptype.Dimensions + dims }, pname, byReference || dims > 0));
                }
                while (Accept(","));
            }
            else if (IsWord("void"))
                Next();
            Expect(")");
            if (Accept(";"))
                return At(new EmptyStmt(), start); // a declaration ahead of the definition
            var body = Block();
            return At(new FunctionDef(type, name, parameters, body), start);
        }
        return Statement();
    }

    private bool IsBuiltinStatementStart() => false;

    // Whether a type starts here (and how many tokens it takes).
    private bool StartsType(out int length)
    {
        length = 0;
        var t = Peek();
        if (t.Kind != TokenKind.Name)
            return false;
        if (t.Text == "numeric")
        {
            length = 2;
            return true;
        }
        if (TypeWords.Contains(t.Text) || (t.Text.StartsWith("UL_", StringComparison.Ordinal) && t.Text.Length > 3))
        {
            length = 1;
            return true;
        }
        return false;
    }

    private UlpType ParseType()
    {
        var numeric = false;
        if (IsWord("numeric"))
        {
            Next();
            numeric = true;
        }
        var word = ExpectName();
        return word switch
        {
            "char" => UlpType.Char,
            "int" => UlpType.Int,
            "real" => UlpType.Real,
            "string" => UlpType.String with { Numeric = numeric },
            "void" => UlpType.Void,
            _ when word.StartsWith("UL_", StringComparison.Ordinal) => new UlpType(BaseType.Object, word),
            _ => throw Error($"Unknown type {word}."),
        };
    }

    private BlockStmt Block()
    {
        var start = Expect("{");
        var items = new List<Stmt>();
        while (!Is("}"))
        {
            if (Peek().Kind == TokenKind.End)
                throw Error("'}' expected at the end of the file.");
            items.Add(Statement());
        }
        Next();
        return At(new BlockStmt(items), start);
    }

    private Stmt Statement()
    {
        var start = Peek();
        if (Is("{"))
            return Block();
        if (Accept(";"))
            return At(new EmptyStmt(), start);
        if (start.Kind == TokenKind.Name)
        {
            switch (start.Text)
            {
                case "if":
                {
                    Next();
                    Expect("(");
                    var test = Expression();
                    Expect(")");
                    var then = Statement();
                    Stmt? otherwise = null;
                    if (IsWord("else"))
                    {
                        Next();
                        otherwise = Statement();
                    }
                    return At(new IfStmt(test, then, otherwise), start);
                }
                case "while":
                {
                    Next();
                    Expect("(");
                    var test = Expression();
                    Expect(")");
                    return At(new WhileStmt(test, Statement()), start);
                }
                case "do":
                {
                    Next();
                    var body = Statement();
                    if (!IsWord("while"))
                        throw Error("'while' expected after do.");
                    Next();
                    Expect("(");
                    var test = Expression();
                    Expect(")");
                    Expect(";");
                    return At(new DoStmt(body, test), start);
                }
                case "for":
                {
                    Next();
                    Expect("(");
                    Stmt? init = null;
                    if (!Accept(";"))
                    {
                        if (StartsDeclaration())
                            init = Declaration(); // takes the ';'
                        else
                        {
                            init = At(new ExprStmt(Expression()), start);
                            Expect(";");
                        }
                    }
                    var test = Is(";") ? null : Expression();
                    Expect(";");
                    var step = Is(")") ? null : Expression();
                    Expect(")");
                    return At(new ForStmt(init, test, step, Statement()), start);
                }
                case "switch":
                {
                    Next();
                    Expect("(");
                    var value = Expression();
                    Expect(")");
                    var body = Block();
                    return At(new SwitchStmt(value, body.Items), start);
                }
                case "case":
                {
                    Next();
                    var value = Conditional();
                    Expect(":");
                    return At(new CaseStmt(value), start);
                }
                case "default" when Is(":", 1):
                    Next();
                    Next();
                    return At(new CaseStmt(null), start);
                case "break":
                    Next();
                    Expect(";");
                    return At(new BreakStmt(), start);
                case "continue":
                    Next();
                    Expect(";");
                    return At(new ContinueStmt(), start);
                case "return":
                {
                    Next();
                    var value = Is(";") ? null : Expression();
                    Expect(";");
                    return At(new ReturnStmt(value), start);
                }
                case "enum":
                {
                    Next();
                    if (Peek().Kind == TokenKind.Name && Is("{", 1))
                        Next(); // a tag name, not used
                    Expect("{");
                    var items = new List<(string, Expr?)>();
                    while (!Is("}"))
                    {
                        var name = ExpectName();
                        Expr? value = null;
                        if (Accept("="))
                            value = Conditional();
                        items.Add((name, value));
                        if (!Accept(","))
                            break;
                    }
                    Expect("}");
                    Accept(";"); // some ULPs leave it out
                    return At(new EnumStmt(items), start);
                }
            }
            if (StartsDeclaration())
                return Declaration();
        }
        var expr = Expression();
        // A builtin or loop member that runs a statement: board(B) stmt, B.elements(E) stmt, dlgPushButton("x") stmt.
        if (!Is(";") && TakesBody(expr, out var holder) && holder is not null)
        {
            Attach(holder, Statement());
            return At(new ExprStmt(expr), start);
        }
        // One that already took a block needs no ';' after it.
        if (expr is CallExpr { Body: BlockStmt } or LoopExpr { Body: BlockStmt })
        {
            Accept(";");
            return At(new ExprStmt(expr), start);
        }
        Expect(";");
        return At(new ExprStmt(expr), start);
    }

    private static bool TakesBody(Expr expr, out Expr? holder)
    {
        holder = expr switch
        {
            CallExpr { Body: null } c when BodyBuiltins.Contains(c.Name) => c,
            LoopExpr { Body: null } l => l,
            _ => null,
        };
        return holder is not null;
    }

    private static void Attach(Expr holder, Stmt body)
    {
        if (holder is CallExpr c)
            c.Body = body;
        else if (holder is LoopExpr l)
            l.Body = body;
    }

    private bool StartsDeclaration()
    {
        if (!StartsType(out var length))
            return false;
        // int(x) is a cast, not a declaration.
        return !Is("(", length);
    }

    private Stmt Declaration()
    {
        var start = Peek();
        var type = ParseType();
        var items = new List<Declarator>();
        do
        {
            var name = ExpectName();
            var dims = 0;
            var sizes = new List<Expr?>();
            while (Accept("["))
            {
                sizes.Add(Is("]") ? null : Expression());
                Expect("]");
                dims++;
            }
            Expr? init = null;
            if (Accept("="))
                init = Is("{") ? InitializerList() : Assignment();
            items.Add(new Declarator(name, dims, init, sizes));
        }
        while (Accept(","));
        Expect(";");
        return At(new VarStmt(type, items), start);
    }

    private Expr InitializerList()
    {
        var start = Expect("{");
        var items = new List<object>();
        while (!Is("}"))
        {
            items.Add(Is("{") ? InitializerList() : Assignment());
            if (!Accept(","))
                break;
        }
        Expect("}");
        return At(new InitList(items), start);
    }

    public Expr Expression()
    {
        var start = Peek();
        var first = Assignment();
        if (!Is(","))
            return first;
        var items = new List<Expr> { first };
        while (Accept(","))
            items.Add(Assignment());
        return At(new CommaExpr(items), start);
    }

    private static readonly HashSet<string> AssignOps = ["=", "+=", "-=", "*=", "/=", "%=", "&=", "^=", "|=", "<<=", ">>="];

    private Expr Assignment()
    {
        var start = Peek();
        var left = Conditional();
        if (Peek().Kind == TokenKind.Symbol && AssignOps.Contains(Peek().Text))
        {
            var op = Next().Text;
            var right = Assignment();
            return At(new AssignExpr(op, left, right), start);
        }
        return left;
    }

    private Expr Conditional()
    {
        var start = Peek();
        var test = Binary(0);
        if (!Accept("?"))
            return test;
        var then = Assignment();
        Expect(":");
        var otherwise = Assignment();
        return At(new ConditionalExpr(test, then, otherwise), start);
    }

    private static readonly string[][] Levels =
    [
        ["||"], ["&&"], ["|"], ["^"], ["&"], ["==", "!="], ["<", "<=", ">", ">="], ["<<", ">>"], ["+", "-"], ["*", "/", "%"],
    ];

    private Expr Binary(int level)
    {
        if (level == Levels.Length)
            return Unary();
        var start = Peek();
        var left = Binary(level + 1);
        while (Peek().Kind == TokenKind.Symbol && Levels[level].Contains(Peek().Text))
        {
            var op = Next().Text;
            var right = Binary(level + 1);
            left = At(new BinaryExpr(op, left, right), start);
        }
        return left;
    }

    private Expr Unary()
    {
        var start = Peek();
        if (start.Kind == TokenKind.Symbol)
        {
            switch (start.Text)
            {
                case "!" or "~" or "-" or "+":
                    Next();
                    return At(new UnaryExpr(start.Text, Unary()), start);
                case "++" or "--":
                    Next();
                    return At(new StepExpr(start.Text, Unary(), Prefix: true), start);
            }
        }
        return Postfix(Primary());
    }

    private Expr Postfix(Expr expr)
    {
        while (true)
        {
            var start = Peek();
            if (Accept("["))
            {
                var index = Expression();
                Expect("]");
                expr = At(new IndexExpr(expr, index), start);
            }
            else if (Accept("."))
            {
                var member = ExpectName();
                if (Accept("("))
                {
                    var args = Arguments();
                    var loop = At(new LoopExpr(expr, member, args), start);
                    if (Is("{"))
                        loop.Body = Block();
                    expr = loop;
                }
                else
                    expr = At(new MemberExpr(expr, member), start);
            }
            else if (Is("++") || Is("--"))
            {
                var op = Next().Text;
                expr = At(new StepExpr(op, expr, Prefix: false), start);
            }
            else
                return expr;
        }
    }

    private List<Expr> Arguments()
    {
        var args = new List<Expr>();
        if (!Is(")"))
        {
            do
                args.Add(Assignment());
            while (Accept(","));
        }
        Expect(")");
        return args;
    }

    private Expr Primary()
    {
        var t = Peek();
        switch (t.Kind)
        {
            case TokenKind.Int:
            case TokenKind.Real:
                Next();
                return At(new LiteralExpr(t.Value!), t);
            case TokenKind.Char:
                Next();
                return At(new LiteralExpr(new UlpChar((int)t.Value!)), t);
            case TokenKind.String:
                Next();
                return At(new LiteralExpr(t.Value!), t);
            case TokenKind.Symbol when t.Text == "(":
            {
                Next();
                var inner = Expression();
                Expect(")");
                return inner;
            }
            case TokenKind.Name:
            {
                // A cast: int(x), real(x), char(x).
                if (t.Text is "int" or "real" or "char" or "string" && Is("(", 1))
                {
                    Next();
                    Next();
                    var operand = Expression();
                    Expect(")");
                    return At(new CastExpr(ParseTypeWord(t.Text), operand), t);
                }
                if (Keywords.Contains(t.Text))
                    throw Error($"Unexpected '{t.Text}'.");
                Next();
                if (Accept("("))
                {
                    var call = At(new CallExpr(t.Text, Arguments()), t);
                    if (Is("{") && BodyBuiltins.Contains(t.Text))
                        call.Body = Block();
                    return call;
                }
                if (BareBuiltins.Contains(t.Text))
                {
                    // dlgHBoxLayout { ... }, or followed by one statement (dlgHBoxLayout dlgSpacing(5);).
                    var call = At(new CallExpr(t.Text, []), t);
                    if (Is("{"))
                        call.Body = Block();
                    return call;
                }
                return At(new NameExpr(t.Text), t);
            }
        }
        throw Error($"Unexpected '{Describe(t)}'.");
    }

    private static UlpType ParseTypeWord(string word) => word switch
    {
        "int" => UlpType.Int,
        "real" => UlpType.Real,
        "char" => UlpType.Char,
        _ => UlpType.String,
    };
}

/// <summary>A char value: a number 0..255 that prints as a character.</summary>
public readonly record struct UlpChar(int Code)
{
    public override string ToString() => ((char)Code).ToString();
}
