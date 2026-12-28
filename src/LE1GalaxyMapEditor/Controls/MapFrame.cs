using System.Windows;
using System.Windows.Media;
using static LE1GalaxyMapEditor.Controls.MapDrawing;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>Marks the actual extent of the square 2DA surface, including its edges when panned.</summary>
public sealed class MapFrame : FrameworkElement
{
    private static readonly Pen Edge = CreatePen(Color.FromArgb(166, 49, 153, 198), 1);
    private static readonly Pen Corner = CreatePen(Color.FromRgb(121, 227, 253), 2);

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 40 || ActualHeight < 40) return;
        dc.DrawRectangle(null, Edge, new Rect(0.5, 0.5, ActualWidth - 1, ActualHeight - 1));
        foreach (var x in new[] { 1d, ActualWidth - 1 })
        foreach (var y in new[] { 1d, ActualHeight - 1 })
        {
            var point = new Point(x, y);
            dc.DrawLine(Corner, point, new Point(x + (x == 1 ? 16 : -16), y));
            dc.DrawLine(Corner, point, new Point(x, y + (y == 1 ? 16 : -16)));
        }
    }
}
