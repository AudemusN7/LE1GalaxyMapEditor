using System.Globalization;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.Workflows.Editing;

public sealed record MoveParentChange(
    int ParentRowId,
    string ResultingLabel,
    NavigationTarget Destination,
    string SuccessMessage);

public sealed record InspectorEditResult(bool Handled, WorkflowResult? Result = null);

public sealed class InspectorEditWorkflow(
    EditorSession session,
    EditSessionService edits,
    Func<GalaxyMapRow, string, bool>? canRepairIdentity = null)
{
    public const string MoveParentProperty = "MoveParent";

    public bool IsManaged(GalaxyMapRow row, string propertyName, object? value)
    {
        var move = propertyName == MoveParentProperty && value is MoveParentChange;
        return row switch
        {
            _ when propertyName == nameof(GalaxyMapRow.RowId) => true,
            Cluster or GalaxySystem or Planet or PlotPlanetEntry when
                propertyName == AvailabilityPreset.PropertyName && value is AvailabilityPreset => true,
            Cluster => propertyName == nameof(Cluster.Label),
            GalaxySystem => propertyName is nameof(GalaxySystem.Label) or nameof(GalaxySystem.ClusterRowId) || move,
            Planet planet => propertyName is nameof(Planet.Label) or nameof(Planet.SystemRowId) or
                nameof(Planet.Name) or nameof(Planet.NameText) or nameof(Planet.SystemLevelType) ||
                planet.PlotPlanet is not null && IsPlotPlanetMirrorField(propertyName) || move,
            _ => false
        };
    }

    public bool TryGetCsvColumn(GalaxyMapRow row, string? propertyName, out string column)
    {
        column = string.Empty;
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            return false;
        }

        const string extraPrefix = "ExtraFields[";
        if (propertyName.StartsWith(extraPrefix, StringComparison.Ordinal) && propertyName.EndsWith(']'))
        {
            column = propertyName[extraPrefix.Length..^1];
            return column.Length > 0;
        }

        column = row switch
        {
            _ when propertyName == nameof(GalaxyMapRow.RowId) => CsvRowSnapshot.RowIdColumnName,
            Cluster when propertyName is nameof(Cluster.Label) or nameof(Cluster.X) or nameof(Cluster.Y) or
                nameof(Cluster.Name) or nameof(Cluster.NameText) or nameof(Cluster.SphereSize) => propertyName,
            Cluster when propertyName == nameof(Cluster.Background) => "Background",
            GalaxySystem when propertyName == nameof(GalaxySystem.ClusterRowId) => "Cluster",
            GalaxySystem when propertyName is nameof(GalaxySystem.Label) or nameof(GalaxySystem.X) or
                nameof(GalaxySystem.Y) or nameof(GalaxySystem.Name) or nameof(GalaxySystem.NameText) or
                nameof(GalaxySystem.Scale) or nameof(GalaxySystem.ShowNebula) => propertyName,
            Planet when propertyName == nameof(Planet.SystemRowId) => "System",
            Planet when propertyName == nameof(Planet.MapRowId) => "Map",
            Planet when propertyName is nameof(Planet.Label) or nameof(Planet.X) or nameof(Planet.Y) or
                nameof(Planet.Name) or nameof(Planet.NameText) or nameof(Planet.ActiveWorld) or
                nameof(Planet.Description) or nameof(Planet.ButtonLabel) or nameof(Planet.Scale) or
                nameof(Planet.RingColor) or nameof(Planet.OrbitRing) or nameof(Planet.SystemLevelType) or
                nameof(Planet.PlanetLevelType) or nameof(Planet.Event) or nameof(Planet.ImageIndex) => propertyName,
            PlotPlanetEntry when propertyName is nameof(PlotPlanetEntry.Code) or nameof(PlotPlanetEntry.Name) or
                nameof(PlotPlanetEntry.NameText) => propertyName,
            MapEntry when propertyName == nameof(MapEntry.MapName) => "Map",
            MapEntry when propertyName == nameof(MapEntry.StartPoint) => "StartPoint",
            RelayConnection when propertyName == nameof(RelayConnection.StartClusterEncoded) => "StartCluster",
            RelayConnection when propertyName == nameof(RelayConnection.EndClusterEncoded) => "EndCluster",
            _ => string.Empty
        };
        return column.Length > 0;
    }

    public string? ValidateEdit(GalaxyMapRow row, string propertyName, object? value)
    {
        var document = session.Document;
        if (document is null)
        {
            return null;
        }

        propertyName = NormalizePropertyName(row, propertyName);
        if (propertyName == nameof(GalaxyMapRow.RowId))
        {
            var rowId = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            if (rowId < 0)
            {
                return "Row ID must be zero or greater.";
            }

            var physicalLayer = session.Workspace?.Layers.FirstOrDefault(layer =>
                layer.Rows(row.Table).Any(candidate => ReferenceEquals(candidate, row))) ??
                session.Workspace?.ModuleLayers.FirstOrDefault(layer =>
                    string.Equals(layer.Module.Tag, row.Origin?.ModuleTag, StringComparison.OrdinalIgnoreCase));
            if (physicalLayer?.Rows(row.Table).Any(candidate =>
                    candidate.RowId == rowId && candidate.RowId != row.RowId) == true)
            {
                return $"{row.Table} row ID {rowId} is already used in {physicalLayer.Module.Tag}.";
            }

            return null;
        }
        if (propertyName is nameof(Cluster.X) or nameof(Cluster.Y) && value is double coordinate &&
            coordinate is < 0 or > 1)
        {
            return "Enter a value from 0 to 1.";
        }

        if (TryExtraColumn(propertyName, out var extraColumn))
        {
            var token = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            if ((extraColumn.EndsWith("Conditional", StringComparison.OrdinalIgnoreCase) ||
                 extraColumn.EndsWith("Parameter", StringComparison.OrdinalIgnoreCase) &&
                 (extraColumn.StartsWith("Visible", StringComparison.OrdinalIgnoreCase) ||
                  extraColumn.StartsWith("Usable", StringComparison.OrdinalIgnoreCase))) &&
                token is not "0" and not "1")
            {
                return $"{extraColumn} must be 0 or 1.";
            }
            if (extraColumn.EndsWith("Function", StringComparison.OrdinalIgnoreCase) &&
                (extraColumn.StartsWith("Visible", StringComparison.OrdinalIgnoreCase) ||
                 extraColumn.StartsWith("Usable", StringComparison.OrdinalIgnoreCase)) &&
                (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var function) || function < 0))
            {
                return $"{extraColumn} must be a non-negative whole number.";
            }
            return null;
        }

        switch (row)
        {
            case Cluster cluster when propertyName == nameof(Cluster.Label):
            {
                var label = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                if (!GalaxyMapIdentity.TryLabelSuffix(label, "Cluster", out var suffix) ||
                    suffix is <= 0 or > GalaxyMapIdentityLimits.MaxClusterLabel)
                {
                    return "Use a Cluster label from Cluster01 to Cluster99.";
                }
                if (document.Clusters.Any(candidate => candidate.RowId != cluster.RowId &&
                        GalaxyMapIdentity.TryLabelSuffix(candidate.Label, "Cluster", out var other) && other == suffix))
                {
                    return $"Cluster code {suffix} is already used by another Cluster.";
                }
                break;
            }
            case GalaxySystem system when propertyName is nameof(GalaxySystem.Label) or nameof(GalaxySystem.ClusterRowId):
            {
                var label = propertyName == nameof(GalaxySystem.Label)
                    ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                    : system.Label;
                var clusterRowId = propertyName == nameof(GalaxySystem.ClusterRowId)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : system.ClusterRowId;
                if (!document.ClustersByRowId.ContainsKey(clusterRowId))
                {
                    return $"Cluster row {clusterRowId} is not available.";
                }
                if (!GalaxyMapIdentity.TryLabelSuffix(label, "System", out var suffix) ||
                    suffix is <= 0 or > GalaxyMapIdentityLimits.MaxSystemLabel)
                {
                    return "Use a System label from System01 to System09.";
                }
                if (document.Systems.Any(candidate => candidate.RowId != system.RowId &&
                        candidate.ClusterRowId == clusterRowId &&
                        GalaxyMapIdentity.TryLabelSuffix(candidate.Label, "System", out var other) && other == suffix))
                {
                    return $"System code {suffix:00} is already used in that Cluster.";
                }
                break;
            }
            case Planet planet when propertyName is nameof(Planet.Label) or nameof(Planet.SystemRowId):
            {
                var label = propertyName == nameof(Planet.Label)
                    ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                    : planet.Label;
                var systemRowId = propertyName == nameof(Planet.SystemRowId)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : planet.SystemRowId;
                if (!document.SystemsByRowId.TryGetValue(systemRowId, out var system) || system.Cluster is null)
                {
                    return $"System row {systemRowId} is not available or has no valid Cluster.";
                }
                if (!GalaxyMapIdentity.TryLabelSuffix(label, "Planet", out var suffix) ||
                    suffix is <= 0 or > GalaxyMapIdentityLimits.MaxPlanetLabel)
                {
                    return "Use Planet followed by a number from 01 to 99.";
                }
                if (document.Planets.Any(candidate => candidate.RowId != planet.RowId &&
                        candidate.SystemRowId == systemRowId &&
                        GalaxyMapIdentity.TryLabelSuffix(candidate.Label, "Planet", out var other) && other == suffix))
                {
                    return $"Planet code {suffix:00} is already used in that System.";
                }
                if (!GalaxyMapIdentity.TryDeriveActiveWorld(system.Cluster.Label, system.Label, label, out var activeWorld) ||
                    document.Planets.Any(candidate => candidate.RowId != planet.RowId && candidate.ActiveWorld == activeWorld))
                {
                    return "That label chain cannot produce a unique, valid ActiveWorld value.";
                }
                break;
            }
            case Planet when propertyName == nameof(Planet.MapRowId):
            {
                var mapRowId = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                if (mapRowId < -1 || mapRowId >= 0 && !document.MapsByRowId.ContainsKey(mapRowId))
                {
                    return "Choose No linked Map or an available Map row.";
                }
                break;
            }
            case Planet when propertyName == nameof(Planet.PlanetLevelType) && value is null:
                return "PlanetLevelType is required; choose a value from 0 to 7.";
            case Planet when propertyName == nameof(Planet.RingColor) && value is long color &&
                             color is < int.MinValue or > uint.MaxValue:
                return "RingColor must fit a signed or unsigned packed 32-bit colour value.";
            case PlotPlanetEntry plot when propertyName == nameof(PlotPlanetEntry.Code):
            {
                if (!document.PlanetsByRowId.TryGetValue(plot.RowId, out var planet) ||
                    Convert.ToInt32(value, CultureInfo.InvariantCulture) != planet.ActiveWorld)
                {
                    return "Code must equal the linked Planet's ActiveWorld value.";
                }
                break;
            }
            case RelayConnection relay when propertyName is nameof(RelayConnection.StartClusterEncoded) or nameof(RelayConnection.EndClusterEncoded):
            {
                var start = propertyName == nameof(RelayConnection.StartClusterEncoded)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : relay.StartClusterEncoded;
                var end = propertyName == nameof(RelayConnection.EndClusterEncoded)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : relay.EndClusterEncoded;
                var changedEndpoint = propertyName == nameof(RelayConnection.StartClusterEncoded) ? start : end;
                if (!RelayEndpointResolves(document, changedEndpoint))
                {
                    return "The selected Relay endpoint must resolve to one available Cluster.";
                }
                if (start == end)
                {
                    return "A Relay cannot connect a Cluster to itself.";
                }
                if (document.Relays.Any(candidate => candidate.RowId != relay.RowId &&
                        (candidate.StartClusterEncoded == start && candidate.EndClusterEncoded == end ||
                         candidate.StartClusterEncoded == end && candidate.EndClusterEncoded == start)))
                {
                    return "Those Clusters already have a Relay connection.";
                }
                break;
            }
        }

        return null;
    }

    public WorkflowResult ApplyScalarEdit(
        GalaxyMapRow row,
        string propertyName,
        GalaxyMapModule target,
        HistoryPresentationState presentation)
    {
        var workspace = session.Workspace;
        if (workspace is null || !TryGetCsvColumn(row, propertyName, out var column))
        {
            return WorkflowResult.Failure("The edited property is not backed by a galaxy-map CSV column.");
        }

        var physicalLayer = workspace.Layers.FirstOrDefault(candidate =>
            ReferenceEquals(candidate.Find(row.Key), row));
        if (physicalLayer is not null)
        {
            if (physicalLayer.Module.IsReadOnly || physicalLayer.Module.IsBaseGame)
            {
                workspace.Recompose();
                return WorkflowResult.Failure($"{physicalLayer.Module.Tag} is read-only.");
            }

            return edits.CompleteObservedEdit(row, physicalLayer.Module, column, presentation);
        }

        workspace.SetActiveModule(target);
        var layer = workspace.ActiveLayer!;
        var existing = layer.Find(row.Key);
        // The inspected row can be a lower layer. Preserve the target's other
        // cells, their PCC types and any uncommitted changes on this override.
        var physical = existing is null
            ? GalaxyMapRowCloner.CloneForOverride(row, target)
            : GalaxyMapRowCloner.Clone(existing);
        if (existing is not null)
            GalaxyMapRowValueAccessor.SetValue(physical, column, GalaxyMapRowValueAccessor.GetValue(row, column));
        physical.Origin = workspace.OriginFor(row.Key, target);
        GalaxyMapRowAuthoring.EnsureSnapshot(physical).MarkDirty(column);
        return edits.ExecuteMutation(new EditMutationRequest(
            [row.Key],
            [row.Table],
            () => layer.Upsert(physical),
            presentation,
            $"Staged {row.Table} row {row.RowId} in {target.Tag}.",
            IsStructural: false));
    }

    /// <summary>
    /// Applies an editable table cell through the same validation, target-layer,
    /// dependent-row, history and dirty-column machinery used by the inspector.
    /// </summary>
    public WorkflowResult ApplyTableCellEdit(
        GalaxyMapRow inspectedRow,
        string column,
        string token,
        GalaxyMapModule target,
        HistoryPresentationState presentation)
    {
        var workspace = session.Workspace;
        if (workspace is null)
        {
            return WorkflowResult.Failure("This table is a read-only reference view.", inspectedRow.Key);
        }

        if (ValidationRepairPolicy.IsManagedIdentity(inspectedRow, column) &&
            canRepairIdentity?.Invoke(inspectedRow, column) != true)
        {
            return WorkflowResult.Failure(
                $"{column} is managed by the editor and current validation does not offer it as a manual repair.",
                inspectedRow.Key);
        }

        if (!GalaxyMapRowValueAccessor.TryParse(inspectedRow, column, token, out var value, out var parseError))
        {
            return WorkflowResult.Failure(parseError ?? $"{column} is not a valid value.", inspectedRow.Key);
        }

        var propertyName = GalaxyMapRowValueAccessor.PropertyName(inspectedRow, column);
        if (ValidateEdit(inspectedRow, propertyName, value) is { } validationError)
        {
            return WorkflowResult.Failure(validationError, inspectedRow.Key);
        }

        if (Equals(GalaxyMapRowValueAccessor.GetValue(inspectedRow, column), value))
        {
            return WorkflowResult.Success(
                $"{inspectedRow.Table} row {inspectedRow.RowId} was already set to that value.",
                inspectedRow.Key,
                presentation.Navigation,
                ChangeImpact.Empty);
        }

        if (IsManaged(inspectedRow, propertyName, value))
        {
            var managed = ApplyEdit(inspectedRow, propertyName, value, target, presentation);
            return managed.Handled
                ? managed.Result ?? WorkflowResult.Failure("The managed cell edit produced no result.", inspectedRow.Key)
                : WorkflowResult.Failure($"{column} could not be edited through its managed workflow.", inspectedRow.Key);
        }

        workspace.SetActiveModule(target);
        var layer = workspace.ActiveLayer!;
        var existing = layer.Find(inspectedRow.Key);
        var staged = existing is not null
            ? GalaxyMapRowCloner.Clone(existing)
            : GalaxyMapRowCloner.CloneForOverride(inspectedRow, target);
        staged.Origin = workspace.OriginFor(inspectedRow.Key, target);
        GalaxyMapRowValueAccessor.SetValue(staged, column, value);
        GalaxyMapRowAuthoring.EnsureSnapshot(staged).MarkDirty(column);

        var structural = propertyName is nameof(Planet.MapRowId) or
            nameof(RelayConnection.StartClusterEncoded) or nameof(RelayConnection.EndClusterEncoded);
        return edits.ExecuteMutation(new EditMutationRequest(
            [inspectedRow.Key],
            [inspectedRow.Table],
            () => layer.Upsert(staged),
            presentation,
            $"Updated {inspectedRow.Table} row {inspectedRow.RowId}, column {column}, in {target.Tag}.",
            IsStructural: structural));
    }

    public InspectorEditResult ApplyEdit(
        GalaxyMapRow inspectedRow,
        string propertyName,
        object? value,
        GalaxyMapModule target,
        HistoryPresentationState presentation)
    {
        var workspace = session.Workspace;
        var document = session.Document;
        if (workspace is null || document is null || !IsManaged(inspectedRow, propertyName, value))
        {
            return new InspectorEditResult(false);
        }

        var layer = workspace.ModuleLayers.First(candidate =>
            string.Equals(candidate.Module.Tag, target.Tag, StringComparison.OrdinalIgnoreCase));
        if (ValidateEdit(layer.Find(inspectedRow.Key) ?? inspectedRow, propertyName, value) is { } validationError)
        {
            return new InspectorEditResult(true, WorkflowResult.Failure(validationError));
        }

        if (propertyName == nameof(GalaxyMapRow.RowId))
        {
            return ApplyRowIdEdit(inspectedRow, Convert.ToInt32(value, CultureInfo.InvariantCulture), target, presentation);
        }

        var moveRequest = propertyName == MoveParentProperty ? value as MoveParentChange : null;
        workspace.SetActiveModule(target);

        var staged = new Dictionary<GalaxyMapRowKey, GalaxyMapRow>();
        T Stage<T>(T source) where T : GalaxyMapRow
        {
            if (staged.TryGetValue(source.Key, out var already))
            {
                return (T)already;
            }

            var existing = layer.Find(source.Key);
            var copy = existing is not null
                ? GalaxyMapRowCloner.Clone((T)existing)
                : GalaxyMapRowCloner.CloneForOverride(source, target);
            copy.Origin = workspace.OriginFor(source.Key, target);
            staged[source.Key] = copy;
            return copy;
        }

        void UpdatePlanetIdentity(Planet source, string clusterLabel, string systemLabel, string planetLabel)
        {
            if (!GalaxyMapIdentity.TryDeriveActiveWorld(clusterLabel, systemLabel, planetLabel, out var activeWorld))
            {
                return;
            }

            var planet = Stage(source);
            planet.ActiveWorld = activeWorld;
            GalaxyMapRowAuthoring.MarkDirty(planet, "ActiveWorld");
            if (source.PlotPlanet is { } sourcePlot)
            {
                var plot = Stage(sourcePlot);
                plot.Code = activeWorld;
                GalaxyMapRowAuthoring.MarkDirty(plot, "Code");
            }
        }

        switch (inspectedRow)
        {
            case GalaxyMapRow availabilityRow when propertyName == AvailabilityPreset.PropertyName && value is AvailabilityPreset preset:
            {
                void ApplyRules(GalaxyMapRow source)
                {
                    var original = layer.Find(source.Key) ?? source;
                    foreach (var (column, token) in preset.Values(original))
                    {
                        if (original.ExtraFields[column] == token) continue;
                        var destination = Stage(source);
                        destination.SetExtraField(column, token);
                        GalaxyMapRowAuthoring.MarkDirty(destination, column);
                    }
                }

                ApplyRules(availabilityRow);
                if (availabilityRow is Planet { PlotPlanet: { } linked } && preset.Scope != AvailabilityScope.UsablePlanet)
                    ApplyRules(linked);
                if (staged.Count == 0)
                {
                    edits.CancelUserEdit();
                    return new InspectorEditResult(true);
                }
                break;
            }
            case Cluster inspectedCluster when value is string newLabel:
            {
                if (!GalaxyMapIdentity.TryLabelSuffix(newLabel, "Cluster", out var newClusterNumber) ||
                    newClusterNumber is <= 0 or > GalaxyMapIdentityLimits.MaxClusterLabel)
                {
                    return new InspectorEditResult(false);
                }

                var effectiveCluster = document.ClustersByRowId.GetValueOrDefault(inspectedCluster.RowId) ?? inspectedCluster;
                var cluster = Stage(inspectedCluster);
                cluster.Label = newLabel;
                GalaxyMapRowAuthoring.MarkDirty(cluster, "Label");
                foreach (var system in effectiveCluster.Systems)
                foreach (var planet in system.Planets)
                {
                    UpdatePlanetIdentity(planet, newLabel, system.Label, planet.Label);
                }

                if (!GalaxyMapIdentity.TryEncodeClusterRelayEndpoint(newLabel, out var newCode))
                {
                    return new InspectorEditResult(false);
                }
                foreach (var sourceRelay in document.Relays.Where(relay =>
                             relay.StartCluster?.RowId == effectiveCluster.RowId ||
                             relay.EndCluster?.RowId == effectiveCluster.RowId))
                {
                    var relay = Stage(sourceRelay);
                    if (sourceRelay.StartCluster?.RowId == effectiveCluster.RowId)
                    {
                        relay.StartClusterEncoded = newCode;
                        GalaxyMapRowAuthoring.MarkDirty(relay, "StartCluster");
                    }
                    if (sourceRelay.EndCluster?.RowId == effectiveCluster.RowId)
                    {
                        relay.EndClusterEncoded = newCode;
                        GalaxyMapRowAuthoring.MarkDirty(relay, "EndCluster");
                    }
                }
                break;
            }
            case GalaxySystem inspectedSystem:
            {
                var effectiveSystem = document.SystemsByRowId.GetValueOrDefault(inspectedSystem.RowId) ?? inspectedSystem;
                var system = Stage(inspectedSystem);
                var clusterRowId = moveRequest?.ParentRowId ?? (propertyName == nameof(GalaxySystem.ClusterRowId)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : system.ClusterRowId);
                var systemLabel = moveRequest?.ResultingLabel ?? (propertyName == nameof(GalaxySystem.Label)
                    ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                    : system.Label);
                if (!GalaxyMapIdentity.TryLabelSuffix(systemLabel, "System", out var systemNumber) ||
                    systemNumber is <= 0 or > GalaxyMapIdentityLimits.MaxSystemLabel ||
                    !document.ClustersByRowId.TryGetValue(clusterRowId, out var parentCluster))
                {
                    return new InspectorEditResult(false);
                }

                system.Label = systemLabel;
                system.ClusterRowId = clusterRowId;
                GalaxyMapRowAuthoring.MarkDirty(system, moveRequest is not null
                    ? ["Label", "Cluster"]
                    : [propertyName == nameof(GalaxySystem.Label) ? "Label" : "Cluster"]);
                foreach (var planet in effectiveSystem.Planets)
                {
                    UpdatePlanetIdentity(planet, parentCluster.Label, systemLabel, planet.Label);
                }
                break;
            }
            case Planet inspectedPlanet:
            {
                var effectivePlanet = document.PlanetsByRowId.GetValueOrDefault(inspectedPlanet.RowId) ?? inspectedPlanet;
                var planet = Stage(inspectedPlanet);
                if (TryExtraColumn(propertyName, out var mirroredColumn) && IsPlotPlanetMirrorField(propertyName))
                {
                    var token = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                    planet.SetExtraField(mirroredColumn, token);
                    GalaxyMapRowAuthoring.MarkDirty(planet, mirroredColumn);
                    if (effectivePlanet.PlotPlanet is { } sourcePlot)
                    {
                        var plot = Stage(sourcePlot);
                        plot.SetExtraField(mirroredColumn, token);
                        GalaxyMapRowAuthoring.MarkDirty(plot, mirroredColumn);
                    }
                    break;
                }
                if (propertyName == nameof(Planet.SystemLevelType))
                {
                    planet.SystemLevelType = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                    GalaxyMapRowAuthoring.MarkDirty(planet, "SystemLevelType");
                    if (planet.SystemLevelType != 2 && planet.RingColor != -1)
                    {
                        planet.RingColor = -1;
                        GalaxyMapRowAuthoring.MarkDirty(planet, "RingColor");
                    }
                    break;
                }
                if (propertyName == nameof(Planet.Name))
                {
                    planet.Name = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                    GalaxyMapRowAuthoring.MarkDirty(planet, "Name");
                    if (effectivePlanet.PlotPlanet is { } sourcePlot)
                    {
                        var plot = Stage(sourcePlot);
                        plot.Name = planet.Name;
                        GalaxyMapRowAuthoring.MarkDirty(plot, "Name");
                    }
                    break;
                }
                if (propertyName == nameof(Planet.NameText))
                {
                    planet.NameText = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                    GalaxyMapRowAuthoring.MarkDirty(planet, "NameText");
                    if (effectivePlanet.PlotPlanet is { } sourcePlot)
                    {
                        var plot = Stage(sourcePlot);
                        plot.NameText = planet.NameText;
                        GalaxyMapRowAuthoring.MarkDirty(plot, "NameText");
                    }
                    break;
                }

                var systemRowId = moveRequest?.ParentRowId ?? (propertyName == nameof(Planet.SystemRowId)
                    ? Convert.ToInt32(value, CultureInfo.InvariantCulture)
                    : planet.SystemRowId);
                var planetLabel = moveRequest?.ResultingLabel ?? (propertyName == nameof(Planet.Label)
                    ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                    : planet.Label);
                if (!document.SystemsByRowId.TryGetValue(systemRowId, out var parentSystem) || parentSystem.Cluster is null ||
                    !GalaxyMapIdentity.TryDeriveActiveWorld(parentSystem.Cluster.Label, parentSystem.Label, planetLabel, out var activeWorld))
                {
                    return new InspectorEditResult(false);
                }

                planet.Label = planetLabel;
                planet.SystemRowId = systemRowId;
                planet.ActiveWorld = activeWorld;
                GalaxyMapRowAuthoring.MarkDirty(planet, moveRequest is not null
                    ? ["Label", "System", "ActiveWorld"]
                    : [propertyName == nameof(Planet.Label) ? "Label" : "System", "ActiveWorld"]);
                if (effectivePlanet.PlotPlanet is { } linkedPlot)
                {
                    var plot = Stage(linkedPlot);
                    plot.Code = activeWorld;
                    GalaxyMapRowAuthoring.MarkDirty(plot, "Code");
                }
                break;
            }
        }

        if (staged.Count == 0)
        {
            return new InspectorEditResult(false);
        }

        var mutationPresentation = moveRequest is null
            ? presentation
            : presentation with { Navigation = moveRequest.Destination };
        var result = edits.ExecuteMutation(new EditMutationRequest(
            staged.Keys.ToArray(),
            staged.Values.Select(row => row.Table).ToArray(),
            () =>
            {
                foreach (var stagedRow in staged.Values)
                {
                    layer.Upsert(stagedRow);
                }
            },
            mutationPresentation,
            moveRequest?.SuccessMessage ??
            $"Updated {inspectedRow.Table} row {inspectedRow.RowId} and {staged.Count - 1} dependent row(s).",
            IsStructural: true));
        return new InspectorEditResult(true, result);
    }

    private InspectorEditResult ApplyRowIdEdit(
        GalaxyMapRow inspectedRow,
        int newRowId,
        GalaxyMapModule target,
        HistoryPresentationState presentation)
    {
        var workspace = session.Workspace!;
        workspace.SetActiveModule(target);
        var layer = workspace.ActiveLayer!;
        var oldKey = inspectedRow.Key;
        var newKey = new GalaxyMapRowKey(inspectedRow.Table, newRowId);
        var existing = layer.Find(oldKey);
        if (existing is null)
        {
            return new InspectorEditResult(true, WorkflowResult.Failure(
                $"Row ID can only be changed in the writable module that owns {oldKey}."));
        }

        var staged = GalaxyMapRowCloner.Clone(existing);
        staged.RowId = newRowId;
        staged.Origin = workspace.OriginFor(newKey, target);
        GalaxyMapRowAuthoring.MarkDirty(staged, CsvRowSnapshot.RowIdColumnName);

        var updatedPresentation = presentation with { SelectionKey = newKey };
        var result = edits.ExecuteMutation(new EditMutationRequest(
            [oldKey, newKey],
            [inspectedRow.Table],
            () =>
            {
                layer.Remove(existing);
                layer.Upsert(staged);
            },
            updatedPresentation,
            $"Changed {inspectedRow.Table} row ID {oldKey.RowId} to {newRowId} without altering references.",
            IsStructural: true));
        return new InspectorEditResult(true, result);
    }

    public static bool IsPlotPlanetMirrorField(string propertyName)
        => TryExtraColumn(propertyName, out var column) && column is
            "VisibleConditional" or "VisibleFunction" or "VisibleParameter" or
            "UsableConditional" or "UsableFunction" or "UsableParameter";

    public static bool TryExtraColumn(string propertyName, out string column)
    {
        const string prefix = "ExtraFields[";
        if (propertyName.StartsWith(prefix, StringComparison.Ordinal) && propertyName.EndsWith(']'))
        {
            column = propertyName[prefix.Length..^1];
            return column.Length > 0;
        }
        column = string.Empty;
        return false;
    }

    private static string NormalizePropertyName(GalaxyMapRow row, string propertyName)
        => (row, propertyName) switch
        {
            (GalaxySystem, "Cluster") => nameof(GalaxySystem.ClusterRowId),
            (Planet, "System") => nameof(Planet.SystemRowId),
            (Planet, "Map") => nameof(Planet.MapRowId),
            (RelayConnection, "StartCluster") => nameof(RelayConnection.StartClusterEncoded),
            (RelayConnection, "EndCluster") => nameof(RelayConnection.EndClusterEncoded),
            _ => propertyName
        };

    private static bool RelayEndpointResolves(GalaxyMapDocument document, int encoded)
    {
        if (encoded <= 0 || encoded % 10_000 != 0)
        {
            return false;
        }

        return document.Clusters.Count(cluster =>
            GalaxyMapIdentity.TryEncodeClusterRelayEndpoint(cluster.Label, out var clusterCode) &&
            clusterCode == encoded) == 1;
    }
}
