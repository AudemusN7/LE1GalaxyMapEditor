using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>Composite the game materials behind the editable square. Panning, editing
/// and labels never share the animated projection or its GPU resources.</summary>
public sealed class MapBackdrop : FrameworkElement
{
    private static readonly DependencyPropertyKey HasSunPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(HasSun), typeof(bool), typeof(MapBackdrop), new PropertyMetadata(false));
    public static readonly DependencyProperty HasSunProperty = HasSunPropertyKey.DependencyProperty;
    public bool HasSun => (bool)GetValue(HasSunProperty);

    private static readonly Lazy<ImageSource> FallbackGalaxy = new(() => MakeSky(true));
    private static readonly Brush Stars = StarBrush();
    private static readonly Lazy<MapMaterialReader> Materials = new(MapMaterialReader.Load);
    private static readonly SemaphoreSlim Loading = new(1);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1d / 30) };
    private readonly DispatcherTimer _resize = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly Stopwatch _clock = new();
    private readonly Action<IntPtr, int> _present;
    private Window? _window;
    private MapSceneRenderer? _renderer;
    private WriteableBitmap? _frame;
    private ImageSource? _fallback;
    private Scene? _scene;
    private bool IsGalaxy => _scene?.Kind == MapProjection.Galaxy;

    internal sealed record Scene(ImageSource? Image, MapProjection Kind, ClusterBackdrop? Parameters, SystemLight? Light, double Scale = 1)
    {
        internal static Scene From(MapViewModelBase view) => view switch
        {
            GalaxyViewModel galaxy => new(galaxy.BackgroundTexture, MapProjection.Galaxy, null, null),
            ClusterViewModel cluster => new(cluster.BackgroundTexture, MapProjection.Cluster,
                ClusterBackdrop.From(cluster.Cluster), null),
            SystemViewModel { UsesNebulaBackground: true } system => new(system.BackgroundTexture, MapProjection.System,
                system.System.Cluster is { } parent ? ClusterBackdrop.From(parent) : null, null, system.BackgroundScale),
            SystemViewModel system => new(system.BackgroundTexture, MapProjection.SolarSystem, null, SystemLight.From(system.System)),
            _ => throw new ArgumentOutOfRangeException(nameof(view))
        };
    }

    internal sealed record Prepared(Scene Scene, MapSceneRenderer? Renderer = null, BitmapSource? Fallback = null);

    public MapBackdrop()
    {
        _present = Present;
        _timer.Tick += DrawFrame;
        _resize.Tick += (_, _) => FitFrame();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            QueueResize();
            UpdatePlayback();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window is not null)
        {
            _window.Closed += WindowClosed;
            _window.Activated += UpdatePlayback;
            _window.Deactivated += UpdatePlayback;
            _window.StateChanged += UpdatePlayback;
        }
        UpdatePlayback();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.Closed -= WindowClosed;
            _window.Activated -= UpdatePlayback;
            _window.Deactivated -= UpdatePlayback;
            _window.StateChanged -= UpdatePlayback;
        }
        _window = null;
        ReleaseScene();
    }

    private void WindowClosed(object? sender, EventArgs args) => ReleaseScene();

    private void ReleaseScene()
    {
        _timer.Stop();
        _resize.Stop();
        _clock.Stop();
        ReleaseRenderer();
        _fallback = null;
        _scene = null;
    }

    private void UpdatePlayback(object? sender = null, EventArgs? e = null)
    {
        if (IsLoaded && IsVisible && _window is { IsActive: true, WindowState: not WindowState.Minimized } &&
            (bool)GetValue(SquareViewport.AnimateProperty) && (_renderer is not null || IsGalaxy))
        {
            _clock.Start();
            _timer.Start();
        }
        else
        {
            _clock.Stop();
            _timer.Stop();
        }
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SquareViewport.AnimateProperty) UpdatePlayback();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        QueueResize();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        QueueResize();
    }

    private void QueueResize()
    {
        _resize.Stop();
        if (_renderer is not null && IsVisible && !IsGalaxy) _resize.Start();
    }

    private void FitFrame(double? targetWidth = null)
    {
        _resize.Stop();
        if (_renderer is null) return;
        // Avoid blurring tiny stars a second time in WPF. Wait until a drag
        // settles before replacing the presentation bitmap, never the device.
        var pixels = (int)Math.Round((targetWidth ?? ActualWidth) * VisualTreeHelper.GetDpi(this).DpiScaleX);
        // The native star field is 2048 square. A large or high-DPI pane
        // should not magnify a 1024px intermediate. Keep smaller panes cheap.
        if (!IsGalaxy && pixels > _renderer.Size && _renderer.Size < 2048)
        {
            try { _renderer.Reserve(pixels <= 1536 ? 1536 : 2048); }
            catch (SharpDX.SharpDXException error)
            {
                Trace.TraceWarning("Keeping the smaller map surface: {0}", error.Message);
            }
        }
        var side = IsGalaxy || pixels < 1 ? _renderer.Size : Math.Min(pixels, _renderer.Size);
        if (_frame?.PixelWidth == side) return;
        _frame = new WriteableBitmap(side, side, 96, 96, PixelFormats.Bgr32, null);
        DrawFrame(this, EventArgs.Empty);
        InvalidateVisual();
    }

    // Keep drawing the current scene while a detached replacement is being built.
    // Same-sky selections and edits can keep the resident renderer and animation clock.
    internal async Task<Prepared?> PrepareAsync(Scene scene, CancellationToken token)
    {
        if (scene == _scene) return null;
        if (scene.Image is not BitmapSource { IsFrozen: true } bitmap) return new(scene);

        await Loading.WaitAsync(token);
        try
        {
            return await Task.Run(() =>
            {
                var reader = Materials.Value;
                token.ThrowIfCancellationRequested();
                var layers = reader.Layers(bitmap, scene.Kind, scene.Parameters, scene.Light);
                token.ThrowIfCancellationRequested();
                return new Prepared(scene, new MapSceneRenderer(1024, layers));
            }, token);
        }
        catch (Exception error) when (error is not OperationCanceledException and not OutOfMemoryException)
        {
            Trace.TraceWarning("LE1 map materials unavailable: {0}", error.Message);
            return new(scene, Fallback: await Task.Run(() => RemoveBlack(bitmap), token));
        }
        finally
        {
            Loading.Release();
        }
    }

    internal void PresentScene(Prepared? prepared, double targetWidth)
    {
        if (prepared is not null)
        {
            ReleaseScene();
            _scene = prepared.Scene;
            _renderer = prepared.Renderer;
            _fallback = prepared.Fallback;
            SetValue(HasSunPropertyKey, _renderer?.HasSun == true);
            InvalidateVisual();
            UpdatePlayback();
        }

        // The previous view can still be zoomed in when the new camera fits.
        // Use the arriving square's size for the very first post-processed frame.
        FitFrame(targetWidth);
    }

    private void DrawFrame(object? sender, EventArgs e)
    {
        if (_renderer is null)
        {
            InvalidateVisual();
            return;
        }

        try { _renderer.Draw((float)_clock.Elapsed.TotalSeconds, _frame!.PixelWidth, _present); }
        catch (Exception error) { UseStaticMap(error); }
    }

    private void ReleaseRenderer()
    {
        _renderer?.Dispose();
        _renderer = null;
        SetValue(HasSunPropertyKey, false);
        _frame = null;
    }

    private void UseStaticMap(Exception error)
    {
        Trace.TraceWarning("LE1 map renderer unavailable: {0}", error.Message);
        ReleaseRenderer();
        if (_scene?.Image is BitmapSource bitmap) _fallback = RemoveBlack(bitmap);
        UpdatePlayback();
        InvalidateVisual();
    }

    private void Present(IntPtr data, int stride)
    {
        var side = _frame!.PixelWidth;
        _frame.WritePixels(new Int32Rect(0, 0, side, side), data, checked(stride * side), stride);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_scene is null) return;
        var bounds = new Rect(RenderSize);
        if (_frame is not null)
        {
            dc.DrawImage(_frame, bounds);
            return;
        }

        dc.DrawRectangle(Stars, null, bounds);
        var image = _fallback ?? _scene.Image ?? (IsGalaxy ? FallbackGalaxy.Value : null);
        if (image is null) return;
        var rect = bounds;
        rect.Inflate(bounds.Width * (_scene.Scale - 1) / 2, bounds.Height * (_scene.Scale - 1) / 2);
        if (IsGalaxy)
            dc.PushTransform(new RotateTransform(_clock.Elapsed.TotalSeconds * 0.009 * 180 / Math.PI, rect.Width / 2, rect.Height / 2));
        dc.DrawImage(image, rect);
        if (IsGalaxy) dc.Pop();
    }

    // Software fallback for machines without D3D11. The maximum channel gives
    // coverage with the original RGB already premultiplied, removing the black
    // matte without desaturating the image or dropping dim nebula details.
    internal static BitmapSource RemoveBlack(BitmapSource source)
    {
        var surface = source.Format == PixelFormats.Bgr32 || source.Format == PixelFormats.Bgra32
            ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(surface.PixelWidth * 4);
        var pixels = GC.AllocateUninitializedArray<byte>(checked(surface.PixelHeight * stride));
        surface.CopyPixels(pixels, stride, 0);
        for (int i = 0; i < pixels.Length; i += 4)
            pixels[i + 3] = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
        var result = BitmapSource.Create(surface.PixelWidth, surface.PixelHeight, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        result.Freeze();
        return result;
    }

    private static Brush StarBrush()
    {
        var brush = new ImageBrush(MakeSky(false))
        {
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 768, 768),
            TileMode = TileMode.Tile
        };
        brush.Freeze();
        return brush;
    }

    // Two small cached bitmaps, independent of viewport resolution. No per-frame particle work.
    private static BitmapSource MakeSky(bool galaxy)
    {
        const int side = 768;
        var random = new Random(744);
        var pixels = new byte[side * side * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 6;
            pixels[i + 1] = 3;
            pixels[i + 2] = 1;
        }

        void Light(int x, int y, double intensity, bool warm = false)
        {
            if ((uint)x >= side || (uint)y >= side) return;
            int i = (x + y * side) * 4;
            pixels[i] = (byte)Math.Min(255, pixels[i] + intensity * (warm ? 0.56 : 1));
            pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + intensity * 0.78);
            pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + intensity * (warm ? 1 : 0.48));
        }

        if (galaxy)
        {
            for (int n = 0; n < 290000; n++)
            {
                double t = random.NextDouble();
                double a = n % 4 * Math.PI / 2 + 5 * Math.Sqrt(t) + random.NextDouble() * 0.34;
                double radius = t * 326;
                double dust = 12 + t * 38;
                var (sin, cos) = Math.SinCos(a);
                int x = (int)(side / 2 + radius * cos + dust * (random.NextDouble() + random.NextDouble() - 1));
                int y = (int)(side / 2 + radius * sin + dust * (random.NextDouble() + random.NextDouble() - 1));
                var brightness = Math.Pow(1 - t, 1.3) * 7;
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    Light(x + dx, y + dy, brightness / (1 + dx * dx + dy * dy), t < 0.14);
            }
        }

        for (int n = 0; n < 2200; n++)
        {
            int x = random.Next(side), y = random.Next(side);
            double brightness = 15 + 160 * Math.Pow(random.NextDouble(), 5);
            Light(x, y, brightness, n % 8 == 0);
            if (brightness < 140) continue;
            Light(x + 1, y, brightness / 4);
            Light(x - 1, y, brightness / 4);
            Light(x, y + 1, brightness / 4);
            Light(x, y - 1, brightness / 4);
        }

        var result = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgr32, null, pixels, side * 4);
        result.Freeze();
        return result;
    }
}
