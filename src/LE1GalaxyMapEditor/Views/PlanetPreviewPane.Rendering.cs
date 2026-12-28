using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Views;

public partial class PlanetPreviewPane
{
    private readonly DispatcherTimer _animation = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _resize = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(130) };
    private readonly Stopwatch _clock = new();
    private readonly ConcurrentDictionary<string, PlanetPreviewTextureSource?> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
    private Window _owner = null!;
    private PlanetDesignerViewModel _model = null!;
    private PlanetPreviewRenderer? _renderer;
    private WriteableBitmap? _bitmap;
    private WriteableBitmap? _originalBitmap;
    private DispatcherOperation? _scheduled;
    private bool _explicitFrame;
    private PlanetRenderMaterial _draft = null!;
    private PlanetRenderMaterial _original = null!;
    private PlanetAppearance? _baseline;
    private PlanetPreviewOptions? _referenceOptions;
    private bool _sceneChanged = true;
    private bool _closed;
    private bool _failed;
    private double _time;
    private long _lastStatus;
    private bool _hadFallback;

    internal PlanetDesignerWindowDiagnostics Diagnostics { get; } = new();

    internal void Attach(Window owner, PlanetDesignerViewModel model)
    {
        _owner = owner;
        _model = model;
        _animation.Tick += AnimationTick;
        _resize.Tick += ResizeTick;
        model.PreviewRequested += PreviewRequested;
        model.TextureSourcesChanged += TextureSourcesChanged;
        owner.Loaded += OwnerLoaded;
        owner.Closed += OwnerClosed;
        owner.Activated += ActivityChanged;
        owner.Deactivated += ActivityChanged;
        owner.StateChanged += ActivityChanged;
        owner.IsVisibleChanged += VisibilityChanged;
        owner.DpiChanged += DpiChanged;
    }

    private bool Active => !_closed && _owner.IsVisible && IsVisible && _owner.WindowState != WindowState.Minimized &&
        (_owner.IsActive || _owner.OwnedWindows.Cast<Window>().Any(window =>
            window.IsVisible && window is ColorPickerWindow or HdrColorPickerWindow));

    private void OwnerLoaded(object sender, RoutedEventArgs e)
    {
        _owner.Loaded -= OwnerLoaded;
        Dispatcher.BeginInvoke(InitializeRenderer, DispatcherPriority.ContextIdle);
    }

    private void OwnerClosed(object? sender, EventArgs e)
    {
        _closed = true;
        StopPlayback();
        _model.PreviewRequested -= PreviewRequested;
        _model.TextureSourcesChanged -= TextureSourcesChanged;
        _owner.Activated -= ActivityChanged;
        _owner.Deactivated -= ActivityChanged;
        _owner.StateChanged -= ActivityChanged;
        _owner.IsVisibleChanged -= VisibilityChanged;
        _owner.DpiChanged -= DpiChanged;
        ReleaseRenderer();
    }

    private void ReleaseRenderer()
    {
        if (_renderer is not null)
        {
            _renderer.Dispose();
            Diagnostics.RecordRendererDisposal();
        }
        _renderer = null;
        _bitmap = _originalBitmap = null;
        OriginalImage.Source = null;
        Comparison.Visibility = Visibility.Collapsed;
        InvalidateReference();
    }

    private void ActivityChanged(object? sender, EventArgs e)
    {
        if (!Active)
        {
            StopPlayback();
            return;
        }

        UpdatePlayback();
        SchedulePreview();
    }

    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => ActivityChanged(sender, EventArgs.Empty);
    private void DpiChanged(object sender, DpiChangedEventArgs e) => ScheduleResize();

    private void StopPlayback()
    {
        _resize.Stop();
        _animation.Stop();
        _clock.Stop();
        _scheduled?.Abort();
        _scheduled = null;
        _explicitFrame = false;
    }

    private void UpdatePlayback()
    {
        if (_renderer is null || _failed) return;
        var moving = Active && !Comparing && Pause.IsChecked != true && _model.CloudSpeed > 0 &&
            Options.Channel is PlanetPreviewChannel.Beauty or PlanetPreviewChannel.Clouds;
        if (!moving)
        {
            _clock.Reset();
            _animation.Stop();
            return;
        }

        var interval = TimeSpan.FromSeconds(1.0 / (_model.PerformanceMode ? 60 : 10));
        if (_animation.Interval != interval) _animation.Interval = interval;
        _clock.Start();
        _animation.Start();
    }

    private void AnimationTick(object? sender, EventArgs e)
    {
        if (!Active)
        {
            StopPlayback();
            return;
        }
        Diagnostics.RecordTimerTick();
        SchedulePreview(animation: true);
    }

    private void ScheduleResize()
    {
        if (_renderer is null || !Active) return;
        _resize.Stop();
        _resize.Start();
    }

    private void ResizeTick(object? sender, EventArgs e)
    {
        _resize.Stop();
        var size = Resolution();
        if (_bitmap is null || _bitmap.PixelWidth != size.Width || _bitmap.PixelHeight != size.Height)
            SchedulePreview();
    }

    private PlanetPreviewPixelSize Resolution()
    {
        var dpi = VisualTreeHelper.GetDpi(PreviewHost);
        return PlanetPreviewResolution.Fit16By9(PreviewHost.ActualWidth, PreviewHost.ActualHeight, dpi.DpiScaleX, dpi.DpiScaleY);
    }

    private void PreviewRequested(object? sender, EventArgs e)
    {
        Diagnostics.RecordPreviewRequest();
        _sceneChanged = true;
        UpdatePlayback();
        SchedulePreview();
    }

    private void TextureSourcesChanged(object? sender, EventArgs e)
    {
        _textures.Clear();
        _loading.Clear();
        _sourceGeneration++;
        InvalidateReference();
        PreviewRequested(sender, e);
    }

    private void SchedulePreview(bool animation = false)
    {
        if (_renderer is null || _failed || !Active) return;
        // Timer ticks have their own counter. A tick and an explicit invalidation
        // in one dispatcher turn must still produce just one frame.
        if (!animation && !_explicitFrame)
        {
            _explicitFrame = true;
            Diagnostics.RecordScheduledPreviewOperation();
        }
        if (_scheduled is not null) return;
        _scheduled = Dispatcher.BeginInvoke(() =>
        {
            _scheduled = null;
            if (_explicitFrame) Diagnostics.RecordScheduledPreviewDispatch();
            _explicitFrame = false;
            if (!Active || _renderer is null || _failed) return;
            try
            {
                RenderCurrent();
            }
            catch (Exception ex)
            {
                Failed(ex);
            }
        }, DispatcherPriority.Render);
    }

    private void Failed(Exception ex)
    {
        _failed = true;
        StopPlayback();
        ReleaseRenderer();
        ShaderSource.Text = string.Empty;
        LoadingLabel.Text = "Preview unavailable";
        Loading.Visibility = Retry.Visibility = Visibility.Visible;
        _model.SetPreviewError($"Planet preview unavailable. {ex.GetBaseException().Message}");
    }

    private void Retry_OnClick(object sender, RoutedEventArgs e)
    {
        Retry.Visibility = Visibility.Collapsed;
        LoadingLabel.Text = "Preparing live preview…";
        _failed = false;
        TextureSourcesChanged(this, EventArgs.Empty);
        InitializeRenderer();
    }

    private async void InitializeRenderer()
    {
        if (_closed) return;
        Diagnostics.RecordRendererInitializationStarted();
        try
        {
            var target = Resolution();
            UpdateMaterials();
            var textures = ResolveTexturesAsync();
            var material = _draft;
            var options = Options;
            var initialized = await Task.Run(async () =>
            {
                var renderer = new PlanetPreviewRenderer(target.Width, target.Height,
                    materialTextureResolver: name => _textures.GetValueOrDefault(name));
                try
                {
                    await textures.ConfigureAwait(false);
                    return (Renderer: renderer, Frame: renderer.Render(material, options, 0));
                }
                catch
                {
                    renderer.Dispose();
                    throw;
                }
            });

            Diagnostics.RecordRendererInitializationCompleted();
            _renderer = initialized.Renderer;
            if (_closed)
            {
                ReleaseRenderer();
                return;
            }

            var frame = initialized.Frame;
            _bitmap = NewBitmap(frame.Width, frame.Height);
            _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.BgraPixels, frame.Width * 4, 0);
            Present(frame.RenderTime, frame.MissingTextures, refreshStatus: true);
            UpdatePlayback();
            if (_sceneChanged || Comparing || target != Resolution() || options != Options) SchedulePreview();
        }
        catch (Exception ex)
        {
            Diagnostics.RecordRendererInitializationFailure();
            if (!_closed) Failed(ex);
        }
    }

    private void InvalidateReference() => _referenceOptions = null;

    private void UpdateMaterials()
    {
        _sceneChanged = false;
        _draft = _model.CreateRenderMaterial();
        if (ReferenceEquals(_model.CurrentSession.Original, _baseline)) return;
        _baseline = _model.CurrentSession.Original;
        _original = _model.CreateOriginalMaterial();
        InvalidateReference();
    }

    private static WriteableBitmap NewBitmap(int width, int height) =>
        new(width, height, 96, 96, PixelFormats.Bgra32, null);

    private void RenderCurrent()
    {
        Diagnostics.RecordRenderAttempt();
        var refreshStatus = _sceneChanged;
        if (!_resize.IsEnabled)
        {
            var size = Resolution();
            if (_bitmap!.PixelWidth != size.Width || _bitmap.PixelHeight != size.Height)
            {
                _renderer!.Resize(size.Width, size.Height);
                _bitmap = NewBitmap(size.Width, size.Height);
                _originalBitmap = null;
                InvalidateReference();
                refreshStatus = true;
            }
        }

        if (_sceneChanged)
        {
            UpdateMaterials();
            _ = ResolveTexturesAsync();
        }

        if (_clock.IsRunning)
        {
            _time += _clock.Elapsed.TotalSeconds * _model.CloudSpeed;
            _clock.Restart();
        }

        var options = Options;
        if (Comparing && options != _referenceOptions)
        {
            _originalBitmap ??= NewBitmap(_bitmap!.PixelWidth, _bitmap.PixelHeight);
            var reference = _renderer!.RenderInto(_original, options, WriteReference, (float)_time);
            ReferenceLabel.Text = reference.MissingTextures.Count > 0 ? "Original · fallback" : "Original";
            OriginalImage.Source = _originalBitmap;
            _referenceOptions = options;
            Comparison.Visibility = Visibility.Visible;
            PositionDivider();
        }

        var frame = _renderer!.RenderInto(_draft, options, WriteDraft, (float)_time);
        Present(frame.RenderTime, frame.MissingTextures, refreshStatus);
    }

    private void WriteReference(IntPtr pixels, int stride, int width, int height) =>
        _originalBitmap!.WritePixels(new Int32Rect(0, 0, width, height), pixels, checked(stride * height), stride);

    private void WriteDraft(IntPtr pixels, int stride, int width, int height) =>
        _bitmap!.WritePixels(new Int32Rect(0, 0, width, height), pixels, checked(stride * height), stride);

    private void Present(TimeSpan renderTime, IReadOnlyList<string> missingTextures, bool refreshStatus)
    {
        var backend = Options.Channel != PlanetPreviewChannel.Beauty ? string.Empty :
            _renderer!.UsesGameShaders ? "LE1 shaders" : "Portable preview";
        if (ShaderSource.Text != backend)
        {
            ShaderSource.Text = backend;
            ShaderSource.ToolTip = _renderer!.UsesGameShaders
                ? "Rendering with the installed LE1 planet shaders."
                : "Compatible LE1 shaders could not be loaded. The editor is using its own approximation.";
            ShaderSource.SetResourceReference(ForegroundProperty, _renderer.UsesGameShaders ? "MutedTextBrush" : "WarningBrush");
        }
        // Updating the same bitmap already invalidates WPF. Throttle the cost of
        // formatting and laying out the frame time, without hiding texture warnings.
        if (refreshStatus || _hadFallback != (missingTextures.Count > 0) ||
            Stopwatch.GetElapsedTime(_lastStatus).TotalMilliseconds >= 500)
        {
            _lastStatus = Stopwatch.GetTimestamp();
            _hadFallback = missingTextures.Count > 0;
            _model.SetPreview(_bitmap!, renderTime, missingTextures);
        }
        Loading.Visibility = Visibility.Collapsed;
        Diagnostics.RecordFramePresented();
    }

    private int _sourceGeneration;
    private HashSet<string> _activeReferences = new(StringComparer.OrdinalIgnoreCase);

    private async Task ResolveTexturesAsync()
    {
        // Keep both halves of a comparison resident. No package lookup, LINQ or
        // material decoding runs on the animation path.
        _activeReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BIOA_GXM10_T.GXM_PlanetNormal01", "BIOA_GXM10_T.GXM_ContinentMask02",
            "BIOA_GXM10_T.GXM_ContinentMask01", "BIOA_GXM10_T.GXM_DiffuseMask01",
            "BIOA_GXM10_T.GXM_Atmosphere01", PlanetRenderMaterial.CoronaReference
        };
        _activeReferences.UnionWith(_original.TextureReferences());
        _activeReferences.UnionWith(_draft.TextureReferences());
        foreach (var key in _textures.Keys.Where(key => !_activeReferences.Contains(key)).ToArray())
            _textures.TryRemove(key, out _);
        var missing = _activeReferences.Where(key => !_textures.ContainsKey(key) && _loading.Add(key)).ToArray();
        if (missing.Length == 0) return;
        var generation = _sourceGeneration;
        try
        {
            var resolved = await _model.ResolvePreviewTexturesAsync(missing);
            if (_closed || generation != _sourceGeneration) return;
            foreach (var key in missing)
            {
                _loading.Remove(key);
                if (_activeReferences.Contains(key)) _textures[key] = resolved.GetValueOrDefault(key);
            }
            InvalidateReference();
            SchedulePreview();
        }
        catch (Exception ex)
        {
            if (_closed || generation != _sourceGeneration) return;
            foreach (var key in missing) _loading.Remove(key);
            _model.SetTextureWarning(ex.GetBaseException().Message);
        }
    }
}
