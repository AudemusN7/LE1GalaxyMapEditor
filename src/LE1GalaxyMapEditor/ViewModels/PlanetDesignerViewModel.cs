using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed record PlanetTextureLinkOption(
    string ModuleTag,
    string ModuleName,
    string LinkId,
    string InMemoryPath,
    PlanetTextureCategory Categories,
    bool IsAvailable,
    bool CanUnlink,
    int ReferenceCount)
{
    public string Availability => IsAvailable ? "Preview available" : "Preview file missing";
    public string ReferenceDetail => ReferenceCount == 0
        ? "No Planet rows currently reference this texture"
        : $"Referenced by {ReferenceCount} Planet row" + (ReferenceCount == 1 ? string.Empty : "s");
}

public enum PlanetDesignerNavigationChoice
{
    Apply,
    Discard,
    Cancel
}

public sealed partial class PlanetDesignerViewModel : ObservableObject
{
    private const int MaximumDraftHistoryEntries = 50;
    private static PlanetAppearance? s_appearanceClipboard;
    private static string s_appearanceClipboardSource = string.Empty;
    private readonly Func<GalaxyMapWorkspace?> _workspace;
    private PlanetDesignerSession _session;
    private readonly Func<PlanetDesignerSession, WorkflowResult> _apply;
    private readonly Func<GalaxyMapRowKey, bool> _undo;
    private readonly Func<GalaxyMapRowKey, bool> _redo;
    private readonly Func<bool> _canUndo;
    private readonly Func<bool> _canRedo;
    private readonly Func<GalaxyMapRowKey, string?, Planet?> _resolvePlanet;
    private readonly Func<PlanetTextureLinkRequest, WorkflowResult> _linkTexture;
    private readonly Func<string, string, WorkflowResult> _unlinkTexture;
    private readonly Func<string, Rendering.PlanetPreviewTextureSource?> _resolvePreviewTexture;
    private readonly Func<IEnumerable<string>, Task<IReadOnlyDictionary<string, Rendering.PlanetPreviewTextureSource>>>
        _resolvePreviewTexturesAsync;
    private readonly Func<IReadOnlyList<string>> _packageTextureOptions;
    private IReadOnlyList<string>? _cachedPackageTextureOptions;
    private GalaxyMapModule[] _textureModules;
    private readonly Stack<PlanetAppearance> _draftUndo = [];
    private readonly Stack<PlanetAppearance> _draftRedo = [];
    private PlanetAppearance _lastDraftSnapshot;
    private PlanetAppearance? _draftEditStart;
    private int _draftEditDepth;
    private readonly PlanetAppearanceTemplateStore _templates;
    private IReadOnlyList<PlanetAppearancePreset> _allPresets;
    private string _presetSearch = string.Empty;
    private string _statusMessage = string.Empty;
    private string _errorMessage = string.Empty;
    private ImageSource? _previewImage;
    private bool _previewFailed;
    private string _previewDetail = "Preparing preview…";
    private bool _showLighting = true;
    private bool _showPostProcessing = true;
    private bool _showCorona = true;
    private bool _showStars = true;
    private bool _performanceMode = true;
    private double _cloudSpeed = 1;

    public PlanetDesignerViewModel(
        Func<GalaxyMapWorkspace?> workspace,
        PlanetDesignerSession session,
        Func<PlanetDesignerSession, WorkflowResult> apply,
        Func<GalaxyMapRowKey, bool> undo,
        Func<GalaxyMapRowKey, bool> redo,
        Func<bool> canUndo,
        Func<bool> canRedo,
        Func<GalaxyMapRowKey, string?, Planet?> resolvePlanet,
        PlanetAppearanceTemplateStore? templates = null)
        : this(
            workspace,
            session,
            apply,
            undo,
            redo,
            canUndo,
            canRedo,
            resolvePlanet,
            _ => WorkflowResult.Failure("Planet texture linking is unavailable in this context."),
            _ => null,
            templates,
            null,
            null)
    {
    }

