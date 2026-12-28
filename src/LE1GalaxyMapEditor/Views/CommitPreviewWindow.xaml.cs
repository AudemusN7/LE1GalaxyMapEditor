using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Workflows.Queries;

namespace LE1GalaxyMapEditor.Views;

public partial class CommitPreviewWindow : Window
{
    public CommitPreviewWindow(CommitPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        InitializeComponent();
        DarkTitleBar.Apply(this);
        DataContext = preview;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    private void ReviewSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) e.Handled = true;
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (DataContext is not CommitPreview preview) return;
        var terms = ReviewSearch.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sections = new List<CommitPreviewSection>();
        foreach (var section in preview.Sections)
        {
            var entries = section.Entries.Where(entry =>
            {
                var text = $"{section.ModuleDisplay} {section.FileName} {entry.Title} {entry.Badge} {string.Join(" ", entry.Details)}";
                return terms.All(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            if (entries.Length > 0) sections.Add(section with { Entries = entries });
        }

        ReviewSections.ItemsSource = sections;
        Scope.Visibility = terms.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoMatches.Visibility = sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ChangeScrollViewer.ScrollToTop();
    }

    private void CommitButton_OnClick(object sender, RoutedEventArgs e) => DialogResult = true;

    private void CancelButton_OnClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
