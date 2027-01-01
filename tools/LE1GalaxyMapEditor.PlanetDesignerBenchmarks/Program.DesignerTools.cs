using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LE1GalaxyMapEditor.Views;

namespace LE1GalaxyMapEditor.PlanetDesignerBenchmarks;

internal static partial class Program
{
    private static void CheckDesignerTools()
    {
        var app = new App(launchEditor: false) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        using var editor = new MainViewModel(new CsvGalaxyMapLoader());
        Require(editor.LoadBuiltIn(), "BASEGAME must load before exercising the Designer.");
        var planets = editor.Document!.Planets.Where(PlanetAppearanceCodec.IsAppearanceCapable).ToArray();
        var earth = planets.Single(planet => planet.NameText == "Earth");
        var designer = editor.CreatePlanetDesigner(earth.Key);

        // Replace only the list in this window. Never create, delete or overwrite a personal template.
        designer.PersonalTemplates.Clear();
        foreach (var planet in planets.Take(20))
        {
            var appearance = PlanetAppearanceCodec.Decode(planet);
            designer.PersonalTemplates.Add(new(planet.NameText, "In-memory specimen", DateTimeOffset.UtcNow, appearance.Values));
        }
        var broken = PlanetAppearanceCodec.Decode(earth);
        broken["Normal_Map"] = "MissingPackage.GXM_PlanetNormal01";
        designer.PersonalTemplates.Add(new("Broken sampler", "", DateTimeOffset.UtcNow, broken.Values));

        var window = new PlanetDesignerWindow(designer);
        var list = (ListBox)window.FindName("TemplateList");
        var preview = (PlanetPreviewPane)window.FindName("Preview");
        var frame = (Grid)preview.FindName("Frame");
        var globe = (ToggleButton)preview.FindName("Globe");
        var timeout = TimeSpan.FromSeconds(20);
        var start = Stopwatch.GetTimestamp();
        window.Show();
        window.Activate();
        try
        {
            Image? Thumbnail(int index) =>
                list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item ? FindVisual<Image>(item) : null;
            Require(PumpDispatcherUntil(() => Thumbnail(0)?.Source is BitmapSource && Thumbnail(1)?.Source is BitmapSource, timeout),
                "Visible game-crop thumbnails did not resolve. Check the installed LE1 resources.");
            Console.WriteLine($"First two templates after Show: {ElapsedMilliseconds(start):N0} ms");
            Require(!designer.IsDirty, "Rendering a template must not change the draft.");
            var first = Thumbnail(0)!.Source;
            var last = list.Items.Count - 1;
            Require(Thumbnail(last) is null, "Off-screen thumbnails must remain virtualised.");

            CheckRenderPassMenu((ComboBox)preview.FindName("Channels"), timeout);
            CheckBoundSelection((Panel)window.Content, timeout);

            void PressFrame() => frame.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            void SetGlobe(bool value)
            {
                globe.IsChecked = value;
                globe.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }

            PressFrame();
            Require(!frame.IsMouseCaptured, "Dragging the game crop must not start an orbit.");
            SetGlobe(true);
            PressFrame();
            Require(frame.IsMouseCaptured, "Dragging the globe must start an orbit.");
            SetGlobe(false);
            Require(!frame.IsMouseCaptured, "Leaving Globe must release the drag.");
            Console.WriteLine("Orbit is exclusive to Globe and releases on mode change.");

            list.ScrollIntoView(designer.PersonalTemplates[last]);
            Require(PumpDispatcherUntil(() => Thumbnail(last) is { Source: null, Tag: "Unavailable" }, timeout),
                "A missing sampler must not show a guessed or recycled thumbnail.");
            list.ScrollIntoView(designer.PersonalTemplates[0]);
            Require(PumpDispatcherUntil(() => ReferenceEquals(first, Thumbnail(0)?.Source), timeout),
                "A round trip through the list must recover its cached template frame.");
            Require(!designer.IsDirty && !editor.HasPendingChanges, "Browsing templates must leave both histories untouched.");
            Console.WriteLine("Visible, missing, recycled and cached template cases passed.");
        }
        finally
        {
            if (frame.IsMouseCaptured) frame.ReleaseMouseCapture();
            designer.ResetDraft();
            window.Close();
            app.Shutdown();
        }
    }

    private static void CheckRenderPassMenu(ComboBox channels, TimeSpan timeout)
    {
        // Reading ComboBoxItem.Content misses a broken template. Check what the open popup actually draws.
        string[] expected = ["Rendered", "Albedo", "Normals", "Emission", "Clouds", "Land mask"];
        string? Label(int index) =>
            channels.ItemContainerGenerator.ContainerFromIndex(index) is ComboBoxItem row
                ? FindVisual<TextBlock>(row)?.Text : null;

        channels.IsDropDownOpen = true;
        try
        {
            Require(PumpDispatcherUntil(() => !string.IsNullOrEmpty(Label(expected.Length - 1)), timeout),
                "The render pass popup did not display all its rows.");
            var labels = Enumerable.Range(0, channels.Items.Count).Select(Label).ToArray();
            Require(labels.SequenceEqual(expected), $"Wrong render pass labels before selection: {string.Join(", ", labels)}");
        }
        finally
        {
            channels.IsDropDownOpen = false;
        }
        channels.SelectedIndex = expected.Length - 1;
        Require(channels.SelectedValue is PlanetPreviewChannel.LandMask &&
                PumpDispatcherUntil(() => FindVisual<TextBlock>(channels)?.Text == "Land mask", timeout),
            "Choosing Land mask must select the matching channel and keep its label.");
        channels.SelectedIndex = 0;
        Console.WriteLine("Render pass labels passed in the open menu and after selection.");
    }

    private static void CheckBoundSelection(Panel host, TimeSpan timeout)
    {
        // The shared style must also respect DisplayMemberPath when the selected object has its own ToString().
        var choice = new ComboBox
        {
            IsHitTestVisible = false, Opacity = 0, Width = 180, Height = 30,
            ItemsSource = new[] { new { Value = 2, Label = "Always hidden" } },
            DisplayMemberPath = "Label",
            SelectedIndex = 0
        };
        host.Children.Add(choice);
        try
        {
            Require(PumpDispatcherUntil(() => FindVisual<TextBlock>(choice)?.Text == "Always hidden", timeout),
                "A collapsed dropdown must respect DisplayMemberPath.");
        }
        finally
        {
            host.Children.Remove(choice);
        }
    }

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) return match;
            if (FindVisual<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
