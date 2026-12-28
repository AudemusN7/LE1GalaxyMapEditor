using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Workflows.Queries;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class TableViewerViewModel
{
    private string _search = string.Empty;
    private bool _stagedOnly;
    private bool _overridesOnly;

    public BulkObservableCollection<TableRowViewModel> VisibleRows { get; } = [];
    public bool NoMatches => VisibleRows.Count == 0;
    public string ResultCount => $"{VisibleRows.Count:N0} of {Rows.Count:N0} rows";
    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value ?? string.Empty)) ApplyFilter(); }
    }
    public bool StagedOnly
    {
        get => _stagedOnly;
        set { if (SetProperty(ref _stagedOnly, value)) ApplyFilter(); }
    }
    public bool OverridesOnly
    {
        get => _overridesOnly;
        set { if (SetProperty(ref _overridesOnly, value)) ApplyFilter(); }
    }

    public void ResetFilter()
    {
        Search = string.Empty;
        StagedOnly = false;
        OverridesOnly = false;
    }

    private void ApplyFilter()
    {
        var terms = Search.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var filtered = Rows.Where(row =>
            (!StagedOnly || row.Cells.Any(cell => cell.IsStaged)) &&
            (!OverridesOnly || row.Cells.FirstOrDefault()?.OverrideCount > 1) &&
            (terms.Length == 0 || terms.All(term => Matches(row, term)))).ToArray();
        if (!VisibleRows.SequenceEqual(filtered)) VisibleRows.ReplaceAll(filtered);
        OnPropertyChanged(nameof(ResultCount));
        OnPropertyChanged(nameof(NoMatches));
    }

    private static bool Matches(TableRowViewModel row, string term)
    {
        if (term.StartsWith('#')) return int.TryParse(term.AsSpan(1), out var id) && row.Key.RowId == id;
        if (row.Cells.FirstOrDefault()?.EffectiveModuleTag.Contains(term, StringComparison.OrdinalIgnoreCase) == true)
            return true;
        foreach (var cell in row.Cells)
        {
            if (cell.DisplayValue.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                cell.TlkToolTipText?.Contains(term, StringComparison.OrdinalIgnoreCase) == true) return true;
        }
        return false;
    }

    // Keep the DataGrid's cell focus, Tab destination and scroll offset on
    // scalar edits. Only a new set of keys or a different schema needs a reset.
    private void PublishRows(TableProjectionService.TableSource source, bool schemaChanged)
    {
        if (schemaChanged || source.Rows.Count != Rows.Count ||
            source.Rows.Where((row, i) => row.Row.Key != Rows[i].Key).Any())
        {
            Rows.ReplaceAll(source.Rows.Select(row => ProjectRow(row, source.Columns)));
            return;
        }
        for (var i = 0; i < Rows.Count; i++)
        {
            var row = source.Rows[i];
            var existing = Rows[i];
            for (var index = 0; index < source.Columns.Count; index++)
            {
                var column = source.Columns[index];
                var cell = existing.Cells[index];
                var value = row.Read(column.Name);
                if (cell.DisplayValue == value.Text && cell.EditValue == value.Text &&
                    cell.IsStaged == value.Staged && !cell.HasError &&
                    ReferenceEquals(cell.EffectiveModule, row.Winner) && cell.OverrideCount == row.Chain.Count &&
                    cell.DiffersFromLowerInstance == value.Differs && cell.LowerValue == value.Lower &&
                    cell.LowerModuleTag == (row.Chain.Count > 1 ? row.Chain[^2].Origin?.ModuleTag ?? GalaxyMapModule.BaseGameTag : null) &&
                    cell.TlkToolTipText == ResolveTlkToolTip(column, value.Text, row.Winner)) continue;
                existing.ReplaceCells(ProjectRow(row, source.Columns).Cells);
                break;
            }
        }
        RefreshIdentityEditability();
    }
}
