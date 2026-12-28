using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static LE1GalaxyMapEditor.Controls.MapDrawing;

namespace LE1GalaxyMapEditor.Controls;

public sealed class CoordinateGridLayer : FrameworkElement
{
    public const int DivisionCount = 40;
    public const int MajorDivisionInterval = 10;
    public const double MinorIncrement = 1d / DivisionCount;
    public const double MajorIncrement = MajorDivisionInterval * MinorIncrement;

    public static IReadOnlyList<string> AxisLabels { get; } = Enumerable.Range(0, (DivisionCount / MajorDivisionInterval) + 1)
        .Select(index => (index * MajorIncrement).ToString("0.00", CultureInfo.InvariantCulture))
        .ToArray();

    public static IReadOnlyList<string> BottomAxisLabels { get; } = AxisLabels.Skip(1).ToArray();

    public static IReadOnlyList<string> LeftAxisLabels { get; } = AxisLabels.Take(AxisLabels.Count - 1).ToArray();

    private static readonly Brush LabelBrush = CreateBrush(Color.FromRgb(218, 239, 247));
    private static readonly Brush LabelBackground = CreateBrush(Color.FromArgb(185, 5, 13, 20));
    private static readonly Pen MinorGridPen = CreatePen(Color.FromArgb(45, 144, 211, 232), 0.75);
    private static readonly Pen MajorGridPen = CreatePen(Color.FromArgb(112, 144, 211, 232), 1);
    private static readonly Pen BorderPen = CreatePen(Color.FromArgb(185, 170, 229, 246), 1.5);
    private static readonly Pen CursorBorderPen = CreatePen(Color.FromArgb(185, 170, 229, 246), 1);
    private static readonly Typeface CursorTypeface = new("Consolas");

    private Point? _cursorPosition;
    private DrawingGroup? _grid;
    private (Rect Area, Size Size, double Dpi) _gridKey;

