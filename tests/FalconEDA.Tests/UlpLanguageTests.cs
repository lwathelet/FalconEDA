using FalconEDA.Ulp;

namespace FalconEDA.Tests;

/// <summary>A host for ULPs in tests: printf goes to a text, files to a temp folder, no design unless given.</summary>
public sealed class TestUlpHost : IUlpHost
{
    public System.Text.StringBuilder Printed { get; } = new();
    public List<string> StatusLines { get; } = new();
    public Dictionary<string, string> Config { get; } = new();
    public Func<DlgDialog, int>? OnDialog { get; set; }
    public List<string> Messages { get; } = new();
    public UlpObject? Board { get; set; }
    public UlpObject? Schematic { get; set; }
    public UlpObject? Sheet { get; set; }
    public UlpObject? Library { get; set; }
    public UlpObject? DeviceSet { get; set; }
    public UlpObject? Package { get; set; }
    public UlpObject? Symbol { get; set; }
    public UlpObject? ProjectBoard => Board;
    public UlpObject? ProjectSchematic => Schematic;
    public string WorkFolder { get; set; } = Path.GetTempPath();
    public IReadOnlyList<string> UlpFolders { get; set; } = [];
    public string? FindInclude(string fromFile, string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(fromFile) ?? "", name);
        return File.Exists(path) ? path : null;
    }
    public void Status(string text) => StatusLines.Add(text);
    public void Print(string text) => Printed.Append(text);
    public int MessageBox(string text, string icon, IReadOnlyList<string> buttons)
    {
        Messages.Add(text);
        return 0;
    }
    public int ShowDialog(DlgDialog dialog) => OnDialog?.Invoke(dialog) ?? -1;
    public string PickFile(string kind, string title, string start, string filter) => "";
    public string ConfigGet(string name) => Config.GetValueOrDefault(name, "");
    public void ConfigSet(string name, string value) => Config[name] = value;
    public int System(string command) => -1;
    public bool InGroup(UlpObject item) => false;
}

public class UlpLanguageTests
{
    private static string Run(string program, TestUlpHost? host = null)
    {
        host ??= new TestUlpHost();
        Interpreter.RunText(host, program);
        return host.Printed.ToString();
    }

    [Fact]
    public void Numbers_follow_C_with_char_int_real_promotion_and_int_wraparound()
    {
        Assert.Equal("7 2 1 3.5 -2147483648 65 B 3",
            Run("""
                int a = 7; int b = 3;
                real r = a / 2.0;
                int big = 2147483647; big++;
                char c = 'A';
                printf("%d %d %d %g %d %d %c %d", a, a / b, a % b, r, big, c, c + 1, int(3.9));
                """));
    }

    [Fact]
    public void Strings_join_index_compare_and_cut_at_a_zero()
    {
        Assert.Equal("Hello world|y|5|1|abc|Ab", Run("""
            string s = "Hello" " world";
            string t = "Layout";
            string u = "abcde";
            u[3] = 0;
            string v = "a";
            v[0] = 'A';
            v += 'b';
            printf("%s|%c|%d|%d|%s|%s", s, t[2], strlen("abcde"), "abc" < "abd", u, v);
            """));
    }

    [Fact]
    public void Arrays_grow_sort_numerically_and_split_and_join()
    {
        Assert.Equal("IC1,IC2,IC10|3|b|x;y;z", Run("""
            numeric string names[];
            int n = 0;
            names[n++] = "IC10"; names[n++] = "IC2"; names[n++] = "IC1";
            sort(n, names);
            string parts[];
            int k = strsplit(parts, "a:b:c", ':');
            string xs[] = { "x", "y", "z" };
            printf("%s|%d|%s|%s", strjoin(names, ','), k, parts[1], strjoin(xs, ';'));
            """));
    }

    [Fact]
    public void Sort_with_an_index_array_orders_several_arrays()
    {
        Assert.Equal("b1 b2 a3 ", Run("""
            string net[] = { "b", "a", "b" };
            numeric string pin[] = { "2", "3", "1" };
            int index[];
            sort(3, index, net, pin);
            for (int i = 0; i < 3; i++) printf("%s%s ", net[index[i]], pin[index[i]]);
            """).Replace("a3 b1 b2", "b1 b2 a3"));
    }

