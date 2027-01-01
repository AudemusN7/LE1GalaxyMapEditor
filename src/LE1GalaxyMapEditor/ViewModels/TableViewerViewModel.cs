using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Queries;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class TableViewerViewModel : ObservableObject
{
    private static readonly GalaxyMapTable[] TabOrder =
    [
        GalaxyMapTable.Cluster,
        GalaxyMapTable.Relay,
        GalaxyMapTable.System,
        GalaxyMapTable.Planet,
        GalaxyMapTable.PlotPlanet,
        GalaxyMapTable.Map
    ];

    private readonly TableProjectionService _projection;
    private readonly Func<GalaxyMapRowKey, string, string, WorkflowResult> _applyEdit;
    private readonly Func<bool> _canEdit;
    private readonly ValidationRepairPolicy _repairs;
    private readonly GalaxyMapTlkService? _tlk;
    private readonly Func<GalaxyMapModule, MELocalization> _localeForModule;
    private IReadOnlyList<TableColumn> _columns = [];
    private GalaxyMapTable _selectedTable = GalaxyMapTable.Cluster;
    private bool _needsRefresh = true;
    private bool _isEditingAvailable;
    private long _sessionRevision;

    public TableViewerViewModel(
        TableProjectionService projection,
        Func<GalaxyMapRowKey, string, string, WorkflowResult> applyEdit,
        Func<bool> canEdit,
        ValidationRepairPolicy? repairs = null,
        GalaxyMapTlkService? tlk = null,
        Func<GalaxyMapModule, MELocalization>? localeForModule = null)
    {
        _projection = projection ?? throw new ArgumentNullException(nameof(projection));
        _applyEdit = applyEdit ?? throw new ArgumentNullException(nameof(applyEdit));
        _canEdit = canEdit ?? throw new ArgumentNullException(nameof(canEdit));
        _repairs = repairs ?? new ValidationRepairPolicy(() => []);
        _tlk = tlk;
        _localeForModule = localeForModule ?? (module => module.TlkLocale);
        Tabs = new ObservableCollection<TableTabViewModel>(TabOrder.Select(table =>
            new TableTabViewModel(table, () => SelectedTable = table)));
        UpdateTabSelection();
    }

    public ObservableCollection<TableTabViewModel> Tabs { get; }
    public BulkObservableCollection<TableRowViewModel> Rows { get; } = [];
    public IReadOnlyList<TableColumn> Columns
    {
        get => _columns;
        private set
        {
            _columns = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ColumnCount));
        }
    }

    public GalaxyMapTable SelectedTable
    {
        get => _selectedTable;
        set
        {
            if (!SetProperty(ref _selectedTable, value))
            {
                return;
            }

            ResetFilter();
            UpdateTabSelection();
            Invalidate();
            RefreshIfNeeded();
            OnPropertyChanged(nameof(Title));
        }
    }

    public int RowCount => Rows.Count;
    public int ColumnCount => Columns.Count;
    public string Title => $"GalaxyMap_{SelectedTable}";
    public long SessionRevision => _sessionRevision;
    public bool IsEditingAvailable
    {
        get => _isEditingAvailable;
        private set
        {
            if (SetProperty(ref _isEditingAvailable, value))
            {
                OnPropertyChanged(nameof(EditingHint));
            }
        }
    }

    public string EditingHint => IsEditingAvailable
        ? "Double-click or press F2 to edit • Enter/Tab applies • Esc cancels • Shift + wheel scrolls horizontally"
        : "Read-only preview • Create or open a writable module to edit • Shift + wheel scrolls horizontally";

    public void Invalidate(ChangeImpact? impact = null)
    {
        if (impact is null || impact.IsStructural || impact.Tables.Contains(SelectedTable))
        {
            _needsRefresh = true;
        }
    }

    public void RefreshIfNeeded(bool force = false)
    {
        if (!force && !_needsRefresh)
        {
            return;
        }

        var snapshot = _projection.Read(SelectedTable);
        // Column generation queries this value synchronously when Columns changes.
        // Publish edit availability first so writable columns are not created read-only.
        var canEdit = _canEdit();
        var editingAvailabilityChanged = IsEditingAvailable != canEdit;
        IsEditingAvailable = canEdit;
        var schemaChanged = !Columns.SequenceEqual(snapshot.Columns);
        if (editingAvailabilityChanged || schemaChanged)
        {
            Columns = snapshot.Columns;
        }
        PublishRows(snapshot, schemaChanged);
        _sessionRevision = snapshot.Revision;
        ApplyFilter();
        _needsRefresh = false;
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(SessionRevision));
        OnPropertyChanged(nameof(EditingHint));
    }

    public bool IsCellReadOnly(TableRowViewModel row, int columnIndex)
        => !IsEditingAvailable || columnIndex < 0 || columnIndex >= row.Cells.Count ||
           row.Cells[columnIndex].IsReadOnly;

    public void RefreshIdentityEditability()
    {
        for (var index = 0; index < Columns.Count; index++)
        {
            var column = Columns[index];
            if (!ValidationRepairPolicy.IsManagedIdentity(SelectedTable, column.Name)) continue;
            foreach (var row in Rows)
            {
                var cell = row.Cells[index];
                var repair = _repairs.CanRepair(row.Key, cell.EffectiveModule, column.Name);
                cell.SetIdentityState(isReadOnly: !repair, isIdentityRepair: repair);
            }
        }
    }

    public WorkflowResult CommitCellEdit(TableRowViewModel row, int columnIndex, string token)
    {
        if (columnIndex < 0 || columnIndex >= Columns.Count || columnIndex >= row.Cells.Count)
        {
            return WorkflowResult.Failure("The selected table cell is no longer available.", row.Key);
        }

        var column = Columns[columnIndex];
        var cell = row.Cells[columnIndex];
        if (IsCellReadOnly(row, columnIndex))
        {
            var message = !IsEditingAvailable
                ? "Create or open a writable module before editing table cells."
                : $"{column.Name} is managed by the editor and only unlocks when validation offers it as a manual repair.";
            cell.SetValidationError(message);
            return WorkflowResult.Failure(message, row.Key);
        }

        var result = _applyEdit(row.Key, column.Name, token);
        cell.SetValidationError(result.Succeeded ? null : result.Error ?? result.Message);
        if (result.Succeeded)
        {
            Invalidate(result.Impact);
        }
        return result;
    }

    public void CancelCellEdit(TableRowViewModel row, int columnIndex)
    {
        if (columnIndex < 0 || columnIndex >= row.Cells.Count)
        {
            return;
        }

        var cell = row.Cells[columnIndex];
        cell.EditValue = cell.DisplayValue;
        cell.SetValidationError(null);
    }

    private TableRowViewModel ProjectRow(TableProjectionService.RowSource source, IReadOnlyList<TableColumn> columns)
    {
        var key = source.Row.Key;
        var module = source.Winner;
        var lower = source.Chain.Count > 1 ? source.Chain[^2].Origin?.ModuleTag ?? GalaxyMapModule.BaseGameTag : null;
        var cells = new TableCellViewModel[columns.Count];
        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            var cell = source.Read(column.Name);
            var managed = ValidationRepairPolicy.IsManagedIdentity(key.Table, column.Name);
            var repair = managed && _repairs.CanRepair(key, module, column.Name);
            cells[i] = new(cell.Text, module.Tag, module.Color, cell.Staged, cell.Differs,
                source.Chain.Count, ResolveTlkToolTip(column, cell.Text, module), module, managed && !repair, repair,
                lower, cell.Lower);
        }
        return new(key, cells);
    }

    private string? ResolveTlkToolTip(TableColumn column, string value, GalaxyMapModule module)
    {
        if (_tlk is null || !GalaxyMapStrRefSchema.IsStrRef(SelectedTable, column.Name) ||
            !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stringRef) ||
            stringRef < 0)
        {
            return null;
        }

        var locale = _localeForModule(module);
        var lookup = _tlk.Find(locale, stringRef);
        return lookup is null
            ? $"No {locale} TLK string was found for StrRef {stringRef}."
            : $"Current string from {Path.GetFileName(lookup.SourcePackage)}{(lookup.IsStaged ? " (staged)" : "")}.\n\n{lookup.Text}";
    }

    private void UpdateTabSelection()
    {
        foreach (var tab in Tabs)
        {
            tab.IsSelected = tab.Table == SelectedTable;
        }
    }
}

