using System.Text;
using FalconEDA.Core;
using FalconEDA.IO;

namespace FalconEDA.Tests;

public class PinDrawingTests
{
    private static SheetView Build(string sample) =>
        SheetView.Build(EagleSchematicReader.Read(new MemoryStream(Encoding.UTF8.GetBytes(sample))), 0);

    [Theory]
    [InlineData("!CE", "CE", 0, 2)]
    [InlineData("!HOLD!/IO3", "HOLD/IO3", 0, 4)]
    [InlineData("A!B", "AB", 1, 1)]
    public void An_exclamation_mark_puts_a_bar_over_the_text(string text, string shown, int start, int length)
    {
        var (value, bars) = Overbar.Parse(text);

        Assert.Equal(shown, value);
        Assert.Equal((start, length), Assert.Single(bars));
    }

    [Fact]
    public void An_escaped_exclamation_mark_is_shown_as_it_is()
    {
        var (value, bars) = Overbar.Parse("STOP\\!");

        Assert.Equal("STOP!", value);
        Assert.Empty(bars);
    }

    [Fact]
    public void Every_pin_has_a_circle_and_its_direction_on_the_pins_layer()
    {
        var view = Build(EagleSchematicReaderTests.Sample);

        Assert.Equal(2, view.Circles.Count(c => c.Layer == 93));
        Assert.Equal(2, view.Texts.Count(t => t.Layer == 93 && t.Value == "pas 1"));
    }

    [Fact]
    public void An_inverted_pin_ends_in_a_circle_on_the_symbol_layer()
    {
        var sample = EagleSchematicReaderTests.Sample.Replace(
            "<pin name=\"1\" x=\"-5.08\" y=\"0\" visible=\"off\" length=\"short\"",
            "<pin name=\"1\" x=\"-5.08\" y=\"0\" visible=\"off\" length=\"short\" function=\"dot\"");

        var circle = Assert.Single(Build(sample).Circles, c => c.Layer == 94);
        Assert.True(circle.Width > 0);
    }
}
