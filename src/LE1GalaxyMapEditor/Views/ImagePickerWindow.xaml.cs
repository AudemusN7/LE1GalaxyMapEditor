using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.Views;

internal partial class ImagePickerWindow : Window
{
    public const double RowHeight = 144;
    private const int Columns = 4;
    private readonly GalaxyMapImageService _images;
    private readonly IReadOnlyList<GalaxyMapModule> _modules;
    private readonly int? _current;
    private readonly bool _editable;
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _page;
    private Tile[] _all = [];
    private Tile[] _results = [];

    internal int Result { get; private set; }

    public ImagePickerWindow(GalaxyMapImageService images, IReadOnlyList<GalaxyMapModule> modules,
        int? current, bool editable)
    {
        _images = images;
        _modules = modules;
        _current = current;
        _editable = editable;
        InitializeComponent();
        DarkTitleBar.Apply(this);
        Scroller.Height = 3 * RowHeight;
        Current.Text = current is >= 0 ? $"Current image   #{current}" : "No image assigned";
        if (!editable)
        {
            Current.Text += "    ·    Read-only";
            Apply.Visibility = Clear.Visibility = Visibility.Collapsed;
            Cancel.Content = "Close";
        }
    }

    private async void LoadCatalog(object sender, RoutedEventArgs args)
    {
        var token = _lifetime.Token;
        try
        {
            var choices = await _images.BrowseAsync(_modules, token);
            if (token.IsCancellationRequested) return;
            _all = choices.Select(choice => new Tile(choice)).ToArray();
            ShowResults();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Trace.TraceWarning("Could not load preview images: {0}", error.Message);
            Message.Text = "Could not read the preview image tables. Check the installed LE1 and DLC packages.";
        }
    }

    private void FilterChanged(object sender, TextChangedEventArgs args)
    {
        if (_all.Length > 0) ShowResults();
    }

    private void ShowResults()
    {
        string term = Filter.Text.Trim();
        _results = term.Length == 0 ? _all : _all.Where(t => t.Detail.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        Images.ItemsSource = _results;
        Count.Text = term.Length == 0 ? $"{_all.Length} images" : $"{_results.Length} of {_all.Length}";
        Message.Text = _all.Length == 0 ? "No preview images found. Check your LE1 installation and module resources."
            : _results.Length == 0 ? "No matching images" : string.Empty;
        int selected = Array.FindIndex(_results, t => t.Choice.Index == _current);
        Images.SelectedIndex = selected;
        Scroller.ScrollToVerticalOffset(Math.Max(0, selected / Columns - 1) * RowHeight);
        LoadVisible();
    }

    private void ScrollRows(object sender, MouseWheelEventArgs args)
    {
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - Math.Sign(args.Delta) * RowHeight);
        args.Handled = true;
    }

    private void ScrollChanged(object sender, ScrollChangedEventArgs args) => LoadVisible();

    // Prioritise the visible rows after every scroll, then warm the next row.
    private async void LoadVisible()
    {
        if (_lifetime.IsCancellationRequested) return;
        _page?.Cancel();
        using var page = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _page = page;
        try
        {
            int start = (int)(Scroller.VerticalOffset / RowHeight) * Columns;
            int end = (int)Math.Ceiling((Scroller.VerticalOffset + Scroller.Height) / RowHeight) * Columns + Columns;
            for (int i = start; i < Math.Min(end, _results.Length); i++)
            {
                var tile = _results[i];
                if (tile.Loaded) continue;
                DescriptionImage? image = null;
                try { image = await _images.LoadThumbnailAsync(tile.Choice, page.Token); }
                catch (OperationCanceledException) when (page.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    Trace.TraceWarning("Cannot preview image {0}: {1}", tile.Choice.Index, error.Message);
                }
                if (page.IsCancellationRequested) return;
                tile.SetImage(image?.Bitmap);
                if (Images.SelectedItem == tile) UpdateApply();
            }
        }
        finally { if (_page == page) _page = null; }
    }

    private void StopLoading(object? sender, EventArgs args)
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void Selected(object sender, SelectionChangedEventArgs args) => UpdateApply();

    private void UpdateApply()
    {
        Apply.IsEnabled = _editable && Images.SelectedItem is Tile { Thumbnail: not null };
        Apply.Content = Images.SelectedItem is Tile tile ? $"Use {tile.Number}" : "Use image";
    }

    private void ChooseImage(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton == MouseButton.Left && sender is ListBoxItem { IsSelected: true })
            ApplyClicked(sender, args);
    }

    private void ApplyClicked(object sender, RoutedEventArgs args)
    {
        if (!_editable || Images.SelectedItem is not Tile { Thumbnail: not null } tile) return;
        Result = tile.Choice.Index;
        DialogResult = true;
    }

    private void ClearClicked(object sender, RoutedEventArgs args)
    {
        if (!_editable) return;
        Result = -1;
        DialogResult = true;
    }

    internal sealed class Tile(MapImageChoice choice) : ObservableObject
    {
        public MapImageChoice Choice => choice;
        public string Number => $"#{choice.Index}";
        public string Label => choice.Source.StartsWith("DLC_MOD_", StringComparison.OrdinalIgnoreCase)
            ? choice.Source[8..] : choice.Source;
        public string Detail => $"{Number}   ·   {choice.Source}\n{choice.Resource}";
        public BitmapSource? Thumbnail { get; private set; }
        public bool Loaded { get; private set; }
        public string Status => Loaded ? Thumbnail is null ? "Image unavailable" : "" : "Loading…";

        public void SetImage(BitmapSource? bitmap)
        {
            Loaded = true;
            Thumbnail = bitmap;
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(Status));
        }
    }
}
