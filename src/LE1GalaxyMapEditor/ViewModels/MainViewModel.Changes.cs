using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Views;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LE1GalaxyMapEditor.Workflows.Queries;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    public bool CommitPendingChanges()
    {
        var selectionKey = _navigation.SelectedKey;
        var view = CaptureView();
        var pendingTexts = _session.Changes.TalkEdits.Count;
        var result = _edits.Commit(_workspaceWorkflows.CommitCurrentWorkspace);
        if (pendingTexts != _session.Changes.TalkEdits.Count)
        {
            _tlkService.Reload(Workspace?.Modules);
            TableViewer.Invalidate();
        }
        if (!result.Succeeded)
        {
            if (result.Impact is not null && Workspace is not null)
            {
                RefreshWorkspace(selectionKey, view, null);
            }
            NotifyPendingChanges();
            return Fail(result.Error ?? result.Message);
        }

        if (Workspace is null || string.IsNullOrEmpty(result.Message))
        {
            return true;
        }

        RefreshWorkspace(_navigation.SelectedKey, CaptureView(), result.Message);
        ErrorMessage = string.Empty;
        NotifyPendingChanges();
        return true;
    }

    public CommitPreview CreateCommitPreview() => _commitPreviewBuilder.Build(_session);

    private void ReviewAndCommitPendingChanges()
    {
        CommitPreview preview;
        try
        {
            preview = CreateCommitPreview();
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            Fail($"Unable to review staged changes. {exception.Message}");
            return;
        }
        if (preview.ChangeCount > 0 && _dialogs.ReviewCommit(preview))
        {
            CommitPendingChanges();
        }
    }

    public void DiscardPendingChanges()
    {
        if (!HasPendingChanges)
        {
            return;
        }

        var revision = _session.Revision;
        ReloadRememberedWorkspace();
        if (_session.Revision == revision)
        {
            return;
        }
        StatusMessage = "Discarded all uncommitted changes.";
    }

    /// <summary>
    /// Abandons process-local edit state when the application is committed to
    /// shutting down. This deliberately does not publish, recompose, validate, or
    /// rebuild presentation state: the remaining in-memory workspace is not safe to
    /// continue editing and is about to be released with the window.
    /// </summary>
    public void AbandonPendingChangesForShutdown()
    {
        _validation.Cancel();
        ClearTransientEditState();
    }

    public bool RefreshRememberedWorkspace()
    {
        var protectLiveEdits = HasPendingChanges;
        if (protectLiveEdits && !Confirm(
                "Refreshing reloads BASEGAME and every module remembered in workspace.json. Discard all uncommitted changes?"))
        {
            StatusMessage = "Refresh cancelled; staged changes were left intact.";
            return false;
        }

        // With no staged data at risk, Refresh follows workspace.json as the
        // authority and may intentionally unmount an externally removed entry.
        var restoredCleanly = ReloadRememberedWorkspace(
            requireCurrentlyMountedModules: protectLiveEdits);
        if (restoredCleanly)
        {
            StatusMessage = Workspace?.ModuleLayers.Count > 0
                ? $"Refreshed BASEGAME and {Workspace.ModuleLayers.Count} remembered module(s); validation is up to date."
                : "Refreshed BASEGAME; no remembered modules were configured.";
        }

        return restoredCleanly;
    }

    private void ClearTransientEditState()
    {
        _session.Changes.Clear();
        _edits.ClearHistory();
    }

    private void BeginUserEdit()
        => _edits.BeginUserEdit(CaptureHistoryPresentation());

    private HistoryPresentationState CaptureHistoryPresentation(
        GalaxyMapRowKey? selectionKey = null,
        ViewContext? view = null)
    {
        var context = view ?? CaptureView();
        return new HistoryPresentationState(
            selectionKey ?? _navigation.SelectedKey,
            new NavigationTarget(context.ClusterRowId, context.SystemRowId),
            _navigation.PreferredInstanceTag,
            _navigation.InspectPhysicalInstance);
    }

    private void Undo()
    {
        var result = _edits.Undo(CaptureHistoryPresentation());
        ApplyHistoryRestore(result);
    }

    private void Redo()
    {
        var result = _edits.Redo(CaptureHistoryPresentation());
        ApplyHistoryRestore(result);
    }

    private void ApplyHistoryRestore(HistoryRestoreResult result)
    {
        if (!result.Succeeded || result.Presentation is not { } presentation)
        {
            return;
        }

        Workspace = _session.Workspace;
        _tlkService.Reload(Workspace?.Modules, onlyIfMountsChanged: true);
        _navigation.RestoreInspectionState(
            presentation.PreferredInstanceTag,
            presentation.InspectPhysicalInstance);
        RefreshWorkspace(
            presentation.SelectionKey,
            new ViewContext(presentation.Navigation.ClusterRowId, presentation.Navigation.SystemRowId),
            result.Message);
        NotifyPendingChanges();
        NotifyHistoryChanged();
    }

    private void ConfirmDiscardChanges()
    {
        if (Confirm("Discard every uncommitted change?"))
        {
            DiscardPendingChanges();
        }
    }
}
