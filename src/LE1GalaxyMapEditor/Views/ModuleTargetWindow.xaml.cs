using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Infrastructure;

namespace LE1GalaxyMapEditor.Views;

public partial class ModuleTargetWindow : Window
{
    public ModuleTargetWindow(IReadOnlyList<GalaxyMapModule> modules, GalaxyMapModule? preferred = null)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        UseModule.IsEnabled = false;
        ModuleList.SelectionChanged += (_, _) => UseModule.IsEnabled = ModuleList.SelectedItem is GalaxyMapModule;
        ModuleList.ItemsSource = modules;
        ModuleList.SelectedItem = preferred is not null && modules.Contains(preferred)
            ? preferred
            : modules.FirstOrDefault();
    }

    public GalaxyMapModule? SelectedModule { get; private set; }

    private void AcceptButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (ModuleList.SelectedItem is not GalaxyMapModule module)
        {
            return;
        }

        SelectedModule = module;
        DialogResult = true;
    }

    private void ModuleList_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ModuleList, source) is ListBoxItem { IsSelected: true })
            AcceptButton_OnClick(sender, e);
    }
}
