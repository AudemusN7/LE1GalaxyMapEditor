using System.ComponentModel;
using System.Globalization;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Presentation;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LE1GalaxyMapEditor.Workflows.Ports;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    private bool ApplyManagedInspectorEdit(GalaxyMapRow inspectedRow, string propertyName, object? value)
    {
        if (!_inspectorEdits.IsManaged(inspectedRow, propertyName, value))
        {
            return false;
        }

        var target = ResolveWritableTarget(inspectedRow);
        if (target is null)
        {
            _edits.CancelUserEdit();
            RestoreInspector();
            return true;
        }

        var edit = _inspectorEdits.ApplyEdit(
            inspectedRow,
            propertyName,
            value,
            target,
            CaptureHistoryPresentation(inspectedRow.Key));
        if (!edit.Handled)
        {
            return false;
        }

        if (edit.Result is not null)
        {
            if (!edit.Result.Succeeded)
            {
                _edits.CancelUserEdit();
                RestoreInspector();
            }
            ApplyMutationResult(edit.Result);
        }
        return true;

        void RestoreInspector()
        {
            // The field already holds the proposed value. Rebind the actual row
            // so the same edit can be attempted again after cancelling the picker.
            if (_navigation.SelectedRow is { } selected) _navigation.RefreshInspector(selected);
            else Inspector.Inspect(inspectedRow);
        }
    }

    private WorkflowResult ApplyTableCellEdit(GalaxyMapRowKey key, string column, string token)
    {
        var row = Workspace?.Resolve(key);
        if (row is null)
        {
            return WorkflowResult.Failure($"{key.Table} row {key.RowId} is no longer present.", key);
        }

        var target = ResolveWritableTarget(row, preferActiveModule: true);
        if (target is null)
        {
            var message = HasError
                ? ErrorMessage
                : "Cell edit cancelled; the source row was left unchanged.";
            return WorkflowResult.Failure(message, key);
        }

        GalaxyMapModule? renamedTextureModule = null;
        if (row is Planet planet && PlanetAppearanceSchema.Properties.Any(definition =>
                definition.Editor == PlanetAppearanceEditorKind.Texture &&
                definition.Columns.Contains(column, StringComparer.OrdinalIgnoreCase)))
        {
            var oldPath = PlanetAppearanceCodec.Decode(planet)[column];
            renamedTextureModule = PlanetTextureWorkflow.CreateRenamedReference(
                target,
                oldPath,
                token,
                out var renameError);
            if (renameError is not null)
            {
                return WorkflowResult.Failure(renameError, key);
            }
        }

        var view = CaptureView();
        _isApplyingTableCellEdit = true;
        try
        {
            var result = _inspectorEdits.ApplyTableCellEdit(
                row,
                column,
                token,
                target,
                CaptureHistoryPresentation(key, view));
            if (!result.Succeeded)
            {
                StatusMessage = result.Error ?? result.Message;
                return result;
            }

            if (renamedTextureModule is not null && Workspace is { } workspace)
            {
                workspace.ReplaceModule(target, renamedTextureModule);
                _edits.MarkMetadataDirty(renamedTextureModule);
            }

            _navigation.PreferredInstanceTag = target.Tag;
            RefreshWorkspace(
                result.SelectionKey ?? key,
                view,
                result.Message,
                preserveHierarchy: result.Impact?.IsStructural != true,
                deferValidation: true);
            ErrorMessage = string.Empty;
            return result;
        }
        finally
        {
            _isApplyingTableCellEdit = false;
        }
    }

    private void ModelOnPropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (_isApplying || _edits.IsApplying || sender is not GalaxyMapRow row ||
            !_inspectorEdits.TryGetCsvColumn(row, eventArgs.PropertyName, out _))
        {
            return;
        }

        if (Workspace is null)
        {
            if (CurrentViewModel is MapViewModelBase legacyMap)
            {
                legacyMap.Refresh();
            }

            if (row is Cluster changedCluster &&
                eventArgs.PropertyName == nameof(Cluster.Background) &&
                CurrentViewModel is ClusterViewModel clusterView &&
                ReferenceEquals(clusterView.Cluster, changedCluster))
            {
                clusterView.UpdateBackgroundTexture(_textures.GetClusterTexture(changedCluster.Background));
            }

            return;
        }

        var view = CaptureView();
        var selectionKey = _navigation.SelectedKey ?? row.Key;
        var physicalLayer = Workspace.Layers.FirstOrDefault(candidate => ReferenceEquals(candidate.Find(row.Key), row));
        var targetModule = physicalLayer?.Module ?? ResolveWritableTarget(row);
        if (targetModule is null)
        {
            _edits.CancelUserEdit();
            Workspace.Recompose();
            RefreshWorkspace(selectionKey, view, null);
            if (!HasError)
            {
                StatusMessage = "Edit cancelled; the source row was left unchanged.";
            }
            return;
        }

        var result = _inspectorEdits.ApplyScalarEdit(
            row,
            eventArgs.PropertyName!,
            targetModule,
            CaptureHistoryPresentation(selectionKey, view));
        if (!result.Succeeded)
        {
            RefreshWorkspace(selectionKey, view, null);
            Fail(result.Error ?? result.Message);
            return;
        }

        _navigation.PreferredInstanceTag = targetModule.Tag;
        RefreshWorkspace(
            selectionKey,
            view,
            result.Message,
            preserveHierarchy: true,
            deferValidation: true);
        ErrorMessage = string.Empty;
    }

    private void ExecuteInspectorAction(GalaxyMapRow row, InspectorActionDescriptor action)
    {
        switch (action.Id)
        {
            case InspectorActionId.LinkClusterTexture when row is Cluster cluster:
                LinkClusterTexture(cluster);
                break;
            case InspectorActionId.ConfigureLandableDestination when row is Planet planet:
                ConfigureLandableDestination(planet);
                break;
            case InspectorActionId.AddPlotPlanet when row is Planet planet:
                AddPlotPlanet(planet);
                break;
            case InspectorActionId.AddLinkedMap when row is Planet planet:
                AddLinkedMap(planet);
                break;
            case InspectorActionId.DeleteLinkedPlotPlanet when row is Planet planet:
                DeleteLinkedPlotPlanet(planet);
                break;
            case InspectorActionId.DeleteLinkedMap when row is Planet planet:
                DeleteLinkedMap(planet);
                break;
            case InspectorActionId.BeginRelayCreation when row is Cluster cluster:
                BeginRelayCreation(cluster);
                break;
            case InspectorActionId.CancelRelayEdit:
                CancelRelayCreation();
                break;
            case InspectorActionId.RedirectRelay when row is Cluster cluster &&
                                                       action.Payload is RelayConnection relay:
                BeginRelayRedirect(cluster, relay);
                break;
            case InspectorActionId.RemoveRelay when action.Payload is RelayConnection relay:
                RemoveRelay(relay);
                break;
        }
    }

    private GalaxyMapModule? ChooseEditTarget(GalaxyMapRow row)
    {
        if (Workspace is null)
        {
            return null;
        }

        var candidates = Workspace.Modules.Where(module => !module.IsReadOnly && !module.IsBaseGame)
            .OrderByDescending(module => module.LoadOrder)
            .ThenBy(module => module.Tag, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
        {
            Fail("Create or open a writable module before editing source rows.");
            return null;
        }

        var target = _dialogs.ChooseEditTarget(row, candidates, ActiveModule);
        if (target is null)
        {
            ErrorMessage = string.Empty;
            StatusMessage = $"Edit cancelled. {row.Table} #{row.RowId} was left unchanged.";
        }
        return target;
    }

    private GalaxyMapModule? ResolveWritableTarget(GalaxyMapRow row, bool preferActiveModule = false)
    {
        if (Workspace is null)
        {
            return null;
        }

        if (row.Origin?.Module is { IsReadOnly: false, IsBaseGame: false } origin)
        {
            var owner = Workspace.Modules.FirstOrDefault(module =>
                string.Equals(module.Tag, origin.Tag, StringComparison.OrdinalIgnoreCase));
            if (owner is null) Fail($"Cannot edit {row.Table} #{row.RowId}. {origin.Tag} is no longer open.");
            return owner;
        }

        if (preferActiveModule && ActiveModule is { IsReadOnly: false, IsBaseGame: false } active)
        {
            return active;
        }

        return ChooseEditTarget(row);
    }
}
