using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>
/// Slightly open up small Domyouji captions. Change glyph advances only, so tags,
/// StrRefs, search terms and accessibility names retain their actual characters.
/// </summary>
public sealed class SmallCaption : Control
{
    private static readonly Typeface Face = new(MapFonts.Body, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SmallCaption),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty WrapProperty = DependencyProperty.Register(
        nameof(Wrap), typeof(bool), typeof(SmallCaption),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public bool Wrap { get => (bool)GetValue(WrapProperty); set => SetValue(WrapProperty, value); }

    private GlyphRun? _line;
    private FormattedText? _formatted;

    protected override Size MeasureOverride(Size available)
    {
        _line = null;
        _formatted = null;
        if (Text is not { Length: > 0 } text || available.Width <= 0) return default;

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        // Leave shaping, mixed scripts, fallback fonts, wrapping and ellipses
        // to the native WPF formatter. Only short Latin labels use simple runs.
        if (FlowDirection == FlowDirection.LeftToRight && text.Length <= 96 &&
            Face.TryGetGlyphTypeface(out var face) && TryTrack(text, face, dpi, available.Width, out var size))
            return size;

        _formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection, Face, FontSize, Foreground, dpi)
        {
            MaxLineCount = Wrap ? int.MaxValue : 1,
            Trimming = Wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis
        };
        if (double.IsFinite(available.Width)) _formatted.MaxTextWidth = available.Width;
        return new Size(_formatted.WidthIncludingTrailingWhitespace, _formatted.Height);
    }

    private bool TryTrack(string text, GlyphTypeface face, double dpi, double limit, out Size size)
    {
        size = default;
        var glyphs = new ushort[text.Length];
        var advances = new double[text.Length];
        double width = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is < ' ' or > '\u00ff' || !face.CharacterToGlyphMap.TryGetValue(c, out glyphs[i])) return false;
            double tracking = i + 1 == text.Length || c == ' ' ? 0 : 0.05;
            advances[i] = FontSize * (face.AdvanceWidths[glyphs[i]] + tracking);
            width += advances[i];
            if (width > limit) return false;
        }
        size = new Size(width, face.Height * FontSize);
        _line = new GlyphRun(face, 0, false, FontSize, (float)dpi, glyphs, new Point(0, face.Baseline * FontSize),
            advances, null, text.ToCharArray(), null, null, null, Language);
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_line is not null) dc.DrawGlyphRun(Foreground, _line);
        else if (_formatted is not null)
        {
            _formatted.SetForegroundBrush(Foreground);
            dc.DrawText(_formatted, default);
        }
    }
}
