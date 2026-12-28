using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.Workflows.Editing;

public sealed record EditMutationRequest(
    IReadOnlyCollection<GalaxyMapRowKey> AffectedRows,
    IReadOnlyCollection<GalaxyMapTable> Tables,
    Action Mutation,
    HistoryPresentationState Presentation,
    string SuccessMessage,
    bool IsStructural = true);

public sealed record HistoryRestoreResult(
    bool Succeeded,
    string Message,
    HistoryPresentationState? Presentation = null,
    ChangeImpact? Impact = null,
    string? Error = null);

public sealed record SessionMutationRequest(
    Action Mutation,
    Action Rollback,
    ChangeImpact Impact,
    HistoryPresentationState Presentation,
    string SuccessMessage);

public sealed class EditSessionService
{
    private readonly EditorSession _session;
    private readonly GalaxyMapCsvWriter _legacyCsvWriter;
    private readonly PccGalaxyMapWriter _pccWriter;
    private readonly GalaxyMapModuleManifestStore _manifestStore;
    private readonly GalaxyMapModuleProfileStore _profileStore;
    private EditCheckpoint? _pendingEdit;

    private sealed record EditCheckpoint(EditHistorySnapshot History, EditChangeSetSnapshot Changes);

    public EditSessionService(
        EditorSession session,
        GalaxyMapCsvWriter? writer = null,
        GalaxyMapModuleManifestStore? manifestStore = null,
        PccGalaxyMapWriter? pccWriter = null,
        GalaxyMapModuleProfileStore? profileStore = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _legacyCsvWriter = writer ?? new GalaxyMapCsvWriter();
        _pccWriter = pccWriter ?? new PccGalaxyMapWriter();
        _manifestStore = manifestStore ?? new GalaxyMapModuleManifestStore();
        _profileStore = profileStore ?? new GalaxyMapModuleProfileStore();
    }

    public bool IsApplying { get; private set; }
    public bool CanUndo => _session.History.CanUndo;
    public bool CanRedo => _session.History.CanRedo;

    public void MarkTableDirty(GalaxyMapModule module, GalaxyMapTable table)
        => _session.Changes.MarkTable(module.Tag, table);

    public void MarkMetadataDirty(GalaxyMapModule module)
        => _session.Changes.MarkMetadata(module.Tag);

    public void StageFile(PendingFileWrite pending)
        => _session.Changes.StageFile(pending);

    public bool RemovePendingFile(string moduleTag, string relativePath)
        => _session.Changes.RemovePendingFile(moduleTag, relativePath);

    public void RemoveModuleChanges(string moduleTag)
        => _session.Changes.RemoveModule(moduleTag);

    public void StageWorkspaceModuleAdded(GalaxyMapModule module)
        => _session.Changes.StageWorkspaceModuleAdded(module);

    public void StageWorkspaceModuleRemoved(GalaxyMapModule module)
        => _session.Changes.StageWorkspaceModuleRemoved(module);

    public void MigrateModuleTag(string oldTag, string newTag)
        => _session.Changes.MigrateModuleTag(oldTag, newTag);

    public void Publish(ChangeImpact impact) => _session.Publish(impact);

    public void BeginUserEdit(HistoryPresentationState presentation)
    {
        if (_session.Workspace is not null) _pendingEdit ??= CaptureCheckpoint(presentation);
    }

    private EditCheckpoint CaptureCheckpoint(HistoryPresentationState presentation)
    {
        // The undo entry already owns a copy of staged data, including any pending files.
        // Use that same snapshot for rollback rather than copying the contents twice.
        var state = CaptureState(presentation);
        var checkpoint = new EditCheckpoint(_session.History.Capture(), state.Changes);
        _session.History.PushUndo(state);
        _session.History.ClearRedo();
        return checkpoint;
    }

    public void CancelUserEdit()
    {
        if (_pendingEdit is not null) RestoreCheckpoint(_pendingEdit);
        _pendingEdit = null;
    }

    private void RestoreCheckpoint(EditCheckpoint checkpoint)
    {
        _session.Changes.Restore(checkpoint.Changes);
        _session.History.Restore(checkpoint.History);
    }

