using System.Windows;
using System.Windows.Controls;
using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Controls;

public partial class ReservationGrid : UserControl
{
    public ReservationGrid() => InitializeComponent();

    internal void SetRanges(ModuleIdReservations ranges, bool readOnly = false)
    {
        LabelWidth.Width = new GridLength(readOnly ? 145 : 130);
        Set(ClusterStartBox, ClusterEndBox, ranges.Cluster);
        Set(SystemStartBox, SystemEndBox, ranges.System);
        Set(PlanetStartBox, PlanetEndBox, ranges.Planet);
        Set(MapStartBox, MapEndBox, ranges.Map);
        Set(RelayStartBox, RelayEndBox, ranges.Relay);

        void Set(TextBox start, TextBox end, RowIdRange? range)
        {
            start.IsReadOnly = end.IsReadOnly = readOnly;
            start.Text = range?.Start.ToString() ?? string.Empty;
            end.Text = range?.End.ToString() ?? string.Empty;
        }
    }

    internal ModuleIdReservations ReadRanges() => new(
        ReadRange("Cluster", ClusterStartBox, ClusterEndBox),
        ReadRange("System", SystemStartBox, SystemEndBox),
        ReadRange("Planet", PlanetStartBox, PlanetEndBox),
        ReadRange("Map", MapStartBox, MapEndBox),
        ReadRange("Relay", RelayStartBox, RelayEndBox));

    private static RowIdRange? ReadRange(string table, TextBox startBox, TextBox endBox)
    {
        var startText = startBox.Text.Trim();
        var endText = endBox.Text.Trim();
        if (startText.Length == 0 && endText.Length == 0)
        {
            return null;
        }

        if (!int.TryParse(startText, out var start) || !int.TryParse(endText, out var end) || start < 0 || end < start)
        {
            throw new InvalidOperationException($"Enter a valid inclusive {table} row range.");
        }

        return new RowIdRange(start, end);
    }
}
