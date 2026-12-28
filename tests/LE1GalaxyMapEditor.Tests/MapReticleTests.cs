using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LE1GalaxyMapEditor.Controls;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.ViewModels;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LE1GalaxyMapEditor.Tests;

[STATestClass]
public sealed class MapReticleTests
{
    [TestMethod, TestCategory("Wpf")]
    public void TargetTracksTheDisplayedLevelAndScale()
    {
        var cluster = new Cluster { RowId = 4, X = 0.75, Y = 0.25 };
        var system = new GalaxySystem { RowId = 9, ClusterRowId = 4, X = 0.2, Y = 0.8 };
        var planet = new Planet { SystemRowId = 9, X = 0.5, Y = 0.4 };
        var galaxyView = new GalaxyViewModel([], [], _ => { }, _ => { }, false, null);
        var clusterView = new ClusterViewModel(cluster, [], _ => { }, _ => { }, null);
        var systemView = new SystemViewModel(system, [], _ => { });
        var size = new Size(400, 400);
        Assert.AreEqual(new Point(300, 100), MapReticle.Position(galaxyView, cluster, size));
        Assert.AreEqual(new Point(80, 320), MapReticle.Position(clusterView, system, size));
        Assert.AreEqual(new Point(200, 160), MapReticle.Position(systemView, planet, size));
        Assert.AreEqual(new Point(400, 320), MapReticle.Position(systemView, planet, new Size(800, 800)));
        Assert.IsNull(MapReticle.Position(clusterView, cluster, size));
        Assert.IsNull(MapReticle.Position(systemView, system, size));
        planet.SystemRowId++;
        Assert.IsNull(MapReticle.Position(systemView, planet, size));
    }

    [TestMethod, TestCategory("Wpf")]
    public void ReticleLeavesTheCentreClearAndDoesNotInterceptMapClicks()
    {
        var planet = new Planet { SystemRowId = 7, X = 0.25, Y = 0.75 };
        using var selected = new HierarchyNodeViewModel(planet, _ => { }) { IsSelected = true };
        var layer = new MapReticle
        {
            DataContext = new SystemViewModel(new GalaxySystem { RowId = 7 }, [selected], _ => { }),
            Selection = selected
        };
        var size = new Size(200, 200);
        layer.Measure(size);
        layer.Arrange(new Rect(size));
        var bitmap = new RenderTargetBitmap(200, 200, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(layer);
        var pixels = new byte[200 * 200 * 4];
        bitmap.CopyPixels(pixels, 200 * 4, 0);
        byte Alpha(int x, int y) => pixels[(y * 200 + x) * 4 + 3];
        Assert.AreEqual((byte)0, Alpha(50, 150));
        Assert.AreEqual((byte)0, Alpha(100, 100));
        Assert.IsGreaterThan((byte)0, Alpha(50, 20));
        Assert.IsGreaterThan((byte)0, Alpha(120, 150));
        Assert.IsFalse(layer.IsHitTestVisible);
    }
}
