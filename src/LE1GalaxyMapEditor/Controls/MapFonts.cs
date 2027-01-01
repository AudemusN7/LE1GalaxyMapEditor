using System.Windows.Media;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>Use the same application resources for WPF controls and manually measured map captions.</summary>
public static class MapFonts
{
    private static readonly Uri Location = new("pack://application:,,,/LE1GalaxyMapEditor;component/resources/fonts/");
    public static FontFamily Body { get; } = new(Location, "./#Domyouji, Segoe UI");
    public static FontFamily Heading { get; } = new(Location, "./#Biomass_jpn, Segoe UI");
}
