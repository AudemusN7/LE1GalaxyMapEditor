using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LE1GalaxyMapEditor.Controls;

public sealed class SearchBox : TextBox
{
    public static readonly RoutedCommand ClearSearch = new(nameof(ClearSearch), typeof(SearchBox));

    public SearchBox()
    {
        CommandBindings.Add(new(ClearSearch, (_, _) =>
        {
            Clear();
            Focus();
        }));
    }

    public string Hint { get; set; } = "Search";

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && Text.Length > 0)
        {
            Clear();
            e.Handled = true;
        }
    }
}
