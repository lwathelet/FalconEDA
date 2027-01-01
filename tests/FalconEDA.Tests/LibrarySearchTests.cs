using FalconEDA.IO;

namespace FalconEDA.Tests;

public class LibrarySearchTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("falconeda-search-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LibraryIndex Index()
    {
        File.WriteAllText(Path.Combine(_folder, "caps.lbr"), """
            <?xml version="1.0" encoding="utf-8"?>
            <eagle version="9.4.2"><drawing><library><devicesets>
            <deviceset name="C-EU" prefix="C"><gates/><devices>
            <device name="C0402" package="C0402"><technologies><technology name="">
            <attribute name="VALUE" value="15n/50V/X7R"/><attribute name="MPN" value="GRM155R71H153KA12"/>
            </technology></technologies></device>
            <device name="C0603" package="C0603"/>
            </devices></deviceset>
            <deviceset name="L-EU_" prefix="L"><gates/><devices>
            <device name="L0402" package="L0402"><technologies><technology name="15N_"/><technology name="22N_"/></technologies></device>
            </devices></deviceset>
            </devicesets></library></drawing></eagle>
            """);
        return LibraryIndex.Build([_folder], Path.Combine(_folder, "index.json"));
    }

    [Fact]
    public void A_star_stands_for_any_text_and_a_question_mark_for_one_character()
    {
        var index = Index();
        Assert.Equal(2, index.Search("C-EU*").Count());
        Assert.Equal("C-EUC0402", Assert.Single(index.Search("C*0402")).FullName);
        Assert.Equal("C-EUC0603", Assert.Single(index.Search("C-EUC06?3")).FullName);
        Assert.Empty(index.Search("0402*X"));
    }

    [Fact]
    public void Attribute_values_are_searched_only_when_asked()
    {
        var index = Index();
        Assert.Empty(index.Search("*X7R*"));
        Assert.Equal("C-EUC0402", Assert.Single(index.Search("*X7R*", inAttributes: true)).FullName);
        Assert.Single(index.Search("GRM155", inAttributes: true));
    }

    [Fact]
    public void Each_technology_is_a_device_of_its_own_with_its_full_name()
    {
        var index = Index();
        var found = Assert.Single(index.Search("*15n*"));
        Assert.Equal("L-EU_15N_L0402", found.FullName);
        Assert.Equal("L-EU_15N_L0402@caps", found.AddName);
        Assert.Equal(2, index.Search("L-EU_").Count());
    }
}
