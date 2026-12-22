namespace FalconEDA.Commands;

/// <summary>
/// RUN: runs a ULP by name with its arguments; <paramref name="execute"/> runs a command in the editor (for what the
/// ULP hands back). Returns what to show in the status line; throws <see cref="CommandException"/> when it fails.
/// </summary>
public delegate string UlpRun(string name, IReadOnlyList<string> arguments, Func<string, string> execute);
