using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using FalconEDA.Commands;
using FalconEDA.Core;
using FalconEDA.IO;
using FalconEDA.Ulp;

namespace FalconEDA.App.Services;

/// <summary>
/// ULPs in the library editors: the library as UL_LIBRARY, and the device set, package or symbol being edited (as it is
/// now, before it is written back) for deviceset(D), package(P) and symbol(S).
/// </summary>
public static class LibraryUlp
{
    /// <summary>The library as it is in the document, with its layers.</summary>
    public static Library Read(LibraryDocument document)
    {
        var library = EagleSchematicReader.ReadLibrary(document.Library, document.Name);
        if (library.Layers.Count == 0)
            library.Layers.AddRange(document.Layers());
        return library;
    }

    private static string FileName(LibraryDocument document) => document.Path ?? document.Name + ".lbr";

    /// <summary>The library window's context.</summary>
    public static UlpContext ForLibrary(LibraryDocument document) => new()
    {
        Kind = "LBR",
        Library = UlpModel.Library(Read(document), FileName(document)),
        DesignFolder = System.IO.Path.GetDirectoryName(document.Path),
    };

    /// <summary>The device editor's context: the library and the device set.</summary>
    public static UlpContext ForDeviceSet(LibraryDocument document, string name)
    {
        var library = Read(document);
        return new UlpContext
        {
            Kind = "DEV",
            Library = UlpModel.Library(library, FileName(document)),
            DeviceSet = library.DeviceSets.TryGetValue(name, out var set) ? UlpModel.DeviceSet(library, set) : null,
            DesignFolder = System.IO.Path.GetDirectoryName(document.Path),
        };
    }

    /// <summary>The package or symbol editor's context: the library, and what is on the editor's sheet now.</summary>
    public static UlpContext ForSheet(LibraryDocument document, string name, Sheet sheet)
    {
        var library = Read(document);
        UlpObject? package = null;
        UlpObject? symbol = null;
        if (sheet.IsPackage)
        {
            var p = new Package { Name = name, Description = library.Packages.GetValueOrDefault(name)?.Description ?? "" };
            Fill(p.Graphics, sheet.Plain);
            p.Pads.AddRange(sheet.Pads);
            p.Smds.AddRange(sheet.Smds);
            p.Holes.AddRange(sheet.Holes);
            package = UlpModel.Package(p, library.Name);
        }
        else
        {
            var s = new Symbol { Name = name, Source = library.Symbols.GetValueOrDefault(name)?.Source };
            Fill(s.Graphics, sheet.Plain);
            s.Pins.AddRange(sheet.SymbolPins);
            symbol = UlpModel.Symbol(library, s, null);
        }
        return new UlpContext
        {
            Kind = sheet.IsPackage ? "PAC" : "SYM",
            Library = UlpModel.Library(library, FileName(document)),
            Package = package,
            Symbol = symbol,
            DesignFolder = System.IO.Path.GetDirectoryName(document.Path),
        };
    }

    private static void Fill(Graphics to, Graphics from)
    {
        to.Wires.AddRange(from.Wires);
        to.Circles.AddRange(from.Circles);
        to.Rectangles.AddRange(from.Rectangles);
        to.Polygons.AddRange(from.Polygons);
        to.Texts.AddRange(from.Texts);
        to.Frames.AddRange(from.Frames);
        to.Dimensions.AddRange(from.Dimensions);
    }

    /// <summary>For a window that takes no commands: what a ULP hands back is told as not run.</summary>
    public static string NoCommands(string line) =>
        throw new CommandException("this window takes no typed commands (open the symbol or package editor for drawing commands)");

    /// <summary>Run ULP...: a ULP picked, run in the window's context; the result for the status line.</summary>
    public static async Task<string?> PickAndRunAsync(Window owner, Func<UlpContext> context, Func<string, string> execute, Action<string> status)
    {
        var settings = AppSettings.Load();
        var start = settings.UlpFolders.FirstOrDefault(System.IO.Directory.Exists);
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Run ULP",
            SuggestedStartLocation = start is null ? null : await owner.StorageProvider.TryGetFolderFromPathAsync(start),
            FileTypeFilter = [new FilePickerFileType("User Language programs") { Patterns = ["*.ulp"] }],
        });
        if (files.Count == 0 || StorageProviderExtensions.TryGetLocalPath(files[0]) is not { } path)
            return null;
        try
        {
            return UlpRunner.Run(owner, settings, context(), path, [], execute, status);
        }
        catch (CommandException ex)
        {
            return "Error: " + ex.Message;
        }
    }
}
