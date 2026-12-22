namespace FalconEDA.Ulp;

/// <summary>One object of a ULP dialog. A cell in a grid layout gives where it goes.</summary>
public abstract class DlgItem
{
    /// <summary>In a grid layout: row, column and the last row and column it spans.</summary>
    public (int Row, int Column, int Row2, int Column2)? Cell { get; internal set; }
}

public enum DlgLayout { Vertical, Horizontal, Grid, Group, Tabs, TabPage }

/// <summary>A layout, group, tab widget or tab page, and what is in it.</summary>
public sealed class DlgContainer(DlgLayout layout, string title = "") : DlgItem
{
    public DlgLayout Layout { get; } = layout;
    public string Title { get; } = title;
    public List<DlgItem> Children { get; } = new();

    /// <summary>A tab widget's selected page, read and written (null: none bound).</summary>
    public Func<int>? GetIndex { get; internal set; }
    public Action<int>? SetIndex { get; internal set; }

    // Radio buttons in a group are numbered in order.
    internal int Radios;
}

public sealed class DlgLabel(Func<string> text, bool updates) : DlgItem
{
    public Func<string> Text { get; } = text;
    public bool Updates { get; } = updates;
}

/// <summary>A push button; '+' before its text makes it the default button, '-' the cancel button.</summary>
public sealed class DlgButton(string text, bool isDefault, bool isCancel, Action? click) : DlgItem
{
    public string Text { get; } = text;
    public bool IsDefault { get; } = isDefault;
    public bool IsCancel { get; } = isCancel;
    public Action? Click { get; } = click;
}

public sealed class DlgCheckBox(string text, Func<bool> get, Action<bool> set, Action? changed) : DlgItem
{
    public string Text { get; } = text;
    public Func<bool> Get { get; } = get;
    public Action<bool> Set { get; } = set;
    public Action? Changed { get; } = changed;
}

/// <summary>A radio button: one of a group that share one variable holding the index of the one chosen.</summary>
public sealed class DlgRadioButton(string text, int index, string group, Func<int> get, Action<int> set, Action? changed) : DlgItem
{
    public string Text { get; } = text;
    public int Index { get; } = index;
    public string Group { get; } = group;
    public Func<int> Get { get; } = get;
    public Action<int> Set { get; } = set;
    public Action? Changed { get; } = changed;
}

public enum DlgEditKind { String, Int, Real, Spin, Text }

/// <summary>An entry field: one line of text, a whole or real number, a spin box, or several lines.</summary>
public sealed class DlgEdit(DlgEditKind kind, Func<string> get, Func<string, bool> set) : DlgItem
{
    public DlgEditKind Kind { get; } = kind;
    public Func<string> Get { get; } = get;

    /// <summary>Takes a value typed; false when it is not a number of the right kind in range.</summary>
    public Func<string, bool> Set { get; } = set;
    public double Min { get; init; } = double.MinValue;
    public double Max { get; init; } = double.MaxValue;
    public Func<IReadOnlyList<string>>? History { get; init; }
    public Action<string>? AddHistory { get; init; }
}

public enum DlgListKind { ListBox, ComboBox, ListView }

/// <summary>A list box, combo box or list view (tab-separated columns) over a string array.</summary>
public sealed class DlgList(DlgListKind kind, Func<IReadOnlyList<string>> items, Func<int> get, Action<int> set) : DlgItem
{
    public DlgListKind Kind { get; } = kind;
    public Func<IReadOnlyList<string>> Items { get; } = items;
    public Func<int> Get { get; } = get;
    public Action<int> Set { get; } = set;
    public IReadOnlyList<string> Headers { get; init; } = [];

    /// <summary>A list view's sort column (1-based, negative for descending), read and written.</summary>
    public Func<int>? GetSort { get; init; }
    public Action<int>? SetSort { get; init; }

    /// <summary>Runs the list's statement; the flag tells whether only the selection changed (not a double click).</summary>
    public Action<bool>? Activated { get; init; }

    /// <summary>Whether the statement wants to hear of selection changes (it calls dlgSelectionChanged).</summary>
    public bool WantsSelectionChanges { get; init; }
}

public sealed class DlgTextView(Func<string> text, Action<string>? link) : DlgItem
{
    public Func<string> Text { get; } = text;

    /// <summary>A link clicked, for a text view given a Link variable.</summary>
    public Action<string>? Link { get; } = link;
}

public sealed class DlgSpacing(int size) : DlgItem
{
    public int Size { get; } = size;
}

public sealed class DlgStretch(int factor) : DlgItem
{
    public int Factor { get; } = factor;
}

