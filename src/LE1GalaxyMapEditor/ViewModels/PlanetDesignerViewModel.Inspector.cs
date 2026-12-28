using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows.Editing;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class PlanetDesignerViewModel
{
    private string _parameterSearch = string.Empty;
    private bool _changedOnly;
    private int _changedCount;
    private bool _pendingFilter;

    internal PlanetDesignerSession CurrentSession => _session;
    public bool CanPasteAppearance => s_appearanceClipboard is not null;
    public int ChangedCount => _changedCount;
    public IReadOnlyList<PlanetAppearanceGroupViewModel> VisibleGroups { get; private set; } = [];

    public string ParameterSearch
    {
        get => _parameterSearch;
        set
        {
            if (SetProperty(ref _parameterSearch, value ?? string.Empty)) RefreshMaterialInspector();
        }
    }

    public bool ChangedOnly
    {
        get => _changedOnly;
        set
        {
            if (SetProperty(ref _changedOnly, value)) RefreshMaterialInspector();
        }
    }

    public PlanetRenderMaterial CreateOriginalMaterial() => PlanetAppearanceCodec.ToRenderMaterial(_session.Original);

    public void CopyDraft()
    {
        s_appearanceClipboard = _session.Draft.Clone();
        s_appearanceClipboardSource = $"{PlanetName} [{ModuleTag}]";
        OnPropertyChanged(nameof(CanPasteAppearance));
        StatusMessage = $"Copied the current draft from {s_appearanceClipboardSource}.";
    }

    public void ResetField(PlanetAppearanceFieldViewModel field)
    {
        if (!field.IsChanged || !Groups.Any(group => group.Fields.Contains(field))) return;
        // Restore the original tokens directly. Passing through sliders or display
        // labels would lose float precision, alpha or the package part of a texture.
        foreach (var column in field.Definition.Columns)
            _session.Draft[column] = _session.Original[column];
        field.Refresh();
        StatusMessage = $"Restored {field.DisplayName}.";
        AppearanceChanged();
    }

    public void ResetDraft()
    {
        if (!IsDirty) return;
        _session.Draft.ReplaceFrom(_session.Original);
        RefreshFields();
        StatusMessage = "Restored the appearance from the workspace.";
        AppearanceChanged();
    }

    private void UpdateChangedFields()
    {
        var count = 0;
        var changedSet = false;
        foreach (var group in Groups)
        foreach (var field in group.Fields)
        {
            var changed = false;
            foreach (var column in field.Definition.Columns)
            {
                if (string.Equals(_session.Original[column], _session.Draft[column], StringComparison.Ordinal)) continue;
                changed = true;
                break;
            }

            if (changed) count++;
            if (field.IsChanged == changed) continue;
            changedSet = true;
            field.IsChanged = changed;
        }

        SetProperty(ref _changedCount, count, nameof(ChangedCount));
        // Replacing a realised control in the middle of a drag loses mouse capture.
        _pendingFilter |= ChangedOnly && changedSet;
        if (_pendingFilter && _draftEditDepth == 0) RefreshMaterialInspector();
    }

    private void RefreshMaterialInspector()
    {
        _pendingFilter = false;
        var terms = ParameterSearch.Split([' ', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!ChangedOnly && terms.Length == 0)
        {
            VisibleGroups = Groups;
        }
        else
        {
            bool Matches(PlanetAppearanceFieldViewModel field)
            {
                if (ChangedOnly && !field.IsChanged) return false;
                return terms.All(term =>
                    field.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    field.Definition.Group.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    field.Definition.Columns.Any(column => column.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    field.VisibleComponents.Any(component => component.Label.Contains(term, StringComparison.OrdinalIgnoreCase)));
            }

            VisibleGroups = Groups.Select(group => group with
            {
                Fields = group.Fields.Where(Matches).ToArray(),
                IsExpanded = true
            }).Where(group => group.Fields.Count > 0).ToArray();
        }
        OnPropertyChanged(nameof(VisibleGroups));
    }
}
