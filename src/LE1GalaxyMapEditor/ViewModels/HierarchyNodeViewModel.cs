using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using LE1GalaxyMapEditor.Infrastructure;
using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed class HierarchyNodeViewModel : ObservableObject, IDisposable
{
    private sealed class GalaxyRootItem : GalaxyMapRow
    {
    }

    private readonly Action<HierarchyNodeViewModel> _selectedAction;
    private bool _isSelected;
    private bool _isExpanded;
    private bool? _expandedBeforeSearch;
    private bool _isVisible = true;
    private bool _suppressSelectedAction;

    public HierarchyNodeViewModel(
        GalaxyMapRow item,
        Action<HierarchyNodeViewModel> selectedAction,
        HierarchyNodeViewModel? parent = null,
        int instanceCount = 1,
        Action<GalaxyMapRow>? cloneAction = null,
        Action<GalaxyMapRow>? deleteAction = null,
        Action<GalaxyMapRow>? moveAction = null,
        Action<Planet>? openPlanetDesignerAction = null,
        bool canMoveToParent = false,
        Action<HierarchyNodeViewModel>? addChildAction = null,
        Func<bool>? canAddChild = null)
    {
        Item = item;
        Parent = parent;
        _selectedAction = selectedAction;
        InstanceCount = Math.Max(1, instanceCount);
        SupportsAddChild = item is Cluster or GalaxySystem && addChildAction is not null;
        AddChildCommand = SupportsAddChild
            ? new RelayCommand(() => addChildAction!(this), () => canAddChild?.Invoke() ?? true)
            : null;
        CloneCommand = new RelayCommand(() => cloneAction?.Invoke(Item), () => cloneAction is not null);
        DeleteCommand = new RelayCommand(() => deleteAction?.Invoke(Item), () => deleteAction is not null);
        SupportsParentMove = item is GalaxySystem or Planet;
        CanMoveToParent = SupportsParentMove && canMoveToParent;
        MoveCommand = new RelayCommand(
            () => moveAction?.Invoke(Item),
            () => moveAction is not null && CanMoveToParent);
        OpenPlanetDesignerCommand = new RelayCommand(
            () =>
            {
                if (Item is Planet planet) openPlanetDesignerAction?.Invoke(planet);
            },
            () => openPlanetDesignerAction is not null && Item is Planet planet &&
                  PlanetAppearanceCodec.IsAppearanceCapable(planet));
        Item.PropertyChanged += ItemOnPropertyChanged;
    }

    private HierarchyNodeViewModel(
        Action<HierarchyNodeViewModel> selectedAction,
        Action<HierarchyNodeViewModel>? addChildAction,
        Func<bool>? canAddChild)
    {
        Item = new GalaxyRootItem();
        IsGalaxyRoot = true;
        _isExpanded = true;
        _selectedAction = selectedAction;
        SupportsAddChild = addChildAction is not null;
        AddChildCommand = SupportsAddChild
            ? new RelayCommand(() => addChildAction!(this), () => canAddChild?.Invoke() ?? true)
            : null;
        OpenPlanetDesignerCommand = new RelayCommand(() => { }, () => false);
    }

    public static HierarchyNodeViewModel CreateGalaxyRoot(
        Action<HierarchyNodeViewModel> selectedAction,
        Action<HierarchyNodeViewModel>? addChildAction = null,
        Func<bool>? canAddChild = null)
        => new(selectedAction, addChildAction, canAddChild);

    private ImageSource? _planetThumbnail;
    public ImageSource? PlanetThumbnail
    {
        get => _planetThumbnail;
        internal set => SetProperty(ref _planetThumbnail, value);
    }

    private ImageSource? _horizonPreview;
    public ImageSource? HorizonPreview
    {
        get => _horizonPreview;
        internal set => SetProperty(ref _horizonPreview, value);
    }

    public GalaxyMapRow Item { get; private set; }
    public GalaxyMapRow? Model => IsGalaxyRoot ? null : Item;
    public HierarchyNodeViewModel? Parent { get; }
    public ObservableCollection<HierarchyNodeViewModel> Children { get; } = [];
    public bool IsGalaxyRoot { get; }
    public bool SupportsRowActions => !IsGalaxyRoot;
    public bool SupportsAddChild { get; }
    public int InstanceCount { get; private set; }
    public bool HasMultipleInstances => InstanceCount > 1;

    public string DisplayName => IsGalaxyRoot ? "The Milky Way"
        : Item is GalaxyMapMarker marker ? marker.DisplayName : $"Row {Item.RowId}";

    public string ItemType => IsGalaxyRoot ? "Galaxy" : Item is GalaxyMapMarker ? Item.Table.ToString() : "Row";

    public string Icon => IsGalaxyRoot ? "\u273A" : Item switch
    {
        Cluster => "\u2726",
        GalaxySystem => "\u2299",
        Planet => "\u25CF",
        _ => "\u2022"
    };

    public string ToolTipText => IsGalaxyRoot
        ? "Galaxy overview · BASEGAME"
        : $"{ItemType} row {Item.RowId} · {ModuleTag}";
    public ModuleColor ModuleColor => IsGalaxyRoot
        ? ModuleColor.BaseGameBlue
        : Item.Origin?.Color ?? ModuleColor.BaseGameBlue;
    public string ModuleTag => IsGalaxyRoot
        ? GalaxyMapModule.BaseGameTag
        : Item.Origin?.ModuleTag ?? GalaxyMapModule.BaseGameTag;
    // A mounted tag remains the identity used in search, tooltips and saves.
    // In a deep branch the common LE1 folder prefix obscures the useful part.
    public string ModuleCaption => ModuleTag.StartsWith("DLC_MOD_", StringComparison.OrdinalIgnoreCase)
        && ModuleTag.Length > 8 ? ModuleTag[8..] : ModuleTag;
    public RelayCommand? CloneCommand { get; }
    public RelayCommand? DeleteCommand { get; }
    public RelayCommand? MoveCommand { get; }
    public RelayCommand OpenPlanetDesignerCommand { get; }
    public RelayCommand? AddChildCommand { get; }
    public string AddChildMenuHeader => Item switch
    {
        GalaxyRootItem => "Add Cluster",
        Cluster => "Add System",
        GalaxySystem => "Add Planet/Object",
        _ => string.Empty
    };
    public bool SupportsParentMove { get; }
    public bool SupportsPlanetDesigner => Item is Planet planet && PlanetAppearanceCodec.IsAppearanceCapable(planet);
    public bool IsNearBottomEdge => NearBottom(Item);
    private static bool NearBottom(GalaxyMapRow item) => item is GalaxyMapMarker { Y: >= 0.97 };
    public string SystemMapToolTip => Item is Planet
        {
            VisualKind: PlanetVisualKind.Planet or PlanetVisualKind.RingedPlanet
        }
            ? "Double-click to open Planet Designer"
            : Item is Planet planet
                ? planet.VisualKind.ToString()
                : ToolTipText;
    public bool CanMoveToParent { get; private set; }
    public string MoveMenuHeader => Item is GalaxySystem ? "Move to Cluster…" : "Move to System…";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value && !_suppressSelectedAction)
            {
                _selectedAction(this);
            }
        }
    }

    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }

    public bool ApplySearch(IReadOnlyList<string> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return ApplySearch(terms, "");
    }

    private bool ApplySearch(IReadOnlyList<string> terms, string prefix)
    {
        if (terms.Count == 0)
        {
            if (_expandedBeforeSearch is not { } expanded) return true;
            _expandedBeforeSearch = null;
            IsExpanded = expanded;
            IsVisible = true;
            foreach (var child in Children) child.ApplySearch(terms, string.Empty);
            return true;
        }

        _expandedBeforeSearch ??= IsExpanded;
        var path = IsGalaxyRoot ? $"{DisplayName} {ItemType} {ModuleTag}"
            : $"{prefix} {DisplayName} {(Item as GalaxyMapMarker)?.NameText} {ItemType} {ModuleTag} {Item.RowId}";
        var match = terms.All(term => path.Contains(term, StringComparison.OrdinalIgnoreCase));
        foreach (var child in Children) match |= child.ApplySearch(terms, path);
        IsVisible = match;
        if (match && Children.Count > 0) IsExpanded = true;
        return match;
    }

    internal void SetSelectedSilently(bool value)
    {
        try
        {
            _suppressSelectedAction = true;
            IsSelected = value;
        }
        finally
        {
            _suppressSelectedAction = false;
        }
    }

    internal void UpdateItem(GalaxyMapRow item, int instanceCount, bool canMoveToParent)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (IsGalaxyRoot)
        {
            throw new InvalidOperationException("The galaxy root cannot be retargeted to a CSV row.");
        }

        var name = DisplayName;
        var oldCount = InstanceCount;
        var oldMove = CanMoveToParent;
        var previous = Item;
        previous.PropertyChanged -= ItemOnPropertyChanged;
        Item = item;
        InstanceCount = Math.Max(1, instanceCount);
        CanMoveToParent = SupportsParentMove && canMoveToParent;
        Item.PropertyChanged += ItemOnPropertyChanged;

        if (!ReferenceEquals(previous, item))
        {
            OnPropertyChanged(nameof(Item));
            OnPropertyChanged(nameof(Model));
        }
        var sourceChanged = previous.Origin?.Module != item.Origin?.Module;
        if (sourceChanged)
        {
            OnPropertyChanged(nameof(ModuleColor));
            OnPropertyChanged(nameof(ModuleTag));
            OnPropertyChanged(nameof(ModuleCaption));
        }
        if (name != DisplayName) OnPropertyChanged(nameof(DisplayName));
        if (sourceChanged || name != DisplayName) OnPropertyChanged(nameof(ToolTipText));
        if (oldCount != InstanceCount)
        {
            OnPropertyChanged(nameof(InstanceCount));
            OnPropertyChanged(nameof(HasMultipleInstances));
        }
        if (oldMove != CanMoveToParent)
        {
            OnPropertyChanged(nameof(CanMoveToParent));
            MoveCommand?.RaiseCanExecuteChanged();
        }
        if (previous is Planet old && item is Planet current)
        {
            if (old.VisualKind != current.VisualKind || sourceChanged) OnPropertyChanged(nameof(SystemMapToolTip));
            if (PlanetAppearanceCodec.IsAppearanceCapable(old) != PlanetAppearanceCodec.IsAppearanceCapable(current))
            {
                OnPropertyChanged(nameof(SupportsPlanetDesigner));
                OpenPlanetDesignerCommand.RaiseCanExecuteChanged();
            }
        }
        if (NearBottom(previous) != NearBottom(item)) OnPropertyChanged(nameof(IsNearBottomEdge));
    }

    public void ExpandAncestors()
    {
        for (var ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            ancestor.IsExpanded = true;
        }
    }

    internal void RaiseCommandStates()
    {
        AddChildCommand?.RaiseCanExecuteChanged();
        OpenPlanetDesignerCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        if (!IsGalaxyRoot)
        {
            Item.PropertyChanged -= ItemOnPropertyChanged;
        }

        foreach (var child in Children)
        {
            child.Dispose();
        }
    }

    private void ItemOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GalaxyMapMarker.DisplayName) or nameof(GalaxyMapRow.RowId))
        {
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(ToolTipText));
        }

        if (e.PropertyName == nameof(GalaxyMapRow.Origin))
        {
            OnPropertyChanged(nameof(ModuleColor));
            OnPropertyChanged(nameof(ModuleTag));
            OnPropertyChanged(nameof(ModuleCaption));
            OnPropertyChanged(nameof(ToolTipText));
        }

        if (e.PropertyName == nameof(GalaxyMapMarker.Y))
        {
            OnPropertyChanged(nameof(IsNearBottomEdge));
        }

        if (e.PropertyName is nameof(Planet.VisualKind) or nameof(Planet.SystemLevelType) or nameof(Planet.PlanetLevelType))
        {
            OnPropertyChanged(nameof(SystemMapToolTip));
            OnPropertyChanged(nameof(SupportsPlanetDesigner));
            OpenPlanetDesignerCommand.RaiseCanExecuteChanged();
        }
    }

}
