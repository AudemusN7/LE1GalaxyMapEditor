using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Views;

public partial class InspectorPane : UserControl
{
    private readonly GalaxyMapImageService _images = new();
    private CancellationTokenSource? _loading;
    private Planet? _inspectedPlanet;
    private int? _displayIndex;
    private IReadOnlyList<GalaxyMapModule> _imageModules = [];

    public InspectorPane()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => RefreshArtwork();
        DataContextChanged += (_, _) => RefreshArtwork();
    }

    internal void RefreshArtwork()
    {
        if (_inspectedPlanet is not null)
            _inspectedPlanet.PropertyChanged -= PlanetChanged;
        _inspectedPlanet = IsVisible && DataContext is MainViewModel editor
            ? editor.Inspector.InspectedRow as Planet : null;
        if (_inspectedPlanet is not null)
            _inspectedPlanet.PropertyChanged += PlanetChanged;
        LoadArtwork();
    }

    private void PlanetChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(Planet.ImageIndex)) LoadArtwork();
    }

    private async void LoadArtwork()
    {
        int? selected = _inspectedPlanet?.ImageIndex;
        var modules = (DataContext as MainViewModel)?.Workspace?.Modules ?? [];
        // Editing an unrelated field can recompose the inspector. Keep its
        // height and current thumbnail stable if the source is unchanged.
        if (selected is >= 0 && selected == _displayIndex && modules.SequenceEqual(_imageModules)) return;
        _displayIndex = selected;
        _imageModules = modules;
        _loading?.Cancel();
        _loading = null;
        ArtworkPopup.IsOpen = false;
        Artwork.Source = LargeArtwork.Source = null;
        ArtworkButton.Visibility = Visibility.Collapsed;
        ArtworkButton.ToolTip = null;
        ImageResource.Text = string.Empty;
        if (selected is not int index || index < 0) return;

        using var request = new CancellationTokenSource();
        _loading = request;
        var token = request.Token;
        DescriptionImage? image = null;
        try
        {
            await Task.Delay(60, token).ConfigureAwait(false);
            image = await _images.LoadAsync(index, modules, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            Trace.TraceWarning("Could not display ImageIndex {0}: {1}", index, error.Message);
        }
        if (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_loading, request)) return;
            _loading = null;
            PresentArtwork(index, image);
        });
    }

    private void PresentArtwork(int index, DescriptionImage? image)
    {
        Artwork.Source = LargeArtwork.Source = image?.Bitmap;
        Artwork.Visibility = ExpandIcon.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        ArtworkTitle.Text = image is null ? "Preview image unavailable" : "Preview image";
        ArtworkCaption.Text = $"ImageIndex  {index}";
        ImageResource.Text = image?.Resource;
        ArtworkButton.IsEnabled = image is not null;
        ArtworkButton.ToolTip = image is null
            ? $"Could not resolve image {index}. Check Images_GalaxyMapImages and the linked GUI package."
            : $"Enlarge {image.Resource} in {image.Package}";
        ArtworkButton.Visibility = Visibility.Visible;
    }

    private void BrowseImages(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: InspectorFieldViewModel { IsImageIndex: true } field } ||
            DataContext is not MainViewModel editor || editor.Inspector.InspectedRow is not Planet planet) return;

        var picker = new ImagePickerWindow(_images, editor.Workspace?.Modules ?? [], planet.ImageIndex, field.IsEditable)
        {
            Owner = Window.GetWindow(this)
        };
        if (picker.ShowDialog() == true && field.IsEditable && ReferenceEquals(planet, editor.Inspector.InspectedRow))
            field.Value = picker.Result.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void ShowArtwork(object sender, RoutedEventArgs e) => ArtworkPopup.IsOpen = true;
    private void HideArtwork(object sender, MouseButtonEventArgs e) => ArtworkPopup.IsOpen = false;

    public event Action<GalaxyMapTable, int?>? TableRequested;

    private void Designer_Click(object sender, RoutedEventArgs args)
    {
        if (DataContext is MainViewModel editor) editor.DesignInspectedPlanet();
    }

    private void Table_OnClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: GalaxyMapTable table }) TableRequested?.Invoke(table, null);
        else if (DataContext is MainViewModel { Inspector.CurrentKey: { } key })
            TableRequested?.Invoke(key.Table, key.RowId);
    }

    private void Search_Changed(object sender, TextChangedEventArgs args) => InspectorScroll?.ScrollToTop();

    public void ResetScroll() => InspectorScroll.ScrollToTop();

    private void InspectorField_OnPreviewKeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key != Key.Enter || sender is not TextBox { IsReadOnly: false } textBox)
        {
            return;
        }

        textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (textBox.DataContext is InspectorFieldViewModel { HasError: false })
        {
            textBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }

        eventArgs.Handled = true;
    }

    private void ColorField_OnClick(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not Button { DataContext: InspectorFieldViewModel field } || field.IsReadOnly) return;
        var dialog = new ColorPickerWindow(field.Value) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.Result is { } value) field.Value = value;
    }

}
