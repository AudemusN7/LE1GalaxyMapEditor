using System.Globalization;
using System.Windows;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Views;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LE1GalaxyMapEditor.Workflows.Ports;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    private void AddCluster()
    {
        if (Workspace is null)
        {
            return;
        }

        string suggestedLabel;
        try
        {
            suggestedLabel = _rowAuthoring.GetSuggestedClusterLabel();
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            Fail(exception.Message);
            return;
        }

        string? ValidateLabel(string candidate)
        {
            if (!GalaxyMapIdentity.TryLabelSuffix(candidate, "Cluster", out var suffix) ||
                suffix is < GalaxyMapIdentityLimits.MinAuthoredClusterLabel or > GalaxyMapIdentityLimits.MaxClusterLabel ||
                !string.Equals(candidate, $"Cluster{suffix:D2}", StringComparison.OrdinalIgnoreCase))
            {
                return "Use the exact form ClusterNN, from Cluster22 to Cluster99.";
            }

            var conflict = Workspace.Layers
                .SelectMany(layer => layer.Clusters.Select(cluster => (layer.Module, Cluster: cluster)))
                .FirstOrDefault(item =>
                    GalaxyMapIdentity.TryLabelSuffix(item.Cluster.Label, "Cluster", out var existing) &&
                    existing == suffix);
            return conflict.Cluster is null
                ? null
                : $"Cluster{suffix:D2} is already used by {conflict.Module.Name} [{conflict.Module.Tag}].";
        }

        var mountedLabels = Workspace.Layers
            .SelectMany(layer => layer.Clusters.Select(cluster => $"{cluster.Label} — {layer.Module.Tag}"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(label => label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var request = new ClusterLabelRequest(suggestedLabel, mountedLabels, ValidateLabel);
        var label = _dialogs.ChooseClusterLabel(request);
        if (label is null)
        {
            StatusMessage = "Cluster creation cancelled.";
            return;
        }
        if (ValidateLabel(label) is { } error)
        {
            Fail(error);
            return;
        }

        ApplyMutationResult(_rowAuthoring.CreateCluster(label, CaptureHistoryPresentation()));
    }

    private bool CanAddForCurrentView() => HasActiveModule && CurrentViewModel switch
    {
        GalaxyViewModel => true,
        ClusterViewModel => CurrentCluster is not null,
        SystemViewModel => CurrentSystem is not null,
        _ => false
    };

    private void AddForCurrentView()
    {
        switch (CurrentViewModel)
        {
            case GalaxyViewModel:
                AddCluster();
                break;
            case ClusterViewModel when CurrentCluster is not null:
                AddSystem();
                break;
            case SystemViewModel when CurrentSystem is not null:
                AddPlanet();
                break;
        }
    }

    private void AddChildToHierarchyNode(HierarchyNodeViewModel node)
    {
        switch (node)
        {
            case { IsGalaxyRoot: true }:
                _navigation.ActivateHierarchyNode(node);
                NavigateGalaxy();
                AddCluster();
                break;
            case { Item: Cluster cluster }:
                _navigation.ActivateHierarchyNode(node);
                NavigateCluster(cluster);
                AddSystem();
                break;
            case { Item: GalaxySystem system }:
                _navigation.ActivateHierarchyNode(node);
                NavigateSystem(system);
                AddPlanet();
                break;
        }
    }

    private void AddSystem()
    {
        if (CurrentCluster is not { } cluster)
        {
            return;
        }

        ApplyMutationResult(_rowAuthoring.CreateSystem(cluster, CaptureHistoryPresentation()));
    }

    private void AddPlanet()
    {
        if (CurrentSystem is not { } system)
        {
            return;
        }

        var request = _dialogs.CreatePlanet();
        if (request is null)
        {
            return;
        }

        var destination = request.Destination is null
            ? null
            : new LandableDestinationChange(
                request.Destination.MapName,
                request.Destination.StartPoint,
                request.Destination.Event,
                request.Destination.ButtonLabel,
                request.Destination.AddPlotPlanet);
        var result = _rowAuthoring.CreatePlanet(
            system,
            new PlanetCreationChange(request.Template, request.NameText, request.Name, request.Scale, destination),
            CaptureHistoryPresentation());
        ApplyMutationResult(result);
        if (result.Succeeded && result.SelectionKey is { } key &&
            Workspace?.Resolve(key) is Planet planet && PlanetAppearanceCodec.IsAppearanceCapable(planet))
        {
            RequestPlanetDesigner(planet);
        }
    }

    private void CloneRow(GalaxyMapRow source)
    {
        CloneDefaults defaults;
        try
        {
            defaults = _rowAuthoring.GetCloneDefaults(source);
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            Fail(exception.Message);
            return;
        }

        if (_dialogs.ConfigureClone(source, defaults.RowId, defaults.Label) is { } request)
        {
            CloneRow(source, request);
        }
    }

    public bool CloneRow(GalaxyMapRow source, CloneContentRequest request)
    {
        var result = _rowAuthoring.Clone(
            source,
            new CloneRowChange(
                request.RowId,
                request.Label,
                request.Name,
                request.NameText,
                request.CloneChildren),
            CaptureHistoryPresentation());
        if (!result.Succeeded)
        {
            return Fail(result.Error ?? result.Message);
        }
        ApplyMutationResult(result);
        if (result.SelectionKey is { } key && Workspace?.Resolve(key) is Planet planet &&
            PlanetAppearanceCodec.IsAppearanceCapable(planet))
        {
            RequestPlanetDesigner(planet);
        }
        return true;
    }

    private void AddPlotPlanet(Planet planet)
    {
        var target = ResolveWritableTarget(planet);
        if (target is null)
        {
            return;
        }

        ApplyMutationResult(_planetRelationships.AddPlotPlanet(
            planet,
            target,
            CaptureHistoryPresentation(
                planet.Key,
                new ViewContext(planet.System?.ClusterRowId, planet.SystemRowId))));
    }

    private void ConfigureLandableDestination(Planet planet)
    {
        if (Workspace is null)
        {
            return;
        }
        if (planet.OrbitRing == 2)
        {
            Fail("Asteroid belts cannot be configured as landable destinations.");
            return;
        }

        var request = _dialogs.ConfigureLandableDestination(new LandableDestinationDefaults(
            planet.LinkedMap?.MapName ?? string.Empty,
            planet.LinkedMap?.StartPoint ?? string.Empty,
            planet.Event,
            planet.ButtonLabel,
            planet.PlotPlanet is null));
        if (request is null)
        {
            return;
        }

        var target = ResolveWritableTarget(planet);
        if (target is null)
        {
            return;
        }
        ApplyMutationResult(_planetRelationships.ConfigureLandableDestination(
            planet,
            target,
            new LandableDestinationChange(
                request.MapName,
                request.StartPoint,
                request.Event,
                request.ButtonLabel,
                request.AddPlotPlanet),
            CaptureHistoryPresentation(
                planet.Key,
                new ViewContext(planet.System?.ClusterRowId, planet.SystemRowId))));
    }

    private void AddLinkedMap(Planet planet)
    {
        var target = ResolveWritableTarget(planet);
        if (target is null)
        {
            return;
        }

        ApplyMutationResult(_planetRelationships.AddLinkedMap(
            planet,
            target,
            CaptureHistoryPresentation(
                planet.Key,
                new ViewContext(planet.System?.ClusterRowId, planet.SystemRowId))));
    }

    private void DeleteLinkedPlotPlanet(Planet planet)
    {
        if (Workspace is null || planet.PlotPlanet is not { } linked || !Confirm($"Delete PlotPlanet row {linked.RowId}?")) return;
        ApplyMutationResult(_planetRelationships.DeleteLinkedPlotPlanet(
            planet,
            CaptureHistoryPresentation(
                planet.Key,
                new ViewContext(planet.System?.ClusterRowId, planet.SystemRowId))));
    }

    private void DeleteLinkedMap(Planet planet)
    {
        if (Workspace is null || planet.LinkedMap is not { } linked || !Confirm($"Delete Map row {linked.RowId} and clear its Planet link?")) return;
        var target = ResolveWritableTarget(planet);
        if (target is null) return;
        ApplyMutationResult(_planetRelationships.DeleteLinkedMap(
            planet,
            target,
            CaptureHistoryPresentation(
                planet.Key,
                new ViewContext(planet.System?.ClusterRowId, planet.SystemRowId))));
    }

    public bool CanMoveOwnedRow(GalaxyMapRow row)
        => row is GalaxySystem or Planet;

    private void MoveRowDialog(GalaxyMapRow source)
    {
        if (Document is null || source is not (GalaxySystem or Planet))
        {
            return;
        }

        var target = ResolveWritableTarget(source);
        if (target is null)
        {
            return;
        }

        IReadOnlyList<MoveDestinationChoice> choices;
        try
        {
            choices = _rowAuthoring.GetMoveDestinations(source);
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            Fail(exception.Message);
            return;
        }

        if (choices.Count == 0)
        {
            Fail($"No alternative {(source is GalaxySystem ? "Clusters" : "Systems")} are available.");
            return;
        }

        var options = choices.Select(choice => new MoveDestinationOption(
            choice.RowId,
            choice.DisplayName,
            choice.Detail,
            choice.CurrentLabel,
            choice.ResultingLabel)).ToArray();
        if (_dialogs.ChooseMoveDestination(source, options) is { } destination)
        {
            MoveRow(source, destination.RowId, target);
        }
    }

    public bool MoveRow(GalaxyMapRow source, int destinationParentRowId)
    {
        var target = ResolveWritableTarget(source);
        return target is not null && MoveRow(source, destinationParentRowId, target);
    }

    private bool MoveRow(GalaxyMapRow source, int destinationParentRowId, GalaxyMapModule target)
    {
        var result = _rowAuthoring.Move(
            source,
            destinationParentRowId,
            target,
            CaptureHistoryPresentation(source.Key, CaptureView()));
        if (!result.Succeeded)
        {
            return Fail(result.Error ?? result.Message);
        }
        ApplyMutationResult(result);
        return true;
    }

    private void DeleteRow(GalaxyMapRow row)
    {
        if (!Confirm($"Delete {row.Table} row {row.RowId} ({RowDisplayName(row)})?"))
        {
            return;
        }
        ApplyMutationResult(_rowAuthoring.Delete(row, CaptureHistoryPresentation()));
    }

    private void BeginRelayCreation(Cluster source)
    {
        var result = _relay.BeginCreation(source);
        if (!result.Succeeded)
        {
            Fail(result.Error ?? result.Message);
            return;
        }

        ErrorMessage = string.Empty;
        NavigateGalaxy();
        _navigation.TrySelectWithoutNavigation(source.Key);
        _navigation.RefreshInspector(source);
        StatusMessage = result.Message;
    }

    private void BeginRelayRedirect(Cluster source, RelayConnection relay)
    {
        var targetModule = ResolveWritableTarget(relay);
        if (targetModule is null)
        {
            return;
        }

        var result = _relay.BeginRedirect(source, relay, targetModule);
        if (!result.Succeeded)
        {
            Fail(result.Error ?? result.Message);
            return;
        }

        OnActiveModuleChanged();
        ErrorMessage = string.Empty;
        NavigateGalaxy();
        _navigation.TrySelectWithoutNavigation(source.Key);
        _navigation.RefreshInspector(source);
        StatusMessage = result.Message;
    }

    private void CancelRelayCreation()
    {
        if (_relay.Cancel() is not { } sourceKey)
        {
            return;
        }

        NavigateGalaxy();
        if (Workspace?.Resolve(sourceKey) is Cluster source)
        {
            _navigation.TrySelectWithoutNavigation(source.Key);
            _navigation.RefreshInspector(source);
        }
        UpdateDocumentSummary(null);
    }

    private void RemoveRelay(RelayConnection relay)
    {
        if (_navigation.SelectedRow is not Cluster selectedCluster)
        {
            Fail("Create or open a writable module before removing Relay connections.");
            return;
        }

        ApplyMutationResult(_relay.Remove(
            relay,
            selectedCluster,
            CaptureHistoryPresentation(selectedCluster.Key, ViewContext.Galaxy)));
    }
}