    public WorkflowResult CompleteObservedEdit(
        GalaxyMapRow row,
        GalaxyMapModule module,
        string column,
        HistoryPresentationState presentation)
    {
        try
        {
            GalaxyMapRowAuthoring.EnsureSnapshot(row).MarkDirty(column);
            _session.Changes.MarkTable(module.Tag, row.Table);
            _session.Workspace?.Recompose();
            var impact = ChangeImpact.For([row.Table], [row.Key], isStructural: false);
            _session.Publish(impact);
            _pendingEdit = null;
            return WorkflowResult.Success(
                $"Staged {row.Table} row {row.RowId} in {module.Tag}.",
                presentation.SelectionKey ?? row.Key,
                presentation.Navigation,
                impact);
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            CancelUserEdit();
            _session.Workspace?.Recompose();
            return WorkflowResult.Failure(exception.Message, presentation.SelectionKey);
        }
    }

    public WorkflowResult ExecuteMutation(EditMutationRequest request)
    {
        if (_session.Workspace?.ActiveLayer is not { } layer)
        {
            return WorkflowResult.Failure("A writable active module is required for this edit.", request.Presentation.SelectionKey);
        }

        var impact = ChangeImpact.For(request.Tables, request.AffectedRows, request.IsStructural);
        var backups = impact.Rows.ToDictionary(
            key => key,
            key => layer.Find(key) is { } row ? GalaxyMapRowCloner.Clone(row) : null);
        return ExecuteSessionMutation(new SessionMutationRequest(
            () =>
            {
                request.Mutation();
                _session.Changes.MarkTables(layer.Module.Tag, impact.Tables);
            },
            () => RestoreRows(layer, backups),
            impact,
            request.Presentation,
            request.SuccessMessage), recomposeRows: true);
    }

    public WorkflowResult ExecuteSessionMutation(SessionMutationRequest request) =>
        ExecuteSessionMutation(request, recomposeRows: false);

    private WorkflowResult ExecuteSessionMutation(SessionMutationRequest request, bool recomposeRows)
    {
        if (_session.Workspace is not { } workspace)
        {
            return WorkflowResult.Failure("A workspace is required for this edit.", request.Presentation.SelectionKey);
        }

        // A field editor may already have captured the pre-edit values before its setter ran.
        var checkpoint = _pendingEdit;
        _pendingEdit = null;
        try
        {
            checkpoint ??= CaptureCheckpoint(request.Presentation);
            IsApplying = true;
            request.Mutation();
            if (recomposeRows) workspace.Recompose();
            _session.Publish(request.Impact);
            return WorkflowResult.Success(
                $"Staged: {request.SuccessMessage}",
                request.Presentation.SelectionKey,
                request.Presentation.Navigation,
                request.Impact);
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            request.Rollback();
            if (checkpoint is not null) RestoreCheckpoint(checkpoint);
            if (recomposeRows) workspace.Recompose();
            return WorkflowResult.Failure(exception.Message, request.Presentation.SelectionKey);
        }
        finally
        {
            IsApplying = false;
        }
    }

