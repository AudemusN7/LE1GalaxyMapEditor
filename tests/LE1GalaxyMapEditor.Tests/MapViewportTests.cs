using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LE1GalaxyMapEditor.Controls;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.ViewModels;
using LegendaryExplorerCore.GameFilesystem;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class MapViewportTests
{
    [TestMethod, TestCategory("Wpf")]
    public void PointerAndDragCoordinatesStayRegisteredThroughZoomAndFit()
    {
        var square = new Grid();
        var viewport = new SquareViewport { Child = square };
        var size = new Size(900, 600);
        var pointer = new Point(510, 240);

        Point Coordinates()
        {
            viewport.Measure(size);
            viewport.Arrange(new Rect(size));
            var local = viewport.TranslatePoint(pointer, square);
            return CoordinateGridLayer.NormalizePosition(local, square.RenderSize);
        }

        var before = Coordinates();
        Assert.AreEqual(new Point(0.6, 0.4), before);
        viewport.ZoomAt(pointer, 1.2);
        Assert.AreEqual(0d, (before - Coordinates()).Length, 0.000001);
        viewport.ZoomAt(pointer, 2 / 1.2);
        Assert.AreEqual(0d, (before - Coordinates()).Length, 0.000001);
        Assert.AreEqual(1200d, square.ActualWidth);
        var moved = viewport.TranslatePoint(pointer + new Vector(12, 24), square);
        Assert.AreEqual(new Point(0.61, 0.42), CoordinateGridLayer.RoundNormalizedPosition(
            CoordinateGridLayer.NormalizePosition(moved, square.RenderSize)));

        viewport.Fit();
        Assert.AreEqual(before, Coordinates());
        Assert.AreEqual(600d, square.ActualWidth);
    }

    [TestMethod, TestCategory("Wpf")]
    public void MapEditsKeepTheCameraButChangingDestinationsFitsTheNewView()
    {
        static SystemViewModel SystemView(int id) => new(new GalaxySystem { RowId = id }, [], _ => { });
        var viewport = new SquareViewport { Child = new Grid(), Scene = SystemView(4) };
        viewport.Measure(new Size(600, 600));
        viewport.Arrange(new Rect(0, 0, 600, 600));
        viewport.ZoomAt(new Point(150, 250), 2);

        viewport.Scene = SystemView(4);
        Assert.AreEqual(2d, viewport.Zoom);
        viewport.Scene = SystemView(5);
        Assert.AreEqual(1d, viewport.Zoom);
    }

    [TestMethod, TestCategory("Wpf")]
    public void MapNavigationKeepsTheLastFrameUntilTheLatestDestinationIsReady()
    {
        using var editor = new MainViewModel(new CsvGalaxyMapLoader());
        using var earth = new HierarchyNodeViewModel(new Planet { RowId = 6 }, _ => { });
        var texture = new DrawingImage();
        earth.PlanetThumbnail = earth.HorizonPreview = texture;
        var sol = new SystemViewModel(new GalaxySystem { RowId = 4 }, [earth], _ => { });
        var cluster = new ClusterViewModel(new Cluster { RowId = 3 }, [], _ => { }, _ => { }, null);
        var galaxy = new GalaxyViewModel([], [], _ => { }, _ => { }, false, null);
        var viewport = new SquareViewport { Child = new Grid(), Scene = sol };
        viewport.Measure(new Size(900, 600));
        viewport.Arrange(new Rect(0, 0, 900, 600));
        viewport.StepZoom(2);

        viewport.ShowScene(editor, cluster, showSurfaces: true);
        viewport.ShowScene(editor, galaxy, showSurfaces: true);
        Assert.AreSame(sol, viewport.Scene);
        Assert.AreSame(texture, earth.PlanetThumbnail);
        Assert.AreSame(texture, earth.HorizonPreview);
        Assert.IsGreaterThan(1d, viewport.Zoom);
        Assert.IsFalse(viewport.IsEnabled, "The departing scene cannot accept edits.");

        // No game textures in this scene. The software fallback must still publish.
        viewport.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Assert.AreSame(galaxy, viewport.Scene);
        Assert.AreEqual(1d, viewport.Zoom);
        Assert.IsTrue(viewport.IsEnabled);
        Assert.IsNull(earth.PlanetThumbnail);
        Assert.IsNull(earth.HorizonPreview);

        viewport.ShowScene(editor, cluster, showSurfaces: false);
        viewport.CancelTransition();
        viewport.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        Assert.AreSame(galaxy, viewport.Scene, "Leaving the map cancels the pending switch.");
        Assert.IsTrue(viewport.IsEnabled);
    }

    [TestMethod, TestCategory("Pcc")]
    public void SolFirstAppearsWithItsSunAndPlanetSurfacesTogether()
    {
        LegendaryExplorerCoreService.Initialize(TaskScheduler.Default);
        if (LE1Directory.CookedPCPath is not { } root ||
            !File.Exists(Path.Combine(root, "BIOA_NOR10_03_GM_LAY.pcc")) || RenderCapability.Tier == 0)
            Assert.Inconclusive("This check needs the installed LE1 map and a hardware rendering device.");

        using var editor = new MainViewModel(new CsvGalaxyMapLoader());
        Assert.IsTrue(editor.LoadBuiltIn());
        Assert.IsTrue(editor.ShowOnMap(new(GalaxyMapTable.Planet, 6)));
        var sol = (SystemViewModel)editor.CurrentViewModel!;
        var earth = sol.Planets.Single(node => node.Item.RowId == 6);
        var viewport = new SquareViewport { Animate = false };
        viewport.Child = viewport.Backdrop;
        viewport.Measure(new Size(600, 600));
        viewport.Arrange(new Rect(0, 0, 600, 600));
        var published = DependencyPropertyDescriptor.FromProperty(SquareViewport.SceneProperty, typeof(SquareViewport));
        var wait = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timeout.Tick += (_, _) => wait.Continue = false;
        bool completeAtPublish = false;
        void OnPublished(object? sender, EventArgs args)
        {
            completeAtPublish = viewport.Backdrop.HasSun && earth.PlanetThumbnail is not null && earth.HorizonPreview is not null;
            wait.Continue = false;
        }
        published.AddValueChanged(viewport, OnPublished);
        try
        {
            timeout.Start();
            viewport.ShowScene(editor, sol, showSurfaces: true);
            Dispatcher.PushFrame(wait);
            Assert.AreSame(sol, viewport.Scene);
            Assert.IsTrue(completeAtPublish, "The map switched before the sun and Earth previews were ready.");
            viewport.ShowScene(editor, sol, showSurfaces: false);
            viewport.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Assert.IsNull(earth.PlanetThumbnail);
            Assert.IsTrue(viewport.Backdrop.HasSun);
        }
        finally
        {
            timeout.Stop();
            published.RemoveValueChanged(viewport, OnPublished);
            viewport.CancelTransition();
            viewport.Backdrop.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        }
    }

    [TestMethod, TestCategory("Wpf")]
    [DataRow(95)]
    [DataRow(590)]
    public void SelectionAndLabelVisibilityKeepTheRenderedNameAndMarkerFixed(int x)
    {
        using var node = new HierarchyNodeViewModel(new GalaxySystem { RowId = 12 }, _ => { });
        var marker = new MapMarker { DataContext = node, Title = "Matano", Detail = "#12 · GALAXY_EXPANDED" };
        var size = new Size(680, 680);
        var centre = new Point(x, 310);
        Rect Arrange()
        {
            marker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var anchor = new MapLabelLayout.Anchor(centre, marker.Radius(size.Width), marker.DesiredSize);
            var label = MapLabelLayout.Arrange(size, [anchor])[0];
            marker.Place(anchor, label, new Rect(size));
            Assert.AreEqual(centre.Y, label.Top + label.Height / 2, 0.001);
            Assert.IsTrue(label.Left > centre.X + anchor.Radius || label.Right < centre.X - anchor.Radius);
            Assert.AreSame(marker, Hit(centre));
            return label;
        }

        DependencyObject? Hit(Point point) =>
            VisualTreeHelper.HitTest(marker, point - VisualTreeHelper.GetOffset(marker))?.VisualHit;

        static IEnumerable<Drawing> Parts(Drawing drawing)
        {
            if (drawing is DrawingGroup group)
            {
                foreach (var child in group.Children)
                foreach (var part in Parts(child)) yield return part;
            }
            else yield return drawing;
        }

        Rect RenderedName()
        {
            var drawing = Parts(VisualTreeHelper.GetDrawing(marker)!).ToArray();
            var name = drawing.OfType<GlyphRunDrawing>()
                .Single(d => new string(d.GlyphRun.Characters.ToArray()).Trim() == marker.Title);
            var bounds = name.Bounds;
            bounds.Offset(VisualTreeHelper.GetOffset(marker));
            var rings = drawing.OfType<GeometryDrawing>().Select(d => d.Geometry)
                .OfType<EllipseGeometry>().Where(e => e.RadiusX > 2).ToArray();
            Assert.IsNotEmpty(rings);
            foreach (var ring in rings) Assert.AreEqual(ring.RadiusX, ring.RadiusY);
            return bounds;
        }

        var normal = Arrange();
        var name = RenderedName();
        var point = new Point(normal.Left + 20, normal.Top + 5);
        Assert.AreSame(marker, Hit(point));
        marker.SetValue(SquareViewport.ShowLabelsProperty, false);
        Assert.AreEqual(normal, Arrange());
        Assert.IsNull(Hit(point));

        marker.IsSelected = true;
        Assert.AreEqual(normal, Arrange());
        Assert.AreEqual(name, RenderedName());
        Assert.AreSame(marker, Hit(point));
        var detail = new Point(point.X, normal.Bottom + 6);
        Assert.AreSame(marker, Hit(detail));
        marker.SetValue(SquareViewport.ShowLabelsProperty, true);
        Assert.AreEqual(normal, Arrange());
        Assert.AreEqual(name, RenderedName());
        marker.IsSelected = false;
        Assert.AreEqual(normal, Arrange());
        Assert.AreEqual(name, RenderedName());
        Assert.IsNull(Hit(detail));
    }

    [TestMethod, TestCategory("Wpf")]
    public void SolNamesLeaveRoomForBothUranusAndMarsAtNormalSize()
    {
        var map = new Size(659, 659);
        var sol = new CsvGalaxyMapLoader().LoadBuiltIn().Planets.Where(p => p.SystemRowId == 4).ToList();
        var anchors = sol.Select(planet =>
        {
            using var node = new HierarchyNodeViewModel(planet, _ => { });
            var marker = new MapMarker { DataContext = node, Title = node.DisplayName, SourceScale = planet.Scale };
            marker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return new MapLabelLayout.Anchor(new Point(planet.X * map.Width, planet.Y * map.Height),
                marker.Radius(map.Width), marker.DesiredSize);
        }).ToArray();
        var labels = MapLabelLayout.Arrange(map, anchors);
        var mars = sol.FindIndex(p => p.RowId == 7);
        var uranus = sol.FindIndex(p => p.RowId == 10);
        Assert.IsFalse(labels[mars].IntersectsWith(labels[uranus]));
        Assert.AreEqual(anchors[mars].Label.Width, labels[mars].Width);
        Assert.AreEqual(anchors[uranus].Label.Width, labels[uranus].Width);
    }

    [TestMethod, TestCategory("Wpf")]
    [DataRow(659)]
    [DataRow(425)]
    public void DenseGalaxyNamesStayBesideTheirMarkersAndNeverJumpOnSelection(int side)
    {
        var document = new CsvGalaxyMapLoader().LoadBuiltIn();
        var map = new Size(side, side);
        var scene = new GalaxyViewModel([], document.Relays, _ => { }, _ => { }, false, null);
        var markers = document.Clusters.Select(cluster =>
        {
            using var node = new HierarchyNodeViewModel(cluster, _ => { });
            return new MapMarker
            {
                DataContext = node, Title = node.DisplayName,
                Detail = $"#{node.Item.RowId} · {node.ModuleCaption}"
            };
        }).ToArray();

        Rect[] Arrange()
        {
            var anchors = markers.Select((marker, index) =>
            {
                var cluster = document.Clusters[index];
                marker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return new MapLabelLayout.Anchor(new Point(cluster.X * side, cluster.Y * side),
                    marker.Radius(side), marker.DesiredSize);
            }).ToArray();
            var labels = MapLabelLayout.Arrange(map, anchors, scene);
            for (int i = 0; i < labels.Length; i++)
            {
                var label = labels[i];
                var anchor = anchors[i];
                Assert.IsTrue(new Rect(map).Contains(label));
                if (side == 659 && document.Clusters[i].RowId == 12)
                    Assert.IsFalse(anchors.Any(a => label.Contains(a.Centre)), "Voyager hides a nearby ring.");
                Assert.AreEqual(anchor.Centre.Y, label.Top + label.Height / 2, 0.001);
                Assert.IsTrue(label.Right < anchor.Centre.X - anchor.Radius || label.Left > anchor.Centre.X + anchor.Radius);
            }
            return labels;
        }

        var original = Arrange();
        foreach (var marker in markers)
        {
            marker.IsSelected = true;
            CollectionAssert.AreEqual(original, Arrange());
            marker.IsSelected = false;
        }
    }
}
