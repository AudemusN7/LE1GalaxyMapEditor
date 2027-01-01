using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Presentation;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Views;

public partial class PlanetDesignerWindow
{
    private const int MaximumTemplatePreviews = 32;
    private readonly HashSet<Image> _visibleTemplates = [];
    private readonly Dictionary<PlanetAppearanceTemplate, TemplateFrame> _templateFrames = [];
    private readonly SemaphoreSlim _templateWorker = new(1);
    private CancellationTokenSource? _templateBatch;
    private bool _templatesClosed;

    private sealed record TemplateFrame(BitmapSource? Image, string? Warning = null);

    private void AttachTemplatePreviews()
    {
        ViewModel.TextureSourcesChanged += InvalidateTemplatePreviews;
        ViewModel.PropertyChanged += PreviewReady;
        Activated += TemplateActivityChanged;
        Deactivated += TemplateActivityChanged;
        StateChanged += TemplateActivityChanged;
        Closed += (_, _) =>
        {
            _templatesClosed = true;
            _templateBatch?.Cancel();
            ViewModel.TextureSourcesChanged -= InvalidateTemplatePreviews;
            ViewModel.PropertyChanged -= PreviewReady;
            _visibleTemplates.Clear();
            _templateFrames.Clear();
        };
    }

    private void TemplateActivityChanged(object? sender, EventArgs e) => QueueTemplatePreviews();

    private void PreviewReady(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlanetDesignerViewModel.PreviewImage) or nameof(PlanetDesignerViewModel.PreviewFailed))
            QueueTemplatePreviews();
    }

    private void InvalidateTemplatePreviews(object? sender, EventArgs e)
    {
        _templateFrames.Clear();
        QueueTemplatePreviews();
    }

    private void TemplateImage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_templatesClosed || sender is not Image image || !_visibleTemplates.Add(image)) return;
        image.DataContextChanged += TemplateImage_Recycled;
        QueueTemplatePreviews();
    }

    private void TemplateImage_Unloaded(object sender, RoutedEventArgs e)
    {
        var image = (Image)sender;
        image.DataContextChanged -= TemplateImage_Recycled;
        _visibleTemplates.Remove(image);
        image.Source = null;
        QueueTemplatePreviews();
    }

    private void TemplateImage_Recycled(object sender, DependencyPropertyChangedEventArgs e) =>
        QueueTemplatePreviews();

    private bool PublishCachedFrames()
    {
        var pending = false;
        foreach (var image in _visibleTemplates)
        {
            var template = image.DataContext as PlanetAppearanceTemplate;
            var frame = template is null ? null : _templateFrames.GetValueOrDefault(template);
            image.Source = frame?.Image;
            image.Tag = frame?.Image is not null ? "" : frame is not null || ViewModel.PreviewFailed ? "Unavailable" : "…";
            AutomationProperties.SetHelpText(image, frame?.Warning ?? string.Empty);
            pending |= template is not null && frame is null;
        }
        return pending;
    }

    // Wait for the main viewport first. Only resolve realised list rows after
    // scrolling settles. Never let a recycled row inherit another template's image.
    private async void QueueTemplatePreviews()
    {
        _templateBatch?.Cancel();
        if (_templatesClosed || !PublishCachedFrames() || !IsActive || WindowState == WindowState.Minimized ||
            ViewModel.PreviewImage is null) return;

        using var cancellation = new CancellationTokenSource();
        _templateBatch = cancellation;
        var token = cancellation.Token;
        var templates = _visibleTemplates.Select(image => image.DataContext).OfType<PlanetAppearanceTemplate>()
            .Where(template => !_templateFrames.ContainsKey(template)).Distinct().ToArray();
        try
        {
            await Task.Delay(125, token);
            await _templateWorker.WaitAsync(token);
            try
            {
                var materials = templates.Select(template => PlanetAppearanceCodec.ToRenderMaterial(template.ToAppearance())).ToArray();
                var names = materials.SelectMany(material => material.TextureReferences())
                    .Append(PlanetRenderMaterial.CoronaReference).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var sources = await ViewModel.ResolvePreviewTexturesAsync(names);
                var frames = await Task.Run(() => RenderTemplates(materials, sources, token), token);
                token.ThrowIfCancellationRequested();
                for (var index = 0; index < templates.Length; index++) Remember(templates[index], frames[index]);
            }
            finally
            {
                _templateWorker.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            // A missing package or unavailable renderer must not prevent loading a template.
            if (token.IsCancellationRequested) return;
            foreach (var template in templates) Remember(template, new(null, error.GetBaseException().Message));
        }
        finally
        {
            if (ReferenceEquals(_templateBatch, cancellation))
            {
                _templateBatch = null;
                if (!_templatesClosed) PublishCachedFrames();
            }
        }
    }

    private void Remember(PlanetAppearanceTemplate template, TemplateFrame frame)
    {
        if (_templateFrames.Count >= MaximumTemplatePreviews) _templateFrames.Remove(_templateFrames.Keys.First());
        _templateFrames[template] = frame;
    }

    private static TemplateFrame[] RenderTemplates(PlanetRenderMaterial[] materials,
        IReadOnlyDictionary<string, PlanetPreviewTextureSource> sources, CancellationToken token)
    {
        using var renderer = new PlanetPreviewRenderer(256, 144, materialTextureResolver: name => sources.GetValueOrDefault(name));
        var result = new TemplateFrame[materials.Length];
        for (var i = 0; i < materials.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var frame = renderer.RenderTemplate(materials[i]);
                var image = SystemSurfacePreview.Freeze(frame, PixelFormats.Bgr32);
                result[i] = image is null
                    ? new(null, $"Missing textures: {string.Join(", ", frame.MissingTextures)}")
                    : new(image);
            }
            catch (Exception error)
            {
                result[i] = new(null, error.GetBaseException().Message);
            }
        }
        return result;
    }
}