    public PlanetDesignerViewModel(
        Func<GalaxyMapWorkspace?> workspace,
        PlanetDesignerSession session,
        Func<PlanetDesignerSession, WorkflowResult> apply,
        Func<GalaxyMapRowKey, bool> undo,
        Func<GalaxyMapRowKey, bool> redo,
        Func<bool> canUndo,
        Func<bool> canRedo,
        Func<GalaxyMapRowKey, string?, Planet?> resolvePlanet,
        Func<PlanetTextureLinkRequest, WorkflowResult> linkTexture,
        Func<string, Rendering.PlanetPreviewTextureSource?> resolvePreviewTexture,
        PlanetAppearanceTemplateStore? templates = null,
        Func<string, string, WorkflowResult>? unlinkTexture = null,
        Func<IReadOnlyList<string>>? packageTextureOptions = null,
        Func<IEnumerable<string>, Task<IReadOnlyDictionary<string, Rendering.PlanetPreviewTextureSource>>>?
            resolvePreviewTexturesAsync = null)
    {
        _workspace = workspace;
        _session = session;
        _apply = apply;
        _undo = undo;
        _redo = redo;
        _canUndo = canUndo;
        _canRedo = canRedo;
        _resolvePlanet = resolvePlanet;
        _linkTexture = linkTexture;
        _unlinkTexture = unlinkTexture ?? ((_, _) =>
            WorkflowResult.Failure("Planet texture unlinking is unavailable in this context."));
        _resolvePreviewTexture = resolvePreviewTexture;
        _resolvePreviewTexturesAsync = resolvePreviewTexturesAsync ?? ResolveIndividually;
        _packageTextureOptions = packageTextureOptions ?? (() => []);
        _textureModules = workspace()?.Modules.ToArray() ?? [];
        _templates = templates ?? new PlanetAppearanceTemplateStore();
        _allPresets = workspace() is { } currentWorkspace
            ? PlanetAppearancePresetCatalog.Build(currentWorkspace)
            : [];

        _lastDraftSnapshot = session.Draft.Clone();
        _randomisationGroups = PlanetAppearanceSchema.Properties
            .Where(property => property.Editor != PlanetAppearanceEditorKind.Shader)
            .Select(property => property.Group)
            .Distinct()
            .ToDictionary(name => name, name => new MaterialRandomisationGroup(
                name, Randomise, CanRandomise, RefreshRandomisationCommands));
        Groups = CreateGroups(session.Draft);
        RefreshMaterialInspector();
        ApplyCommand = new RelayCommand(Apply, CanApply);
        RandomiseCommand = new RelayCommand(() => Randomise(null),
            () => CanRandomise() && _randomisationGroups.Values.Any(group => !group.IsLocked));
        UnlockGroupsCommand = new RelayCommand(() =>
        {
            foreach (var group in _randomisationGroups.Values) group.IsLocked = false;
        }, () => _randomisationGroups.Values.Any(group => group.IsLocked));
        UndoCommand = new RelayCommand(Undo,
            () => _draftEditDepth == 0 && (_draftUndo.Count > 0 || !IsDirty && _canUndo()));
        RedoCommand = new RelayCommand(Redo,
            () => _draftEditDepth == 0 && (_draftRedo.Count > 0 || !IsDirty && _canRedo()));
        UseTemplateCommand = new RelayCommand<PlanetAppearanceTemplate>(UseTemplate, template => template is not null);
        DeleteTemplateCommand = new RelayCommand<PlanetAppearanceTemplate>(DeleteTemplate, template => template is not null);
        DismissErrorCommand = new RelayCommand(
            () => ErrorMessage = string.Empty,
            () => HasError);
        RefreshPresets();
        RefreshTemplates();
        Validate();
        ReportUnavailableTextureLinks();
    }

