using System.Windows;
using LE1GalaxyMapEditor.ViewModels;

namespace LE1GalaxyMapEditor.Controls;

/// <summary>
/// A name stays level with its 2DA marker. Selection, hover, details and the
/// label toggle only change the drawing and never participate in placement.
/// </summary>
internal static class MapLabelLayout
{
    internal readonly record struct Anchor(Point Centre, double Radius, Size Label);

    internal static Rect[] Arrange(Size map, Anchor[] anchors, MapViewModelBase? scene = null, Rect viewport = default)
    {
        var bounds = viewport.Width > 0 && viewport.Height > 0 ? viewport : new Rect(map);
        var labels = new Rect[anchors.Length];
        Array.Fill(labels, Rect.Empty);
        var obstacles = new Rect[anchors.Length];
        var sun = scene is SystemViewModel { UsesNebulaBackground: false }
            ? new Rect(map.Width / 2 - 17, map.Height / 2 - 17, 34, 34)
            : Rect.Empty;
        for (int i = 0; i < anchors.Length; i++)
        {
            var p = anchors[i].Centre;
            var r = anchors[i].Radius + 3;
            obstacles[i] = new Rect(p.X - r, p.Y - r, 2 * r, 2 * r);
        }

        // Revisit the earlier names once their neighbours have chosen sides.
        // Prefer a local overlap to detaching a name from its marker.
        for (int pass = 0; pass < 2; pass++)
        for (int n = 0; n < anchors.Length; n++)
        {
            int i = pass == 0 ? n : anchors.Length - 1 - n;
            var (p, radius, size) = anchors[i];
            if (!bounds.Contains(p) || size.IsEmpty) continue;
            var gap = Math.Max(18, radius + 5);
            var room = Math.Max(p.X - bounds.Left, bounds.Right - p.X) - gap - 3;
            if (room < 28) continue;
            var fullWidth = Math.Min(size.Width, room);
            var top = p.Y - size.Height / 2;
            double best = double.PositiveInfinity;
            for (int side = 1; side >= -1; side -= 2)
            {
                var space = (side > 0 ? bounds.Right - p.X : p.X - bounds.Left) - 3;
                var width = Math.Min(fullWidth, space - gap);
                if (width < Math.Min(fullWidth, 54)) continue;
                var preferred = Math.Max(gap, Math.Min(gap + 14, space - width));
                Try(preferred, width, 0);
                if (preferred > gap) Try(gap, width, 1);
                if (space >= gap + 32 + width) Try(gap + 32, width, 3);

                // When the only full-width position would cover another
                // marker, try fitting between the two rings before overlapping.
                if (best > 100)
                {
                    foreach (var obstacle in obstacles)
                    {
                        if (obstacle.Bottom < top || obstacle.Top > top + size.Height) continue;
                        var free = (side > 0 ? obstacle.Left - p.X : p.X - obstacle.Right) - gap - 2;
                        if (free >= 54 && free < width) Try(gap, free, 5);
                    }
                }

                void Try(double distance, double width, double cost)
                {
                    // A little overlap is preferable to shortening a name,
                    // but an obscured marker is hard to select or drag.
                    if (width < fullWidth) cost += 3500 + 6 * (fullWidth - width);
                    if (cost >= best) return;
                    var x = side > 0 ? p.X + distance : p.X - distance - width;
                    var candidate = new Rect(x, top, width, size.Height);
                    var padded = Rect.Inflate(candidate, 1, 1);
                    cost += 8 * Overlap(padded, sun);
                    for (int j = 0; j < anchors.Length && cost < best; j++)
                    {
                        if (j == i) continue;
                        if (candidate.Contains(anchors[j].Centre)) cost += 10000;
                        cost += 6 * Overlap(padded, obstacles[j]) + Overlap(padded, labels[j]);
                    }
                    if (cost >= best) return;
                    best = cost;
                    labels[i] = candidate;
                }
            }
        }
        return labels;
    }

    internal static Rect DetailPanel(Rect label, Point centre, Size detail, Rect bounds)
    {
        if (label.IsEmpty || detail.IsEmpty) return Rect.Empty;
        var left = label.Right <= centre.X;
        var space = left ? label.Right - bounds.Left - 3 : bounds.Right - label.Left - 3;
        var width = Math.Min(Math.Max(label.Width, detail.Width), space);
        if (width < 28) return Rect.Empty;
        var top = label.Bottom + detail.Height <= bounds.Bottom - 2 ? label.Bottom : label.Top - detail.Height;
        return new Rect(left ? label.Right - width : label.Left, top, width, detail.Height);
    }

    private static double Overlap(Rect a, Rect b)
    {
        if (!a.IntersectsWith(b)) return 0;
        var overlap = Rect.Intersect(a, b);
        return 3 + overlap.Width * overlap.Height;
    }
}
