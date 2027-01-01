using FalconEDA.Core;

namespace FalconEDA.IO;

/// <summary>Reads Eagle library files (.lbr). The library is named after the file, as in Eagle.</summary>
public static class EagleLibraryReader
{
    public static Library Read(string path)
    {
        using var stream = File.OpenRead(path);
        // Libraries from Eagle 4 and 5 are binary; they are read into the same XML form.
        var document = EagleBinaryLibrary.IsBinary(stream) ? EagleBinaryLibrary.Read(stream) : EagleSchematicReader.LoadXml(stream);
        var drawing = document.Root?.Element("drawing") ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not an Eagle file.");
        var element = drawing.Element("library") ?? throw new InvalidDataException($"{Path.GetFileName(path)} is not an Eagle library.");

        var library = EagleSchematicReader.ReadLibrary(element, Path.GetFileNameWithoutExtension(path));

        // A library file is never copied into a schematic as a whole, only the items that are used.
        library.Source = null;
        library.Layers.AddRange(EagleSchematicReader.ReadLayers(drawing));
        return library;
    }
}
