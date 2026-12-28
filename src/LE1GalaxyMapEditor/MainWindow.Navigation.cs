using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor;

public partial class MainWindow
{
    private void Map_Click(object sender, RoutedEventArgs args) => ChangeWorkspace(false);
    private void Table_Click(object sender, RoutedEventArgs args) => ChangeWorkspace(true);
    private void Find_Click(object sender, RoutedEventArgs args) => Find();

    private void Designer_Click(object sender, RoutedEventArgs args) => OpenDesigner();

    private void OpenDesigner()
    {
        if (_subscribedViewModel is not { HasDocument: true, HasActiveCoordinateDrag: false } editor) return;
        var key = editor.IsTableViewVisible ? Tables.ActiveRowKey : null;
        if (FinishEditing()) editor.DesignSelection(key);
    }

    private bool FinishEditing()
    {
        if (Tables.IsVisible && !Tables.FinishEdit()) return false;
        if (Keyboard.FocusedElement is TextBox { DataContext: InspectorFieldViewModel field, IsReadOnly: false } box)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (field.HasError) return false;
            Keyboard.ClearFocus();
        }
        return true;
    }

    private void Find()
    {
        if (_subscribedViewModel is { HasActiveCoordinateDrag: false } editor && FinishEditing()) Finder.Open(editor);
    }

    private void ChangeWorkspace(bool tables)
    {
        if (_subscribedViewModel is not { HasActiveCoordinateDrag: false } editor ||
            tables == editor.IsTableViewVisible || !FinishEditing()) return;
        if (editor.IsAddingRelay) editor.CancelRelayCommand.Execute(null);
        editor.ToggleTableViewCommand.Execute(null);
    }

    private void ShowTable(GalaxyMapTable table, int? rowId)
    {
        if (FinishEditing() && _subscribedViewModel?.ShowTable(table, rowId) is { } row) Tables.Reveal(row);
    }

    private bool HandleShortcut(KeyEventArgs args)
    {
        if (_subscribedViewModel is not { HasActiveCoordinateDrag: false } editor) return false;
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            if (args.Key == Key.F8) return Run(editor.ToggleDiagnosticsCommand);
            if (args.Key == Key.F5) return Run(editor.RefreshRememberedWorkspaceCommand);
            if (args.Key == Key.Escape)
            {
                if (editor.IsAddingRelay) return Run(editor.CancelRelayCommand);
                if (editor.IsDiagnosticsPanelOpen) return Run(editor.ToggleDiagnosticsCommand);
            }
            return false;
        }

        if (Keyboard.Modifiers != ModifierKeys.Control) return false;
        switch (args.Key)
        {
            case Key.N: return Run(editor.CreateModuleCommand);
            case Key.O: return Run(editor.OpenModuleCommand);
            case Key.S: return Run(editor.CommitCommand, "No staged changes to commit.");
            case Key.Z when Keyboard.FocusedElement is not TextBoxBase: return Run(editor.UndoCommand, "Nothing to undo.");
            case Key.Y when Keyboard.FocusedElement is not TextBoxBase: return Run(editor.RedoCommand, "Nothing to redo.");
            case Key.K: Find(); break;
            case Key.F:
                if (!FinishEditing()) break;
                if (editor.IsTableViewVisible) Tables.FocusSearch();
                else
                {
                    HierarchySearch.Focus();
                    HierarchySearch.SelectAll();
                }
                break;
            case Key.J:
                if (editor.IsTableViewVisible) Tables.ShowOnMap();
                else if (editor.Inspector.CurrentKey is { } key) ShowTable(key.Table, key.RowId);
                else editor.ShowHint("Select a map object to jump to its 2DA row.");
                break;
            case Key.D1: ChangeWorkspace(false); break;
            case Key.D2: ChangeWorkspace(true); break;
            case Key.D3: if (!args.IsRepeat) OpenDesigner(); break;
            default: return false;
        }
        return true;

        bool Run(ICommand command, string? unavailable = null)
        {
            if (args.IsRepeat || !FinishEditing()) return true;
            if (command.CanExecute(null)) command.Execute(null);
            else if (unavailable is not null) editor.ShowHint(unavailable);
            return true;
        }
    }
}