    public WorkflowResult Commit(Action? persistWorkspace = null)
    {
        var workspace = _session.Workspace;
        if (workspace is null || !_session.Changes.HasChanges)
        {
            return WorkflowResult.Success(string.Empty);
        }

        if (ValidateChangedPlanetShaders(workspace) is { } shaderError)
        {
            return WorkflowResult.Failure(shaderError);
        }

        var failedModules = new List<string>();
        var committedProgress = false;
        var committedTables = new HashSet<GalaxyMapTable>();
        var committedRows = new HashSet<GalaxyMapRowKey>();
        var completedModuleTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in _session.Changes.ModuleTags().ToArray())
        {
            var layer = workspace.ModuleLayers.FirstOrDefault(candidate =>
                string.Equals(candidate.Module.Tag, tag, StringComparison.OrdinalIgnoreCase));
            if (layer is null)
            {
                failedModules.Add($"{tag}: module is no longer mounted");
                continue;
            }

            try
            {
                var talkPackages = _session.Changes.TalkEdits
                    .Where(edit => string.Equals(edit.Target.ModuleTag, tag, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(edit => edit.Target.PackagePath, StringComparer.OrdinalIgnoreCase)
                    .Select(group => group.ToArray()).ToArray();
                // A stale TLK must fail before a 2DA that refers to its new text is written.
                foreach (var changes in talkPackages)
                    TlkPackageWriter.CheckSource(layer.Module, changes[0].Target);

                var files = _session.Changes.FilesFor(tag);
                foreach (var pending in files)
                {
                    var targetPath = GalaxyMapTextureService.ResolveModuleTexturePath(layer.Module, pending.RelativePath)
                        ?? throw new InvalidOperationException($"Invalid module file path '{pending.RelativePath}'.");
                    AtomicFileWriter.Write(targetPath, pending.Contents);
                    committedProgress = true;
                }

                var tables = _session.Changes.TablesFor(tag);
                if (tables.Count > 0)
                {
                    var dirtyRows = tables.ToDictionary(
                        table => table,
                        table => layer.Rows(table)
                            .Where(row => row.CsvSnapshot?.DirtyColumns.Count > 0)
                            .Select(row => row.Key)
                            .ToArray());
                    if (layer.SourcePackagePath is not null)
                    {
                        _pccWriter.WriteTables(layer, tables);
                        committedProgress = true;
                        foreach (var table in tables)
                        {
                            committedTables.Add(table);
                            committedRows.UnionWith(dirtyRows[table]);
                        }
                    }
                    else
                    {
                        _legacyCsvWriter.WriteTables(layer, tables, table =>
                        {
                            committedProgress = true;
                            committedTables.Add(table);
                            committedRows.UnionWith(dirtyRows[table]);
                        });
                    }
                }

                // PCCs are independent commit boundaries. Never replay a successful
                // replacement against its old fingerprint if a later file fails.
                foreach (var changes in talkPackages)
                {
                    TlkPackageWriter.Write(layer.Module, changes);
                    committedProgress = true;
                    _session.Changes.ClearTlk(changes);
                }

                var metadataDirty = _session.Changes.IsMetadataDirty(tag);
                if (metadataDirty && layer.Module.IsPccBacked)
                {
                    _profileStore.Save(GalaxyMapModuleProfile.FromModule(layer.Module));
                    committedProgress = true;
                }
                var hasOwnedManifest = layer.Module.FolderPath is { } folderPath &&
                                       File.Exists(Path.Combine(folderPath, GalaxyMapModuleManifestStore.FileName));
                if (!layer.Module.IsPccBacked && (metadataDirty || files.Count > 0) &&
                    (!layer.Module.IsReadOnly || hasOwnedManifest))
                {
                    _manifestStore.Save(layer.Module);
                    committedProgress = true;
                }
                else if (metadataDirty && layer.Module.IsReadOnly)
                {
                    // Legacy read-only mounts intentionally have no module.json. Their
                    // editable presentation metadata is authoritative in workspace.json,
                    // so the caller must supply that durable boundary before its staged
                    // flag can clear.
                    if (persistWorkspace is null)
                    {
                        throw new InvalidOperationException(
                            $"Read-only module {layer.Module.Tag} has no manifest; workspace persistence is required to commit its metadata.");
                    }
                }

                // A TLK-only edit is complete at the verified PCC boundary.
                // It changes no workspace settings, and cannot be replayed if an
                // unrelated workspace.json replacement subsequently fails.
                if (_session.Changes.ContainsModule(tag)) completedModuleTags.Add(tag);
            }
            catch (Exception exception) when (IsExpectedOperationFailure(exception))
            {
                failedModules.Add($"{tag}: {exception.Message}");
            }
        }

        var workspacePersistenceFailed = false;
        var hasWorkspaceChanges = _session.Changes.HasWorkspaceChanges;
        if ((completedModuleTags.Count > 0 || hasWorkspaceChanges) && persistWorkspace is not null)
        {
            try
            {
                // Workspace persistence is part of the commit boundary, not a second
                // best-effort UI step. Keep every completed tag retryable until this
                // single atomic save has succeeded.
                persistWorkspace();
                committedProgress = true;
            }
            catch (Exception exception) when (IsExpectedOperationFailure(exception))
            {
                workspacePersistenceFailed = true;
                failedModules.Add($"workspace: {exception.Message}");
            }
        }

        if (!workspacePersistenceFailed)
        {
            foreach (var tag in completedModuleTags)
            {
                _session.Changes.ClearModule(tag);
            }
            if (hasWorkspaceChanges)
            {
                _session.Changes.ClearWorkspaceChanges();
            }
        }

        if (failedModules.Count > 0)
        {
            var error = committedProgress
                ? "Some changes were committed, but others could not be committed: " +
                  string.Join(" | ", failedModules) +
                  ". Remaining staged changes can be retried."
                : "Some changes could not be committed: " + string.Join(" | ", failedModules);
            if (!committedProgress)
            {
                return WorkflowResult.Failure(error);
            }

            // A successful atomic replacement cannot be undone in memory. Recompose so
            // newly-clean CSV snapshots and any completed modules are reflected by the
            // effective document, then establish a history boundary before publishing.
            workspace.Recompose();
            ClearHistory();
            var impact = ChangeImpact.For(committedTables, committedRows, isStructural: false);
            _session.Publish(impact);
            return new WorkflowResult(
                Succeeded: false,
                Message: error,
                Impact: impact,
                Error: error);
        }

        workspace.Recompose();
        ClearHistory();
        _session.Publish(ChangeImpact.StructuralAll);
        return WorkflowResult.Success("Committed all staged module changes.", impact: ChangeImpact.StructuralAll);
    }

    private string? ValidateChangedPlanetShaders(GalaxyMapWorkspace workspace)
    {
        foreach (var tag in _session.Changes.ModuleTags())
        {
            if (!_session.Changes.TablesFor(tag).Contains(GalaxyMapTable.Planet))
            {
                continue;
            }

            var layer = workspace.ModuleLayers.FirstOrDefault(candidate =>
                string.Equals(candidate.Module.Tag, tag, StringComparison.OrdinalIgnoreCase));
            if (layer is null)
            {
                continue;
            }

            foreach (var planet in layer.Planets.Where(PlanetAppearanceCodec.IsAppearanceCapable))
            {
                var snapshot = planet.CsvSnapshot;
                if (snapshot is null || !PlanetAppearanceSchema.Columns.Any(snapshot.IsDirty))
                {
                    continue;
                }

                var result = PlanetShaderNameValidator.Validate(
                    workspace,
                    planet.Key,
                    PlanetAppearanceCodec.Decode(planet),
                    tag);
                if (!result.IsValid)
                {
                    return $"Planet row {planet.RowId} in {tag} cannot be committed: {result.Message}";
                }
            }
        }

        return null;
    }

    public HistoryRestoreResult Undo(HistoryPresentationState currentPresentation)
    {
        if (_session.Workspace is null || !_session.History.CanUndo)
        {
            return new HistoryRestoreResult(false, string.Empty);
        }

        _session.History.PushRedo(CaptureState(currentPresentation));
        return RestoreState(_session.History.PopUndo(), "Undid the last staged change.");
    }

    public HistoryRestoreResult Redo(HistoryPresentationState currentPresentation)
    {
        if (_session.Workspace is null || !_session.History.CanRedo)
        {
            return new HistoryRestoreResult(false, string.Empty);
        }

        _session.History.PushUndo(CaptureState(currentPresentation));
        return RestoreState(_session.History.PopRedo(), "Redid the staged change.");
    }

    public void ClearHistory()
    {
        _session.History.Clear();
        _pendingEdit = null;
    }

    private EditorHistoryState CaptureState(HistoryPresentationState presentation)
    {
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var layers = _session.Workspace!.ModuleLayers.Select(GalaxyMapLayerCloner.Clone).ToArray();
        var changes = _session.Changes.Capture();
        var allocatedBytes = Math.Max(1, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        return new EditorHistoryState(
            layers,
            _session.ActiveModule?.Tag,
            changes,
            presentation,
            allocatedBytes);
    }

    private HistoryRestoreResult RestoreState(EditorHistoryState state, string message)
    {
        if (_session.Workspace is null)
        {
            return new HistoryRestoreResult(false, string.Empty);
        }

        var restored = new GalaxyMapWorkspace(_session.Workspace.BaseLayer, state.Layers);
        var active = restored.Modules.FirstOrDefault(module =>
            string.Equals(module.Tag, state.ActiveModuleTag, StringComparison.OrdinalIgnoreCase));
        if (active is { IsReadOnly: false })
        {
            restored.SetActiveModule(active);
        }

        _session.Workspace = restored;
        _session.Changes.Restore(state.Changes);
        _pendingEdit = null;
        _session.Publish(ChangeImpact.StructuralAll);
        return new HistoryRestoreResult(true, message, state.Presentation, ChangeImpact.StructuralAll);
    }

    private static void RestoreRows(
        GalaxyMapLayer layer,
        IReadOnlyDictionary<GalaxyMapRowKey, GalaxyMapRow?> backups)
    {
        foreach (var (key, backup) in backups)
        {
            if (layer.Find(key) is { } current)
            {
                layer.Remove(current);
            }

            if (backup is not null)
            {
                layer.Upsert(backup);
            }
        }
    }

    private static bool IsExpectedOperationFailure(Exception exception)
        => exception is GalaxyMapLoadException or IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or OverflowException;

}
