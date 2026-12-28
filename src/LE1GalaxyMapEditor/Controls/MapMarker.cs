using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LE1GalaxyMapEditor.Converters;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.ViewModels;
using static LE1GalaxyMapEditor.Controls.MapDrawing;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>A real button with a single retained drawing for the symbol, leader and caption.</summary>
public sealed class MapMarker : Button
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(MapMarker), new FrameworkPropertyMetadata(
            string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(string), typeof(MapMarker), new FrameworkPropertyMetadata(
            string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SourceScaleProperty = DependencyProperty.Register(
        nameof(SourceScale), typeof(double), typeof(MapMarker), new FrameworkPropertyMetadata(
            1d, FrameworkPropertyMetadataOptions.AffectsParentArrange));
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(PlanetVisualKind), typeof(MapMarker), new FrameworkPropertyMetadata(
            PlanetVisualKind.Planet, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(MapMarker), new FrameworkPropertyMetadata(
            false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SourceColorProperty = DependencyProperty.Register(
        nameof(SourceColor), typeof(ModuleColor), typeof(MapMarker), new FrameworkPropertyMetadata(
            ModuleColor.BaseGameBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ThumbnailProperty = DependencyProperty.Register(
        nameof(Thumbnail), typeof(ImageSource), typeof(MapMarker), new FrameworkPropertyMetadata(
            null, FrameworkPropertyMetadataOptions.AffectsRender, ThumbnailChanged));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Detail { get => (string)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public double SourceScale { get => (double)GetValue(SourceScaleProperty); set => SetValue(SourceScaleProperty, value); }
    public PlanetVisualKind Kind { get => (PlanetVisualKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }
    public ModuleColor SourceColor { get => (ModuleColor)GetValue(SourceColorProperty); set => SetValue(SourceColorProperty, value); }
    public ImageSource? Thumbnail { get => (ImageSource?)GetValue(ThumbnailProperty); set => SetValue(ThumbnailProperty, value); }

    private static readonly Typeface CaptionFont = new(MapFonts.Body,
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Brush CaptionText = CreateBrush(Color.FromRgb(188, 232, 240));
    private static readonly Brush SelectedText = CreateBrush(Color.FromRgb(255, 175, 111));
    // LE1's blue caption hangs below its rule. The selected name sits above
    // the orange rule, with context on a second blue panel below it.
    private static readonly Brush DefaultLabel = CalloutBrush(Color.FromRgb(12, 37, 48), Color.FromRgb(49, 153, 198), 0.9);
    private static readonly Brush DetailLabel = CalloutBrush(Color.FromRgb(12, 37, 48), Color.FromRgb(49, 153, 198));
    private static readonly Brush ActiveLabel = CalloutBrush(Color.FromRgb(74, 31, 2), Color.FromRgb(220, 103, 27));
    private static readonly Pen LabelEdge = CreatePen(Color.FromArgb(160, 49, 153, 198), 0.8);
    private static readonly Pen LabelRule = CreatePen(Color.FromRgb(49, 153, 198), 2.5);
    private static readonly Pen ActiveEdge = CreatePen(Color.FromRgb(203, 104, 47), 0.8);
    private static readonly Pen ActiveRule = CreatePen(Color.FromRgb(255, 156, 91), 3);
    private static readonly Brush Black = CreateBrush(Color.FromRgb(7, 19, 31));
    private static readonly Pen Shadow = Frozen(new Pen(Black, 3.5));
    private static readonly Pen BlueOrbit = CreatePen(Color.FromRgb(5, 104, 201), 2.6);
    private static readonly Pen BlueShadow = CreatePen(Color.FromArgb(155, 3, 31, 72), 4);
    private static readonly Pen AmberOrbit = CreatePen(Color.FromRgb(255, 174, 56), 2.4);
    private static readonly Pen OrangeOrbit = CreatePen(Color.FromRgb(255, 91, 46), 2.5);
    private static readonly Pen SelectionGlow = CreatePen(Color.FromArgb(100, 250, 65, 20), 6);
    private static readonly Pen HotOrbit = Frozen(new Pen(CaptionText, 1));
    private static readonly Pen Ring = Frozen(new Pen(Brushes.White, 1));
    private static readonly IReadOnlyDictionary<ModuleColor, Ink> ModuleInks =
        Enum.GetValues<ModuleColor>().ToDictionary(key => key, key => new Ink(ModuleColorPalette.GetColor(key)));
    private static readonly Ink Selection = new(Color.FromRgb(255, 153, 0));

    private const double CaptionPadding = 15;
    private FormattedText? _caption;
    private FormattedText? _detail;
    private Size _detailSize;
    private ImageBrush? _planet;
    private Point _centre;
    private double _radius;
    private Rect _label;
    private Rect _detailPanel;

    private GalaxyMapRow? Row => (DataContext as HierarchyNodeViewModel)?.Model;
    private bool ShowCaption => IsSelected || IsMouseOver || IsKeyboardFocused ||
        (bool)GetValue(SquareViewport.ShowLabelsProperty);

    private static void ThumbnailChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var marker = (MapMarker)sender;
        marker._planet = e.NewValue is ImageSource source ? new ImageBrush(source) : null;
        if (marker._planet is { CanFreeze: true }) marker._planet.Freeze();
        RenderOptions.SetBitmapScalingMode(marker, BitmapScalingMode.HighQuality);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var compact = Row is Cluster;
        FormattedText Format(string? value, double size, Brush brush) =>
            new(value ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                CaptionFont, size, brush, dpi)
            {
                MaxTextWidth = 163,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };

        var fontSize = Row switch { Cluster => 12, GalaxySystem => 14, _ => 13 };
        _caption = Format(Title, fontSize, IsSelected ? SelectedText : CaptionText);
        _detail = !string.IsNullOrWhiteSpace(Detail) ? Format(Detail, compact ? 11 : 12.5, CaptionText) : null;
        _detailSize = _detail is null ? Size.Empty : new Size(Math.Ceiling(_detail.Width) + CaptionPadding, Math.Ceiling(_detail.Height) + 4);
        // Only the name contributes to layout. The extra row can extend to
        // either side without ever changing the name or its neighbours.
        return new Size(Math.Max(Math.Ceiling(_caption.Width) + CaptionPadding, Row is GalaxySystem ? 90 : 42),
            Math.Ceiling(_caption.Height) + 6);
    }

    internal double Radius(double extent) => Row switch
    {
        Cluster => Math.Clamp(extent / 65, 8, 12),
        GalaxySystem => Math.Max(8, 13 * ObjectScaleConverter.Calculate(SourceScale, extent)),
        _ => 7.5 * ObjectScaleConverter.Calculate(SourceScale, extent)
    };

    private bool IsRing => Row is Cluster or GalaxySystem;
    private double SelectionRadius => Math.Max(_radius + (IsRing ? 4 : 7), IsRing ? 16 : 19);

    internal void Place(MapLabelLayout.Anchor anchor, Rect label, Rect bounds)
    {
        var detail = MapLabelLayout.DetailPanel(label, anchor.Centre, _detailSize, bounds);
        // The button always has space for its selection ring and detail row.
        // Changing state therefore never moves its WPF origin or glyphs.
        var reach = Math.Max(23, anchor.Radius + 10);
        var box = new Rect(anchor.Centre.X - reach, anchor.Centre.Y - reach, 2 * reach, 2 * reach);
        box.Union(label);
        box.Union(detail);
        var centre = new Point(anchor.Centre.X - box.X, anchor.Centre.Y - box.Y);
        if (!label.IsEmpty) label.Offset(-box.X, -box.Y);
        if (!detail.IsEmpty) detail.Offset(-box.X, -box.Y);
        if (_centre != centre || _label != label || _radius != anchor.Radius || _detailPanel != detail)
        {
            _centre = centre;
            _label = label;
            _radius = anchor.Radius;
            _detailPanel = detail;
            InvalidateVisual();
        }
        Arrange(box);
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hit)
    {
        var p = hit.HitPoint;
        var reach = IsSelected ? SelectionRadius + 2 : Math.Max(12, _radius + 3);
        return (ShowCaption && _label.Contains(p)) || (IsSelected && _detailPanel.Contains(p)) ||
               (_centre - p).Length <= reach
            ? new PointHitTestResult(this, p)
            : null;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == IsSelectedProperty)
            _caption?.SetForegroundBrush(IsSelected ? SelectedText : CaptionText);
        if (e.Property == IsMouseOverProperty || e.Property == IsKeyboardFocusedProperty ||
            e.Property == SquareViewport.ShowLabelsProperty) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_caption is null || DataContext is not HierarchyNodeViewModel) return;
        var ink = IsSelected ? Selection : ModuleInks.GetValueOrDefault(SourceColor, ModuleInks[ModuleColor.BaseGameBlue]);
        bool hot = IsMouseOver || IsKeyboardFocused;
        var p = _centre;
        var r = _radius;
        if (ShowCaption && !_label.IsEmpty)
        {
            bool left = _label.Right <= p.X;
            var rule = IsSelected ? ActiveRule : LabelRule;
            var y = IsSelected ? _label.Bottom : _label.Top;
            var end = new Point(left ? _label.Right : _label.Left, y);
            var leader = Connector(p, end, IsSelected ? SelectionRadius : r, rule.Thickness);
            if (leader is not null) dc.DrawGeometry(rule.Brush, null, leader);
            dc.DrawGeometry(IsSelected ? ActiveLabel : DefaultLabel, IsSelected ? ActiveEdge : LabelEdge,
                Callout(_label, IsSelected, left));
            var indent = left ? 11 : 3;
            if (IsSelected && _detail is not null && !_detailPanel.IsEmpty)
            {
                dc.DrawGeometry(DetailLabel, LabelEdge, Callout(_detailPanel, false, left));
                _detail.MaxTextWidth = _detailPanel.Width - CaptionPadding;
                dc.DrawText(_detail, new Point(_detailPanel.Left + indent, _detailPanel.Top + 2));
            }
            dc.DrawLine(rule, new Point(_label.Left, y), new Point(_label.Right, y));
            _caption.MaxTextWidth = _label.Width - CaptionPadding;
            dc.DrawText(_caption, new Point(_label.Left + indent, _label.Top + 3));
        }

        if (IsRing)
        {
            if (!IsSelected)
            {
                dc.DrawEllipse(null, BlueShadow, p, r, r);
                dc.DrawEllipse(null, SourceColor == ModuleColor.BaseGameBlue ? BlueOrbit : ink.Edge, p, r, r);
            }
            // Keep the material visible inside every ring, with a tiny star exactly at the 2DA coordinate.
            dc.DrawEllipse(IsSelected ? SelectedText : CaptionText, null, p, 1.2, 1.2);
        }
        else
        {
            dc.DrawEllipse(ink.Halo, null, p, r + 9, r + 9);
            DrawObject(dc, p, r, ink);
        }

        if (IsSelected)
        {
            var outer = SelectionRadius;
            dc.DrawEllipse(null, SelectionGlow, p, outer, outer);
            dc.DrawEllipse(null, OrangeOrbit, p, outer, outer);
            dc.DrawEllipse(null, AmberOrbit, p, outer - 4, outer - 4);
        }
        else if (hot)
        {
            dc.DrawEllipse(null, HotOrbit, p, r + 5, r + 5);
        }
    }

    private static Geometry? Connector(Point centre, Point end, double radius, double thickness)
    {
        var delta = end - centre;
        var distance = delta.Length;
        if (distance < radius + 2) return null;
        var start = centre + delta * (radius / distance);
        var offset = Math.Abs(delta.X) > Math.Abs(delta.Y)
            ? new Vector(0, thickness / 2) : new Vector(thickness / 2, 0);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(start, true, true);
            path.LineTo(end - offset, true, false);
            path.LineTo(end + offset, true, false);
        }
        return Frozen(shape);
    }

    private static Brush CalloutBrush(Color centre, Color edge, double opacity = 1) => Frozen(new RadialGradientBrush
    {
        Center = new Point(0.23, 0.5),
        GradientOrigin = new Point(0.23, 0.5),
        RadiusX = 0.96,
        RadiusY = 2.7,
        Opacity = opacity,
        GradientStops = [new(centre, 0.5), new(edge, 1)]
    });

    private static Geometry Callout(Rect rect, bool selected, bool onLeft)
    {
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            var topCut = selected ? 9 : 0;
            var bottomCut = selected ? 0 : 9;
            path.BeginFigure(rect.BottomLeft + new Vector(onLeft ? bottomCut : 0, 0), true, true);
            path.LineTo(rect.TopLeft + new Vector(onLeft ? topCut : 0, 0), true, false);
            path.LineTo(rect.TopRight - new Vector(onLeft ? 0 : topCut, 0), true, false);
            path.LineTo(rect.BottomRight - new Vector(onLeft ? 0 : bottomCut, 0), true, false);
        }
        return Frozen(shape);
    }

    private void DrawObject(DrawingContext dc, Point p, double r, Ink ink)
    {
        switch (Kind)
        {
            case PlanetVisualKind.Planet:
            case PlanetVisualKind.RingedPlanet:
                if (Kind == PlanetVisualKind.RingedPlanet)
                {
                    dc.PushTransform(new RotateTransform(-24, p.X, p.Y));
                    dc.DrawEllipse(null, Shadow, p, r * 1.55, r * 0.4);
                    dc.DrawEllipse(null, ink.Edge, p, r * 1.55, r * 0.4);
                    dc.Pop();
                }
                dc.DrawEllipse(_planet ?? ink.Sphere, ink.Edge, p, r, r);
                break;
            case PlanetVisualKind.Sun:
                DrawStar(dc, p, r, ink);
                break;
            default:
                var shape = Kind switch
                {
                    PlanetVisualKind.AsteroidBelt => Triangle,
                    PlanetVisualKind.Anomaly => Diamond,
                    PlanetVisualKind.Relay => Arrows,
                    PlanetVisualKind.FuelDepot => Depot,
                    _ => Outline
                };
                dc.PushTransform(new TranslateTransform(p.X, p.Y));
                dc.PushTransform(new ScaleTransform(r / 8, r / 8));
                dc.DrawGeometry(ink.Fill, null, shape);
                dc.Pop();
                dc.Pop();
                break;
        }
    }

    private static void DrawStar(DrawingContext dc, Point p, double r, Ink ink)
    {
        dc.DrawEllipse(Black, Shadow, p, r, r);
        dc.DrawEllipse(ink.Halo, null, p, 2 * r, 2 * r);
        dc.DrawEllipse(null, ink.Edge, p, r, r);
        dc.DrawEllipse(ink.Fill, null, p, r * 0.55, r * 0.55);
        dc.DrawEllipse(Brushes.White, null, p, r * 0.35, r * 0.35);
        dc.DrawLine(Ring, new Point(p.X - r * 0.85, p.Y), new Point(p.X + r * 0.85, p.Y));
        dc.DrawLine(Ring, new Point(p.X, p.Y - r * 0.85), new Point(p.X, p.Y + r * 0.85));
    }

    private static readonly Geometry Triangle = Frozen(Geometry.Parse("M 0,-9 9,7 -9,7 Z"));
    private static readonly Geometry Diamond = Frozen(Geometry.Parse("M 0,-9 9,0 0,9 -9,0 Z"));
    private static readonly Geometry Outline = Frozen(Geometry.Parse("M 0,-9 9,0 0,9 -9,0 Z M 0,-6 6,0 0,6 -6,0 Z"));
    private static readonly Geometry Depot = Frozen(Geometry.Parse("M -8,-8 8,-8 8,8 -8,8 Z M -6,-6 6,-6 6,6 -6,6 Z M -3,-3 3,-3 3,3 -3,3 Z"));
    private static readonly Geometry Arrows = Frozen(Geometry.Parse("M -10,-4 4,-4 4,-8 10,-3 4,2 4,-1 -10,-1 Z M 10,4 -4,4 -4,8 -10,3 -4,-2 -4,1 10,1 Z"));

    private sealed class Ink(Color color)
    {
        public Brush Fill { get; } = CreateBrush(color);
        public Pen Edge { get; } = CreatePen(color, 1.4);
        public Brush Halo { get; } = Frozen(new RadialGradientBrush(
            Color.FromArgb(160, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B)));
        public Brush Sphere { get; } = Frozen(new RadialGradientBrush
        {
            GradientOrigin = new Point(0.24, 0.18),
            RadiusX = 0.72,
            RadiusY = 0.72,
            GradientStops = [new(Colors.White, 0), new(color, 0.35), new(Color.FromRgb(10, 22, 37), 1)]
        });
    }
}
