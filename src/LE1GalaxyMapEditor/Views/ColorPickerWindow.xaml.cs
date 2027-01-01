using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LE1GalaxyMapEditor.Infrastructure;

namespace LE1GalaxyMapEditor.Views;

public partial class ColorPickerWindow : Window
{
    private bool _editingHex;

    public ColorPickerWindow(string initialValue)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        var packed = long.TryParse(initialValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? unchecked((uint)value) : uint.MaxValue;
        SetColor(UnpackArgb(packed));
        HexBox.TextChanged += (_, _) => _editingHex = true;
        foreach (var component in new[] { ABox, RBox, GBox, BBox })
            component.TextChanged += (_, _) => _editingHex = false;
    }
    public string? Result { get; private set; }
    public event Action<string>? PreviewColorChanged;
    public static uint PackArgb(byte a, byte r, byte g, byte b) => ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
    public static Color UnpackArgb(uint value) => Color.FromArgb((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    public static string SignedDecimal(uint value) => unchecked((int)value).ToString(CultureInfo.InvariantCulture);
    private void Wheel_OnColorChanged(object? sender, EventArgs e) => SetColor(Wheel.SelectedColor);
    private void SetColor(Color color)
    {
        Wheel.SelectedColor = color;
        Preview.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        HexBox.Text = $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        ABox.Text = color.A.ToString(); RBox.Text = color.R.ToString(); GBox.Text = color.G.ToString(); BBox.Text = color.B.ToString();
        var packed = PackArgb(color.A, color.R, color.G, color.B); PackedText.Text = $"Packed value: {SignedDecimal(packed)}  (unsigned {packed})"; ErrorText.Text = "";
        PreviewColorChanged?.Invoke(SignedDecimal(packed));
    }
    private void ApplyFields_OnClick(object sender, RoutedEventArgs e) => ApplyFields();

    private bool ApplyFields()
    {
        // Both representations are prefilled. Only the one edited last is authoritative.
        if (_editingHex)
        {
            var hex = HexBox.Text.Trim();
            if (hex.StartsWith('#')) hex = hex[1..];
            if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var packed))
            {
                ErrorText.Text = "Enter eight hex digits (#AARRGGBB).";
                return false;
            }
            SetColor(UnpackArgb(packed));
        }
        else if (byte.TryParse(ABox.Text, out var a) && byte.TryParse(RBox.Text, out var r) &&
                 byte.TryParse(GBox.Text, out var g) && byte.TryParse(BBox.Text, out var b))
        {
            SetColor(Color.FromArgb(a, r, g, b));
        }
        else
        {
            ErrorText.Text = "Enter four values from 0 to 255.";
            return false;
        }
        return true;
    }

    private void Use_OnClick(object sender, RoutedEventArgs e)
    {
        if (!ApplyFields()) return;
        var c = Wheel.SelectedColor;
        Result = SignedDecimal(PackArgb(c.A, c.R, c.G, c.B));
        DialogResult = true;
    }
}