    public event EventHandler? PreviewRequested;
    internal event EventHandler? TextureSourcesChanged;
    internal void SetTextureWarning(string reason) => StatusMessage = $"Some preview textures are unavailable. {reason}";
    public string Title => $"Planet Designer — {_session.DisplayName}";
    public string PlanetName => _session.DisplayName;
    public GalaxyMapRowKey PlanetKey => _session.Key;
    public string ModuleTag => _session.ModuleTag;
    public IReadOnlyList<PlanetAppearanceGroupViewModel> Groups { get; private set; }
    public ObservableCollection<PlanetPresetModuleGroup> PresetModules { get; } = [];
    public ObservableCollection<PlanetAppearanceTemplate> PersonalTemplates { get; } = [];
    public RelayCommand ApplyCommand { get; }
    public RelayCommand RandomiseCommand { get; }
    public RelayCommand UnlockGroupsCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand<PlanetAppearanceTemplate> UseTemplateCommand { get; }
    public RelayCommand<PlanetAppearanceTemplate> DeleteTemplateCommand { get; }
    public RelayCommand DismissErrorCommand { get; }
    public bool IsDirty => _session.HasChanges;
    public bool IsNewPlanet => _session.IsNewPlanet;
    public bool HasWritableModule => _workspace()?.ModuleLayers.Any(layer =>
        !layer.Module.IsReadOnly && !layer.Module.IsBaseGame) == true;