public sealed class DlgSlider(Func<int> get, Action<int> set, int min, int max, Action? changed) : DlgItem
{
    public Func<int> Get { get; } = get;
    public Action<int> Set { get; } = set;
    public int Min { get; } = min;
    public int Max { get; } = max;
    public Action? Changed { get; } = changed;
}

/// <summary>
/// A dialog built by dlgDialog(): its title and objects. The app shows it; a statement run from it (a button, a list)
/// may close it with dlgAccept/dlgReject, ask for a redisplay, or end the program.
/// </summary>
public sealed class DlgDialog(string title)
{
    public string Title { get; } = title;
    public DlgContainer Root { get; } = new(DlgLayout.Vertical);

    /// <summary>Set by dlgAccept/dlgReject: the dialog closes when the statement running ends.</summary>
    public bool Closing { get; internal set; }
    public int Result { get; internal set; } = -1;

    /// <summary>dlgRedisplay() during a statement: the app shows the variables' values now.</summary>
    public event Action? RedisplayRequested;
    internal void RequestRedisplay() => RedisplayRequested?.Invoke();

    /// <summary>The window was closed (Esc, the close box): as dlgReject.</summary>
    public void Cancel() => Reject?.Invoke();

    internal Action? Reject { get; set; }

    /// <summary>A mistake or exit() in a statement: kept, and raised again when the dialog has closed.</summary>
    internal Exception? Failure { get; set; }

    public override string ToString() => Title;
}

public sealed partial class Interpreter
{
    private readonly Stack<DlgContainer> _containers = new();
    private readonly Stack<DlgDialog> _dialogs = new();
    private (int, int, int, int)? _cell;
    private bool _selectionOnly;
    private readonly List<(ILValue Ref, object? Value)> _bound = new();