    public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
        nameof(ShowGrid),
        typeof(bool),
        typeof(CoordinateGridLayer),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public CoordinateGridLayer()
    {
        IsHitTestVisible = false;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                HideCursor();
            }
        };
    }

    public Point? CursorPosition => _cursorPosition;

    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    public static Point NormalizePosition(Point position, Size surfaceSize)
    {
        var x = NormalizeAxis(position.X, surfaceSize.Width);
        var y = NormalizeAxis(position.Y, surfaceSize.Height);
        return new Point(x, y);
    }

    public static string FormatCoordinates(Point normalizedPosition)
    {
        var x = Math.Clamp(normalizedPosition.X, 0, 1);
        var y = Math.Clamp(normalizedPosition.Y, 0, 1);
        return FormattableString.Invariant($"X {x:0.00}   Y {y:0.00}");
    }

    public static Point RoundNormalizedPosition(Point normalizedPosition)
        => new(
            Math.Round(Math.Clamp(normalizedPosition.X, 0, 1), 2, MidpointRounding.AwayFromZero),
            Math.Round(Math.Clamp(normalizedPosition.Y, 0, 1), 2, MidpointRounding.AwayFromZero));

    public void ShowCursor(Point position)
    {
        if (_cursorPosition == position) return;
        _cursorPosition = position;
        InvalidateVisual();
    }

    public void HideCursor()
    {
        if (_cursorPosition is null)
        {
            return;
        }

        _cursorPosition = null;
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SquareViewport.VisibleAreaProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var area = (Rect)GetValue(SquareViewport.VisibleAreaProperty);
        if (area.IsEmpty) area = new Rect(RenderSize);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (ShowGrid)
        {
            // The axes only move with the camera. Cursor motion reuses the complete grid drawing.
            if (_grid is null || _gridKey != (area, RenderSize, dpi))
            {
                _gridKey = (area, RenderSize, dpi);
                _grid = new DrawingGroup();
                using (var dc = _grid.Open()) DrawAxes(dc, area, dpi);
                _grid.Freeze();
            }
            drawingContext.DrawDrawing(_grid);
        }

        if (_cursorPosition is Point position)
        {
            DrawCursorCoordinates(drawingContext, position, area, dpi);
        }
    }

    private void DrawAxes(DrawingContext dc, Rect area, double dpi)
    {
        int spacing = ActualWidth > 2 * Math.Min(area.Width, area.Height) ? 2 : MajorDivisionInterval;
        for (var index = 0; index <= DivisionCount; index++)
        {
            var fraction = index / (double)DivisionCount;
            var x = PixelAligned(fraction * ActualWidth, ActualWidth);
            var y = PixelAligned(fraction * ActualHeight, ActualHeight);
            var pen = index is 0 or DivisionCount ? BorderPen
                : index % spacing == 0 ? MajorGridPen : MinorGridPen;
            dc.DrawLine(pen, new Point(x, 0), new Point(x, ActualHeight));
            dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
            if (index % spacing != 0) continue;

            bool onBottom = index > 0 && x >= area.Left && x <= area.Right;
            bool onLeft = index < DivisionCount && y >= area.Top && y <= area.Bottom;
            if (!onLeft && !onBottom) continue;
            var label = new FormattedText(fraction.ToString("0.00", CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, CursorTypeface, 11, LabelBrush, dpi);
            if (onBottom)
            {
                var left = area.Left + ClampToSurface(x - area.Left - label.Width / 2, label.Width, area.Width, 4);
                DrawLabel(dc, label, new Point(left, area.Bottom - label.Height - 4), LabelBackground);
            }
            if (onLeft)
            {
                var top = area.Top + ClampToSurface(y - area.Top - label.Height / 2, label.Height, area.Height, 4);
                DrawLabel(dc, label, new Point(area.Left + 4, top), LabelBackground);
            }
        }
    }

    private void DrawCursorCoordinates(
        DrawingContext drawingContext,
        Point cursorPosition,
        Rect area,
        double pixelsPerDip)
    {
        var normalizedPosition = NormalizePosition(cursorPosition, new Size(ActualWidth, ActualHeight));
        var formatted = new FormattedText(
            FormatCoordinates(normalizedPosition),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            CursorTypeface,
            11,
            LabelBrush,
            pixelsPerDip);

        const double horizontalPadding = 6;
        const double verticalPadding = 3;
        const double cursorOffset = 14;
        const double edgePadding = 3;
        var width = formatted.Width + (horizontalPadding * 2);
        var height = formatted.Height + (verticalPadding * 2);

        var left = cursorPosition.X + cursorOffset;
        if (left + width > area.Right - edgePadding)
        {
            left = cursorPosition.X - cursorOffset - width;
        }

        var top = cursorPosition.Y + cursorOffset;
        if (top + height > area.Bottom - edgePadding)
        {
            top = cursorPosition.Y - cursorOffset - height;
        }

        left = area.Left + ClampToSurface(left - area.Left, width, area.Width, edgePadding);
        top = area.Top + ClampToSurface(top - area.Top, height, area.Height, edgePadding);

        var rect = new Rect(left, top, width, height);
        drawingContext.DrawRoundedRectangle(LabelBackground, CursorBorderPen, rect, 3, 3);
        drawingContext.DrawText(
            formatted,
            new Point(left + horizontalPadding, top + verticalPadding));
    }

    private static void DrawLabel(
        DrawingContext drawingContext,
        FormattedText text,
        Point origin,
        Brush background)
    {
        var rect = new Rect(origin.X - 2, origin.Y - 1, text.Width + 4, text.Height + 2);
        drawingContext.DrawRoundedRectangle(background, null, rect, 2, 2);
        drawingContext.DrawText(text, origin);
    }

    private static double PixelAligned(double value, double maximum)
        => Math.Clamp(Math.Round(value) + 0.5, 0.5, Math.Max(0.5, maximum - 0.5));

    private static double NormalizeAxis(double value, double length)
        => length > 0 && double.IsFinite(length) && double.IsFinite(value)
            ? Math.Clamp(value / length, 0, 1)
            : 0;

    private static double ClampToSurface(double value, double extent, double surfaceExtent, double padding)
    {
        var maximum = Math.Max(padding, surfaceExtent - extent - padding);
        return Math.Clamp(value, padding, maximum);
    }
}
