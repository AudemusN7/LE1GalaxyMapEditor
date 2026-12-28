using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Views;

public partial class QuickFind : UserControl
{
    public QuickFind() => InitializeComponent();

    private NavigationResult[] _index = [];
    private IInputElement? _previousFocus;
    public event Action<GalaxyMapTable, int?>? TableRequested;

    public void Open(MainViewModel editor)
    {
        if (!IsVisible) _previousFocus = Keyboard.FocusedElement;
        _index = editor.NavigationResults().ToArray();
        Visibility = Visibility.Visible;
        Query.Clear();
        Filter();
        Query.Focus();
    }

    private void Dismiss()
    {
        _index = [];
        Results.ItemsSource = null;
        Visibility = Visibility.Collapsed;
        if (_previousFocus is UIElement { IsVisible: true } element) element.Focus();
        _previousFocus = null;
    }

    private void Filter()
    {
        var query = Query.Text.Trim();
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = _index.Where(result => terms.All(result.Matches))
            .OrderByDescending(result => result.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(result => result.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Results.ItemsSource = matches;
        Count.Text = $"{matches.Length} results";
        Empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Length > 0) Select(0);
    }

    private void Select(int index)
    {
        if (Results.Items.IsEmpty) return;
        Results.SelectedIndex = Math.Clamp(index, 0, Results.Items.Count - 1);
        Results.ScrollIntoView(Results.SelectedItem);
    }

    private void Activate(NavigationResult result)
    {
        Dismiss();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) TableRequested?.Invoke(result.Key.Table, result.Key.RowId);
        else if (DataContext is MainViewModel editor) editor.ShowOnMap(result.Key);
    }

    private void Backdrop_Click(object sender, MouseButtonEventArgs args)
    {
        args.Handled = true;
        Dismiss();
    }

    private void Query_Changed(object sender, TextChangedEventArgs args)
    {
        if (Results is not null) Filter();
    }

    private void Result_Click(object sender, MouseButtonEventArgs args)
    {
        if (sender is ListBoxItem { DataContext: NavigationResult result }) Activate(result);
        args.Handled = true;
    }

    private void Find_KeyDown(object sender, KeyEventArgs args)
    {
        switch (args.Key)
        {
            case Key.Escape: Dismiss(); break;
            case Key.Up: Select(Results.SelectedIndex - 1); break;
            case Key.Down: Select(Results.SelectedIndex + 1); break;
            case Key.Enter when Results.SelectedItem is NavigationResult result: Activate(result); break;
            default: return;
        }
        args.Handled = true;
    }
}
