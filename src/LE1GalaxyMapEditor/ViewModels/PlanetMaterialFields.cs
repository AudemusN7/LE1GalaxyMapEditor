using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed class PlanetAppearanceComponentViewModel : ObservableObject
{
    private readonly PlanetAppearance _appearance;
    private readonly bool _numeric;
    private readonly bool _packedColor;
    private readonly bool _textureReference;
    private readonly Action _changed;
    private readonly Dictionary<string, string> _textureReferencesByDisplayName =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _textureDisplayNames =
        new(StringComparer.OrdinalIgnoreCase);
    private string _validationError = string.Empty;

    public PlanetAppearanceComponentViewModel(
        PlanetAppearance appearance,
        string column,
        string label,
        bool numeric,
        bool textureReference,
        Action changed,
        bool packedColor = false)
    {
        _appearance = appearance;
        Column = column;
        Label = label;
        _numeric = numeric;
        _packedColor = packedColor;
        _textureReference = textureReference;
        _changed = changed;
    }

    public string Column { get; }
    public string Label { get; }
    public string RawValue => _appearance[Column];
    public string Value
    {
        get => _textureReference
            ? _textureDisplayNames.GetValueOrDefault(RawValue) ?? PlanetAppearanceCodec.TextureDisplayName(RawValue)
            : _appearance[Column];
        set
        {
            // A ComboBox can clear its selection while its source is being replaced.
            if (_textureReference && value is null) return;
            value ??= string.Empty;
            var storedValue = _textureReference &&
                              _textureReferencesByDisplayName.TryGetValue(value.Trim(), out var textureReference)
                ? textureReference
                : value;
            if (string.Equals(RawValue, storedValue, StringComparison.Ordinal))
            {
                return;
            }

            _appearance[Column] = storedValue;
            Validate();
            OnPropertyChanged();
            OnPropertyChanged(nameof(RawValue));
            OnPropertyChanged(nameof(NumericValue));
            _changed();
        }
    }

    public double NumericValue
    {
        get => PlanetAppearanceCodec.TryParseFloat(Value, out var value) ? value : 0;
        set => Value = PlanetAppearanceCodec.Format((float)value);
    }

    public string ValidationError
    {
        get => _validationError;
        private set
        {
            if (SetProperty(ref _validationError, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => ValidationError.Length > 0;

    public void Refresh()
    {
        Validate();
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(RawValue));
        OnPropertyChanged(nameof(NumericValue));
    }

    public void SetTextureReferences(IEnumerable<string> references)
    {
        if (!_textureReference)
        {
            return;
        }

        _textureReferencesByDisplayName.Clear();
        _textureDisplayNames.Clear();
        foreach (var reference in references.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            EnsureTextureReference(reference);
        }
    }

    public void EnsureTextureReference(string reference)
    {
        if (!_textureReference || string.IsNullOrWhiteSpace(reference))
        {
            return;
        }

        if (_textureDisplayNames.ContainsKey(reference)) return;
        var label = PlanetAppearanceCodec.TextureDisplayName(reference);
        if (_textureReferencesByDisplayName.TryGetValue(label, out var other) &&
            !string.Equals(reference, other, StringComparison.OrdinalIgnoreCase))
        {
            // Two resource packages may export the same leaf. Keep the first short
            // label and qualify subsequent entries so either identity can be selected.
            if (IsVanillaAlias(reference, label) && IsVanillaAlias(other, label))
            {
                _textureDisplayNames[reference] = label;
                return;
            }
            label = reference;
            if (_textureReferencesByDisplayName.ContainsKey(label))
            {
                label = $"{reference} (unqualified)";
            }
        }
        _textureReferencesByDisplayName[label] = reference;
        _textureDisplayNames[reference] = label;
    }

    public IEnumerable<string> TextureLabels => _textureReferencesByDisplayName.Keys;

    private static bool IsVanillaAlias(string reference, string name)
    {
        const string prefix = "BIOA_GXM10_T.";
        while (reference.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            reference = reference[prefix.Length..];
        return string.Equals(reference, name, StringComparison.OrdinalIgnoreCase);
    }

    private void Validate()
    {
        if (_numeric && !PlanetAppearanceCodec.TryParseFloat(Value, out _))
            ValidationError = "Enter a finite number using a dot as the decimal separator.";
        else if (_packedColor && (!long.TryParse(Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var color)
                || color < int.MinValue || color > uint.MaxValue))
            ValidationError = "Enter a signed or unsigned 32-bit packed colour, or use the colour picker.";
        else
            ValidationError = string.Empty;
    }
}

public sealed class PlanetAppearanceFieldViewModel : ObservableObject
{
    private bool _isChanged;
    public PlanetAppearanceFieldViewModel(
        PlanetAppearance appearance,
        PlanetAppearancePropertyDefinition definition,
        Action changed)
        : this(appearance, definition, [], changed)
    {
    }

    public PlanetAppearanceFieldViewModel(
        PlanetAppearance appearance,
        PlanetAppearancePropertyDefinition definition,
        IEnumerable<string> additionalTextureOptions,
        Action changed)
    {
        Definition = definition;
        var numeric = definition.Editor is PlanetAppearanceEditorKind.Scalar or
            PlanetAppearanceEditorKind.ColorVector or PlanetAppearanceEditorKind.MixerVector;
        void FieldChanged()
        {
            NotifyValuesChanged();
            changed();
        }

        Components = definition.Columns.Select((column, index) => new PlanetAppearanceComponentViewModel(
            appearance,
            column,
            definition.Columns.Count == 1
                ? definition.DisplayName
                : definition.ComponentLabels?.ElementAtOrDefault(index) ?? "RGBA"[index].ToString(),
            numeric,
            definition.Editor == PlanetAppearanceEditorKind.Texture,
            FieldChanged,
            definition.Editor == PlanetAppearanceEditorKind.PackedColor)).ToArray();
        VisibleComponents = Editor == PlanetAppearanceEditorKind.MixerVector
            ? Components.Take(definition.ComponentLabels?.Count ?? 3).ToArray()
            : Components;
        TextureOptions = [];
        RefreshTextureOptions(additionalTextureOptions);
    }

    public PlanetAppearancePropertyDefinition Definition { get; }
    public string DisplayName => Definition.DisplayName;
    public string Description => Definition.Description;
    public PlanetAppearanceEditorKind Editor => Definition.Editor;
    public IReadOnlyList<PlanetAppearanceComponentViewModel> Components { get; }
    public IReadOnlyList<PlanetAppearanceComponentViewModel> VisibleComponents { get; }
    public ObservableCollection<string> TextureOptions { get; }
    public PlanetAppearanceComponentViewModel Primary => Components[0];
    public double Minimum => Definition.Minimum ?? 0;
    public double Maximum => Definition.Maximum ?? 1;
    public double Step => Definition.Step ?? 0.01;
    public bool IsScalar => Editor == PlanetAppearanceEditorKind.Scalar;
    public bool IsShader => Editor == PlanetAppearanceEditorKind.Shader;
    public bool IsTexture => Editor == PlanetAppearanceEditorKind.Texture;
    public bool IsPackedColor => Editor == PlanetAppearanceEditorKind.PackedColor;
    public bool IsColorVector => Editor == PlanetAppearanceEditorKind.ColorVector;
    public bool IsMixer => Editor == PlanetAppearanceEditorKind.MixerVector;
    public bool HasError => Components.Any(component => component.HasError);
    public bool IsChanged
    {
        get => _isChanged;
        internal set => SetProperty(ref _isChanged, value);
    }
    public string Help => $"{Description}\n{string.Join(", ", Definition.Columns)}";
    public Brush ColorBrush => new SolidColorBrush(GetDisplayColor());
    public string ColorSummary
    {
        get
        {
            var color = GetColorValues();
            var display = GetDisplayColor();
            var intensity = Math.Max(color[0], Math.Max(color[1], color[2]));
            return IsPackedColor
                ? $"#{display.A:X2}{display.R:X2}{display.G:X2}{display.B:X2}"
                : $"#{display.R:X2}{display.G:X2}{display.B:X2}  x{intensity:0.###}";
        }
    }

    public void Refresh()
    {
        if (IsTexture && !string.IsNullOrWhiteSpace(Primary.RawValue))
        {
            Primary.EnsureTextureReference(Primary.RawValue);
            if (!TextureOptions.Contains(Primary.Value, StringComparer.OrdinalIgnoreCase))
                TextureOptions.Add(Primary.Value);
        }

        foreach (var component in Components)
        {
            component.Refresh();
        }
        NotifyValuesChanged();
    }

    private void NotifyValuesChanged()
    {
        OnPropertyChanged(nameof(HasError));
        if (IsColorVector || IsPackedColor)
        {
            OnPropertyChanged(nameof(ColorBrush));
            OnPropertyChanged(nameof(ColorSummary));
        }
    }

    public void RefreshTextureOptions(IEnumerable<string> additionalTextureOptions)
    {
        if (!IsTexture)
        {
            return;
        }

        var references = (Definition.TextureOptions ?? [])
            .Concat(additionalTextureOptions)
            .Append(Primary.RawValue)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Primary.SetTextureReferences(references);
        var options = Primary.TextureLabels.ToArray();

        if (TextureOptions.SequenceEqual(options, StringComparer.Ordinal))
        {
            Primary.Refresh();
            return;
        }

        // Keep the current selection present while synchronizing the bound list.
        if (TextureOptions.Count == 0)
        {
            foreach (var option in options) TextureOptions.Add(option);
            return;
        }
        foreach (var option in options)
        {
            if (!TextureOptions.Contains(option, StringComparer.OrdinalIgnoreCase))
            {
                TextureOptions.Add(option);
            }
        }
        Primary.Refresh();

        for (var index = TextureOptions.Count - 1; index >= 0; index--)
        {
            if (!options.Contains(TextureOptions[index], StringComparer.OrdinalIgnoreCase))
            {
                TextureOptions.RemoveAt(index);
            }
        }

        for (var targetIndex = 0; targetIndex < options.Length; targetIndex++)
        {
            var currentIndex = IndexOf(TextureOptions, options[targetIndex]);
            if (currentIndex != targetIndex)
            {
                TextureOptions.Move(currentIndex, targetIndex);
            }
        }
    }

    private static int IndexOf(IReadOnlyList<string> values, string target)
    {
        for (var index = 0; index < values.Count; index++)
        {
            if (string.Equals(values[index], target, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    private double[] GetColorValues()
    {
        if (IsPackedColor)
        {
            var packed = long.TryParse(Primary.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var signed)
                ? unchecked((uint)signed)
                : uint.MaxValue;
            return
            [
                ((packed >> 16) & 0xff) / 255d,
                ((packed >> 8) & 0xff) / 255d,
                (packed & 0xff) / 255d,
                ((packed >> 24) & 0xff) / 255d
            ];
        }

        return Components.Select(component =>
                PlanetAppearanceCodec.TryParseFloat(component.Value, out var value) ? (double)value : 0)
            .ToArray();
    }

    private Color GetDisplayColor()
    {
        var values = GetColorValues();
        var maximum = Math.Max(values[0], Math.Max(values[1], values[2]));
        var divisor = IsPackedColor || maximum <= 1 ? 1 : maximum;
        return Color.FromArgb(
            255,
            (byte)Math.Round(Math.Clamp(values[0] / divisor, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(values[1] / divisor, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(values[2] / divisor, 0, 1) * 255));
    }
}

public sealed record PlanetAppearanceGroupViewModel(
    string Name,
    string Description,
    bool ExpandedByDefault,
    bool ShowLinkTextureButton,
    IReadOnlyList<PlanetAppearanceFieldViewModel> Fields)
{
    public bool IsExpanded { get; set; } = ExpandedByDefault;
    public MaterialRandomisationGroup? Randomisation { get; init; }
}

// A filtered projection can be recreated while a padlock is active. Its lock and
// command belong to the complete schema group, not to the visible subset of rows.
public sealed class MaterialRandomisationGroup : ObservableObject
{
    private bool _isLocked;
    private readonly Action _changed;

    internal MaterialRandomisationGroup(string name, Action<string> randomise, Func<bool> available, Action changed)
    {
        Name = name;
        _changed = changed;
        RandomiseCommand = new RelayCommand(() => randomise(Name), () => !IsLocked && available());
    }

    public string Name { get; }
    public RelayCommand RandomiseCommand { get; }
    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (SetProperty(ref _isLocked, value)) _changed();
        }
    }
}
