using System;
using System.Runtime.InteropServices;
using FalconEDA.Commands;

namespace FalconEDA.App.Services;

/// <summary>The short sound when a command fails (Options, Settings, Beep).</summary>
public static class Sounds
{
    public static void Failed(EditorOptions? options)
    {
        if (options?.Beep == true && OperatingSystem.IsWindows())
            MessageBeep(0);
    }

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);
}
