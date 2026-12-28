using System.IO;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Ports;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    public bool LoadBuiltIn()
    {
        var result = _workspaceWorkflows.LoadBuiltIn();
        if (!result.Succeeded)
        {
            ErrorMessage = result.Error ?? result.Message;
            StatusMessage = "The built-in LE1 galaxy map could not be loaded.";
            return false;
        }

        AttachWorkspace(_session.Workspace!, result.Message);
        ErrorMessage = string.Empty;
        return true;
    }

    /// <summary>
    /// Loads BASEGAME and every remembered module as one session and presentation
    /// transition.
    /// </summary>
    public bool LoadRememberedWorkspace()
        => ApplyRememberedWorkspaceResult(
            _workspaceWorkflows.LoadRememberedWorkspace(),
            resetInspectionState: false,
            startupLoad: true);

    private bool ReloadRememberedWorkspace(bool requireCurrentlyMountedModules = true)
        => ApplyRememberedWorkspaceResult(
            _workspaceWorkflows.ReloadRememberedWorkspace(requireCurrentlyMountedModules),
            resetInspectionState: true,
            startupLoad: false);

    private bool ApplyRememberedWorkspaceResult(
        WorkflowResult result,
        bool resetInspectionState,
        bool startupLoad)
    {
        if (_session.Workspace is null || result.Impact is null)
        {
            ErrorMessage = result.Error ?? result.Message;
            StatusMessage = startupLoad
                ? "The built-in LE1 galaxy map could not be loaded."
                : result.Error ?? result.Message;
            return false;
        }

        if (resetInspectionState)
        {
            _navigation.RestoreInspectionState(null, false);
        }
        AttachWorkspace(_session.Workspace, result.Message);
        ErrorMessage = result.Error ?? string.Empty;
        return result.Succeeded;
    }

    /// <summary>
    /// Legacy full-export loading retained for fixture/reference inspection. It is
    /// always read-only and never becomes an authoring target.
    /// </summary>
    public bool LoadFolder(string folderPath)
    {
        var result = _workspaceWorkflows.LoadReferenceFolder(folderPath);
        if (result.Succeeded && _session.Document is { } document)
        {
            Workspace = null;
            _tlkService.Reload();
            RefreshModuleBarItems();
            AttachDocument(document, null, ViewContext.Galaxy);
            UpdateValidation();
            UpdateDocumentSummary(result.Message);
            ErrorMessage = string.Empty;
            RaiseCommandStates();
            return true;
        }

        ErrorMessage = result.Error ?? result.Message;
        StatusMessage = "The CSV folder could not be loaded. The current document was left unchanged.";
        return false;
    }

    public bool CreateModule(
        string parentFolder,
        string name,
        string tag,
        ModuleColor color,
        ModuleIdReservations reservations,
        int? loadOrder = null)
    {
        var result = _workspaceWorkflows.CreateModule(parentFolder, name, tag, color, reservations, loadOrder);
        return ApplyWorkspaceResult(result);
    }

    public bool OpenExistingModule(string folderPath)
    {
        var result = _workspaceWorkflows.OpenExistingModule(folderPath);
        return ApplyWorkspaceResult(result);
    }

    private void ConfigureBaseGame()
    {
        if (_dialogs.ConfigureBaseGameLocale(BaseGameTlkLocale) is not { } locale ||
            locale == BaseGameTlkLocale)
        {
            return;
        }

        BaseGameTlkLocale = locale;
        _saveBaseGameLocale?.Invoke(locale);
        RefreshMapNames();
        if (_navigation.SelectedRow is { } selectedRow)
        {
            _navigation.RefreshInspector(selectedRow);
        }
        TableViewer.Invalidate();
        if (IsTableViewVisible)
        {
            TableViewer.RefreshIfNeeded();
        }
        StatusMessage = $"BASEGAME TLK locale changed to {locale}.";
    }

    private MELocalization ResolveTlkLocale(GalaxyMapModule module)
        => module.IsBaseGame ? BaseGameTlkLocale : module.TlkLocale;

    public bool CreatePccModule(
        string destinationPackagePath,
        ModuleColor color,
        ModuleIdReservations reservations,
        MELocalization tlkLocale = MELocalization.INT,
        IReadOnlyList<string>? resourcePackagePaths = null,
        string? displayName = null)
    {
        var result = _workspaceWorkflows.CreatePccModule(
            destinationPackagePath,
            color,
            reservations,
            tlkLocale,
            resourcePackagePaths,
            displayName);
        return ApplyWorkspaceResult(result);
    }

    public bool MountReadOnlyModule(
        string folderPath,
        string name,
        string tag,
        ModuleColor color,
        ModuleIdReservations reservations,
        int? loadOrder = null)
    {
        var result = _workspaceWorkflows.MountReadOnlyModule(
            folderPath, name, tag, color, reservations, loadOrder);
        return ApplyWorkspaceResult(result);
    }

    private void CreateModuleDialog()
    {
        if (_usesPccModules)
        {
            var destination = _dialogs.PickNewModulePackage();
            if (destination is null)
            {
                return;
            }
            var cookedDirectory = Path.GetDirectoryName(destination) ?? string.Empty;
            var dlcDirectory = Directory.GetParent(cookedDirectory);
            var dlcName = dlcDirectory?.Name ?? "Galaxy Map Module";
            var autoLoadPath = dlcDirectory is null ? string.Empty : Path.Combine(dlcDirectory.FullName, "AutoLoad.ini");
            var autoLoad = File.Exists(autoLoadPath) ? new AutoloadIni(autoLoadPath) : null;
            var setupResult = _dialogs.ConfigureModule(new ModuleSetupDialogRequest(
                SelectParentFolder: false,
                FolderPath: destination,
                SuggestedName: string.IsNullOrWhiteSpace(autoLoad?.ModName) ? dlcName : autoLoad.ModName,
                SuggestedTag: dlcName,
                SuggestedReservations: ModuleIdReservations.Empty,
                SuggestedLoadOrder: autoLoad?.ModMount ?? 0,
                IdentityReadOnly: true));
            if (setupResult is not null)
            {
                CreatePccModule(
                    destination,
                    setupResult.Color,
                    setupResult.Reservations,
                    setupResult.TlkLocale,
                    setupResult.ResourcePackagePaths,
                    setupResult.Name);
            }
            return;
        }

        var parent = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var result = _dialogs.ConfigureModule(new ModuleSetupDialogRequest(
            SelectParentFolder: true,
            FolderPath: parent,
            SuggestedName: "New Galaxy Map Module",
            SuggestedTag: "NEW_GALAXY_MAP_MODULE",
            SuggestedReservations: ModuleIdReservations.Empty,
            SuggestedLoadOrder: _workspaceWorkflows.NextLoadOrder()));
        if (result is not null)
        {
            CreateModule(result.FolderPath, result.Name, result.Tag, result.Color, result.Reservations, result.LoadOrder);
        }
    }

    private void OpenModuleDialog()
    {
        var selectedPath = _dialogs.PickModuleFolder();
        if (selectedPath is null)
        {
            return;
        }

        if (_usesPccModules)
        {
            OpenExistingModule(selectedPath);
            return;
        }

        var folder = selectedPath;

        if (File.Exists(Path.Combine(folder, GalaxyMapModuleManifestStore.FileName)))
        {
            OpenExistingModule(folder);
            return;
        }

        try
        {
            var name = new DirectoryInfo(folder).Name;
            var result = _dialogs.ConfigureModule(new ModuleSetupDialogRequest(
                SelectParentFolder: false,
                FolderPath: folder,
                SuggestedName: name,
                SuggestedTag: GalaxyMapModule.SuggestTag(name),
                SuggestedReservations: _workspaceWorkflows.InferReservations(folder),
                SuggestedLoadOrder: _workspaceWorkflows.NextLoadOrder()));
            if (result is not null)
            {
                MountReadOnlyModule(folder, result.Name, result.Tag, result.Color, result.Reservations, result.LoadOrder);
            }
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            Fail(exception.Message);
        }
    }

    private void EditModule(GalaxyMapModule module)
    {
        if (Workspace is null || module.IsBaseGame || module.FolderPath is null)
        {
            return;
        }

        var result = _dialogs.ConfigureModule(new ModuleSetupDialogRequest(
            SelectParentFolder: false,
            FolderPath: module.GalaxyMapPackagePath ?? module.FolderPath,
            SuggestedName: module.Name,
            SuggestedTag: module.Tag,
            SuggestedReservations: module.Reservations,
            SuggestedLoadOrder: module.LoadOrder,
            IsEditing: true,
            SuggestedColor: module.Color,
            CanSetActive: !module.IsReadOnly,
            IsActive: ReferenceEquals(module, ActiveModule),
            SetActiveAction: () => SetActiveModule(module),
            UnlinkAction: () => UnlinkModule(module),
            IdentityReadOnly: module.IsPccBacked,
            SuggestedTlkLocale: module.TlkLocale,
            SuggestedResourcePackages: module.ResourcePackagePaths,
            ForgetAction: module.IsPccBacked ? () => ForgetModule(module) : null));
        if (result is null)
        {
            return;
        }

        try
        {
            UpdateModuleMetadata(
                module,
                result.Name,
                result.Tag,
                result.Color,
                result.LoadOrder,
                result.Reservations,
                result.TlkLocale,
                result.ResourcePackagePaths);
        }
        catch (Exception exception) when (IsExpectedOperationFailure(exception))
        {
            Fail(exception.Message);
        }
    }

    public bool SetActiveModule(GalaxyMapModule module)
    {
        var result = _workspaceWorkflows.SetActiveModule(module);
        if (result.Succeeded)
        {
            OnActiveModuleChanged();
            StatusMessage = result.Message;
            ErrorMessage = string.Empty;
            return true;
        }

        return Fail(result.Error ?? result.Message);
    }

    public bool UnlinkModule(GalaxyMapModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (Workspace is null || module.IsBaseGame ||
            Workspace.ModuleLayers.All(layer => !ReferenceEquals(layer.Module, module)))
        {
            return false;
        }

        var hasStagedChanges = _session.Changes.ContainsModule(module.Tag);
        var stagedWarning = hasStagedChanges
            ? "\n\nThis module has staged changes. Unlinking it will discard those changes."
            : string.Empty;
        if (!Confirm(
                $"Unlink {module.Name} [{module.Tag}] from this workspace? Its folder and files will not be deleted.{stagedWarning}"))
        {
            StatusMessage = "Module unlink cancelled.";
            return false;
        }

        var result = _workspaceWorkflows.UnlinkModule(module);
        if (!result.Succeeded)
        {
            OnActiveModuleChanged();
            return Fail(result.Error ?? result.Message);
        }

        if (string.Equals(_navigation.PreferredInstanceTag, module.Tag, StringComparison.OrdinalIgnoreCase))
        {
            _navigation.RestoreInspectionState(null, false);
        }

        _tlkService.Reload(Workspace?.Modules);
        RefreshWorkspace(null, ViewContext.Galaxy, result.Message);
        NotifyPendingChanges();
        ErrorMessage = string.Empty;
        return true;
    }

    public bool ForgetModule(GalaxyMapModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (!module.IsPccBacked)
        {
            return Fail("Only PCC-backed module profiles can be forgotten.");
        }
        if (!Confirm(
                $"Forget {module.Name} [{module.Tag}]? This removes it from the workspace and deletes its " +
                "LE1 Galaxy Map Editor profile. The DLC and every PCC remain untouched."))
        {
            StatusMessage = "Forget module cancelled.";
            return false;
        }

        var result = _workspaceWorkflows.ForgetModule(module);
        if (!result.Succeeded)
        {
            return Fail(result.Error ?? result.Message);
        }

        _tlkService.Reload(Workspace?.Modules);
        RefreshWorkspace(null, ViewContext.Galaxy, result.Message);
        NotifyPendingChanges();
        ErrorMessage = string.Empty;
        return true;
    }

    public bool UpdateModuleMetadata(
        GalaxyMapModule module,
        string name,
        string tag,
        ModuleColor color,
        int loadOrder,
        ModuleIdReservations reservations,
        MELocalization? tlkLocale = null,
        IReadOnlyList<string>? resourcePackagePaths = null)
    {
        var oldTag = module.Tag;
        var result = _workspaceWorkflows.UpdateModuleMetadata(
            module,
            name,
            tag,
            color,
            loadOrder,
            reservations,
            CaptureHistoryPresentation(),
            tlkLocale,
            resourcePackagePaths);
        if (!result.Succeeded)
        {
            return Fail(result.Error ?? result.Message);
        }

        if (string.Equals(_navigation.PreferredInstanceTag, oldTag, StringComparison.OrdinalIgnoreCase))
        {
            _navigation.PreferredInstanceTag = tag;
        }

        RefreshWorkspace(result.SelectionKey, CaptureView(), result.Message);
        return true;
    }

    private void OnActiveModuleChanged()
    {
        OnPropertyChanged(nameof(ActiveModule));
        OnPropertyChanged(nameof(HasActiveModule));
        RaiseCommandStates();
        RefreshModuleBarItems();
    }

    private void RefreshModuleBarItems()
    {
        if (Workspace is null)
        {
            ModuleBarItems.ReplaceAll([]);
            return;
        }

        ModuleBarItems.ReplaceAll(Workspace.Modules.OrderBy(module => module.LoadOrder)
            .ThenBy(module => module.Tag, StringComparer.OrdinalIgnoreCase)
            .Select(module =>
            {
                var isDirty = _session.Changes.ContainsModule(module.Tag);
                return new ModuleBarItemViewModel(
                    module,
                    ReferenceEquals(module, ActiveModule),
                    isDirty,
                    EditModule);
            }));
    }
}
