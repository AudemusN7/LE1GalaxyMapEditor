using System.Collections;
using System.Windows;
using System.Windows.Media;
using LE1GalaxyMapEditor.Models;
using static LE1GalaxyMapEditor.Controls.MapDrawing;

namespace LE1GalaxyMapEditor.Controls;

public sealed class SystemOrbitLayer : FrameworkElement
{
    private static readonly Pen OrbitPen = CreatePen(Color.FromArgb(80, 76, 138, 202), 1);
    private static readonly Pen EmphasisedOrbitPen = CreatePen(Color.FromArgb(132, 98, 177, 241), 1.3);
    private static readonly Pen AsteroidGuidePen = CreatePen(Color.FromArgb(85, 0xE7, 0xBE, 0x84), 1.2);
    private static readonly Brush AsteroidBrush = CreateBrush(Color.FromArgb(235, 0xBF, 0xA1, 0x7D));
    private static readonly Brush AsteroidHighlightBrush = CreateBrush(Color.FromArgb(255, 0xFA, 0xDD, 0xAD));

    private static readonly Pen AsteroidEdge = CreatePen(Color.FromArgb(210, 28, 17, 15), 1.1);
    private static readonly Brush SunlitEdge = CreateBrush(Color.FromArgb(190, 255, 232, 180));

    public static readonly DependencyProperty PlanetsProperty = DependencyProperty.Register(
        nameof(Planets), typeof(IEnumerable), typeof(SystemOrbitLayer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RefreshTokenProperty = DependencyProperty.Register(
        nameof(RefreshToken), typeof(int), typeof(SystemOrbitLayer),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable? Planets
    {
        get => (IEnumerable?)GetValue(PlanetsProperty);
        set => SetValue(PlanetsProperty, value);
    }

    public int RefreshToken
    {
        get => (int)GetValue(RefreshTokenProperty);
        set => SetValue(RefreshTokenProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (Planets is null)
        {
            return;
        }

        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        foreach (var item in Planets)
        {
            if (item is not Planet { OrbitRing: not 0 } planet) continue;
            var point = new Point(planet.X * ActualWidth, planet.Y * ActualHeight);
            var radius = (point - centre).Length;
            if (radius < 3)
            {
                continue;
            }

            if (planet.OrbitRing == 2)
            {
                DrawAsteroidBelt(drawingContext, centre, radius, planet.RowId);
            }
            else
            {
                var pen = planet.OrbitRing == 1 ? OrbitPen : EmphasisedOrbitPen;
                drawingContext.DrawEllipse(null, pen, centre, radius, radius);
            }
        }
    }

    private static void DrawAsteroidBelt(
        DrawingContext drawingContext,
        Point centre,
        double radius,
        int seed)
    {
        // Belt particles retain their original neutral sandstone colour. Only
        // the triangular anchor marker is provenance-coloured in SystemView.
        drawingContext.DrawEllipse(null, AsteroidGuidePen, centre, radius, radius);
        var count = Math.Clamp((int)(2 * Math.PI * radius / 7), 48, 320);
        var state = unchecked((uint)(seed * 747796405 + 2891336453));

        double NextFraction()
        {
            state = unchecked(state * 1664525 + 1013904223);
            return ((state >> 8) & 0xFFFF) / 65535d;
        }

        for (var index = 0; index < count; index++)
        {
            var angleJitter = NextFraction();
            var radialJitter = (NextFraction() - 0.5) * 12;
            var size = 1.3 + NextFraction() * 1.8;

            var angle = ((index + (angleJitter * 0.7)) / count) * Math.PI * 2;
            var asteroidRadius = radius + radialJitter;
            var point = new Point(
                centre.X + (Math.Cos(angle) * asteroidRadius),
                centre.Y + (Math.Sin(angle) * asteroidRadius));
            drawingContext.DrawEllipse(
                index % 7 == 0 ? AsteroidHighlightBrush : AsteroidBrush,
                AsteroidEdge, point, size, size * 0.78);
            if (size > 2 && asteroidRadius > 0)
            {
                var rim = point + (centre - point) * (0.45 * size / asteroidRadius);
                drawingContext.DrawEllipse(SunlitEdge, null, rim, size * 0.4, size * 0.28);
            }
        }
    }
}