public sealed class TableTabViewModel : ObservableObject
{
    private bool _isSelected;

    public TableTabViewModel(GalaxyMapTable table, Action select)
    {
        Table = table;
        Label = table.ToString();
        SelectCommand = new RelayCommand(select);
    }

    public GalaxyMapTable Table { get; }
    public string Label { get; }
    public RelayCommand SelectCommand { get; }
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }
}

public sealed class TableRowViewModel : ObservableObject
{
    public TableRowViewModel(GalaxyMapRowKey key, IReadOnlyList<TableCellViewModel> cells)
    {
        Key = key;
        Cells = cells;
    }

    public GalaxyMapRowKey Key { get; }
    public IReadOnlyList<TableCellViewModel> Cells { get; private set; }

    internal void ReplaceCells(IReadOnlyList<TableCellViewModel> cells)
    {
        Cells = cells;
        OnPropertyChanged(nameof(Cells));
    }
}

public sealed class TableCellViewModel : ObservableObject
{
    private string _editValue;
    private string? _validationError;
    private bool _isReadOnly;
    private bool _isIdentityRepair;

    public TableCellViewModel(
        string displayValue,
        string effectiveModuleTag,
        ModuleColor effectiveModuleColor,
        bool isStaged,
        bool differsFromLowerInstance,
        int overrideCount,
        string? tlkToolTipText = null,
        GalaxyMapModule? effectiveModule = null,
        bool isReadOnly = false,
        bool isIdentityRepair = false,
        string? lowerModuleTag = null,
        string? lowerValue = null)
    {
        DisplayValue = displayValue;
        _editValue = displayValue;
        EffectiveModuleTag = effectiveModuleTag;
        EffectiveModuleColor = effectiveModuleColor;
        IsStaged = isStaged;
        DiffersFromLowerInstance = differsFromLowerInstance;
        OverrideCount = overrideCount;
        TlkToolTipText = tlkToolTipText;
        EffectiveModule = effectiveModule ?? GalaxyMapModule.BaseGame;
        _isReadOnly = isReadOnly;
        _isIdentityRepair = isIdentityRepair;
        LowerModuleTag = lowerModuleTag;
        LowerValue = lowerValue;
    }

