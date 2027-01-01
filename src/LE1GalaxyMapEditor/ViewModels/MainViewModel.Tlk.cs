using System.Windows;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Views;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    public RelayCommand OpenTlkEditorCommand { get; }

    public void OpenTlkEditor(string? reference = null)
    {
        if (ActiveModule is not { IsPccBacked: true, IsReadOnly: false } module)
        {
            Fail("Open a writable DLC module to edit its GlobalTlk text.");
            return;
        }
        var targets = _tlkService.Targets(module);
        if (targets.Count == 0)
        {
            Fail($"No editable GlobalTlk PCC found in {module.Tag}. Place a supported GlobalTlk PCC in " +
                 "CookedPCConsole and refresh. Registered resources and the galaxy-map PCC are read-only for TLK edits.");
            return;
        }

        var dialog = new TlkEditorWindow(module, _tlkService, targets, reference, StageTlk)
        {
            Owner = Application.Current?.MainWindow
        };
        dialog.ShowDialog();
    }

    internal WorkflowResult StageTlk(TlkExportTarget target, int id, string text, bool both, bool append = false)
    {
        var writable = _tlkService.Targets(ActiveModule);
        if (ActiveModule is not { IsReadOnly: false, IsPccBacked: true } module || !writable.Contains(target))
            return WorkflowResult.Failure("The chosen export is no longer available in the active module.");
        if (id <= 0) return WorkflowResult.Failure("Enter a positive StrRef.");
        if (text.Contains('\0')) return WorkflowResult.Failure("Remove embedded null characters before staging text.");
        text = text.ReplaceLineEndings("\n");

        IReadOnlyList<TlkExportTarget> targets = [target];
        if (append)
        {
            var plan = _tlkService.PlanAppend(target, writable);
            if (plan is null || plan.StringRef != id)
                return WorkflowResult.Failure("This StrRef is no longer the next free ID. Start a new string again.");
            targets = plan.ForExport(target, both);
        }
        else if (both)
        {
            if (GalaxyMapTlkService.Counterpart(target, writable) is not { } sibling)
                return WorkflowResult.Failure("No unambiguous paired TLK export is available.");
            targets = [target, sibling];
        }
        var edits = targets.Where(item => _tlkService.Text(item, id) != text)
            .Select(item => new TlkTextEdit(item, id, _tlkService.OriginalText(item, id), text)).ToArray();
        if (edits.Length == 0) return WorkflowResult.Success("This text is already current.");

        var packages = targets.DistinctBy(item => item.PackagePath, StringComparer.OrdinalIgnoreCase).ToArray();
        try
        {
            foreach (var package in packages) TlkPackageWriter.CheckSource(module, package);
        }
        catch (Exception e) when (IsExpectedOperationFailure(e))
        {
            return WorkflowResult.Failure(e.Message);
        }
        var result = _edits.ExecuteSessionMutation(new SessionMutationRequest(
            () =>
            {
                foreach (var edit in edits) _session.Changes.StageTlk(edit);
            },
            () => { }, // ExecuteSessionMutation restores the change-set snapshot itself.
            ChangeImpact.For([GalaxyMapTable.Cluster, GalaxyMapTable.System, GalaxyMapTable.Planet, GalaxyMapTable.PlotPlanet],
                isStructural: false),
            CaptureHistoryPresentation(),
            packages.Length > 1 ? $"Added StrRef {id} to {packages.Length} TLK packages."
                : $"Updated {target.Locale} StrRef {id} in {target.FileName}."));
        if (!result.Succeeded) return result;

        RefreshMapNames();
        if (_navigation.SelectedRow is { } selected) _navigation.RefreshInspector(selected);
        else if (Inspector.InspectedRow is { } inspected) Inspector.Inspect(inspected);
        if (IsTableViewVisible) TableViewer.RefreshIfNeeded();
        StatusMessage = result.Message;
        ErrorMessage = string.Empty;
        return result;
    }
}
