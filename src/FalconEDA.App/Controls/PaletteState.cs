using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FalconEDA.Commands;

namespace FalconEDA.App.Controls;

/// <summary>
/// Shows the palette button of the running tool pressed, however the tool was started: by the button, or by the
/// command typed on the command line (MOVE, or MOV).
/// </summary>
public static class PaletteState
{
    public static void Attach(Window window, Editor editor)
    {
        void Update()
        {
            var running = editor.Tool is null ? null : editor.ToolCommand;
            foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("palette")))
            {
                // Only buttons that run a command; the others (open, corner style...) keep their own state.
                if (button.CommandParameter is not string text || text.Split(' ', 2)[0] is not { Length: > 0 } word
                    || CommandExecutor.FullName(word) is not { } command)
                    continue;
                button.Classes.Set("on", command == running);
            }
        }
        editor.Changed += () => Dispatcher.UIThread.Post(Update);
        window.Opened += (_, _) => Update();
    }
}
