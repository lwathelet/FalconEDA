using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FalconEDA.IO;

/// <summary>
/// Reads and writes Eagle's XML so that a file saved by FalconEDA differs from Eagle's only where something
/// was changed, which keeps version control diffs small: one element per line, no indentation, empty
/// elements closed with "/>", UTF-8 without byte order mark, the original XML declaration and doctype,
/// the original line endings (LF or CR LF) and a line break at the end.
/// </summary>
public static class EagleXml
{
    /// <summary>How the file was written, kept on its document: line ending, and whether it had a doctype.</summary>
    private sealed record SourceFormat(string NewLine, bool HasDoctype, bool EndsWithNewLine = true, bool HasDeclaration = true);

    // Line breaks and tabs inside attribute values (Eagle writes them as they are, e.g. at the end of an MNF)
    // would become spaces when read, as XML demands. They are read as these private characters instead and
    // written back as they were.
    private const char LineFeed = '', CarriageReturn = '', Tab = '';

    /// <summary>An attribute value as written in the file: the kept line breaks and tabs turned back.</summary>
    public static string Unprotect(string value) =>
        value.IndexOfAny([LineFeed, CarriageReturn, Tab]) < 0
            ? value
            : value.Replace(LineFeed, '\n').Replace(CarriageReturn, '\r').Replace(Tab, '\t');

    public static XDocument Load(Stream stream)
    {
        var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        bytes.Position = 0;
        var format = DetectFormat(bytes);

        // Eagle files declare <!DOCTYPE eagle SYSTEM "eagle.dtd">; the DTD file is not needed to read them.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new MemoryStream(ProtectAttributeWhitespace(bytes.ToArray())), settings);
        var document = XDocument.Load(reader);
        document.AddAnnotation(format);
        return document;
    }

    // Replaces line breaks and tabs inside attribute values with references to the private characters above.
    // Works on the bytes, so whatever encoding the file declares is still read by the XML reader.
    private static byte[] ProtectAttributeWhitespace(byte[] data)
    {
        List<byte>? result = null;
        var copiedTo = 0;
        var i = 0;
        bool At(string s) => i + s.Length <= data.Length && s.Select((c, k) => data[i + k] == c).All(b => b);
        void SkipTo(string end)
        {
            while (i < data.Length && !At(end))
                i++;
            i += end.Length;
        }

        while (i < data.Length)
        {
            if (data[i] != '<')
            {
                i++;
                continue;
            }
            if (At("<!--")) { SkipTo("-->"); continue; }
            if (At("<![CDATA[")) { SkipTo("]]>"); continue; }
            if (At("<?")) { SkipTo("?>"); continue; }
            if (At("<!")) { SkipTo(">"); continue; }

            // Inside a tag: only quoted attribute values are looked at.
            byte quote = 0;
            for (i++; i < data.Length; i++)
            {
                var b = data[i];
                if (quote == 0)
                {
                    if (b == '>')
                        break;
                    if (b is (byte)'"' or (byte)'\'')
                        quote = b;
                }
                else if (b == quote)
                {
                    quote = 0;
                }
                else if (b is (byte)'\n' or (byte)'\r' or (byte)'\t')
                {
                    result ??= new List<byte>(data.Length + 64);
                    result.AddRange(data.AsSpan(copiedTo, i - copiedTo).ToArray());
                    var code = b == '\n' ? LineFeed : b == '\r' ? CarriageReturn : Tab;
                    result.AddRange(Encoding.ASCII.GetBytes($"&#x{(int)code:X};"));
                    copiedTo = i + 1;
                }
            }
            i++;
        }
        if (result is null)
            return data;
        result.AddRange(data.AsSpan(copiedTo).ToArray());
        return result.ToArray();
    }

    /// <summary>A copy to change and save, keeping how the original file was written.</summary>
    public static XDocument Copy(XDocument document)
    {
        var copy = new XDocument(document);
        if (document.Annotation<SourceFormat>() is { } format)
            copy.AddAnnotation(format);
        return copy;
    }

    public static void Save(XDocument document, Stream stream)
    {
        var format = document.Annotation<SourceFormat>() ?? new SourceFormat("\n", HasDoctype: true);
        var newLine = format.NewLine;

        // The reader keeps the line breaks between elements as text. Next to new elements they would stop the
        // writer from putting each element on its own line, so remove them; text inside elements stays.
        document.DescendantNodes().OfType<XText>()
            .Where(t => string.IsNullOrWhiteSpace(t.Value) && (t.Parent is null || t.Parent.HasElements))
            .ToList()
            .ForEach(t => t.Remove());

        // Eagle files carry <!DOCTYPE eagle SYSTEM "eagle.dtd"> (a few older ones do not); the reader skips it, so put it back.
        document.DocumentType?.Remove();
        if (format.HasDoctype)
            document.AddFirst(new XDocumentType("eagle", null, "eagle.dtd", null));

        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            IndentChars = "",
            NewLineChars = newLine,
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = true,
        };
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, settings))
            document.Save(writer);

        // .NET writes "<a b="c" />"; Eagle writes "<a b="c"/>". Inside text and attribute values '>' is
        // always escaped, so " />" only occurs at the end of empty elements.
        text.Replace(" />", "/>");
        text.Replace(LineFeed, '\n').Replace(CarriageReturn, '\r').Replace(Tab, '\t');

        // Files written by other tools may lack the declaration, or the line break at the end; they keep that.
        var declaration = format.HasDeclaration
            ? (document.Declaration?.ToString() ?? "<?xml version=\"1.0\" encoding=\"utf-8\"?>") + newLine
            : "";
        stream.Write(new UTF8Encoding(false).GetBytes(declaration + text + (format.EndsWithNewLine ? newLine : "")));
    }

    private static SourceFormat DetectFormat(Stream stream)
    {
        if (!stream.CanSeek)
            return new SourceFormat("\n", HasDoctype: true);
        var start = stream.Position;
        var buffer = new byte[512];
        var count = stream.Read(buffer, 0, buffer.Length);
        stream.Position = start;
        var newLine = Array.IndexOf(buffer, (byte)'\n', 0, count);
        var hasDoctype = Encoding.UTF8.GetString(buffer, 0, count).Contains("<!DOCTYPE", StringComparison.Ordinal);
        var endsWithNewLine = true;
        if (stream.Length > 0)
        {
            stream.Position = stream.Length - 1;
            endsWithNewLine = stream.ReadByte() == '\n';
            stream.Position = start;
        }
        var hasDeclaration = Encoding.UTF8.GetString(buffer, 0, count).TrimStart('﻿', ' ', '\t', '\r', '\n').StartsWith("<?xml", StringComparison.Ordinal);
        return new SourceFormat(newLine > 0 && buffer[newLine - 1] == (byte)'\r' ? "\r\n" : "\n", hasDoctype, endsWithNewLine, hasDeclaration);
    }
}