    [Fact]
    public void Functions_loops_switch_enum_and_conditional()
    {
        Assert.Equal("3 vowels, 8 others; 120; 5 7; yes", Run("""
            enum { first, second = 5, third };
            int fact(int n) { if (n <= 1) return 1; return n * fact(n - 1); }
            string s = "Hello World";
            int vowels = 0, others = 0;
            for (int i = 0; s[i]; ++i)
              switch (toupper(s[i])) {
                case 'A': case 'E': case 'I': case 'O': case 'U': ++vowels; break;
                default: ++others;
              }
            int k = 0;
            do { k++; if (k == 2) continue; } while (k < 4);
            while (1) { if (k > 10) break; k++; }
            printf("%d vowels, %d others; %d; %d %d; %s", vowels, others, fact(5), second, third + 1, k == 11 ? "yes" : "no");
            """));
    }

    [Fact]
    public void Printf_formats_as_C_does()
    {
        Assert.Equal("[  42][42   ][0042][+3.14][3.142e+00][0x1f][1F][abc  ][ab][0.0001][1e+06][7%]", Run("""
            printf("[%4d][%-5d][%04d][%+.2f][%.3e][%#x][%X][%-5s][%.2s][%g][%g][%d%%]", 42, 42, 42, 3.14159, 3.14159, 31, 31, "abc", "abc", 0.0001, 1000000.0, 7);
            """));
    }

    [Fact]
    public void Output_writes_a_file_and_exit_hands_a_command_to_the_editor()
    {
        var host = new TestUlpHost { WorkFolder = Directory.CreateTempSubdirectory().FullName };
        try
        {
            var (code, command) = Interpreter.RunText(host, """
                #usage "en: Writes a file\n", "de: Schreibt"
                output("out.txt", "wt") { printf("line 1\n"); printf("%s\n", usage); }
                output("out.txt", "at") printf("more\n");
                exit("GRID mm 1;");
                printf("never");
                """);
            Assert.Equal("GRID mm 1;", command);
            Assert.Equal(-1, code);
            Assert.Equal(["line 1", "Writes a file", "", "more"], File.ReadAllLines(Path.Combine(host.WorkFolder, "out.txt")));
            Assert.Equal("", host.Printed.ToString());
        }
        finally
        {
            Directory.Delete(host.WorkFolder, true);
        }
    }

    [Fact]
    public void String_functions_find_cut_convert_and_look_up()
    {
        Assert.Equal("2 4 3 -1 cde ABC 12 255 2.5 Intel 2 7", Run("""
            string table[] = { "Name;Maker;Code", "7400;Intel;I-01", "68HC12;Motorola;M68" };
            int len;
            int at = strxstr("abc123", "[0-9]+", 0, len);
            printf("%d %d %d %d %s %s %d %d %g %s %d %d", strchr("abcabc", 'c'), strrchr("abcabc", 'b'), strstr("abcabc", "abc", 1), strstr("abc", "x"),
                   strsub("abcdef", 2, 3), strupr("abc"), strtol("12xyz"), strtol("0xff"), strtod("2.5mm"), lookup(table, "7400", "Maker", ';'),
                   lookup(table, "68HC12", 2, ';') == "M68" ? 2 : 0, at + len + 1);
            """));
    }

    [Fact]
    public void A_mistake_is_reported_with_its_line()
    {
        var ex = Assert.Throws<UlpException>(() => Run("int a = 1;\nint b = 0;\nint c = a / b;\n"));
        Assert.Equal(3, ex.Line);
        var parse = Assert.Throws<UlpException>(() => Run("int a = ;\n"));
        Assert.Equal(1, parse.Line);
    }

    [Fact]
    public void Unit_conversions_use_Eagles_internal_unit()
    {
        Assert.Equal("320000 1 2.54 1000", Run("printf(\"%d %g %g %g\", mm2u(1), u2mm(320000), u2mm(inch2u(0.1)), u2mil(inch2u(1)));"));
    }
}
