using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    public HierarchyNodeViewModel? SelectedNode =>
        _navigation.SelectedKey is { } key && _navigation.TryGetNode(key, out var node) ? node : null;

    public bool IsInspectingLowerLayer => RowInstanceTabs.Any(tab => tab.IsSelected && !tab.IsEffective);
    internal event Action? MapNamesChanged;

    private void RefreshMapNames()
    {
        if (Document is not { } document || Workspace is not { } workspace) return;
        var namesChanged = false;

        void Refresh(GalaxyMapMarker marker, GalaxyMapMarker? previous = null)
        {
            var locale = ResolveTlkLocale(marker.Origin?.Module ?? GalaxyMapModule.BaseGame);
            var name = _tlkService.MapName(locale, marker.Name);
            namesChanged |= (previous ?? marker).TlkName != name;
            marker.TlkName = name;
        }

        // The map uses the merged rows, while Inspector tabs and Designer presets
        // can display any version of the same row, including a different StrRef.
        foreach (var marker in document.Clusters.Cast<GalaxyMapMarker>().Concat(document.Systems).Concat(document.Planets))
        {
            Refresh(marker, _navigation.Document?.Resolve(marker.Key) as GalaxyMapMarker);
            foreach (var instance in workspace.GetOverrideChain(marker.Key))
                if (instance is GalaxyMapMarker source) Refresh(source);
        }

        if (!namesChanged) return;
        if (!string.IsNullOrWhiteSpace(HierarchySearch)) ApplyHierarchySearch();
        MapNamesChanged?.Invoke();
    }

    public bool CanDesignInspectedPlanet => Workspace is not null && Inspector.InspectedRow is Planet planet &&
        Services.PlanetAppearanceCodec.IsAppearanceCapable(planet);

    internal void DesignInspectedPlanet()
    {
        if (CanDesignInspectedPlanet && Inspector.InspectedRow is Planet planet) RequestPlanetDesigner(planet);
    }

    internal void DesignSelection(GalaxyMapRowKey? tableSelection)
    {
        if (Workspace is null) return;
        var selected = Inspector.InspectedRow as Planet;
        if (IsTableViewVisible)
            selected = tableSelection is { Table: GalaxyMapTable.Planet } key ? Workspace.Resolve(key) as Planet : null;
        if (selected is not null && Services.PlanetAppearanceCodec.IsAppearanceCapable(selected))
        {
            RequestPlanetDesigner(selected);
            return;
        }

        // Earth is Planet row 6 in LE1, independent of locale or an edited display name.
        var earth = new GalaxyMapRowKey(GalaxyMapTable.Planet, 6);
        if (Workspace.Resolve(earth) is Planet effective && Services.PlanetAppearanceCodec.IsAppearanceCapable(effective))
            RequestPlanetDesigner(effective);
        else if (ResolvePlanetForDesigner(earth, GalaxyMapModule.BaseGameTag) is { } original)
            RequestPlanetDesigner(original);
        else
            Fail("Select a planet to open Planet Designer. Earth is unavailable in this workspace.");
    }

    public TableRowViewModel? ShowTable(GalaxyMapTable table, int? rowId = null)
    {
        if (!HasDocument || HasActiveCoordinateDrag) return null;
        if (IsAddingRelay) CancelRelayCreation();
        TableViewer.ResetFilter();
        TableViewer.SelectedTable = table;
        TableViewer.RefreshIfNeeded();
        IsTableViewVisible = true;
        return rowId.HasValue ? TableViewer.Rows.FirstOrDefault(row => row.Key.RowId == rowId) : null;
    }

    // Use table + row identity throughout. A shared Map or a Relay has no
    // unique planet to select, so retain the requested row in the inspector.
    public bool ShowOnMap(GalaxyMapRowKey key)
    {
        if (Document is null || HasActiveCoordinateDrag || !Enum.IsDefined(key.Table)) return false;
        var row = (Workspace?.EffectiveDocument ?? Document).Resolve(key);
        if (row is null) return false;
        if (IsAddingRelay) CancelRelayCreation();
        HierarchySearch = string.Empty;
        IsTableViewVisible = false;
        IsDiagnosticsPanelOpen = false;
        if (_navigation.TrySelect(key)) return true;
        if (row is PlotPlanetEntry && _navigation.TrySelect(new(GalaxyMapTable.Planet, key.RowId))) return true;
        if (row is MapEntry)
        {
            var planets = Document.Planets.Where(planet => planet.LinkedMap?.RowId == key.RowId).Take(2).ToArray();
            if (planets.Length == 1 && _navigation.TrySelect(planets[0].Key)) return true;
        }
        _navigation.InspectStandalone(row);
        return true;
    }

    public IEnumerable<NavigationResult> NavigationResults()
    {
        if (Document is not { } document) yield break;
        foreach (var row in document.Clusters.Cast<GalaxyMapRow>().Concat(document.Systems)
                     .Concat(document.Planets).Concat(document.Relays).Concat(document.Maps).Concat(document.PlotPlanets))
        {
            var name = row switch
            {
                MapEntry map => map.MapName,
                PlotPlanetEntry plot => _tlkService.MapName(
                    ResolveTlkLocale(plot.Origin?.Module ?? GalaxyMapModule.BaseGame), plot.Name) ?? plot.NameText,
                RelayConnection relay => $"{relay.StartCluster?.DisplayName ?? relay.StartClusterEncoded.ToString()} → {relay.EndCluster?.DisplayName ?? relay.EndClusterEncoded.ToString()}",
                _ => RowDisplayName(row)
            };
            var path = row switch
            {
                GalaxySystem system => system.Cluster?.DisplayName,
                Planet planet => $"{planet.System?.Cluster?.DisplayName}  /  {planet.System?.DisplayName}",
                MapEntry map => map.StartPoint,
                _ => null
            };
            var extra = row switch
            {
                Planet planet => $"{planet.Label} {planet.ActiveWorld} {planet.Name} {planet.Event} {planet.NameText} {planet.System?.NameText} {planet.System?.Cluster?.NameText}",
                Cluster cluster => $"{cluster.Label} {cluster.Name} {cluster.NameText}",
                GalaxySystem system => $"{system.Label} {system.Name} {system.NameText} {system.Cluster?.NameText}",
                PlotPlanetEntry plot => $"{plot.Code} {plot.Name} {plot.NameText}",
                _ => string.Empty
            };
            yield return new(row.Key, string.IsNullOrWhiteSpace(name) ? row.Key.ToString() : name,
                path, row.Origin?.ModuleTag ?? GalaxyMapModule.BaseGameTag, extra);
        }
    }
}

public sealed record NavigationResult(GalaxyMapRowKey Key, string Name, string? Path, string Module, string Aliases)
{
    public string Detail => string.IsNullOrWhiteSpace(Path) ? Module : $"{Path}   ·   {Module}";
    public string Location => $"{Key.Table}  #{Key.RowId}";
    private string SearchText { get; } = $"{Key} {Name} {Path} {Module} {Aliases}";

    public bool Matches(string term) => term.StartsWith('#')
        ? int.TryParse(term.AsSpan(1), out var id) && id == Key.RowId
        : SearchText.Contains(term, StringComparison.OrdinalIgnoreCase);
}