    private bool DialogBuiltin(CallExpr call, Scope scope, out object? result)
    {
        var a = call.Args;
        object? Arg(int i) => i < a.Count ? Eval(a[i], scope) : null;
        string Str(int i) => Values.ToText(Arg(i));
        result = null;
        switch (call.Name)
        {
            case "dlgMessageBox":
            {
                var text = Str(0);
                var icon = text.Length > 0 && text[0] is ';' or '!' or ':' ? text[0] switch { ';' => "info", '!' => "warning", _ => "error" } : "";
                if (icon.Length > 0)
                    text = text[1..];
                var buttons = a.Skip(1).Select(x => Values.ToText(Eval(x, scope))).ToList();
                result = Host.MessageBox(text, icon, buttons.Count == 0 ? ["OK"] : buttons);
                return true;
            }
            case "dlgFileOpen":
                result = Host.PickFile("open", Str(0), a.Count > 1 ? Str(1) : Host.WorkFolder, a.Count > 2 ? Str(2) : "*");
                return true;
            case "dlgFileSave":
                result = Host.PickFile("save", Str(0), a.Count > 1 ? Str(1) : Host.WorkFolder, a.Count > 2 ? Str(2) : "*");
                return true;
            case "dlgDirectory":
                result = Host.PickFile("directory", Str(0), a.Count > 1 ? Str(1) : Host.WorkFolder, "");
                return true;
            case "dlgDialog":
                result = Dialog(Str(0), call.Body, scope);
                return true;
            case "dlgAccept" or "dlgReject":
            {
                if (_dialogs.Count == 0)
                    throw new UlpException($"{call.Name}() outside a dialog.");
                var dialog = _dialogs.Peek();
                dialog.Closing = true;
                dialog.Result = a.Count > 0 ? Values.ToInt(Arg(0)) : call.Name == "dlgAccept" ? 1 : -1;
                if (call.Name == "dlgReject")
                    RestoreBound();
                return true;
            }
            case "dlgRedisplay":
                if (_dialogs.Count > 0)
                    _dialogs.Peek().RequestRedisplay();
                return true;
            case "dlgReset":
                RestoreBound();
                if (_dialogs.Count > 0)
                    _dialogs.Peek().RequestRedisplay();
                return true;
            case "dlgSelectionChanged":
                result = _selectionOnly ? 1 : 0;
                return true;
        }
        if (!call.Name.StartsWith("dlg", StringComparison.Ordinal))
            return false;
        if (_containers.Count == 0)
            throw new UlpException($"{call.Name}() can only be used inside dlgDialog().", call.File, call.Line);

        var dialogNow = _dialogs.Peek();
        Action? Callback(Stmt? body, bool selectionOnly = false) => body is null ? null : () => RunCallback(dialogNow, body, scope, selectionOnly);
        switch (call.Name)
        {
            case "dlgHBoxLayout": Container(new DlgContainer(DlgLayout.Horizontal), call.Body, scope); return true;
            case "dlgVBoxLayout": Container(new DlgContainer(DlgLayout.Vertical), call.Body, scope); return true;
            case "dlgGridLayout": Container(new DlgContainer(DlgLayout.Grid), call.Body, scope); return true;
            case "dlgGroup": Container(new DlgContainer(DlgLayout.Group, Str(0)), call.Body, scope); return true;
            case "dlgTabPage": Container(new DlgContainer(DlgLayout.TabPage, Str(0)), call.Body, scope); return true;
            case "dlgTabWidget":
            {
                var tabs = new DlgContainer(DlgLayout.Tabs);
                if (a.Count > 0)
                {
                    var index = LValue(a[0], scope);
                    Bind(index);
                    tabs.GetIndex = () => Values.ToInt(index.Get());
                    tabs.SetIndex = v => index.Set(v);
                }
                Container(tabs, call.Body, scope);
                return true;
            }
            case "dlgCell":
            {
                var row = Values.ToInt(Arg(0));
                var column = Values.ToInt(Arg(1));
                var row2 = a.Count > 3 ? Values.ToInt(Arg(2)) : row;
                var column2 = a.Count > 3 ? Values.ToInt(Arg(3)) : column;
                // What a cell holds goes side by side in it (dlgCell(1, 6) { dlgSpacing(30); dlgCheckBox(...); }).
                _cell = (row, column, row2, column2);
                Container(new DlgContainer(DlgLayout.Horizontal), call.Body, scope);
                return true;
            }
            case "dlgLabel":
            {
                var updates = a.Count > 1 && Values.Truth(Arg(1));
                var expr = a[0];
                var first = Str(0);
                Add(new DlgLabel(updates ? () => Values.ToText(Eval(expr, scope)) : () => first, updates));
                return true;
            }
            case "dlgPushButton":
            {
                var text = Str(0);
                var isDefault = text.StartsWith('+');
                var isCancel = text.StartsWith('-');
                if (isDefault || isCancel)
                    text = text[1..];
                else if (text.StartsWith("\\+") || text.StartsWith("\\-"))
                    text = text[1..];
                Add(new DlgButton(text, isDefault, isCancel, Callback(call.Body)));
                return true;
            }
            case "dlgCheckBox":
            {
                var target = LValue(a[1], scope);
                Bind(target);
                Add(new DlgCheckBox(Str(0), () => Values.Truth(target.Get()), v => target.Set(v ? 1 : 0), Callback(call.Body)));
                return true;
            }
            case "dlgRadioButton":
            {
                var target = LValue(a[1], scope);
                Bind(target);
                var group = _containers.FirstOrDefault(c => c.Layout == DlgLayout.Group) ?? _containers.Peek();
                Add(new DlgRadioButton(Str(0), group.Radios++, group.GetHashCode().ToString(), () => Values.ToInt(target.Get()), v => target.Set(v), Callback(call.Body)));
                return true;
            }
            case "dlgStringEdit":
            {
                var target = LValue(a[0], scope);
                Bind(target);
                Func<IReadOnlyList<string>>? history = null;
                Action<string>? addHistory = null;
                if (a.Count > 1)
                {
                    var historyRef = LValue(a[1], scope);
                    var size = a.Count > 2 ? Values.ToInt(Arg(2)) : 0;
                    history = () => historyRef.Get() is UlpArray h ? h.Items.Select(Values.ToText).TakeWhile(s => s.Length > 0).ToList() : [];
                    addHistory = text =>
                    {
                        if (text.Length == 0 || historyRef.Get() is not UlpArray h)
                            return;
                        var list = h.Items.Select(Values.ToText).TakeWhile(s => s.Length > 0).Where(s => s != text).Prepend(text).ToList();
                        if (size > 0)
                            list = list.Take(size).ToList();
                        h.Items.Clear();
                        h.Items.AddRange(list);
                    };
                }
                Add(new DlgEdit(DlgEditKind.String, () => Values.ToText(target.Get()), v => { target.Set(v); return true; })
                {
                    History = history,
                    AddHistory = addHistory,
                });
                return true;
            }
            case "dlgTextEdit":
            {
                var target = LValue(a[0], scope);
                Bind(target);
                Add(new DlgEdit(DlgEditKind.Text, () => Values.ToText(target.Get()), v => { target.Set(v); return true; }));
                return true;
            }
            case "dlgIntEdit" or "dlgSpinBox":
            {
                var target = LValue(a[0], scope);
                Bind(target);
                var min = a.Count > 1 ? Values.ToInt(Arg(1)) : int.MinValue;
                var max = a.Count > 2 ? Values.ToInt(Arg(2)) : int.MaxValue;
                Add(new DlgEdit(call.Name == "dlgSpinBox" ? DlgEditKind.Spin : DlgEditKind.Int,
                    () => Values.ToInt(target.Get()).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    v =>
                    {
                        if (!int.TryParse(v.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) || n < min || n > max)
                            return false;
                        target.Set(n);
                        return true;
                    })
                { Min = min, Max = max });
                return true;
            }
            case "dlgRealEdit":
            {
                var target = LValue(a[0], scope);
                Bind(target);
                var min = a.Count > 1 ? Values.ToReal(Arg(1)) : double.MinValue;
                var max = a.Count > 2 ? Values.ToReal(Arg(2)) : double.MaxValue;
                Add(new DlgEdit(DlgEditKind.Real,
                    () => Values.ToReal(target.Get()).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture),
                    v =>
                    {
                        if (!double.TryParse(v.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) || n < min || n > max)
                            return false;
                        target.Set(n);
                        return true;
                    })
                { Min = min, Max = max });
                return true;
            }
            case "dlgListBox" or "dlgComboBox":
            {
                var arrayExpr = a[0];
                var target = LValue(a[1], scope);
                Bind(target);
                var combo = call.Name == "dlgComboBox";
                IReadOnlyList<string> Items()
                {
                    var items = Eval(arrayExpr, scope) is UlpArray array ? array.Items.Select(Values.ToText).ToList() : [];
                    return combo ? items.TakeWhile(s => s.Length > 0).ToList() : items;
                }
                if (combo)
                {
                    var count = Items().Count;
                    var start = Values.ToInt(target.Get());
                    if (start < 0 || start >= count)
                        target.Set(0);
                }
                var body = call.Body;
                Add(new DlgList(combo ? DlgListKind.ComboBox : DlgListKind.ListBox, Items, () => Values.ToInt(target.Get()), v => target.Set(v))
                {
                    Activated = body is null ? null : selectionOnly => RunCallback(dialogNow, body, scope, selectionOnly),
                    WantsSelectionChanges = combo || Calls(body, "dlgSelectionChanged"),
                });
                return true;
            }
            case "dlgListView":
            {
                var headers = Str(0).Split('\t');
                var arrayExpr = a[1];
                var target = LValue(a[2], scope);
                Bind(target);
                ILValue? sort = a.Count > 3 ? LValue(a[3], scope) : null;
                if (sort is not null)
                    Bind(sort);
                var body = call.Body;
                // No headers given: the array's first line holds them, and the list is the rest (as Eagle does).
                var firstIsHeader = Str(0).Length == 0;
                if (firstIsHeader)
                    headers = (Eval(arrayExpr, scope) is UlpArray first && first.Count > 0 ? Values.ToText(first.Items[0]) : "").Split('\t');
                var skip = firstIsHeader ? 1 : 0;
                Add(new DlgList(DlgListKind.ListView,
                    () => Eval(arrayExpr, scope) is UlpArray array ? array.Items.Skip(skip).Select(Values.ToText).ToList() : [],
                    () => Values.ToInt(target.Get()) is var v && v >= 0 ? v - skip : v, v => target.Set(v >= 0 ? v + skip : v))
                {
                    Headers = headers,
                    GetSort = sort is null ? () => 1 : () => Values.ToInt(sort.Get()),
                    SetSort = sort is null ? null : v => sort.Set(v),
                    Activated = body is null ? null : selectionOnly => RunCallback(dialogNow, body, scope, selectionOnly),
                    WantsSelectionChanges = Calls(body, "dlgSelectionChanged"),
                });
                return true;
            }
            case "dlgTextView":
            {
                var expr = a[0];
                Action<string>? link = null;
                if (a.Count > 1)
                {
                    var target = LValue(a[1], scope);
                    var body = call.Body;
                    link = href =>
                    {
                        target.Set(href);
                        if (body is not null)
                            RunCallback(dialogNow, body, scope, false);
                    };
                }
                Add(new DlgTextView(() => Values.ToText(Eval(expr, scope)), link));
                return true;
            }
            case "dlgSpacing":
                Add(new DlgSpacing(a.Count > 0 ? Values.ToInt(Arg(0)) : 5));
                return true;
            case "dlgStretch":
                Add(new DlgStretch(a.Count > 0 ? Values.ToInt(Arg(0)) : 1));
                return true;
            case "dlgSlider":
            {
                var target = LValue(a[0], scope);
                Bind(target);
                Add(new DlgSlider(() => Values.ToInt(target.Get()), v => target.Set(v), Values.ToInt(Arg(1)), Values.ToInt(Arg(2)), Callback(call.Body)));
                return true;
            }
            case "dlgButtonGroup":
                Container(new DlgContainer(DlgLayout.Group, a.Count > 0 ? Str(0) : ""), call.Body, scope);
                return true;
        }
        return false;
    }

    private int Dialog(string title, Stmt? body, Scope scope)
    {
        var dialog = new DlgDialog(title);
        var outerBound = _bound.ToList();
        _bound.Clear();
        _dialogs.Push(dialog);
        _containers.Push(dialog.Root);
        try
        {
            Escape(RunBody(body, scope, null, null, null));
        }
        finally
        {
            _containers.Pop();
        }
        try
        {
            dialog.Reject = () =>
            {
                RestoreBound();
                dialog.Closing = true;
                dialog.Result = -1;
            };
            var result = Host.ShowDialog(dialog);
            if (dialog.Failure is { } failure)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            return dialog.Closing ? dialog.Result : result;
        }
        finally
        {
            _dialogs.Pop();
            _bound.Clear();
            _bound.AddRange(outerBound);
        }
    }

    // The values the dialog's variables had when it opened, for dlgReject and dlgReset.
    private void Bind(ILValue target) => _bound.Add((target, target.Get() is UlpArray a ? a.Copy() : target.Get()));

    private void RestoreBound()
    {
        foreach (var (target, value) in _bound)
            target.Set(value is UlpArray a ? a.Copy() : value);
    }

    private void Container(DlgContainer container, Stmt? body, Scope scope)
    {
        Add(container);
        _containers.Push(container);
        try
        {
            Escape(RunBody(body, scope, null, null, null));
        }
        finally
        {
            _containers.Pop();
        }
    }

    private void Add(DlgItem item)
    {
        if (_cell is { } cell)
        {
            item.Cell = cell;
            _cell = null;
        }
        _containers.Peek().Children.Add(item);
    }

    // A statement run from the dialog (a button, a list...). A mistake or exit() ends the dialog and is raised after it.
    private void RunCallback(DlgDialog dialog, Stmt body, Scope scope, bool selectionOnly)
    {
        if (dialog.Failure is not null)
            return;
        var outerSelection = _selectionOnly;
        _selectionOnly = selectionOnly;
        _dialogs.Push(dialog);
        try
        {
            RunBody(body, scope, null, null, null);
            _escape = Flow.Normal;
        }
        catch (Exception ex) when (ex is UlpExit or UlpException or InvalidOperationException or ArgumentException)
        {
            dialog.Failure = ex is UlpException { File: null } && _at is not null ? new UlpException(ex.Message, _at.File, _at.Line) : ex;
            dialog.Closing = true;
        }
        finally
        {
            _dialogs.Pop();
            _selectionOnly = outerSelection;
        }
    }

    private static bool Calls(Node? node, string name) => node switch
    {
        null => false,
        CallExpr c => c.Name == name || c.Args.Any(x => Calls(x, name)) || Calls(c.Body, name),
        LoopExpr l => Calls(l.Target, name) || l.Args.Any(x => Calls(x, name)) || Calls(l.Body, name),
        BlockStmt b => b.Items.Any(x => Calls(x, name)),
        ExprStmt e => Calls(e.Expr, name),
        IfStmt i => Calls(i.Test, name) || Calls(i.Then, name) || Calls(i.Else, name),
        WhileStmt w => Calls(w.Test, name) || Calls(w.Body, name),
        DoStmt d => Calls(d.Body, name) || Calls(d.Test, name),
        ForStmt f => Calls(f.Init, name) || Calls(f.Test, name) || Calls(f.Step, name) || Calls(f.Body, name),
        SwitchStmt s => Calls(s.Value, name) || s.Items.Any(x => Calls(x, name)),
        ReturnStmt r => Calls(r.Value, name),
        VarStmt v => v.Items.Any(d => Calls(d.Init, name)),
        UnaryExpr u => Calls(u.Operand, name),
        BinaryExpr b => Calls(b.Left, name) || Calls(b.Right, name),
        AssignExpr a => Calls(a.Target, name) || Calls(a.Value, name),
        ConditionalExpr c => Calls(c.Test, name) || Calls(c.Then, name) || Calls(c.Else, name),
        CommaExpr c => c.Items.Any(x => Calls(x, name)),
        IndexExpr i => Calls(i.Target, name) || Calls(i.Index, name),
        MemberExpr m => Calls(m.Target, name),
        CastExpr c => Calls(c.Operand, name),
        StepExpr s => Calls(s.Target, name),
        _ => false,
    };
}
