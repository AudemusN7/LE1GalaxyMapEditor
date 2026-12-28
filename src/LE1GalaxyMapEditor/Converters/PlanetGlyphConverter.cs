using System.Globalization;
using System.Windows.Data;
using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Converters;

public sealed class PlanetGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is PlanetVisualKind kind
            ? kind switch
            {
                PlanetVisualKind.Planet => "●",
                PlanetVisualKind.AsteroidBelt => "▲",
                PlanetVisualKind.Anomaly => "◆",
                PlanetVisualKind.RingedPlanet => "◉",
                PlanetVisualKind.Relay => "⇄",
                PlanetVisualKind.FuelDepot => "▣",
                PlanetVisualKind.Sun => "☀",
                _ => "◇"
            }
            : "●";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
