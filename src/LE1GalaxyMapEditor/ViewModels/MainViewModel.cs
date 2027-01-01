using System.Collections.ObjectModel;
using System.IO;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LE1GalaxyMapEditor.Workflows.Ports;
using LE1GalaxyMapEditor.Workflows.Queries;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Presentation;
using LE1GalaxyMapEditor.Services;
using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed record PlanetDesignerRequestedEventArgs(GalaxyMapRowKey PlanetKey, string ModuleTag);

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly GalaxyMapTextureService _textures;
    private readonly bool _usesPccModules;
    private readonly GalaxyMapTlkService _tlkService;
    private readonly Action<MELocalization>? _saveBaseGameLocale;
    private readonly IEditorDialogs _dialogs;
    private readonly ValidationCoordinator _validation;
    private readonly EditorSession _session = new();
    private readonly EditSessionService _edits;
    private readonly WorkspaceWorkflowService _workspaceWorkflows;
    private readonly RelayWorkflow _relay;
    private readonly ClusterTextureWorkflow _clusterTextures;
    private readonly PlanetTextureWorkflow _planetTextures;
    private readonly PlanetRelationshipWorkflow _planetRelationships;
    private readonly InspectorEditWorkflow _inspectorEdits;
    private readonly RowAuthoringWorkflow _rowAuthoring;
    private readonly PlanetDesignerWorkflow _planetDesigner;
    private readonly HierarchyNavigationCoordinator _navigation;
    private readonly CommitPreviewBuilder _commitPreviewBuilder;
    private readonly object _planetTextureWarmupLock = new();
    private Task? _planetTextureWarmupTask;

    private GalaxyMapWorkspace? _workspace;
    private GalaxyMapDocument? _document;
    private string _statusMessage = "Loading the built-in LE1 galaxy map.";
    private string _errorMessage = string.Empty;
    private bool _isCoordinateGridVisible;
    private bool _isShiftDragMode;
    private CoordinateDragSession? _coordinateDrag;
    private bool _isDiagnosticsPanelOpen;
    private bool _isTableViewVisible;
    private bool _isApplyingTableCellEdit;
    private bool _isApplying;
    private bool _isDisposed;
    private string _hierarchySearch = string.Empty;
    private MELocalization _baseGameTlkLocale;

    public MainViewModel(
        CsvGalaxyMapLoader loader,
        GalaxyMapTextureService? textures = null,
        GalaxyMapWorkspaceStore? workspaceStore = null,
        Func<GalaxyMapRow, IReadOnlyList<GalaxyMapModule>, GalaxyMapModule?>? editTargetSelector = null,
        Func<string, bool>? confirmAction = null,
        IEditorDialogs? dialogs = null,
        IDeferredScheduler? deferredScheduler = null,
        Func<PlanetShaderNameRequest, string?>? shaderNameSelector = null,
        Func<CommitPreview, bool>? commitReviewAction = null,
        Func<ClusterLabelRequest, string?>? clusterLabelSelector = null,
        GalaxyMapProfileWorkspaceStore? profileWorkspaceStore = null,
        GalaxyMapModuleProfileStore? profileStore = null,
        GalaxyMapTlkService? tlkService = null,
        MELocalization baseGameTlkLocale = MELocalization.INT,
        Action<MELocalization>? saveBaseGameLocale = null)
    {
        var manifestStore = new GalaxyMapModuleManifestStore();
        _textures = textures ?? new GalaxyMapTextureService();
        _usesPccModules = workspaceStore is null || profileWorkspaceStore is not null;
        var activeProfileWorkspaceStore = _usesPccModules
            ? profileWorkspaceStore ?? new GalaxyMapProfileWorkspaceStore()
            : null;
        var activeProfileStore = profileStore ?? new GalaxyMapModuleProfileStore();
        _tlkService = tlkService ?? new GalaxyMapTlkService();
        _baseGameTlkLocale = GalaxyMapModule.SupportedTlkLocales.Contains(baseGameTlkLocale)
            ? baseGameTlkLocale
            : MELocalization.INT;
        _saveBaseGameLocale = saveBaseGameLocale;
        _dialogs = dialogs ?? new WpfEditorDialogs(
            editTargetSelector,
            confirmAction,
            shaderNameSelector,
            commitReviewAction,
            clusterLabelSelector,
            _tlkService,
            () => ActiveModule);
        _commitPreviewBuilder = new CommitPreviewBuilder(manifestStore, loader, profileStore: activeProfileStore);
        _validation = new ValidationCoordinator(deferredScheduler ?? new DispatcherDeferredScheduler());
        _validation.Completed += ValidationOnCompleted;
        var identityRepairs = new ValidationRepairPolicy(() => ValidationDiagnostics);
        _edits = new EditSessionService(
            _session,
            manifestStore: manifestStore,
            profileStore: activeProfileStore);
        _workspaceWorkflows = new WorkspaceWorkflowService(
            _session,
            _edits,
            loader,
            manifestStore,
            workspaceStore,
            activeProfileWorkspaceStore,
            activeProfileStore);
        _relay = new RelayWorkflow(_session, _edits);
        _relay.StateChanged += RelayStateOnChanged;
        _clusterTextures = new ClusterTextureWorkflow(_session, _edits, _textures);
        _planetTextures = new PlanetTextureWorkflow(_session, _edits, _textures);
        _planetRelationships = new PlanetRelationshipWorkflow(_session, _edits);
        _inspectorEdits = new InspectorEditWorkflow(_session, _edits, identityRepairs.CanRepair);
        TableViewer = new TableViewerViewModel(
            new TableProjectionService(_session),
            ApplyTableCellEdit,
            () => Workspace?.Modules.Any(module => !module.IsReadOnly && !module.IsBaseGame) == true,
            identityRepairs,
            _tlkService,
            ResolveTlkLocale);
        _rowAuthoring = new RowAuthoringWorkflow(_session, _edits, _inspectorEdits);
        _planetDesigner = new PlanetDesignerWorkflow(_session, _edits);
        _session.Changed += SessionOnChanged;
        Inspector = new PropertyInspectorViewModel(new MainInspectorPresentationWorkflow(
            _session,
            _relay,
            identityRepairs,
            () => HasActiveModule,
            BeginUserEdit,
            _inspectorEdits.ValidateEdit,
            ApplyManagedInspectorEdit,
            ExecuteInspectorAction), _tlkService, ResolveTlkLocale);
        _navigation = new HierarchyNavigationCoordinator(
            _session,
            Inspector,
            _textures,
            GetClusterTexture,
            () => HasActiveModule,
            () => IsAddingRelay,
            HandlePendingRelaySelection,
            CloneRow,
            DeleteRow,
            MoveRowDialog,
            RequestPlanetDesigner,
            CanMoveOwnedRow,
            AddChildToHierarchyNode,
            ModelOnPropertyChanged,
            module => SetActiveModule(module));
        _navigation.Changed += NavigationOnChanged;

        OpenTlkEditorCommand = new RelayCommand(() => OpenTlkEditor(), () => HasActiveModule);
        CreateModuleCommand = new RelayCommand(CreateModuleDialog, () => HasDocument);
        OpenModuleCommand = new RelayCommand(OpenModuleDialog, () => HasDocument);
        RefreshRememberedWorkspaceCommand = new RelayCommand(
            () => RefreshRememberedWorkspace(),
            () => HasDocument);
        ConfigureBaseGameCommand = new RelayCommand(ConfigureBaseGame);
        DismissErrorCommand = new RelayCommand(
            () => ErrorMessage = string.Empty,
            () => HasError);
        AddClusterCommand = new RelayCommand(AddCluster, () => HasActiveModule);
        AddSystemCommand = new RelayCommand(AddSystem, () => HasActiveModule && CurrentCluster is not null);
        AddPlanetCommand = new RelayCommand(AddPlanet, () => HasActiveModule && CurrentSystem is not null);
        ContextualAddCommand = new RelayCommand(AddForCurrentView, CanAddForCurrentView);
        NavigateGalaxyCommand = new RelayCommand(NavigateGalaxy, () => HasDocument);
        NavigateClusterCommand = new RelayCommand(
            () =>
            {
                if (CurrentCluster is not null)
                {
                    NavigateCluster(CurrentCluster);
                }
            },
            () => CurrentCluster is not null);
        ToggleTableViewCommand = new RelayCommand(ToggleTableView, () => HasDocument);
        ToggleDiagnosticsCommand = new RelayCommand(ToggleDiagnostics);
        NavigateDiagnosticCommand = new RelayCommand<ValidationDiagnostic>(NavigateToDiagnostic);
        CommitCommand = new RelayCommand(ReviewAndCommitPendingChanges, () => HasPendingChanges);
        UndoCommand = new RelayCommand(Undo, () => _edits.CanUndo);
        RedoCommand = new RelayCommand(Redo, () => _edits.CanRedo);
        DiscardChangesCommand = new RelayCommand(ConfirmDiscardChanges, () => HasPendingChanges);
        CancelRelayCommand = new RelayCommand(CancelRelayCreation);
    }

    public ObservableCollection<HierarchyNodeViewModel> HierarchyRoots => _navigation.HierarchyRoots;
    public string HierarchySearch
    {
        get => _hierarchySearch;
        set
        {
            if (SetProperty(ref _hierarchySearch, value ?? string.Empty))
            {
                ApplyHierarchySearch();
            }
        }
    }
    public event EventHandler<PlanetDesignerRequestedEventArgs>? PlanetDesignerRequested;
    public BulkObservableCollection<ModuleBarItemViewModel> ModuleBarItems { get; } = [];
    public ObservableCollection<RowInstanceTabViewModel> RowInstanceTabs => _navigation.RowInstanceTabs;
    public BulkObservableCollection<ValidationDiagnostic> ValidationDiagnostics { get; } = [];
    public PropertyInspectorViewModel Inspector { get; }
    public TableViewerViewModel TableViewer { get; }

    public GalaxyMapWorkspace? Workspace
    {
        get => _workspace;
        private set
        {
            if (SetProperty(ref _workspace, value))
            {
                _session.Workspace = value;
                OnPropertyChanged(nameof(ActiveModule));
                OnPropertyChanged(nameof(HasActiveModule));
            }
        }
    }

    public GalaxyMapDocument? Document
    {
        get => _document;
        private set
        {
            if (SetProperty(ref _document, value))
            {
                OnPropertyChanged(nameof(HasDocument));
                OnPropertyChanged(nameof(SourceFolder));
            }
        }
    }

    public GalaxyMapModule? ActiveModule => Workspace?.ActiveModule;
    public bool HasActiveModule => ActiveModule is { IsReadOnly: false, IsBaseGame: false };
    public EditorSession Session => _session;
    public bool HasPendingChanges => _session.Changes.HasChanges;
    public int PendingChangeCount => _session.Changes.Count;
    public string CommitButtonText => HasPendingChanges ? $"Commit ({PendingChangeCount})" : "Commit";
    public bool HasMultipleRowInstances => _navigation.HasMultipleRowInstances;
    public MELocalization BaseGameTlkLocale
    {
        get => _baseGameTlkLocale;
        private set
        {
            if (SetProperty(ref _baseGameTlkLocale, value))
            {
                OnPropertyChanged(nameof(BaseGameToolTip));
            }
        }
    }
    public string BaseGameToolTip => $"Click to configure BASEGAME settings (TLK locale: {BaseGameTlkLocale})";
    public object? CurrentViewModel => _navigation.CurrentViewModel;

    public bool HasContextualAddAction => CurrentViewModel is GalaxyViewModel or ClusterViewModel or SystemViewModel;
    public string ContextualAddButtonText => CurrentViewModel switch
    {
        GalaxyViewModel => "Add Cluster",
        ClusterViewModel => "Add System",
        SystemViewModel => "Add Planet/Object",
        _ => string.Empty
    };
    public string ContextualAddToolTip => CurrentViewModel switch
    {
        GalaxyViewModel => "Add a Cluster to the active module",
        ClusterViewModel => "Add a System to this Cluster",
        SystemViewModel => "Add a Planet or system object to this System",
        _ => string.Empty
    };

    public Cluster? CurrentCluster => _navigation.CurrentCluster;

    public GalaxySystem? CurrentSystem => _navigation.CurrentSystem;

    public bool HasDocument => Document is not null;
    public bool HasCurrentCluster => CurrentCluster is not null;
    public bool HasCurrentSystem => CurrentSystem is not null;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasDiagnostics => ValidationDiagnostics.Count > 0;
    public int DiagnosticCount => ValidationDiagnostics.Count;
    public int ValidationErrorCount => ValidationDiagnostics.Count(item => item.Severity == ValidationSeverity.Error);
    public int ValidationWarningCount => ValidationDiagnostics.Count(item => item.Severity == ValidationSeverity.Warning);

    public bool IsAddingRelay => _relay.Source is not null;
    public string RelayLinkPrompt => _relay.Prompt;
    public string SourceFolder => Workspace is not null
        ? Workspace.ModuleLayers.Count == 0
            ? CsvGalaxyMapLoader.BuiltInSourceName
            : string.Join(" + ", Workspace.Layers.Select(layer => layer.Module.Tag))
        : Document?.SourceFolder ?? "No galaxy map loaded";
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    internal void ShowHint(string message) => StatusMessage = message;

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                DismissErrorCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsCoordinateGridVisible
    {
        get => _isCoordinateGridVisible;
        set
        {
            if (SetProperty(ref _isCoordinateGridVisible, value))
            {
                OnPropertyChanged(nameof(CoordinateGridButtonText));
                OnPropertyChanged(nameof(IsCoordinateOverlayVisible));
            }
        }
    }

    public bool IsShiftDragMode
    {
        get => _isShiftDragMode;
        private set
        {
            if (SetProperty(ref _isShiftDragMode, value))
            {
                OnPropertyChanged(nameof(IsCoordinateOverlayVisible));
            }
        }
    }

    public bool IsCoordinateOverlayVisible => IsCoordinateGridVisible || IsShiftDragMode;
    public bool HasActiveCoordinateDrag => _coordinateDrag is not null;
    public string CoordinateGridButtonText => IsCoordinateGridVisible ? "Hide coordinate grid" : "Show coordinate grid";

    public bool IsTableViewVisible
    {
        get => _isTableViewVisible;
        private set
        {
            if (SetProperty(ref _isTableViewVisible, value))
            {
                OnPropertyChanged(nameof(IsGalaxyViewVisible));
            }
        }
    }

    public bool IsGalaxyViewVisible => !IsTableViewVisible;

    public bool IsDiagnosticsPanelOpen
    {
        get => _isDiagnosticsPanelOpen;
        private set => SetProperty(ref _isDiagnosticsPanelOpen, value);
    }

    public RelayCommand CreateModuleCommand { get; }
    public RelayCommand OpenModuleCommand { get; }
    public RelayCommand RefreshRememberedWorkspaceCommand { get; }
    public RelayCommand ConfigureBaseGameCommand { get; }
    public RelayCommand DismissErrorCommand { get; }
    public RelayCommand AddClusterCommand { get; }
    public RelayCommand AddSystemCommand { get; }
    public RelayCommand AddPlanetCommand { get; }
    public RelayCommand ContextualAddCommand { get; }
    public RelayCommand NavigateGalaxyCommand { get; }
    public RelayCommand NavigateClusterCommand { get; }
    public RelayCommand ToggleTableViewCommand { get; }
    public RelayCommand ToggleDiagnosticsCommand { get; }
    public RelayCommand<ValidationDiagnostic> NavigateDiagnosticCommand { get; }
    public RelayCommand CommitCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand DiscardChangesCommand { get; }
    public RelayCommand CancelRelayCommand { get; }

    public void ActivateHierarchyNode(HierarchyNodeViewModel node)
        => _navigation.ActivateHierarchyNode(node);

    public void SelectMapNode(HierarchyNodeViewModel node)
        => _navigation.SelectMapNode(node);

    private static string RowDisplayName(GalaxyMapRow row) =>
        row is GalaxyMapMarker marker ? marker.DisplayName : $"{row.Table} row {row.RowId}";

    private void ToggleDiagnostics()
    {
        IsDiagnosticsPanelOpen = HasDiagnostics && !IsDiagnosticsPanelOpen;
        if (!HasDiagnostics) StatusMessage = "No validation issues to show.";
    }

    private void ToggleTableView()
    {
        if (!HasDocument)
        {
            return;
        }

        IsTableViewVisible = !IsTableViewVisible;
        if (IsTableViewVisible)
        {
            TableViewer.RefreshIfNeeded();
        }
    }

    private void SessionOnChanged(object? sender, SessionChangedEventArgs eventArgs)
    {
        _tlkService.SetStagedTexts(_session.Changes.TalkEdits);
        TableViewer.Invalidate(eventArgs.Impact);
        if (!ReferenceEquals(_workspace, _session.Workspace))
        {
            Workspace = _session.Workspace;
        }

        NotifyPendingChanges();
        NotifyHistoryChanged();
    }

    private void NavigationOnChanged(object? sender, EventArgs eventArgs)
    {
        OnPropertyChanged(nameof(CurrentViewModel));
        OnPropertyChanged(nameof(CurrentCluster));
        OnPropertyChanged(nameof(CurrentSystem));
        OnPropertyChanged(nameof(HasCurrentCluster));
        OnPropertyChanged(nameof(HasCurrentSystem));
        OnPropertyChanged(nameof(HasMultipleRowInstances));
        OnPropertyChanged(nameof(HasContextualAddAction));
        OnPropertyChanged(nameof(ContextualAddButtonText));
        OnPropertyChanged(nameof(ContextualAddToolTip));
        NavigateClusterCommand.RaiseCanExecuteChanged();
        AddSystemCommand.RaiseCanExecuteChanged();
        AddPlanetCommand.RaiseCanExecuteChanged();
        ContextualAddCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedNode));
        OnPropertyChanged(nameof(CanDesignInspectedPlanet));
        OnPropertyChanged(nameof(IsInspectingLowerLayer));
        if (!string.IsNullOrWhiteSpace(HierarchySearch)) ApplyHierarchySearch();
    }

    private void ApplyHierarchySearch()
    {
        var terms = HierarchySearch.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var root in HierarchyRoots)
        {
            root.ApplySearch(terms);
        }
        if (terms.Length == 0) SelectedNode?.ExpandAncestors();
    }

    private void RelayStateOnChanged(object? sender, EventArgs eventArgs)
    {
        OnPropertyChanged(nameof(IsAddingRelay));
        OnPropertyChanged(nameof(RelayLinkPrompt));
    }

    private void ApplyMutationResult(WorkflowResult result)
    {
        if (!result.Succeeded)
        {
            if (result.Error is not null)
            {
                Fail(result.Error);
            }
            else
            {
                StatusMessage = result.Message;
            }
            return;
        }

        var navigation = result.Navigation ?? NavigationTarget.Galaxy;
        RefreshWorkspace(
            result.SelectionKey,
            new ViewContext(navigation.ClusterRowId, navigation.SystemRowId),
            result.Message);
        ErrorMessage = string.Empty;
    }

    private void NotifyPendingChanges()
    {
        OnPropertyChanged(nameof(HasPendingChanges));
        OnPropertyChanged(nameof(PendingChangeCount));
        OnPropertyChanged(nameof(CommitButtonText));
        CommitCommand.RaiseCanExecuteChanged();
        DiscardChangesCommand.RaiseCanExecuteChanged();
        RefreshModuleBarItems();
    }

    private void NavigateToDiagnostic(ValidationDiagnostic? diagnostic)
    {
        if (diagnostic?.RowId is not { } rowId ||
            !Enum.TryParse<GalaxyMapTable>(diagnostic.TableName, ignoreCase: true, out var table) ||
            Document is null)
        {
            return;
        }

        if (!ShowOnMap(new(table, rowId))) return;
        StatusMessage = $"Selected {diagnostic.Location}: {diagnostic.Message}";
    }

    private void AttachWorkspace(GalaxyMapWorkspace workspace, string status)
    {
        Workspace = workspace;
        _tlkService.Reload(workspace.Modules);
        RefreshWorkspace(null, ViewContext.Galaxy, status);
    }

    private bool ApplyWorkspaceResult(WorkflowResult result)
    {
        if (!result.Succeeded || _session.Workspace is null)
        {
            return Fail(result.Error ?? result.Message);
        }

        Workspace = _session.Workspace;
        var navigation = result.Navigation ?? NavigationTarget.Galaxy;
        _tlkService.Reload(Workspace.Modules);
        RefreshWorkspace(
            result.SelectionKey,
            new ViewContext(navigation.ClusterRowId, navigation.SystemRowId),
            result.Message);
        ErrorMessage = string.Empty;
        return true;
    }

    private void RefreshWorkspace(
        GalaxyMapRowKey? selectionKey,
        ViewContext view,
        string? status,
        bool preserveHierarchy = false,
        bool deferValidation = false)
    {
        if (Workspace is null)
        {
            return;
        }

        AttachDocument(Workspace.EffectiveDocument, selectionKey, view, preserveHierarchy);
        if (deferValidation)
        {
            ScheduleValidation(status);
        }
        else
        {
            UpdateValidation();
        }
        UpdateDocumentSummary(status);
        OnPropertyChanged(nameof(SourceFolder));
        OnActiveModuleChanged();
    }

    private void AttachDocument(
        GalaxyMapDocument document,
        GalaxyMapRowKey? selectionKey,
        ViewContext view,
        bool preserveHierarchy = false)
    {
        _relay.Cancel();
        Document = document;
        RefreshMapNames();
        _navigation.AttachDocument(
            document,
            selectionKey,
            new NavigationTarget(view.ClusterRowId, view.SystemRowId),
            preserveHierarchy);

        if (IsTableViewVisible && !_isApplyingTableCellEdit)
        {
            TableViewer.RefreshIfNeeded();
        }

        NavigateGalaxyCommand.RaiseCanExecuteChanged();
    }

    private bool HandlePendingRelaySelection(HierarchyNodeViewModel node)
    {
        if (!_relay.State.IsActive)
        {
            return false;
        }

        if (node.Item is Cluster target)
        {
            ApplyMutationResult(_relay.AcceptTarget(target, CaptureHistoryPresentation()));
            return true;
        }

        _relay.Cancel();
        return false;
    }

    private void NavigateGalaxy() => _navigation.NavigateGalaxy();

    private void NavigateCluster(Cluster cluster) => _navigation.NavigateCluster(cluster);

    private void NavigateSystem(GalaxySystem system) => _navigation.NavigateSystem(system);

    private void UpdateValidation()
    {
        _validation.Cancel();
        ApplyValidation(_validation.Validate(Workspace, Document, _workspaceWorkflows.StartupDiagnostics));
    }

    private void ApplyValidation(ValidationSnapshot snapshot)
    {
        ValidationDiagnostics.ReplaceAll(snapshot.Diagnostics);
        Inspector.RefreshIdentityEditability();
        TableViewer.RefreshIdentityEditability();

        OnPropertyChanged(nameof(HasDiagnostics));
        OnPropertyChanged(nameof(DiagnosticCount));
        OnPropertyChanged(nameof(ValidationErrorCount));
        OnPropertyChanged(nameof(ValidationWarningCount));
        if (!HasDiagnostics)
        {
            IsDiagnosticsPanelOpen = false;
        }
    }

    private void ScheduleValidation(string? status)
        => _validation.Schedule(
            () => _validation.Validate(Workspace, Document, _workspaceWorkflows.StartupDiagnostics),
            status);

    private void ValidationOnCompleted(object? sender, ValidationCompletedEventArgs eventArgs)
    {
        ApplyValidation(eventArgs.Snapshot);
        UpdateDocumentSummary(eventArgs.DeferredStatus);
    }

    private void UpdateDocumentSummary(string? leadingMessage)
    {
        if (Document is null)
        {
            return;
        }

        StatusMessage = string.IsNullOrWhiteSpace(leadingMessage)
            ? $"{Document.Clusters.Count} clusters, {Document.Systems.Count} systems, " +
              $"{Document.Planets.Count} planets and {Document.Relays.Count} relays."
            : leadingMessage;
    }

    private void RaiseCommandStates()
    {
        OpenTlkEditorCommand.RaiseCanExecuteChanged();
        CreateModuleCommand.RaiseCanExecuteChanged();
        OpenModuleCommand.RaiseCanExecuteChanged();
        RefreshRememberedWorkspaceCommand.RaiseCanExecuteChanged();
        ToggleTableViewCommand.RaiseCanExecuteChanged();
        AddClusterCommand.RaiseCanExecuteChanged();
        AddSystemCommand.RaiseCanExecuteChanged();
        AddPlanetCommand.RaiseCanExecuteChanged();
        ContextualAddCommand.RaiseCanExecuteChanged();
        _navigation.RaiseNodeCommandStates();
        NavigateGalaxyCommand.RaiseCanExecuteChanged();
        NavigateClusterCommand.RaiseCanExecuteChanged();
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
        DiscardChangesCommand.RaiseCanExecuteChanged();
    }

    private ViewContext CaptureView() => CurrentViewModel switch
    {
        SystemViewModel systemView => new ViewContext(systemView.System.ClusterRowId, systemView.System.RowId),
        ClusterViewModel clusterView => new ViewContext(clusterView.Cluster.RowId, null),
        _ => ViewContext.Galaxy
    };

    private bool Fail(string message)
    {
        ErrorMessage = message;
        StatusMessage = message;
        return false;
    }

    private static bool IsExpectedOperationFailure(Exception exception)
        => exception is GalaxyMapLoadException or IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or OverflowException;

    private readonly record struct ViewContext(int? ClusterRowId, int? SystemRowId)
    {
        public static ViewContext Galaxy => new(null, null);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _validation.Completed -= ValidationOnCompleted;
        _validation.Dispose();
        _session.Changed -= SessionOnChanged;
        _relay.StateChanged -= RelayStateOnChanged;
        _navigation.Changed -= NavigationOnChanged;
        _navigation.Dispose();
    }

    private bool Confirm(string message)
        => _dialogs.Confirm(message);

    private void NotifyHistoryChanged()
    {
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
    }
}
