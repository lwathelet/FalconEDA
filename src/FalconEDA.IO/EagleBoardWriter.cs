using System.Globalization;
using System.Xml.Linq;
using FalconEDA.Core;

namespace FalconEDA.IO;

/// <summary>
/// Writes an edited board back into the XML it was read from: each element's place, orientation and smashed
/// texts, and each signal's tracks and vias. Only what changed is touched, so the rest stays as Eagle wrote it.
/// </summary>
public static class EagleBoardWriter
{
    public static void Update(Board board)
    {
        foreach (var element in board.Elements.Values)
        {
            if (element.Source is not XElement e)
                continue;
            SetNumber(e, "x", element.Position.X);
            SetNumber(e, "y", element.Position.Y);
            SetRotation(e, element.Rotation);
            foreach (var attribute in element.Attributes)
            {
                if (e.Elements("attribute").FirstOrDefault(a => (string?)a.Attribute("name") == attribute.Name) is not { } child)
                    continue;
                if (attribute.Position is { } p && child.Attribute("x") is not null)
                {
                    SetNumber(child, "x", p.X);
                    SetNumber(child, "y", p.Y);
                }
                SetRotation(child, attribute.Rotation);
                if ((string?)child.Attribute("layer") is { } layer && layer != attribute.Layer.ToString(CultureInfo.InvariantCulture))
                    child.SetAttributeValue("layer", attribute.Layer.ToString(CultureInfo.InvariantCulture));
            }
        }
        foreach (var signal in board.Signals)
        {
            if (signal.Source is XElement s)
                SymbolWriter.WriteSignal(s, signal.Wires, signal.Vias, signal.Polygons);
        }
    }

    private static void SetNumber(XElement element, string name, double value)
    {
        if ((string?)element.Attribute(name) is { } text
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var old)
            && Math.Abs(old - value) < 1e-6)
            return;
        element.SetAttributeValue(name, (Math.Round(value, 6) + 0.0).ToString("0.######", CultureInfo.InvariantCulture));
    }

    private static void SetRotation(XElement element, Rotation rotation)
    {
        if (Rotation.Parse((string?)element.Attribute("rot")) == rotation)
            return;
        element.SetAttributeValue("rot", rotation == default ? null : rotation.ToString());
    }
}
