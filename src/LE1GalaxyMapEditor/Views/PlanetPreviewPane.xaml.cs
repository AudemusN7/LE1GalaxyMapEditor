using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LE1GalaxyMapEditor.Rendering;

namespace LE1GalaxyMapEditor.Views;

public partial class PlanetPreviewPane : UserControl
{
    private Point _dragStart;
    private float _yaw;
    private float _pitch;
    private float _zoom = 1;
    private double _split = 0.5;

    public PlanetPreviewPane()
    {
        InitializeComponent();
    }

    private PlanetPreviewOptions Options => _model.CreatePreviewOptions() with
    {
        Channel = Channels.SelectedValue is PlanetPreviewChannel channel ? channel : PlanetPreviewChannel.Beauty,
        Globe = Globe.IsChecked == true,
        Zoom = _zoom,
        Yaw = Globe.IsChecked == true ? _yaw : 0,
        Pitch = Globe.IsChecked == true ? _pitch : 0
    };

    private bool Comparing => Compare.IsChecked == true;

    internal void ToggleComparison()
    {
        Compare.IsChecked = !Comparing;
        UpdateComparison();
    }

    private void Compare_OnClick(object sender, RoutedEventArgs e) => UpdateComparison();

    private void UpdateComparison()
    {
        Pause.IsEnabled = Speed.IsEnabled = !Comparing;
        UpdatePauseIcon();
        if (!Comparing)
        {
            Comparison.Visibility = Visibility.Collapsed;
            OriginalImage.Source = null;
            _originalBitmap = null;
        }

        InvalidateReference();
        UpdatePlayback();
        SchedulePreview();
    }

    private void Channels_OnChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_model is null) return;
        Effects.IsEnabled = Options.Channel == PlanetPreviewChannel.Beauty;
        UpdatePlayback();
        SchedulePreview();
    }

    internal bool AnimationPaused
    {
        get => Pause.IsChecked == true;
        set
        {
            Pause.IsChecked = value;
            UpdatePauseIcon();
        }
    }

    private void UpdatePauseIcon() => Pause.Content = Comparing || AnimationPaused ? "\uE768" : "\uE769";

    private void Pause_OnClick(object sender, RoutedEventArgs e)
    {
        UpdatePauseIcon();
        UpdatePlayback();
    }

    private void ResetClouds_OnClick(object sender, RoutedEventArgs e)
    {
        _time = 0;
        _clock.Reset();
        UpdatePlayback();
        InvalidateReference();
        SchedulePreview();
    }

    private void Globe_OnClick(object sender, RoutedEventArgs e) => ResetCamera();

    private void ResetView_OnClick(object sender, RoutedEventArgs e)
    {
        Globe.IsChecked = false;
        ResetCamera();
    }

    private void ResetCamera()
    {
        if (Frame.IsMouseCaptured) Frame.ReleaseMouseCapture();
        _yaw = _pitch = 0;
        _zoom = 1;
        ZoomLabel.Text = "100%";
        SchedulePreview();
    }

    private void Frame_OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ResetView_OnClick(sender, e);
        }
        else if (Globe.IsChecked == true)
        {
            _dragStart = e.GetPosition(Frame);
            Frame.CaptureMouse();
        }
        else return;
        e.Handled = true;
    }

    private void Frame_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (Globe.IsChecked != true || !Frame.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var position = e.GetPosition(Frame);
        var delta = (position - _dragStart) * (130 / Math.Max(1, Frame.ActualHeight * _zoom));
        _dragStart = position;
        _yaw = (_yaw + (float)delta.X) % 360;
        _pitch = Math.Clamp(_pitch + (float)delta.Y, -89, 89);
        SchedulePreview();
    }

    private void Frame_OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (Frame.IsMouseCaptured) Frame.ReleaseMouseCapture();
    }

    private void Frame_OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _zoom = Math.Clamp(_zoom * MathF.Pow(1.12f, e.Delta / 120f), 1, 5);
        ZoomLabel.Text = $"{_zoom * 100:0}%";
        SchedulePreview();
        e.Handled = true;
    }

    private void Divider_OnDragDelta(object sender, DragDeltaEventArgs e)
    {
        _split = Math.Clamp(Mouse.GetPosition(Frame).X / Math.Max(1, Frame.Width), 0.025, 0.975);
        PositionDivider();
    }

    // Dragging the split only moves a WPF clip. Neither GPU image changes.
    private void PositionDivider()
    {
        var x = Frame.Width * _split;
        Divider.Margin = new Thickness(x - Divider.Width / 2, 0, 0, 0);
        OriginalImage.Clip = new RectangleGeometry(new Rect(0, 0, x, Frame.Height));
    }

    private void PreviewHost_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var unit = Math.Min(e.NewSize.Width / 16, e.NewSize.Height / 9);
        Frame.Width = unit * 16;
        Frame.Height = unit * 9;
        PositionDivider();
        ScheduleResize();
    }
}
