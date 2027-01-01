using System.Collections.ObjectModel;
using LE1GalaxyMapEditor.Infrastructure;

namespace LE1GalaxyMapEditor.Models;

public abstract class GalaxyMapRow : ObservableObject
{
    private int _rowId;
    private GalaxyMapRowOrigin? _origin;
    private CsvRowSnapshot? _csvSnapshot;
    private ExtraColumns? _extra;

    public virtual GalaxyMapTable Table
        => throw new InvalidOperationException($"{GetType().Name} is not a persisted galaxy-map table row.");

    public GalaxyMapRowKey Key => new(Table, RowId);

    public int RowId
    {
        get => _rowId;
        set
        {
            if (SetProperty(ref _rowId, value))
            {
                OnPropertyChanged(nameof(Key));
            }
        }
    }

    public GalaxyMapRowOrigin? Origin
    {
        get => _origin;
        internal set => SetProperty(ref _origin, value);
    }

    public CsvRowSnapshot? CsvSnapshot
    {
        get => _csvSnapshot;
        internal set => SetProperty(ref _csvSnapshot, value);
    }

    public IReadOnlyDictionary<string, string> ExtraFields =>
        _extra?.Values ?? ReadOnlyDictionary<string, string>.Empty;

    public IReadOnlyList<string> ExtraFieldOrder => _extra?.Order ?? [];

    public void AddExtraField(string name, string value)
    {
        if (_extra is null)
            _extra = new ExtraColumns();
        else if (_extra.IsShared)
            _extra = new ExtraColumns(_extra);

        _extra.Set(name, value);
    }

    public void SetExtraField(string name, string value)
    {
        if (ExtraFields.TryGetValue(name, out var current) && current == value)
        {
            return;
        }

        AddExtraField(name, value);
        OnPropertyChanged($"ExtraFields[{name}]");
    }

    // A Planet carries over a hundred additional columns. An edit to one marker
    // must not duplicate every other planet's fields in both history and the map.
    // Once shared, a block is immutable for all owners, including the source.
    internal void ShareExtraColumnsFrom(GalaxyMapRow source)
    {
        _extra = source._extra;
        if (_extra is not null)
            _extra.IsShared = true;
    }

    internal void InitialiseExtraColumns(int capacity)
    {
        if (capacity > 0)
            _extra ??= new ExtraColumns(capacity);
    }

    private sealed class ExtraColumns
    {
        private readonly Dictionary<string, string> _fields;
        private readonly List<string> _order;

        public ExtraColumns(int capacity = 0)
        {
            _fields = new(capacity, StringComparer.OrdinalIgnoreCase);
            _order = new(capacity);
            Values = new ReadOnlyDictionary<string, string>(_fields);
            Order = _order.AsReadOnly();
        }

        public ExtraColumns(ExtraColumns source) : this(source._fields.Count)
        {
            foreach (var name in source._order)
                Set(name, source._fields[name]);
        }

        public bool IsShared { get; set; }
        public IReadOnlyDictionary<string, string> Values { get; }
        public IReadOnlyList<string> Order { get; }

        public void Set(string name, string value)
        {
            if (_fields.TryAdd(name, value))
                _order.Add(name);
            else
                _fields[name] = value;
        }
    }
}

/// <summary>Fields shared by the three 2DA row types that can be placed on a map.</summary>
public abstract class GalaxyMapMarker : GalaxyMapRow
{
    private string _label = string.Empty;
    private string _nameText = string.Empty;
    private string? _tlkName;
    private int _name;
    private double _x;
    private double _y;

    public double X { get => _x; set => SetProperty(ref _x, value); }
    public double Y { get => _y; set => SetProperty(ref _y, value); }

    public string Label
    {
        get => _label;
        set { if (SetProperty(ref _label, value)) OnMarkerTextChanged(); }
    }

    public string NameText
    {
        get => _nameText;
        set { if (SetProperty(ref _nameText, value)) OnMarkerTextChanged(); }
    }

    public int Name
    {
        get => _name;
        set { if (SetProperty(ref _name, value)) OnPropertyChanged(nameof(DisplayName)); }
    }

    public string DisplayName => TlkName ?? InternalName;
    internal string InternalName => !string.IsNullOrWhiteSpace(NameText) ? NameText
        : !string.IsNullOrWhiteSpace(Label) ? Label : Name.ToString();

    // A TLK edit changes the caption, never the 2DA's NameText or the marker type.
    internal string? TlkName
    {
        get => _tlkName;
        set => SetProperty(ref _tlkName, value, nameof(DisplayName));
    }

    protected virtual void OnMarkerTextChanged() => OnPropertyChanged(nameof(DisplayName));
}
