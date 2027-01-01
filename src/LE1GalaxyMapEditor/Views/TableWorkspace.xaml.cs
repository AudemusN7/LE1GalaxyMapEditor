using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Views;

public partial class TableWorkspace : UserControl
{
    public TableWorkspace()
    {
        InitializeComponent();
        DataContextChanged += Context_Changed;
    }

    private MainViewModel? Editor => DataContext as MainViewModel;

    public bool FinishEdit() =>
        TableGrid.CommitEdit(DataGridEditingUnit.Cell, true) && TableGrid.CommitEdit(DataGridEditingUnit.Row, true);

    public void FocusSearch()
    {
        RowSearch.Focus();
        RowSearch.SelectAll();
    }

    public void Reveal(TableRowViewModel row)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && TableGrid.Items.Contains(row) && TableGrid.Columns.Count > 0)
                SelectCell(row, TableGrid.Columns[0]);
        }, DispatcherPriority.Loaded);
    }

    // WPF clears CurrentCell when focus moves to the toolbar, even when the
    // selection is still painted. Preserve the actual cell for mouse and Tab.
    private DataGridCellInfo _lastCell;
    private DataGridCellInfo ActiveCell
    {
        get
        {
            // WPF can retain a valid-looking cell after its table or row has disappeared.
            // Check every consumer, including Ctrl+J, TLK actions and column jumps.
            bool IsVisibleCell(DataGridCellInfo cell) =>
                cell.IsValid && cell.Item is TableRowViewModel row &&
                row.Key.Table == Editor?.TableViewer.SelectedTable &&
                TableGrid.Columns.Contains(cell.Column) && TableGrid.Items.Contains(row);

            var current = TableGrid.CurrentCell;
            if (IsVisibleCell(current)) return current;
            var selected = TableGrid.SelectedCells;
            if (IsVisibleCell(_lastCell) && selected.Contains(_lastCell)) return _lastCell;
            return selected.Count == 1 && IsVisibleCell(selected[0]) ? selected[0] : default;
        }
    }

    internal GalaxyMapRowKey? ActiveRowKey => (ActiveCell.Item as TableRowViewModel)?.Key;

    public void ShowOnMap()
    {
        if (ActiveRowKey is not { } key)
        {
            ShowHint("Select a table cell to show its row on the map.");
            return;
        }
        if (FinishEdit() && Editor?.ShowOnMap(key) != true)
            ShowHint($"Could not find {key.Table} #{key.RowId} on the map. Select the row again.");
    }

    private void SelectCell(TableRowViewModel row, DataGridColumn column)
    {
        TableGrid.SelectedCells.Clear();
        var cell = new DataGridCellInfo(row, column);
        TableGrid.CurrentCell = cell;
        TableGrid.SelectedCells.Add(cell);
        TableGrid.ScrollIntoView(row, column);
        TableGrid.Focus();
        UpdateDetail();
    }

    private void Tlk_Click(object sender, RoutedEventArgs args)
    {
        var cell = ActiveCell;
        if (cell.Item is not TableRowViewModel row || cell.Column?.Header is not string name ||
            !GalaxyMapStrRefSchema.IsStrRef(row.Key.Table, name) || !FinishEdit()) return;
        Editor?.OpenTlkEditor(row.Cells[cell.Column.DisplayIndex].EditValue);
    }

    private void Map_Click(object sender, RoutedEventArgs args) => ShowOnMap();
    private void Clear_Click(object sender, RoutedEventArgs args) => Editor?.TableViewer.ResetFilter();
    private void CurrentCell_Changed(object sender, EventArgs args)
    {
        if (TableGrid.CurrentCell.IsValid) _lastCell = TableGrid.CurrentCell;
        UpdateDetail();
    }

    private void Selection_Changed(object sender, SelectedCellsChangedEventArgs args)
    {
        if (!TableGrid.CurrentCell.IsValid) UpdateDetail();
    }

    private void UpdateDetail()
    {
        var active = ActiveCell;
        var column = active.Column;
        if (column is null || active.Item is not TableRowViewModel row ||
            column.DisplayIndex < 0 || column.DisplayIndex >= row.Cells.Count)
        {
            TlkButton.Visibility = Visibility.Collapsed;
            MapButton.IsEnabled = false;
            CellDetail.Text = Editor?.TableViewer.EditingHint;
            CellDetail.ToolTip = null;
            return;
        }

        var cell = row.Cells[column.DisplayIndex];
        MapButton.IsEnabled = true;
        TlkButton.Visibility = column.Header is string name && GalaxyMapStrRefSchema.IsStrRef(row.Key.Table, name)
            ? Visibility.Visible : Visibility.Collapsed;
        var lower = cell.LowerModuleTag is null ? "" : $"     ←     {cell.LowerModuleTag}   {cell.LowerValue}";
        var state = cell.IsStaged ? "    ·    Staged" : cell.IsReadOnly ? "    ·    Managed" : "";
        CellDetail.Text = $"{row.Key.Table} #{row.Key.RowId}    /    {column.Header}    ·    {cell.EffectiveModuleTag}   {cell.DisplayValue}{lower}{state}";
        CellDetail.ToolTip = cell.ToolTipText;
    }

    private void Column_KeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter) return;
        JumpColumn();
        args.Handled = true;
    }

    private void Column_Click(object sender, RoutedEventArgs args) => JumpColumn();

    private void ShowHint(string message)
    {
        CellDetail.Text = message;
        CellDetail.ToolTip = message;
    }

    private void JumpColumn()
    {
        var term = ColumnSearch.Text.Trim();
        if (term.Length == 0 || TableGrid.Items.IsEmpty)
        {
            ShowHint(term.Length == 0 ? "Enter a column name to jump to." : "Clear the row filters before jumping to a column.");
            if (term.Length == 0) ColumnSearch.Focus();
            else RowSearch.Focus();
            return;
        }
        var columns = TableGrid.Columns;
        var active = ActiveCell;
        var start = (active.Column?.DisplayIndex ?? -1) + 1;
        var match = columns.FirstOrDefault(column => string.Equals(column.Header as string, term, StringComparison.OrdinalIgnoreCase))
            ?? columns.Skip(start).Concat(columns.Take(start)).FirstOrDefault(column =>
                column.Header is string name && name.Contains(term, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            ShowHint($"No column matches “{term}” in {Editor?.TableViewer.Title}.");
            ColumnSearch.Focus();
            ColumnSearch.SelectAll();
            return;
        }
        SelectCell(active.Item as TableRowViewModel ?? (TableRowViewModel)TableGrid.Items[0], match);
        ColumnSearch.Focus();
        ColumnSearch.SelectAll();
    }

    private void Context_Changed(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.OldValue is MainViewModel old) old.TableViewer.PropertyChanged -= Table_Changed;
        if (args.NewValue is MainViewModel current) current.TableViewer.PropertyChanged += Table_Changed;
        ConfigureTableColumns();
        UpdateDetail();
    }

    private void Table_Changed(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(TableViewerViewModel.Columns)) ConfigureTableColumns();
        if (args.PropertyName is nameof(TableViewerViewModel.SessionRevision) or nameof(TableViewerViewModel.ResultCount)) UpdateDetail();
    }

    private void ConfigureTableColumns()
    {
        if (DataContext is not MainViewModel viewModel || TableGrid is null)
        {
            return;
        }

        var textStyle = (Style)FindResource("TwoDaCellTextStyle");
        var editorStyle = (Style)FindResource("TwoDaCellEditorStyle");
        var baseCellStyle = (Style)FindResource("TwoDaCellBaseStyle");
        var moduleColorConverter = (IValueConverter)FindResource("ModuleColorBrushConverter");
        var invalidBackground = new SolidColorBrush(Color.FromRgb(0x35, 0x1A, 0x20));
        _lastCell = default;
        TableGrid.FrozenColumnCount = 0;
        TableGrid.Columns.Clear();
        ColumnSearch.Clear();
        for (var index = 0; index < viewModel.TableViewer.Columns.Count; index++)
        {
            var column = viewModel.TableViewer.Columns[index];
            var cellStyle = new Style(typeof(DataGridCell), baseCellStyle);
            Binding Cell(string property) => new($"Cells[{index}].{property}");
            void When(string property, params Setter[] setters)
            {
                var trigger = new DataTrigger { Binding = Cell(property), Value = true };
                foreach (var setter in setters) trigger.Setters.Add(setter);
                cellStyle.Triggers.Add(trigger);
            }

            var color = Cell("EffectiveModuleColor");
            color.Converter = moduleColorConverter;
            cellStyle.Setters.Add(new Setter(BorderBrushProperty, color));
            cellStyle.Setters.Add(new Setter(ToolTipProperty, Cell("ToolTipText")));

            // Keep the order: selection overrides provenance, validation overrides selection.
            When("EffectiveModule.IsBaseGame",
                new Setter(BorderBrushProperty, FindResource("BorderBrush")),
                new Setter(BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            When("IsStaged",
                new Setter(BackgroundProperty, FindResource("AccentDimBrush")),
                new Setter(BorderThicknessProperty, new Thickness(1)));
            cellStyle.Triggers.Add(new Trigger
            {
                Property = DataGridCell.IsSelectedProperty,
                Value = true,
                Setters =
                {
                    new Setter(BorderBrushProperty, Brushes.White),
                    new Setter(BorderThicknessProperty, new Thickness(1.5))
                }
            });
            When("IsReadOnly", new Setter(OpacityProperty, 0.82));
            When("HasError",
                new Setter(BackgroundProperty, invalidBackground),
                new Setter(BorderBrushProperty, FindResource("DangerBrush")),
                new Setter(BorderThicknessProperty, new Thickness(1.5)));

            var editValue = Cell("EditValue");
            editValue.Mode = BindingMode.TwoWay;
            TableGrid.Columns.Add(new DataGridTextColumn
            {
                Header = column.Name,
                ClipboardContentBinding = Cell("DisplayValue"),
                // A OneWay DataGridBoundColumn is coerced read-only by WPF. EditValue is only a
                // presentation buffer; CellEditEnding still routes the mutation through the shared workflow.
                Binding = editValue,
                CellStyle = cellStyle,
                ElementStyle = textStyle,
                EditingElementStyle = editorStyle,
                IsReadOnly = !viewModel.TableViewer.IsEditingAvailable,
                MinWidth = string.Equals(column.Name, CsvRowSnapshot.RowIdColumnName, StringComparison.OrdinalIgnoreCase)
                    ? 72
                    : 86,
                MaxWidth = 420,
                Width = new DataGridLength(Math.Max(ColumnWidth(column.Name), column.Name.Length * 7.5 + 24))
            });
        }

        TableGrid.FrozenColumnCount = TableGrid.Columns.Count == 0 ? 0 : 1;
    }

    private static double ColumnWidth(string columnName)
        => columnName.ToUpperInvariant() switch
        {
            "ROW ID" => 78,
            "NAMETEXT" or "BACKGROUND" or "EVENT" or "MAP" or "STARTPOINT" => 180,
            "SYSTEMLEVELTYPE" or "PLANETLEVELTYPE" or "VISIBLECONDITIONAL" or "VISIBLEFUNCTION" or
                "VISIBLEPARAMETER" or "USABLECONDITIONAL" or "USABLEFUNCTION" or "USABLEPARAMETER" =>
                145,
            _ => 118
        };

    private void TableGrid_OnCellEditEnding(object sender, DataGridCellEditEndingEventArgs eventArgs)
    {
        if (eventArgs.Row.Item is not TableRowViewModel row ||
            DataContext is not MainViewModel viewModel)
        {
            return;
        }

        if (eventArgs.EditAction == DataGridEditAction.Cancel)
        {
            viewModel.TableViewer.CancelCellEdit(row, eventArgs.Column.DisplayIndex);
            UpdateDetail();
            return;
        }

        if (eventArgs.EditingElement is not TextBox editor)
        {
            return;
        }

        var result = viewModel.TableViewer.CommitCellEdit(row, eventArgs.Column.DisplayIndex, editor.Text);
        if (!result.Succeeded)
        {
            ShowHint(result.Error ?? result.Message);
            eventArgs.Cancel = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                editor.Focus();
                editor.SelectAll();
            }), DispatcherPriority.Input);
            return;
        }

        Dispatcher.BeginInvoke(new Action(() => { viewModel.TableViewer.RefreshIfNeeded(); UpdateDetail(); }),
            DispatcherPriority.Background);
    }

    private void TableGrid_OnBeginningEdit(object sender, DataGridBeginningEditEventArgs eventArgs)
    {
        if (eventArgs.Row.Item is TableRowViewModel row &&
            DataContext is MainViewModel viewModel &&
            viewModel.TableViewer.IsCellReadOnly(row, eventArgs.Column.DisplayIndex))
        {
            eventArgs.Cancel = true;
            ShowHint(viewModel.TableViewer.IsEditingAvailable
                ? $"{eventArgs.Column.Header} is managed automatically. It unlocks only for repairs flagged by validation."
                : viewModel.TableViewer.EditingHint);
        }
    }

    private void TableGrid_OnPreviewMouseWheel(object sender, MouseWheelEventArgs eventArgs)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ||
            FindVisualDescendant<ScrollViewer>(TableGrid) is not { } scrollViewer)
        {
            return;
        }

        scrollViewer.ScrollToHorizontalOffset(Math.Max(
            0,
            scrollViewer.HorizontalOffset - eventArgs.Delta / 120d * 96d));
        eventArgs.Handled = true;
    }

    private static T? FindVisualDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
        {
            return null;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                return match;
            }

            if (FindVisualDescendant<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

}
