using System.Windows;
using System.Windows.Media;

namespace LE1GalaxyMapEditor.Controls;

internal static class MapDrawing
{
    public static SolidColorBrush CreateBrush(Color color) => Frozen(new SolidColorBrush(color));
    public static Pen CreatePen(Color color, double width) => Frozen(new Pen(new SolidColorBrush(color), width));

    public static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
