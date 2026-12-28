using System.Windows;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.Views;

public partial class BaseGameSettingsWindow : Window
{
    public BaseGameSettingsWindow(MELocalization locale)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        LocaleBox.ItemsSource = GalaxyMapModule.SupportedTlkLocales.OrderBy(value => value.ToString());
        LocaleBox.SelectedItem = locale;
        Ranges.SetRanges(new ModuleIdReservations(
            Cluster: new(1, 20), System: new(1, 47), Planet: new(1, 2033), Map: new(0, 200), Relay: new(0, 16)),
            readOnly: true);
    }

    public MELocalization SelectedLocale { get; private set; }

    private void Apply_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        if (LocaleBox.SelectedItem is not MELocalization locale)
        {
            return;
        }

        SelectedLocale = locale;
        DialogResult = true;
    }
}
