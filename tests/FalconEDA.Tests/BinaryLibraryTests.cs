using System.Text;
using FalconEDA.IO;

namespace FalconEDA.Tests;

/// <summary>Libraries in the binary format of Eagle 4 and 5, built here record by record.</summary>
public class BinaryLibraryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("falconeda-binary-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class Builder
    {
        private readonly List<byte[]> _records = [];
        private readonly List<string> _strings = [];

        public byte[] Add(int type)
        {
            var record = new byte[24];
            record[0] = (byte)type;
            record[1] = 0x80;
            _records.Add(record);
            return record;
        }

        public static void Int(byte[] r, int offset, int value) => BitConverter.GetBytes(value).CopyTo(r, offset);
        public static void Short(byte[] r, int offset, int value) => BitConverter.GetBytes((ushort)value).CopyTo(r, offset);

        // Short texts sit in the record; longer ones go to the table at the end, marked with 0x7F.
        public void Text(byte[] r, int offset, int length, string text)
        {
            if (text.Length > length)
            {
                r[offset] = 0x7F;
                _strings.Add(text);
                return;
            }
            Encoding.Latin1.GetBytes(text).CopyTo(r, offset);
        }

        public byte[] Build(int settings)
        {
            var header = _records[0];
            Short(header, 2, settings);
            Int(header, 4, _records.Count);
            header[8] = 5;
            header[9] = 4;
            var strings = Encoding.Latin1.GetBytes(string.Join("\0", _strings) + "\0\0");
            var bytes = new List<byte>();
            foreach (var r in _records)
                bytes.AddRange(r);
            bytes.AddRange([0x13, 0x12, 0x99, 0x19]);
            bytes.AddRange(BitConverter.GetBytes(strings.Length));
            bytes.AddRange(strings);
            bytes.AddRange(new byte[4]);
            return bytes.ToArray();
        }
    }

    private const int Mm = 10000;

    private string WriteLibrary()
    {
        var b = new Builder();
        b.Add(0x10);
        var layer = b.Add(0x13);
        (layer[2], layer[3], layer[4], layer[5], layer[6]) = (0x0F, 94, 94, 1, 4);
        b.Text(layer, 15, 9, "Symbols");

        var library = b.Add(0x15);
        Builder.Int(library, 4, 5);
        Builder.Int(library, 8, 5);
        Builder.Int(library, 12, 6);

        var devices = b.Add(0x17);
        Builder.Int(devices, 4, 4);
        Builder.Int(devices, 8, 1);
        var device = b.Add(0x37);
        Builder.Short(device, 2, 1);
        Builder.Short(device, 4, 2);
        device[6] = 0x01;
        device[7] = 0x84;
        b.Text(device, 18, 6, "AMP");
        b.Text(device, 13, 5, "An operational amplifier");
        b.Text(device, 8, 5, "U");
        var variant = b.Add(0x36);
        Builder.Short(variant, 2, 1);
        Builder.Short(variant, 4, 1);
        b.Text(variant, 19, 5, "D");
        b.Text(variant, 6, 13, "\u0001MPN\u0004\u0002X1\u0004HV\u0003X2");
        var connects = b.Add(0x3C);
        (connects[2], connects[3], connects[4]) = (0x11, 0x12, 0x12);
        var gate = b.Add(0x2D);
        gate[12] = 2;
        Builder.Short(gate, 14, 1);
        b.Text(gate, 16, 8, "G$1");

        var symbols = b.Add(0x18);
        Builder.Int(symbols, 4, 4);
        var symbol = b.Add(0x1D);
        Builder.Short(symbol, 2, 3);
        b.Text(symbol, 16, 8, "AMPLIFIER_SYMBOL");
        var input = b.Add(0x2C);
        Builder.Int(input, 4, -76200);
        input[12] = 0x21;
        b.Text(input, 14, 10, "IN");
        var output = b.Add(0x2C);
        Builder.Int(output, 4, 76200);
        output[12] = 0xA2;
        b.Text(output, 14, 10, "OUT");
        var name = b.Add(0x31);
        name[3] = 95;
        Builder.Short(name, 12, 8890);
        name[14] = 8 << 2;
        b.Text(name, 18, 6, ">NAME");

        var packages = b.Add(0x19);
        Builder.Int(packages, 4, 5);
        b.Text(packages, 16, 8, "");
        b.Text(packages, 10, 6, "A library from Eagle 5");
        var package = b.Add(0x1E);
        Builder.Short(package, 2, 4);
        b.Text(package, 18, 6, "SO3");
        var first = b.Add(0x2B);
        first[3] = 1;
        Builder.Int(first, 4, -1 * Mm);
        Builder.Short(first, 12, 3000);
        Builder.Short(first, 14, 5000);
        b.Text(first, 19, 5, "1");
        var second = b.Add(0x2A);
        Builder.Short(second, 12, 4000);
        Builder.Short(second, 16, 1024);
        b.Text(second, 19, 5, "2");
        var third = b.Add(0x2B);
        third[3] = 1;
        Builder.Int(third, 4, 1 * Mm);
        Builder.Short(third, 12, 3000);
        Builder.Short(third, 14, 5000);
        b.Text(third, 19, 5, "3");
        var arc = b.Add(0x22);
        arc[3] = 21;
        Builder.Int(arc, 4, -2 * Mm);
        Builder.Int(arc, 12, 2 * Mm);
        Builder.Short(arc, 20, 635);
        arc[23] = 0x7C;

        var path = Path.Combine(_folder, "old.lbr");
        File.WriteAllBytes(path, b.Build(settings: 1));
        return path;
    }

    [Fact]
    public void A_binary_library_reads_like_an_xml_one()
    {
        var library = EagleLibraryReader.Read(WriteLibrary());

        var deviceSet = library.DeviceSets["AMP"];
        Assert.Equal("U", deviceSet.Prefix);
        Assert.True(deviceSet.UserValue);
        Assert.Equal("AMPLIFIER_SYMBOL", deviceSet.Gates["G$1"].Symbol);

        var device = deviceSet.Devices["D"];
        Assert.Equal("SO3", device.Package);
        Assert.Equal("1", device.Connects[("G$1", "IN")]);
        // One pin on two pads.
        Assert.Equal("2 3", device.Connects[("G$1", "OUT")]);
        Assert.Equal("X1", device.Technologies[""]["MPN"]);
        Assert.Equal("X2", device.Technologies["HV"]["MPN"]);

        var symbol = library.Symbols["AMPLIFIER_SYMBOL"];
        var output = symbol.Pins.Single(p => p.Name == "OUT");
        Assert.Equal(7.62, output.Position.X, 6);
        Assert.Equal(180, output.Rotation.Angle);
        Assert.Equal("out", output.Direction);

        var package = library.Packages["SO3"];
        Assert.Equal(2, package.Smds.Count);
        Assert.Equal(0.6, package.Smds[0].Width, 6);
        Assert.Equal(1.0, package.Smds[0].Height, 6);
        Assert.Equal(0.8, package.Pads.Single().Drill, 6);
        Assert.Equal(90, package.Pads.Single().Rotation.Angle);
        Assert.Contains(library.Layers, l => l.Number == 94 && l.Name == "Symbols");
    }

    [Fact]
    public void The_index_and_the_library_editor_read_binary_libraries()
    {
        var path = WriteLibrary();
        var index = LibraryIndex.Build([_folder], Path.Combine(_folder, "cache.json"));
        var entry = Assert.Single(index.Entries, e => e.Technology == "HV");
        Assert.Equal("AMP", entry.DeviceSet);
        Assert.Equal("An operational amplifier", entry.Description);

        var document = LibraryDocument.Load(path);
        Assert.Equal("A library from Eagle 5", (string?)document.Library.Element("description"));
        // Saved without changes, the file stays as it was.
        var before = File.ReadAllBytes(path);
        document.Save();
        Assert.Equal(before, File.ReadAllBytes(path));
    }
}
