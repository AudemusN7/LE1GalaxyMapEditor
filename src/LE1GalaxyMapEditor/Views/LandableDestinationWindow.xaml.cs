using System.Globalization;
using System.Windows;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Workflows.Ports;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.Views;

public partial class LandableDestinationWindow : Window
{
    public LandableDestinationWindow(
        string mapName,
        string startPoint,
        string eventName,
        int? buttonLabel,
        bool canAddPlotPlanet,
        GalaxyMapTlkService? tlkService = null,
        MELocalization locale = MELocalization.INT)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        MapNameBox.Text = string.IsNullOrWhiteSpace(mapName) ? "BIOA_NEW_MAP" : mapName;
        StartPointBox.Text = startPoint;
        EventBox.Text = string.IsNullOrWhiteSpace(eventName) ? "Land" : eventName;
        ButtonLabelBox.Text = buttonLabel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        ButtonLabelLookup.TlkService = tlkService;
        ButtonLabelLookup.Locale = locale;
        PlotPlanetBox.IsEnabled = canAddPlotPlanet;
        PlotPlanetBox.Visibility = canAddPlotPlanet ? Visibility.Visible : Visibility.Collapsed;
    }

    public LandableDestinationRequest? Result { get; private set; }

    private void Apply_OnClick(object sender, RoutedEventArgs e)
    {
        Result = ReadDestination(MapNameBox.Text, StartPointBox.Text, EventBox.Text, ButtonLabelBox.Text,
            PlotPlanetBox.IsChecked == true, out var error);
        if (Result is null) ErrorText.Text = error;
        else DialogResult = true;
    }

    internal static LandableDestinationRequest? ReadDestination(
        string map, string startPoint, string remoteEvent, string buttonText, bool plotPlanet, out string error)
    {
        if (string.IsNullOrWhiteSpace(map) || string.IsNullOrWhiteSpace(startPoint) || string.IsNullOrWhiteSpace(remoteEvent))
        {
            error = "Enter a persistent level, StartPoint and Remote Event.";
            return null;
        }

        int? buttonLabel = null;
        if (!string.IsNullOrWhiteSpace(buttonText))
        {
            if (!int.TryParse(buttonText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                error = "Use button TLK must be a whole number or blank.";
                return null;
            }
            buttonLabel = parsed;
        }
        error = string.Empty;
        return new LandableDestinationRequest(map.Trim(), startPoint.Trim(), remoteEvent.Trim(), buttonLabel, plotPlanet);
    }
}
