using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace FalconEDA.IO;

/// <summary>
/// Reads libraries saved by Eagle 4 and 5 in their binary format and turns them into the XML form used
/// since Eagle 6, so the rest of the program reads them like any other library.
/// The file is a list of 24-byte records (coordinates in 0.1 µm, sizes stored as halves), followed by
/// a table holding the texts too long to fit in their record, taken in the order the records use them.
/// </summary>
public static class EagleBinaryLibrary
{
    private const int RecordSize = 24;

    /// <summary>True when the stream starts with the binary format's first record.</summary>
    public static bool IsBinary(Stream stream)
    {
        if (!stream.CanSeek)
            return false;
        var start = stream.Position;
        var first = stream.ReadByte();
        var second = stream.ReadByte();
        stream.Position = start;
        return first == 0x10 && (second & 0x80) != 0;
    }

    public static XDocument Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static XDocument Read(Stream stream)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new Decoder(memory.ToArray()).Decode();
    }

    private sealed class Decoder(byte[] data)
    {
        private int _index;
        private Queue<string> _strings = new();

        private ReadOnlySpan<byte> Record(int index) => data.AsSpan(index * RecordSize, RecordSize);

        public XDocument Decode()
        {
            if (data.Length < RecordSize || data[0] != 0x10)
                throw new InvalidDataException("Not a library in Eagle's binary format.");
            var count = BitConverter.ToInt32(data, 4);
            var settingsCount = BitConverter.ToUInt16(data, 2);
            if (count <= 0 || (long)count * RecordSize > data.Length)
                throw new InvalidDataException("The binary library is damaged: its record count does not fit the file.");
            ReadStrings(count * RecordSize);

            var layers = new XElement("layers");
            _index = 1;
            while (_index <= settingsCount && _index < count)
            {
                var r = Record(_index++);
                if (r[0] == 0x13)
                    layers.Add(Layer(r, Text(r, 15, 9)));
            }

            XElement? library = null;
            while (_index < count && library is null)
            {
                if (Record(_index)[0] == 0x15)
                    library = Library();
                else
                    _index++;
            }
            if (library is null)
                throw new InvalidDataException("This binary file is not a library.");

            return new XDocument(
                new XDeclaration("1.0", "utf-8", null),
                new XElement("eagle", new XAttribute("version", "9.4.2"),
                    new XElement("drawing",
                        new XElement("settings",
                            new XElement("setting", new XAttribute("alwaysvectorfont", "no")),
                            new XElement("setting", new XAttribute("keepoldvectorfont", "yes")),
                            new XElement("setting", new XAttribute("verticaltext", "up"))),
                        layers,
                        library)));
        }

        // The table of long texts: a marker, its size, the texts separated by zeros, a checksum.
        private void ReadStrings(int start)
        {
            if (start + 8 > data.Length || data[start] != 0x13 || data[start + 1] != 0x12 || data[start + 2] != 0x99 || data[start + 3] != 0x19)
                return;
            var size = BitConverter.ToInt32(data, start + 4);
            size = Math.Clamp(size, 0, data.Length - start - 8);
            var text = Latin1(data.AsSpan(start + 8, size));
            _strings = new Queue<string>(text.Split('\0'));
        }

        private static string Latin1(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

        // A name field, with the control characters XML cannot hold replaced (some old files have them in pin names).
        private string Text(ReadOnlySpan<byte> r, int offset, int length) =>
            string.Concat(RawText(r, offset, length).Select(c => c < ' ' && c is not ('\n' or '\r' or '\t') ? '_' : c));

        // A name field: the text itself, or 0x7F when it is the next one of the long texts.
        private string RawText(ReadOnlySpan<byte> r, int offset, int length)
        {
            if (r[offset] == 0x7F)
                return _strings.Count > 0 ? _strings.Dequeue() : "";
            var field = r.Slice(offset, length);
            var end = field.IndexOf((byte)0);
            return Latin1(end < 0 ? field : field[..end]);
        }

        private static int Int32(ReadOnlySpan<byte> r, int offset) => BitConverter.ToInt32(r.Slice(offset, 4));
        private static int UInt16(ReadOnlySpan<byte> r, int offset) => BitConverter.ToUInt16(r.Slice(offset, 2));

        private static string Mm(long tenthMicrons) => (tenthMicrons / 10000.0).ToString("0.######", CultureInfo.InvariantCulture);

        private static string Degrees(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

        // The 12-bit angle with the mirror and spin bits, as Eagle writes it in XML (SMR90).
        private static string? Rotation(int raw)
        {
            var angle = (raw & 0x0FFF) * 360.0 / 4096;
            var mirror = (raw & 0x1000) != 0;
            var spin = (raw & 0x4000) != 0;
            if (angle == 0 && !mirror && !spin)
                return null;
            return (spin ? "S" : "") + (mirror ? "M" : "") + "R" + Degrees(angle);
        }

        private static void Attr(XElement element, string name, object? value)
        {
            if (value is not null)
                element.Add(new XAttribute(name, value));
        }

        private static XElement Layer(ReadOnlySpan<byte> r, string name)
        {
            var element = new XElement("layer",
                new XAttribute("number", r[3]),
                new XAttribute("name", name),
                new XAttribute("color", r[6] & 0x3F),
                new XAttribute("fill", r[5] & 0x0F),
                new XAttribute("visible", (r[2] & 0x0C) == 0x0C ? "yes" : "no"),
                new XAttribute("active", (r[2] & 0x02) != 0 ? "yes" : "no"));
            return element;
        }

        private static ReadOnlySpan<byte> TrimZero(ReadOnlySpan<byte> field)
        {
            var end = field.IndexOf((byte)0);
            return end < 0 ? field : field[..end];
        }

        // Every record below the current one, as its counts say: the counts cover the whole subtree.
        private List<int> Children(int subtree)
        {
            var list = new List<int>();
            var end = Math.Min(_index + subtree, data.Length / RecordSize);
            while (_index < end)
            {
                list.Add(_index);
                _index += 1 + SubtreeOf(Record(_index));
            }
            _index = Math.Max(_index, end);
            return list;
        }

        private static int SubtreeOf(ReadOnlySpan<byte> r) => r[0] switch
        {
            0x15 => BitConverter.ToInt32(r.Slice(4, 4)) + BitConverter.ToInt32(r.Slice(8, 4)) + BitConverter.ToInt32(r.Slice(12, 4)),
            0x17 or 0x18 or 0x19 => BitConverter.ToInt32(r.Slice(4, 4)),
            0x1D or 0x1E or 0x21 or 0x36 => BitConverter.ToUInt16(r.Slice(2, 2)),
            0x37 => BitConverter.ToUInt16(r.Slice(2, 2)) + BitConverter.ToUInt16(r.Slice(4, 2)),
            _ => 0,
        };

        private XElement Library()
        {
            var r = Record(_index++);
            var element = new XElement("library");
            Text(r, 16, 8);
            XElement? description = null;
            XElement packages = new("packages"), symbols = new("symbols"), deviceSets = new("devicesets");
            var symbolNames = new List<string>();
            var packageNames = new List<string>();
            var packagePads = new List<List<string>>();
            var pendingDevices = new List<Action>();

            var total = SubtreeOf(r);
            foreach (var index in Children(total))
            {
                _index = index + 1;
                var container = Record(index);
                var subtree = SubtreeOf(container);
                switch (container[0])
                {
                    case 0x17:
                        Text(container, 16, 8);
                        foreach (var child in Children(subtree))
                        {
                            _index = child;
                            deviceSets.Add(DeviceSet(symbolNames, packageNames, packagePads, pendingDevices));
                        }
                        break;
                    case 0x18:
                        Text(container, 16, 8);
                        foreach (var child in Children(subtree))
                        {
                            _index = child;
                            var symbol = Symbol();
                            symbolNames.Add((string)symbol.Attribute("name")!);
                            symbols.Add(symbol);
                        }
                        break;
                    case 0x19:
                        Text(container, 16, 8);
                        var text = Text(container, 10, 6);
                        if (text.Length > 0)
                            description = new XElement("description", text);
                        foreach (var child in Children(subtree))
                        {
                            _index = child;
                            var (package, pads) = Package();
                            packageNames.Add((string)package.Attribute("name")!);
                            packagePads.Add(pads);
                            packages.Add(package);
                        }
                        break;
                }
                _index = index + 1 + subtree;
            }
            // Device sets refer to symbols and packages by number, which are only known once all are read.
            foreach (var resolve in pendingDevices)
                resolve();

            if (description is not null)
                element.Add(description);
            element.Add(packages, symbols, deviceSets);
            return element;
        }

        private XElement Symbol()
        {
            var r = Record(_index++);
            var symbol = new XElement("symbol", new XAttribute("name", Text(r, 16, 8)));
            AddShapes(symbol, UInt16(r, 2));
            _symbolPins.Add(symbol.Elements("pin").Select(p => (string)p.Attribute("name")!).ToList());
            return symbol;
        }

        private (XElement Package, List<string> Pads) Package()
        {
            var r = Record(_index++);
            var name = Text(r, 18, 6);
            var description = Text(r, 13, 5);
            var package = new XElement("package", new XAttribute("name", name));
            if (description.Length > 0)
                package.Add(new XElement("description", description));
            var pads = AddShapes(package, UInt16(r, 2));
            return (package, pads);
        }

        // The drawing of a symbol or package; returns the pad names in their order, for the connections.
        private List<string> AddShapes(XElement parent, int subtree)
        {
            var pads = new List<string>();
            var end = _index + subtree;
            while (_index < end)
            {
                var r = Record(_index);
                var element = Shape(r, pads);
                if (element is not null)
                    parent.Add(element);
                if (r[0] != 0x21)
                    _index++;
            }
            _index = end;
            // Eagle's XML lists them by kind: drawing first, then pads, then texts and areas.
            return pads;
        }

        private XElement? Shape(ReadOnlySpan<byte> r, List<string> pads)
        {
            switch (r[0])
            {
                case 0x22:
                    return Wire(r);
                case 0x21:
                    return Polygon();
                case 0x25:
                {
                    var circle = new XElement("circle",
                        new XAttribute("x", Mm(Int32(r, 4))), new XAttribute("y", Mm(Int32(r, 8))),
                        new XAttribute("radius", Mm(Int32(r, 12))), new XAttribute("width", Mm(2L * BitConverter.ToUInt32(r.Slice(20, 4)))),
                        new XAttribute("layer", r[3]));
                    return circle;
                }
                case 0x26:
                {
                    var rectangle = new XElement("rectangle",
                        new XAttribute("x1", Mm(Int32(r, 4))), new XAttribute("y1", Mm(Int32(r, 8))),
                        new XAttribute("x2", Mm(Int32(r, 12))), new XAttribute("y2", Mm(Int32(r, 16))),
                        new XAttribute("layer", r[3]));
                    Attr(rectangle, "rot", Rotation(UInt16(r, 20) & 0x0FFF));
                    return rectangle;
                }
                case 0x28:
                    return new XElement("hole",
                        new XAttribute("x", Mm(Int32(r, 4))), new XAttribute("y", Mm(Int32(r, 8))),
                        new XAttribute("drill", Mm(2L * BitConverter.ToUInt32(r.Slice(12, 4)))));
                case 0x2A:
                {
                    var name = Text(r, 19, 5);
                    pads.Add(name);
                    var pad = new XElement("pad", new XAttribute("name", name),
                        new XAttribute("x", Mm(Int32(r, 4))), new XAttribute("y", Mm(Int32(r, 8))),
                        new XAttribute("drill", Mm(2L * UInt16(r, 12))));
                    var diameter = UInt16(r, 14);
                    if (diameter != 0)
                        pad.Add(new XAttribute("diameter", Mm(2L * diameter)));
                    var shape = (r[2] & 0x07) switch { 0 => "square", 2 => "octagon", 3 => "long", 4 => "offset", _ => null };
                    Attr(pad, "shape", shape);
                    Attr(pad, "rot", Rotation(UInt16(r, 16)));
                    if ((r[18] & 0x01) != 0)
                        pad.Add(new XAttribute("stop", "no"));
                    if ((r[18] & 0x04) != 0)
                        pad.Add(new XAttribute("thermals", "no"));
                    if ((r[18] & 0x08) != 0)
                        pad.Add(new XAttribute("first", "yes"));
                    return pad;
                }
                case 0x2B:
                {
                    var name = Text(r, 19, 5);
                    pads.Add(name);
                    var smd = new XElement("smd", new XAttribute("name", name),
                        new XAttribute("x", Mm(Int32(r, 4))), new XAttribute("y", Mm(Int32(r, 8))),
                        new XAttribute("dx", Mm(2L * UInt16(r, 12))), new XAttribute("dy", Mm(2L * UInt16(r, 14))),
                        new XAttribute("layer", r[3]));
                    if (r[2] != 0)
                        smd.Add(new XAttribute("roundness", r[2]));
                    Attr(smd, "rot", Rotation(UInt16(r, 16)));
                    if ((r[18] & 0x01) != 0)
                        smd.Add(new XAttribute("stop", "no"));
                    if ((r[18] & 0x04) != 0)
                        smd.Add(new XAttribute("thermals", "no"));
                    if ((r[18] & 0x02) != 0)
                        smd.Add(new XAttribute("cream", "no"));
                    return smd;
                }
                case 0x2C:
                {
                    var pin = new XElement("pin", new XAttribute("name", Text(r, 14, 10)),
                        new XAttribute("x", Mm(Int32(r, 4))), new XAttribute("y", Mm(Int32(r, 8))));
                    Attr(pin, "visible", ((r[2] >> 6) & 3) switch { 0 => "off", 1 => "pad", 2 => "pin", _ => null });
                    Attr(pin, "length", ((r[12] >> 4) & 3) switch { 0 => "point", 1 => "short", 2 => "middle", _ => null });
                    Attr(pin, "direction", (r[12] & 0x0F) switch
                    {
                        0 => "nc", 1 => "in", 2 => "out", 4 => "oc", 5 => "pwr", 6 => "pas", 7 => "hiz", 8 => "sup", _ => null,
                    });
                    Attr(pin, "function", (r[2] & 0x03) switch { 1 => "dot", 2 => "clk", 3 => "dotclk", _ => null });
                    if (r[13] != 0)
                        pin.Add(new XAttribute("swaplevel", r[13]));
                    var quarter = (r[12] >> 6) & 3;
                    if (quarter != 0)
                        pin.Add(new XAttribute("rot", "R" + quarter * 90));
                    return pin;
                }
                case 0x31:
                case 0x41:
                {
                    var content = Text(r, 18, 6);
                    var text = new XElement("text",
                        new XAttribute("x", Mm(Int32(r, 4))), new XAttribute("y", Mm(Int32(r, 8))),
                        new XAttribute("size", Mm(2L * UInt16(r, 12))), new XAttribute("layer", r[3]));
                    Attr(text, "font", (r[2] & 0x03) switch { 0 => "vector", 2 => "fixed", _ => null });
                    var ratio = (r[14] & 0x7C) >> 2;
                    if (ratio != 8)
                        text.Add(new XAttribute("ratio", ratio));
                    Attr(text, "rot", Rotation(UInt16(r, 16)));
                    text.Value = content;
                    return r[0] == 0x31 ? text : null;
                }
                case 0x43:
                {
                    var frame = new XElement("frame",
                        new XAttribute("x1", Mm(Int32(r, 4))), new XAttribute("y1", Mm(Int32(r, 8))),
                        new XAttribute("x2", Mm(Int32(r, 12))), new XAttribute("y2", Mm(Int32(r, 16))),
                        new XAttribute("columns", (sbyte)r[20]), new XAttribute("rows", (sbyte)r[21]),
                        new XAttribute("layer", r[3]));
                    var borders = r[22] & 0x0F;
                    if ((borders & 8) == 0) frame.Add(new XAttribute("border-left", "no"));
                    if ((borders & 4) == 0) frame.Add(new XAttribute("border-top", "no"));
                    if ((borders & 2) == 0) frame.Add(new XAttribute("border-right", "no"));
                    if ((borders & 1) == 0) frame.Add(new XAttribute("border-bottom", "no"));
                    return frame;
                }
                default:
                    return null;
            }
        }

        private XElement Wire(ReadOnlySpan<byte> r)
        {
            var (x1, y1, x2, y2, curve) = WireGeometry(r);
            var wire = new XElement("wire",
                new XAttribute("x1", Mm(x1)), new XAttribute("y1", Mm(y1)),
                new XAttribute("x2", Mm(x2)), new XAttribute("y2", Mm(y2)),
                new XAttribute("width", Mm(2L * UInt16(r, 20))), new XAttribute("layer", r[3]));
            Attr(wire, "style", (r[22] & 0x03) switch { 1 => "longdash", 2 => "shortdash", 3 => "dashdot", _ => null });
            if (curve != 0)
                wire.Add(new XAttribute("curve", Degrees(curve)));
            if ((r[22] & 0x10) != 0)
                wire.Add(new XAttribute("cap", "flat"));
            return wire;
        }

        // Ends and the arc angle (counter-clockwise positive) of a line or arc record.
        private static (long X1, long Y1, long X2, long Y2, double Curve) WireGeometry(ReadOnlySpan<byte> r)
        {
            var kind = r[23];
            var clockwise = (r[22] & 0x20) == 0;
            if (kind != 0x81)
            {
                long x1 = Int32(r, 4), y1 = Int32(r, 8), x2 = Int32(r, 12), y2 = Int32(r, 16);
                double curve = kind switch
                {
                    >= 0x78 and <= 0x7B => 90,
                    >= 0x7C and <= 0x7F => 180,
                    _ => 0,
                };
                return (x1, y1, x2, y2, clockwise ? -curve : curve);
            }

            // A general arc: 24-bit ends, a 24-bit centre coordinate, and the sign bits in byte 19.
            static long Int24(ReadOnlySpan<byte> r, int offset, bool negative) =>
                r[offset] | r[offset + 1] << 8 | r[offset + 2] << 16 | (negative ? unchecked((int)0xFF000000) : 0);
            var signs = r[19];
            long ax1 = Int24(r, 4, (signs & 0x02) != 0), ay1 = Int24(r, 8, (signs & 0x04) != 0);
            long ax2 = Int24(r, 12, (signs & 0x08) != 0), ay2 = Int24(r, 16, (signs & 0x10) != 0);
            long c = r[7] | r[11] << 8 | r[15] << 16 | ((signs & 0x01) != 0 ? unchecked((int)0xFF000000) : 0);

            double dx = ax2 - ax1, dy = ay2 - ay1;
            double mx = (ax1 + ax2) / 2.0, my = (ay1 + ay2) / 2.0;
            double cx, cy;
            // The centre lies on the perpendicular bisector of the chord; the stored value is one of its coordinates.
            if (Math.Abs(dx) < Math.Abs(dy))
            {
                cx = c;
                cy = my + (cx - mx) * -dx / dy;
            }
            else
            {
                cy = c;
                cx = mx + (cy - my) * -dy / dx;
            }
            var a1 = Math.Atan2(ay1 - cy, ax1 - cx);
            var a2 = Math.Atan2(ay2 - cy, ax2 - cx);
            var sweep = (a2 - a1) * 180 / Math.PI;
            if (clockwise)
            {
                while (sweep >= 0) sweep -= 360;
            }
            else
            {
                while (sweep <= 0) sweep += 360;
            }
            return (ax1, ay1, ax2, ay2, Math.Round(sweep, 6));
        }

        private XElement Polygon()
        {
            var r = Record(_index++);
            var polygon = new XElement("polygon",
                new XAttribute("width", Mm(2L * UInt16(r, 12))), new XAttribute("layer", r[18]));
            var spacing = UInt16(r, 14);
            var isolate = UInt16(r, 16);
            if (isolate != 0)
                polygon.Add(new XAttribute("isolate", Mm(2L * isolate)));
            if ((r[19] & 0x01) != 0)
            {
                polygon.Add(new XAttribute("pour", "hatch"));
                polygon.Add(new XAttribute("spacing", Mm(2L * spacing)));
            }
            // The rank only matters on boards; in a library the stored bits mean nothing.
            if ((r[19] & 0x40) != 0)
                polygon.Add(new XAttribute("orphans", "yes"));
            if ((r[19] & 0x80) == 0)
                polygon.Add(new XAttribute("thermals", "no"));
            var end = _index + UInt16(r, 2);
            while (_index < end)
            {
                var edge = Record(_index++);
                if (edge[0] != 0x22)
                    continue;
                var (x1, y1, _, _, curve) = WireGeometry(edge);
                var vertex = new XElement("vertex", new XAttribute("x", Mm(x1)), new XAttribute("y", Mm(y1)));
                if (curve != 0)
                    vertex.Add(new XAttribute("curve", Degrees(curve)));
                polygon.Add(vertex);
            }
            return polygon;
        }

        private XElement DeviceSet(List<string> symbols, List<string> packages, List<List<string>> packagePads, List<Action> pending)
        {
            var r = Record(_index++).ToArray();
            var name = Text(r, 18, 6);
            var description = Text(r, 13, 5);
            var prefix = Text(r, 8, 5);
            var deviceSet = new XElement("deviceset", new XAttribute("name", name));
            if (prefix.Length > 0)
                deviceSet.Add(new XAttribute("prefix", prefix));
            if ((r[6] & 0x01) != 0)
                deviceSet.Add(new XAttribute("uservalue", "yes"));
            if (description.Length > 0)
                deviceSet.Add(new XElement("description", description));
            var gates = new XElement("gates");
            var devices = new XElement("devices");
            deviceSet.Add(gates, devices);

            var packBytes = (r[7] & 0x80) != 0;
            var pinBits = r[7] & 0x0F;
            var variants = new List<(XElement Device, int Package, List<int> Slots)>();

            // Package variants with their connections come first, then the gates.
            var variantEnd = _index + UInt16(r, 4);
            while (_index < variantEnd)
            {
                var v = Record(_index++);
                if (v[0] != 0x36)
                    continue;
                var variantName = Text(v, 19, 5);
                // The variant without a name is written as two quotes.
                if (variantName == "''")
                    variantName = "";
                var table = RawText(v, 6, 13);
                var device = new XElement("device", new XAttribute("name", variantName));
                var slots = new List<int>();
                var connectEnd = _index + UInt16(v, 2);
                while (_index < connectEnd)
                {
                    var c = Record(_index++);
                    if (c[0] != 0x3C)
                        continue;
                    if (packBytes)
                        for (var i = 2; i < RecordSize; i++)
                            slots.Add(c[i]);
                    else
                        for (var i = 2; i + 1 < RecordSize; i += 2)
                            slots.Add(UInt16(c, i));
                }
                device.Add(new XElement("technologies", Technologies(table)));
                variants.Add((device, UInt16(v, 4), slots));
                devices.Add(device);
            }

            var gateSymbols = new List<(XElement Gate, int Symbol)>();
            var gateEnd = variantEnd + UInt16(r, 2);
            while (_index < gateEnd)
            {
                var g = Record(_index++);
                if (g[0] != 0x2D)
                    continue;
                var gate = new XElement("gate", new XAttribute("name", Text(g, 16, 8)),
                    new XAttribute("x", Mm(Int32(g, 4))), new XAttribute("y", Mm(Int32(g, 8))));
                Attr(gate, "addlevel", g[12] switch { 0 => "must", 1 => "can", 3 => "request", 4 => "always", _ => null });
                if (g[13] != 0)
                    gate.Add(new XAttribute("swaplevel", g[13]));
                gateSymbols.Add((gate, UInt16(g, 14)));
                gates.Add(gate);
            }

            pending.Add(() =>
            {
                foreach (var (gate, symbol) in gateSymbols)
                    gate.Add(new XAttribute("symbol", symbol >= 1 && symbol <= symbols.Count ? symbols[symbol - 1] : ""));
                // Reorder so name comes first, as Eagle writes it.
                foreach (var (gate, _) in gateSymbols)
                {
                    var attributes = gate.Attributes().ToList();
                    gate.RemoveAttributes();
                    gate.Add(attributes.Where(a => a.Name == "name"), attributes.Where(a => a.Name == "symbol"), attributes.Where(a => a.Name != "name" && a.Name != "symbol"));
                }

                foreach (var (device, package, slots) in variants)
                {
                    if (package < 1 || package > packages.Count)
                        continue;
                    device.Add(new XAttribute("package", packages[package - 1]));
                    var pads = packagePads[package - 1];
                    var connects = new XElement("connects");
                    var byPin = new Dictionary<(int Gate, int Pin), List<string>>();
                    var order = new List<(int, int)>();
                    for (var i = 0; i < pads.Count && i < slots.Count; i++)
                    {
                        var slot = slots[i];
                        if (slot == 0)
                            continue;
                        var key = (slot >> pinBits, slot & ((1 << pinBits) - 1));
                        if (!byPin.TryGetValue(key, out var list))
                        {
                            byPin[key] = list = [];
                            order.Add(key);
                        }
                        list.Add(pads[i]);
                    }
                    foreach (var (gateNumber, pinNumber) in order)
                    {
                        if (gateNumber < 1 || gateNumber > gateSymbols.Count)
                            continue;
                        var (gate, symbol) = gateSymbols[gateNumber - 1];
                        var pinName = PinName(symbol, pinNumber);
                        if (pinName is null)
                            continue;
                        connects.Add(new XElement("connect",
                            new XAttribute("gate", (string)gate.Attribute("name")!),
                            new XAttribute("pin", pinName),
                            new XAttribute("pad", string.Join(" ", byPin[(gateNumber, pinNumber)]))));
                    }
                    device.Element("technologies")!.AddBeforeSelf(connects);
                }
            });
            return deviceSet;
        }

        /// <summary>
        /// The technologies of a package variant. With attributes: 1 before each attribute name, then for each
        /// technology 4 before its name and one value per attribute, after 2 (variable) or 3 (constant).
        /// Without: the names one after the other, the last letter of each with its top bit set.
        /// </summary>
        private static IEnumerable<XElement> Technologies(string table)
        {
            var result = new List<XElement>();
            if (table.Any(c => c is >= '\u0001' and <= '\u0004'))
            {
                var names = new List<string>();
                XElement? technology = null;
                var valueIndex = 0;
                foreach (var token in System.Text.RegularExpressions.Regex.Matches(table, "[\u0001-\u0004][^\u0001-\u0004]*").Select(m => m.Value))
                {
                    var text = token[1..];
                    switch (token[0])
                    {
                        case '\u0001':
                            names.Add(text);
                            break;
                        case '\u0004':
                            technology = new XElement("technology", new XAttribute("name", text));
                            result.Add(technology);
                            valueIndex = 0;
                            break;
                        default:
                            if (technology is not null && valueIndex < names.Count)
                                technology.Add(new XElement("attribute", new XAttribute("name", names[valueIndex]),
                                    new XAttribute("value", text), new XAttribute("constant", token[0] == '\u0003' ? "yes" : "no")));
                            valueIndex++;
                            break;
                    }
                }
            }
            else
            {
                var name = new StringBuilder();
                foreach (var c in table)
                {
                    if (c == ' ')
                    {
                        if (name.Length > 0) result.Add(new XElement("technology", new XAttribute("name", name.ToString())));
                        name.Clear();
                        continue;
                    }
                    if ((c & 0x7F) != 0)
                        name.Append((char)(c & 0x7F));
                    if (c >= 0x80 && name.Length > 0)
                    {
                        result.Add(new XElement("technology", new XAttribute("name", name.ToString())));
                        name.Clear();
                    }
                }
                if (name.Length > 0)
                    result.Add(new XElement("technology", new XAttribute("name", name.ToString())));
            }
            if (result.Count == 0)
                result.Add(new XElement("technology", new XAttribute("name", "")));
            return result;
        }

        private readonly List<List<string>> _symbolPins = [];

        private string? PinName(int symbol, int pin) =>
            symbol >= 1 && symbol <= _symbolPins.Count && pin >= 1 && pin <= _symbolPins[symbol - 1].Count ? _symbolPins[symbol - 1][pin - 1] : null;
    }
}