    public string? LowerModuleTag { get; }
    public string? LowerValue { get; }
    public string DisplayValue { get; }
    public string EditValue
    {
        get => _editValue;
        set => SetProperty(ref _editValue, value);
    }

    public string EffectiveModuleTag { get; }
    public GalaxyMapModule EffectiveModule { get; }
    public ModuleColor EffectiveModuleColor { get; }
    public bool IsStaged { get; }
    public bool DiffersFromLowerInstance { get; }
    public int OverrideCount { get; }
    public string? TlkToolTipText { get; }
    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set => SetProperty(ref _isReadOnly, value);
    }
    public bool IsIdentityRepair
    {
        get => _isIdentityRepair;
        private set
        {
            if (SetProperty(ref _isIdentityRepair, value))
            {
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ValidationError);
    public string? ValidationError
    {
        get => _validationError;
        private set
        {
            if (SetProperty(ref _validationError, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public string ToolTipText
    {
        get
        {
            if (ValidationError is { Length: > 0 })
            {
                return WrapToolTip(ValidationError);
            }

            var provenance = $"2DA value from {EffectiveModuleTag}.";
            var overrides = OverrideCount > 1
                ? $" {OverrideCount} mounted instances exist for this row."
                : string.Empty;
            var comparison = LowerModuleTag is not null
                ? $" {LowerModuleTag} below supplies “{LowerValue}”."
                : string.Empty;
            var staged = IsStaged ? " This cell has an uncommitted change." : string.Empty;
            var repair = IsIdentityRepair
                ? " Validation has temporarily unlocked this managed identity for manual repair."
                : string.Empty;
            var cellContext = provenance + overrides + comparison + staged + repair;
            var toolTip = string.IsNullOrWhiteSpace(TlkToolTipText)
                ? cellContext
                : $"{cellContext}\n\n{TlkToolTipText}";
            return WrapToolTip(toolTip);
        }
    }

    private static string WrapToolTip(string text, int maximumLineLength = 60)
    {
        var result = new StringBuilder(text.Length + 16);
        var logicalLines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var lineIndex = 0; lineIndex < logicalLines.Length; lineIndex++)
        {
            var remaining = logicalLines[lineIndex].TrimEnd();
            while (remaining.Length > maximumLineLength)
            {
                var breakAt = remaining.LastIndexOf(' ', maximumLineLength);
                if (breakAt <= 0)
                {
                    breakAt = maximumLineLength;
                }

                result.Append(remaining[..breakAt].TrimEnd()).Append('\n');
                remaining = remaining[breakAt..].TrimStart();
            }

            result.Append(remaining);
            if (lineIndex < logicalLines.Length - 1)
            {
                result.Append('\n');
            }
        }

        return result.ToString();
    }

    internal void SetValidationError(string? error) => ValidationError = error;

    internal void SetIdentityState(bool isReadOnly, bool isIdentityRepair)
    {
        IsReadOnly = isReadOnly;
        IsIdentityRepair = isIdentityRepair;
    }
}