    internal void RefreshMapNames()
    {
        // Reloading the entire planet would discard the open material draft.
        if (_resolvePlanet(PlanetKey, ModuleTag) is { } planet && _session.DisplayName != planet.DisplayName)
        {
            _session.DisplayName = planet.DisplayName;
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(PlanetName));
        }
        RefreshPresetCatalog();
    }

    internal void RefreshModuleAvailability()
    {
        OnPropertyChanged(nameof(HasWritableModule));
        ApplyCommand.RaiseCanExecuteChanged();
        var modules = _workspace()?.Modules ?? [];
        if (_textureModules.SequenceEqual(modules)) return;

        // Module settings can change in the parent window while a draft is open.
        // Re-resolve both the live material and thumbnails without touching that draft.
        _textureModules = modules.ToArray();
        _cachedPackageTextureOptions = null;
        RefreshTextureOptions();
        TextureSourcesChanged?.Invoke(this, EventArgs.Empty);
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasErrors => Groups.SelectMany(group => group.Fields).Any(item => item.HasError) || ErrorMessage.Length > 0;

    public string PresetSearch
    {
        get => _presetSearch;
        set
        {
            if (SetProperty(ref _presetSearch, value ?? string.Empty))
            {
                RefreshPresets();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(HasErrors));
                DismissErrorCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ImageSource? PreviewImage
    {
        get => _previewImage;
        private set => SetProperty(ref _previewImage, value);
    }

    internal bool PreviewFailed
    {
        get => _previewFailed;
        private set => SetProperty(ref _previewFailed, value);
    }

    public string PreviewDetail
    {
        get => _previewDetail;
        private set => SetProperty(ref _previewDetail, value);
    }

    public bool ShowLighting
    {
        get => _showLighting;
        set { if (SetProperty(ref _showLighting, value)) RequestPreview(); }
    }

    public bool ShowPostProcessing
    {
        get => _showPostProcessing;
        set { if (SetProperty(ref _showPostProcessing, value)) RequestPreview(); }
    }

    public bool ShowCorona
    {
        get => _showCorona;
        set { if (SetProperty(ref _showCorona, value)) RequestPreview(); }
    }

    public bool ShowStars
    {
        get => _showStars;
        set { if (SetProperty(ref _showStars, value)) RequestPreview(); }
    }

    public bool PerformanceMode
    {
        get => _performanceMode;
        set { if (SetProperty(ref _performanceMode, value)) RequestPreview(); }
    }

    public double CloudSpeed
    {
        get => _cloudSpeed;
        set { if (SetProperty(ref _cloudSpeed, value)) RequestPreview(); }
    }

    public Rendering.PlanetRenderMaterial CreateRenderMaterial() =>
        PlanetAppearanceCodec.ToRenderMaterial(_session.Draft);

    private Task<IReadOnlyDictionary<string, Rendering.PlanetPreviewTextureSource>> ResolveIndividually(IEnumerable<string> paths)
    {
        var resolved = new Dictionary<string, Rendering.PlanetPreviewTextureSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            if (_resolvePreviewTexture(name) is { } texture) resolved[name] = texture;
        return Task.FromResult<IReadOnlyDictionary<string, Rendering.PlanetPreviewTextureSource>>(resolved);
    }

    public Task<IReadOnlyDictionary<string, Rendering.PlanetPreviewTextureSource>> ResolvePreviewTexturesAsync(
        IEnumerable<string> inMemoryPaths)
        => _resolvePreviewTexturesAsync(inMemoryPaths);

    public Rendering.PlanetPreviewOptions CreatePreviewOptions() => new(
        Lit: ShowLighting,
        PointLights: ShowLighting,
        PostProcessed: ShowPostProcessing,
        Corona: ShowCorona,
        Stars: ShowStars);

    public bool TryNavigateToPlanet(
        GalaxyMapRowKey key,
        string? moduleTag,
        PlanetDesignerNavigationChoice choice)
    {
        if (key == _session.Key &&
            (moduleTag is null || string.Equals(moduleTag, _session.ModuleTag, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (IsDirty || IsNewPlanet)
        {
            switch (choice)
            {
                case PlanetDesignerNavigationChoice.Apply when !ApplyCore():
                    return false;
                case PlanetDesignerNavigationChoice.Cancel:
                    return false;
            }
        }

        if (_resolvePlanet(key, moduleTag) is not { } planet || !PlanetAppearanceCodec.IsAppearanceCapable(planet))
        {
            ErrorMessage = "The selected Planet row is no longer available to the designer.";
            return false;
        }

        _session = new PlanetDesignerSession(planet);
        ResetDraftHistory();
        Groups = CreateGroups(_session.Draft);
        RefreshMaterialInspector();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(PlanetName));
        OnPropertyChanged(nameof(PlanetKey));
        OnPropertyChanged(nameof(ModuleTag));
        OnPropertyChanged(nameof(Groups));
        StatusMessage = $"Editing {planet.DisplayName}.";
        Validate();
        RaiseState();
        RequestPreview();
        return true;
    }

    public void CopyAppearance(PlanetAppearancePreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        s_appearanceClipboard = preset.Appearance.Clone();
        s_appearanceClipboardSource = $"{preset.PlanetName} [{preset.ModuleTag}]";
        OnPropertyChanged(nameof(CanPasteAppearance));
        StatusMessage = $"Copied the appearance from {s_appearanceClipboardSource}.";
        ErrorMessage = string.Empty;
    }

    public bool PasteAppearance()
    {
        if (s_appearanceClipboard is null)
        {
            StatusMessage = "Copy a Planet appearance from the tree first.";
            return false;
        }

        _session.Draft.CopyVisualsFrom(s_appearanceClipboard);
        RefreshFields();
        StatusMessage = $"Pasted the appearance from {s_appearanceClipboardSource}. Shader name was kept.";
        AppearanceChanged();
        return true;
    }

    public void UseTemplate(PlanetAppearanceTemplate? template)
    {
        if (template is null)
        {
            return;
        }

        _session.Draft.CopyVisualsFrom(template.ToAppearance());
        RefreshFields();
        StatusMessage = $"Applied personal template '{template.Name}'. Shader name was kept.";
        AppearanceChanged();
    }

    public bool SaveTemplate(string name, string? description)
    {
        try
        {
            _templates.SaveNew(name, description, _session.Draft);
            RefreshTemplates();
            StatusMessage = $"Saved personal template '{name.Trim()}'.";
            ErrorMessage = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            ErrorMessage = exception.Message;
            return false;
        }
    }

    public bool TryApply() => ApplyCore();

    public void BeginDraftPropertyEdit()
    {
        if (_draftEditDepth++ == 0)
        {
            _draftEditStart = _session.Draft.Clone();
            UndoCommand.RaiseCanExecuteChanged();
            RedoCommand.RaiseCanExecuteChanged();
        }
    }

    public void EndDraftPropertyEdit()
    {
        if (_draftEditDepth == 0 || --_draftEditDepth > 0)
        {
            return;
        }

        if (_draftEditStart is { } start &&
            PlanetAppearanceCodec.ChangedColumns(start, _session.Draft).Count > 0)
        {
            PushDraftHistory(_draftUndo, start);
            _draftRedo.Clear();
            _lastDraftSnapshot = _session.Draft.Clone();
        }

        _draftEditStart = null;
        RaiseState();
    }

    private readonly Dictionary<string, MaterialRandomisationGroup> _randomisationGroups;
    private int _randomisationStrength = 100;
    private bool _preserveTextures;

    public bool PreserveTextures
    {
        get => _preserveTextures;
        set => SetProperty(ref _preserveTextures, value);
    }
    public int RandomisationStrength
    {
        get => _randomisationStrength;
        set
        {
            if (SetProperty(ref _randomisationStrength, Math.Clamp(value, 0, 100)))
                RefreshRandomisationCommands();
        }
    }

    private bool CanRandomise() => RandomisationStrength > 0 && _workspace() is not null;

    private void RefreshRandomisationCommands()
    {
        RandomiseCommand.RaiseCanExecuteChanged();
        UnlockGroupsCommand.RaiseCanExecuteChanged();
        foreach (var control in _randomisationGroups.Values) control.RandomiseCommand.RaiseCanExecuteChanged();
    }

    private void Randomise(string? onlyGroup)
    {
        if (_workspace() is not { } workspace)
        {
            ErrorMessage = "The galaxy-map workspace is no longer available.";
            return;
        }

        var groups = _randomisationGroups.Values
            .Where(item => !item.IsLocked && (onlyGroup is null || item.Name == onlyGroup))
            .Select(item => item.Name).ToHashSet();
        if (groups.Count == 0 || RandomisationStrength == 0) return;

        try
        {
            var rollTextures = !PreserveTextures && PlanetAppearanceSchema.Properties.Any(
                property => property.Editor == PlanetAppearanceEditorKind.Texture && groups.Contains(property.Group));
            if (rollTextures) RefreshTextureOptions();
            var linkedTextures = rollTextures ? workspace.Layers
                .SelectMany(layer => layer.Module.PlanetTextureLinks)
                .ToArray() : [];
            var availableTextures = linkedTextures
                .Where(link => _resolvePreviewTexture(link.InMemoryPath) is not null)
                .ToArray();
            var result = PlanetAppearanceRandomizer.Generate(
                _session.Draft,
                workspace.BaseLayer.Planets,
                customTextures: availableTextures,
                options: new(RandomisationStrength, PreserveTextures, groups));
            var changes = PlanetAppearanceCodec.ChangedColumns(_session.Draft, result.Appearance);
            if (changes.Count == 0)
            {
                StatusMessage = "This variation matched the current draft. Try another roll or a higher strength.";
                return;
            }
            foreach (var column in changes) _session.Draft[column] = result.Appearance[column];
            foreach (var field in Groups.SelectMany(group => group.Fields))
                if (field.Definition.Columns.Any(changes.Contains)) field.Refresh();
            var customTextureDetail = result.CustomTexturePaths.Count == 0
                ? string.Empty
                : $" using {result.CustomTexturePaths.Count} linked custom texture" +
                  (result.CustomTexturePaths.Count == 1 ? string.Empty : "s");
            var unavailableTextureDetail = linkedTextures.Length == availableTextures.Length
                ? string.Empty
                : $"; ignored {linkedTextures.Length - availableTextures.Length} unavailable texture link" +
                  (linkedTextures.Length - availableTextures.Length == 1 ? string.Empty : "s");
            StatusMessage =
                $"Randomised {onlyGroup ?? "unlocked groups"} at {RandomisationStrength}% from " +
                $"{result.DonorName}{customTextureDetail}{unavailableTextureDetail} (seed {result.Seed}).";
            ErrorMessage = string.Empty;
            AppearanceChanged();
        }
        catch (InvalidOperationException exception)
        {
            ErrorMessage = exception.Message;
        }
    }

    public bool LinkModuleTexture(PlanetTextureLinkRequest request)
    {
        var result = _linkTexture(request);
        if (!result.Succeeded)
        {
            ErrorMessage = result.Error ?? result.Message;
            return false;
        }

        RefreshTextureOptions();
        TextureSourcesChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = result.Message;
        ErrorMessage = string.Empty;
        return true;
    }

    public IReadOnlyList<PlanetTextureLinkOption> GetLinkedTextureOptions()
    {
        if (_workspace() is not { } workspace)
        {
            return [];
        }

        var textureColumns = PlanetAppearanceSchema.Properties
            .Where(property => property.Editor == PlanetAppearanceEditorKind.Texture)
            .SelectMany(property => property.Columns)
            .ToArray();
        return workspace.Layers
            .SelectMany(layer => layer.Module.PlanetTextureLinks.Select(link =>
            {
                var references = workspace.Layers.SelectMany(candidate => candidate.Planets)
                    .Count(planet => textureColumns.Any(column =>
                    string.Equals(
                        planet.ExtraFields.GetValueOrDefault(column),
                        link.InMemoryPath,
                        StringComparison.OrdinalIgnoreCase)));
                return new PlanetTextureLinkOption(
                    layer.Module.Tag,
                    layer.Module.Name,
                    link.Id,
                    link.InMemoryPath,
                    link.Categories,
                    _resolvePreviewTexture(link.InMemoryPath) is not null,
                    !layer.Module.IsReadOnly && !layer.Module.IsBaseGame,
                    references);
            }))
            .OrderBy(option => option.ModuleTag, StringComparer.OrdinalIgnoreCase)
            .ThenBy(option => option.InMemoryPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public void RefreshLinkedTextureState() => RefreshTextureOptions();

    public bool UnlinkModuleTexture(PlanetTextureLinkOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        var result = _unlinkTexture(option.ModuleTag, option.LinkId);
        if (!result.Succeeded)
        {
            ErrorMessage = result.Error ?? result.Message;
            return false;
        }

        RefreshTextureOptions();
        TextureSourcesChanged?.Invoke(this, EventArgs.Empty);
        StatusMessage = result.Message;
        ErrorMessage = string.Empty;
        return true;
    }

    public void SetPreview(ImageSource image, TimeSpan renderTime, IReadOnlyList<string> missingTextures)
    {
        PreviewFailed = false;
        PreviewImage = image;
        var resolution = image is System.Windows.Media.Imaging.BitmapSource bitmap
            ? $"{bitmap.PixelWidth}x{bitmap.PixelHeight} · "
            : string.Empty;
        PreviewDetail = missingTextures.Count == 0
            ? $"{resolution}rendered in {renderTime.TotalMilliseconds:0.0} ms"
            : $"{resolution}rendered in {renderTime.TotalMilliseconds:0.0} ms · fallback textures: {string.Join(", ", missingTextures)}";
    }

    public void SetPreviewError(string message)
    {
        PreviewDetail = "Preview unavailable";
        PreviewImage = null;
        PreviewFailed = true;
        StatusMessage = message;
    }

    public void RequestPreview() => PreviewRequested?.Invoke(this, EventArgs.Empty);

    private bool CanApply() => HasWritableModule && (IsDirty || IsNewPlanet) &&
        !Groups.SelectMany(group => group.Fields).Any(field => field.HasError);

    internal void ExplainUnavailableApply()
    {
        Validate(applying: true);
        if (!HasErrors) StatusMessage = HasWritableModule
            ? "No appearance changes to apply."
            : "Open a writable module before applying an appearance.";
    }

    private void Apply() => ApplyCore();

    private bool ApplyCore()
    {
        Validate(applying: true);
        if (HasErrors)
        {
            return false;
        }

        var result = _apply(_session);
        if (!result.Succeeded)
        {
            if (result.Error is null)
            {
                StatusMessage = result.Message;
                ErrorMessage = string.Empty;
            }
            else
            {
                ErrorMessage = result.Error;
            }
            return false;
        }

        StatusMessage = result.Message;
        ErrorMessage = string.Empty;
        ResetDraftHistory();
        OnPropertyChanged(nameof(ModuleTag));
        RefreshFields();
        RefreshPresetCatalog();
        RaiseState();
        RequestPreview();
        return true;
    }

    private void Undo()
    {
        if (_draftUndo.Count > 0)
        {
            RestoreDraft(_draftUndo, _draftRedo, "Undid the last Planet Designer property change.");
            return;
        }

        _draftRedo.Clear();
        if (_undo(_session.Key)) ReloadFromWorkspace("Undid the last staged editor change.");
    }

    private void Redo()
    {
        if (_draftRedo.Count > 0)
        {
            RestoreDraft(_draftRedo, _draftUndo, "Redid the Planet Designer property change.");
            return;
        }

        if (_redo(_session.Key)) ReloadFromWorkspace("Redid the staged editor change.");
    }

    private void ReloadFromWorkspace(string status)
    {
        if (_resolvePlanet(_session.Key, null) is not { } planet)
        {
            ErrorMessage = "The Planet row is no longer present after restoring history.";
            return;
        }

        _session.Reload(planet);
        ResetDraftHistory();
        OnPropertyChanged(nameof(ModuleTag));
        RefreshFields();
        RefreshPresetCatalog();
        StatusMessage = status;
        Validate();
        RaiseState();
        RequestPreview();
    }

    private void DeleteTemplate(PlanetAppearanceTemplate? template)
    {
        if (template is null)
        {
            return;
        }

        try
        {
            _templates.Delete(template);
            RefreshTemplates();
            StatusMessage = $"Deleted personal template '{template.Name}'.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = exception.Message;
        }
    }

    private void AppearanceChanged()
    {
        if (_draftEditDepth == 0 &&
            PlanetAppearanceCodec.ChangedColumns(_lastDraftSnapshot, _session.Draft).Count > 0)
        {
            PushDraftHistory(_draftUndo, _lastDraftSnapshot);
            _draftRedo.Clear();
            _lastDraftSnapshot = _session.Draft.Clone();
        }
        Validate();
        RaiseState();
        RequestPreview();
    }

    private void RestoreDraft(
        Stack<PlanetAppearance> source,
        Stack<PlanetAppearance> destination,
        string status)
    {
        PushDraftHistory(destination, _session.Draft.Clone());
        var restored = source.Pop();
        _session.Draft.ReplaceFrom(restored);
        _lastDraftSnapshot = restored.Clone();
        RefreshFields();
        StatusMessage = status;
        Validate();
        RaiseState();
        RequestPreview();
    }

    private void ResetDraftHistory()
    {
        _draftUndo.Clear();
        _draftRedo.Clear();
        _draftEditStart = null;
        _draftEditDepth = 0;
        _lastDraftSnapshot = _session.Draft.Clone();
    }

    private static void PushDraftHistory(Stack<PlanetAppearance> history, PlanetAppearance appearance)
    {
        history.Push(appearance.Clone());
        if (history.Count <= MaximumDraftHistoryEntries)
        {
            return;
        }

        var newestFirst = history.Take(MaximumDraftHistoryEntries).ToArray();
        history.Clear();
        for (var index = newestFirst.Length - 1; index >= 0; index--)
        {
            history.Push(newestFirst[index]);
        }
    }

    private void Validate(bool applying = false)
    {
        var numericError = Groups.SelectMany(group => group.Fields).Any(field => field.HasError);
        if (numericError)
        {
            ErrorMessage = "Correct the highlighted numeric material value before applying.";
        }
        else if (IsDirty || IsNewPlanet)
        {
            if (_workspace() is { } currentWorkspace)
            {
                var sourceLayer = currentWorkspace.Layers.FirstOrDefault(candidate =>
                    string.Equals(candidate.Module.Tag, _session.ModuleTag, StringComparison.OrdinalIgnoreCase));
                if (sourceLayer is not { Module.IsReadOnly: false, Module.IsBaseGame: false })
                {
                    ErrorMessage = !applying || HasWritableModule
                        ? string.Empty
                        : "Select a writable module before applying this Planet appearance.";
                    return;
                }

                var shader = PlanetShaderNameValidator.Validate(
                    currentWorkspace,
                    _session.Key,
                    _session.Draft,
                    sourceLayer.Module.Tag);
                ErrorMessage = shader.IsValid ? string.Empty : shader.Message;
            }
            else
            {
                ErrorMessage = "The galaxy-map workspace is no longer available.";
            }
        }
        else
        {
            ErrorMessage = string.Empty;
        }
    }

    private void RefreshFields()
    {
        foreach (var field in Groups.SelectMany(group => group.Fields))
        {
            field.Refresh();
        }
    }

    private void RefreshTextureOptions()
    {
        foreach (var group in Groups)
        {
            var options = GetModuleTextureOptions(group.Name);
            foreach (var field in group.Fields)
            {
                field.RefreshTextureOptions(options);
            }
        }
    }

    private void ReportUnavailableTextureLinks()
    {
        if (!string.IsNullOrWhiteSpace(StatusMessage))
        {
            return;
        }

        var unavailable = GetLinkedTextureOptions().Count(option => !option.IsAvailable);
        if (unavailable > 0)
        {
            StatusMessage = $"{unavailable} linked Planet texture" +
                            (unavailable == 1 ? " has" : "s have") +
                            " a missing preview file and were excluded from material menus and randomisation.";
        }
    }

    private IReadOnlyList<PlanetAppearanceGroupViewModel> CreateGroups(PlanetAppearance appearance)
        => PlanetAppearanceSchema.Groups
            .Select(group =>
            {
                var textureOptions = GetModuleTextureOptions(group.Name).ToArray();
                return new PlanetAppearanceGroupViewModel(
                group.Name,
                group.Description,
                group.ExpandedByDefault,
                string.Equals(group.Name, "Identity", StringComparison.Ordinal) &&
                _workspace()?.Modules.Any(module => !module.IsPccBacked) == true,
                PlanetAppearanceSchema.Properties
                    .Where(property => property.Group == group.Name)
                    .Select(definition => new PlanetAppearanceFieldViewModel(
                        appearance,
                        definition,
                        textureOptions,
                        AppearanceChanged)).ToArray())
                {
                    Randomisation = _randomisationGroups.GetValueOrDefault(group.Name)
                };
            })
            .ToArray();

    private IEnumerable<string> GetModuleTextureOptions(string groupName)
    {
        var category = groupName switch
        {
            "Continent / Landmass" => PlanetTextureCategory.Continent,
            "Normals" => PlanetTextureCategory.Normals,
            "Ocean" => PlanetTextureCategory.Ocean,
            "City Emissive" => PlanetTextureCategory.CityEmissive,
            "Atmosphere / Horizon" => PlanetTextureCategory.Atmosphere,
            _ => PlanetTextureCategory.None
        };
        if (category == PlanetTextureCategory.None || _workspace() is not { } workspace)
        {
            return [];
        }

        return workspace.Layers
            .SelectMany(layer => layer.Module.PlanetTextureLinks)
            .Where(link => (link.Categories & category) != 0)
            .Where(link => _resolvePreviewTexture(link.InMemoryPath) is not null)
            .Select(link => link.InMemoryPath)
            .Concat(_cachedPackageTextureOptions ??= _packageTextureOptions())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void RefreshPresetCatalog()
    {
        _allPresets = _workspace() is { } currentWorkspace
            ? PlanetAppearancePresetCatalog.Build(currentWorkspace)
            : [];
        RefreshPresets();
    }

    private void RefreshPresets()
    {
        PresetModules.Clear();
        foreach (var module in PlanetAppearancePresetCatalog.Group(_allPresets, PresetSearch))
        {
            // Open straight onto the current branch without realising hundreds
            // of other leaf controls. Searching still expands every match.
            if (!module.IsExpanded && string.Equals(module.Tag, ModuleTag, StringComparison.OrdinalIgnoreCase))
            {
                PresetModules.Add(module with
                {
                    IsExpanded = true,
                    Clusters = module.Clusters.Select(cluster => cluster with
                    {
                        IsExpanded = cluster.Systems.Any(system => system.Planets.Any(p => p.PlanetKey == PlanetKey)),
                        Systems = cluster.Systems.Select(system => system with
                        {
                            IsExpanded = system.Planets.Any(p => p.PlanetKey == PlanetKey)
                        }).ToArray()
                    }).ToArray()
                });
            }
            else PresetModules.Add(module);
        }
    }

    private void RefreshTemplates()
    {
        PersonalTemplates.Clear();
        foreach (var template in _templates.LoadAll())
        {
            PersonalTemplates.Add(template);
        }

        if (_templates.Warnings.Count > 0)
        {
            StatusMessage = _templates.Warnings.Count == 1
                ? _templates.Warnings[0]
                : $"Skipped {_templates.Warnings.Count} unavailable or invalid personal Planet templates.";
        }
    }

    private void RaiseState()
    {
        UpdateChangedFields();
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsNewPlanet));
        OnPropertyChanged(nameof(HasErrors));
        ApplyCommand.RaiseCanExecuteChanged();
        UndoCommand.RaiseCanExecuteChanged();
        RedoCommand.RaiseCanExecuteChanged();
    }
}
