using LE1GalaxyMapEditor.Models;
using LE1GalaxyMapEditor.Rendering;
using LE1GalaxyMapEditor.Services;
using LE1GalaxyMapEditor.Workflows;
using LE1GalaxyMapEditor.Workflows.Editing;
using LE1GalaxyMapEditor.Workflows.Ports;

namespace LE1GalaxyMapEditor.ViewModels;

public sealed partial class MainViewModel
{
    public PlanetDesignerViewModel CreatePlanetDesigner(GalaxyMapRowKey key, string? moduleTag = null)
    {
        if (ResolvePlanetForDesigner(key, moduleTag) is not { } planet)
        {
            throw new InvalidOperationException("The selected Planet row is no longer present.");
        }

        var designer = _planetDesigner.Open(planet);
        PlanetDesignerViewModel? viewModel = null;
        viewModel = new PlanetDesignerViewModel(
            () => Workspace,
            designer,
            ApplyPlanetDesigner,
            UndoPlanetDesigner,
            RedoPlanetDesigner,
            () => _edits.CanUndo,
            () => _edits.CanRedo,
            ResolvePlanetForDesigner,
            request => LinkPlanetTexture(viewModel?.CurrentSession ?? designer, request),
            ResolvePlanetPreviewTexture,
            unlinkTexture: (moduleTag, linkId) => UnlinkPlanetTexture(viewModel?.CurrentSession ?? designer, moduleTag, linkId),
            packageTextureOptions: () => _textures
                .GetPlanetPackageTextureOptions(EffectiveTextureModules(), ReferencedPlanetTexturePaths())
                .Select(texture => texture.InMemoryPath)
                .ToArray(),
            resolvePreviewTexturesAsync: ResolvePlanetPreviewTexturesAsync);
        return viewModel;
    }

    public void WarmPlanetPreviewTextures()
    {
        lock (_planetTextureWarmupLock)
        {
            _planetTextureWarmupTask ??= Task.Run(() =>
            {
                _textures.GetMaterialTextures([], VanillaPlanetTextureReferences());
                PlanetGameSceneLoader.Load();
            });
        }
    }

    private Planet? ResolvePlanetForDesigner(GalaxyMapRowKey key, string? moduleTag)
    {
        if (Workspace is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(moduleTag))
        {
            return Workspace.Layers.FirstOrDefault(candidate =>
                    string.Equals(candidate.Module.Tag, moduleTag, StringComparison.OrdinalIgnoreCase))
                ?.Find(key) as Planet;
        }

        return Workspace.Resolve(key) as Planet;
    }

    private void RequestPlanetDesigner(Planet planet)
    {
        if (!PlanetAppearanceCodec.IsAppearanceCapable(planet))
        {
            Fail("The Planet Designer is available only for planet material rows.");
            return;
        }

        PlanetDesignerRequested?.Invoke(this, new PlanetDesignerRequestedEventArgs(
            planet.Key,
            planet.Origin?.ModuleTag ?? GalaxyMapModule.BaseGameTag));
    }

    private WorkflowResult ApplyPlanetDesigner(PlanetDesignerSession designer)
    {
        WorkflowResult CancelApply()
        {
            var cancelled = new WorkflowResult(false, "Planet appearance apply cancelled; the draft was left unchanged.", designer.Key);
            ApplyMutationResult(cancelled);
            return cancelled;
        }

        GalaxyMapModule? targetModule = null;
        var sourcePlanet = ResolvePlanetForDesigner(designer.Key, designer.ModuleTag);
        if (sourcePlanet is null)
        {
            var missing = WorkflowResult.Failure(
                "The Planet row is no longer present in the workspace.",
                designer.Key);
            ApplyMutationResult(missing);
            return missing;
        }

        if (sourcePlanet.Origin?.Module is not { IsReadOnly: false, IsBaseGame: false })
        {
            targetModule = ChooseEditTarget(sourcePlanet);
            if (targetModule is null)
            {
                return CancelApply();
            }

            string? ValidateShaderName(string shaderName)
            {
                if (Workspace is null)
                {
                    return "The galaxy-map workspace is no longer available.";
                }

                var candidate = designer.Draft.Clone();
                candidate.Shader = shaderName.Trim();
                var validation = PlanetShaderNameValidator.Validate(
                    Workspace,
                    designer.Key,
                    candidate,
                    targetModule.Tag);
                return validation.IsValid ? null : validation.Message;
            }

            var suggestedShader = designer.Draft.Shader.Trim();
            if (string.Equals(suggestedShader, designer.Original.Shader.Trim(), StringComparison.OrdinalIgnoreCase) ||
                ValidateShaderName(suggestedShader) is not null)
            {
                var root = $"{targetModule.Tag}_Planet{designer.Key.RowId}";
                suggestedShader = root;
                for (var suffix = 2; ValidateShaderName(suggestedShader) is not null; suffix++)
                {
                    suggestedShader = $"{root}_{suffix}";
                }
            }

            var shaderRequest = new PlanetShaderNameRequest(
                designer.DisplayName,
                designer.Key.RowId,
                targetModule,
                suggestedShader,
                ValidateShaderName);
            var shaderName = _dialogs.ChoosePlanetShaderName(shaderRequest);
            if (shaderName is null)
            {
                return CancelApply();
            }

            if (ValidateShaderName(shaderName) is { } shaderError)
            {
                var invalid = WorkflowResult.Failure(shaderError, designer.Key);
                ApplyMutationResult(invalid);
                return invalid;
            }

            designer.Draft.Shader = shaderName.Trim();
        }

        var result = _planetDesigner.Apply(
            designer,
            CaptureHistoryPresentation(designer.Key),
            targetModule);
        ApplyMutationResult(result);
        return result;
    }

    private WorkflowResult LinkPlanetTexture(
        PlanetDesignerSession designer,
        PlanetTextureLinkRequest request)
    {
        var planet = ResolvePlanetForDesigner(designer.Key, designer.ModuleTag) ??
                     ResolvePlanetForDesigner(designer.Key, null);
        if (planet is null)
        {
            return WorkflowResult.Failure("The Planet row is no longer present in the workspace.", designer.Key);
        }

        var target = ResolveWritableTarget(planet, preferActiveModule: true);
        if (target is null)
        {
            return WorkflowResult.Failure(
                HasError ? ErrorMessage : "Planet texture link cancelled; no writable module was selected.",
                designer.Key);
        }
        if (target.IsPccBacked)
        {
            return WorkflowResult.Failure(
                "Loose Planet texture links are not used by PCC modules. Register a resource PCC instead.",
                designer.Key);
        }

        var result = _planetTextures.Stage(
            planet,
            target,
            request,
            CaptureHistoryPresentation(designer.Key));
        if (result.Succeeded)
        {
            _navigation.PreferredInstanceTag = target.Tag;
            RefreshWorkspace(designer.Key, CaptureView(), result.Message);
        }
        return result;
    }

    private WorkflowResult UnlinkPlanetTexture(
        PlanetDesignerSession designer,
        string moduleTag,
        string linkId)
    {
        if (Workspace is null)
        {
            return WorkflowResult.Failure("The galaxy-map workspace is no longer available.", designer.Key);
        }

        var target = Workspace.ModuleLayers
            .Select(layer => layer.Module)
            .FirstOrDefault(module => string.Equals(module.Tag, moduleTag, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return WorkflowResult.Failure("The module containing that Planet texture is no longer mounted.", designer.Key);
        }

        var planet = ResolvePlanetForDesigner(designer.Key, designer.ModuleTag) ??
                     ResolvePlanetForDesigner(designer.Key, null);
        if (planet is null)
        {
            return WorkflowResult.Failure("The Planet row is no longer present in the workspace.", designer.Key);
        }

        var result = _planetTextures.Unlink(
            planet,
            target,
            linkId,
            CaptureHistoryPresentation(designer.Key));
        if (result.Succeeded)
        {
            RefreshWorkspace(designer.Key, CaptureView(), result.Message);
        }
        return result;
    }

    // Capture workspace state on the dispatcher. Package I/O and GPU work
    // can then run without enumerating live module or pending-file lists.
    internal async Task<IReadOnlyDictionary<string, PlanetPreviewTextureSource>> ResolvePlanetPreviewTexturesAsync(
        IEnumerable<string> names)
    {
        var sources = new Dictionary<string, PlanetPreviewTextureSource>(StringComparer.OrdinalIgnoreCase);
        if (Workspace is null) return sources;

        var modules = EffectiveTextureModules();
        var references = names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (Workspace.Modules.Any(module => module.PlanetTextureLinks.Count > 0))
        {
            foreach (var reference in references)
                if (_planetTextures.ResolvePreview(reference) is { } linked)
                    sources[reference] = new(linked.CacheKey, linked.Contents);
        }
        var remaining = references.Where(name => !sources.ContainsKey(name)).ToArray();
        Task? warmup;
        lock (_planetTextureWarmupLock) warmup = _planetTextureWarmupTask;
        if (warmup is not null) await warmup.ConfigureAwait(false);

        var packageData = await Task.Run(() => _textures.GetMaterialTextures(modules, remaining)).ConfigureAwait(false);
        foreach (var (name, data) in packageData)
            sources[name] = data.ToPreviewSource();
        return sources;
    }

    private PlanetPreviewTextureSource? ResolvePlanetPreviewTexture(string inMemoryPath)
    {
        var source = _planetTextures.ResolvePreview(inMemoryPath);
        if (source is not null)
        {
            return new PlanetPreviewTextureSource(source.CacheKey, source.Contents);
        }
        if (Workspace is null)
        {
            return null;
        }

        return _textures.GetMaterialTextures(EffectiveTextureModules(), [inMemoryPath])
            .GetValueOrDefault(inMemoryPath.Trim())?.ToPreviewSource();
    }

    private static IReadOnlyList<string> VanillaPlanetTextureReferences() =>
        PlanetAppearanceSchema.Properties
            .SelectMany(property => property.TextureOptions ?? [])
            .Append("BIOA_GXM10_T.GXM_CoronaGradient")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private IReadOnlyList<string> ReferencedPlanetTexturePaths()
    {
        if (Workspace is null)
        {
            return [];
        }

        var textureColumns = PlanetAppearanceSchema.Properties
            .Where(property => property.Editor == PlanetAppearanceEditorKind.Texture)
            .SelectMany(property => property.Columns)
            .ToArray();
        return Workspace.Layers
            .SelectMany(layer => layer.Planets)
            .SelectMany(planet => textureColumns.Select(column => planet.ExtraFields.GetValueOrDefault(column)))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private bool UndoPlanetDesigner(GalaxyMapRowKey key)
    {
        var result = _edits.Undo(CaptureHistoryPresentation(key));
        ApplyHistoryRestore(result);
        return result.Succeeded;
    }

    private bool RedoPlanetDesigner(GalaxyMapRowKey key)
    {
        var result = _edits.Redo(CaptureHistoryPresentation(key));
        ApplyHistoryRestore(result);
        return result.Succeeded;
    }

    private void LinkClusterTexture(Cluster cluster)
    {
        if (Workspace is null)
        {
            return;
        }

        var target = cluster.Origin?.Module is { IsReadOnly: false, IsBaseGame: false } writable
            ? Workspace.Modules.FirstOrDefault(module =>
                string.Equals(module.Tag, writable.Tag, StringComparison.OrdinalIgnoreCase))
            : ChooseEditTarget(cluster);
        if (target is null)
        {
            return;
        }

        if (target.IsPccBacked)
        {
            Fail("Loose Cluster texture links are not used by PCC modules. Reference a Texture2D export instead.");
            return;
        }

        if (_dialogs.PickClusterTexture() is { } sourcePath)
        {
            StageClusterTexture(cluster, target, sourcePath);
        }
    }

    public bool StageClusterTexture(Cluster cluster, GalaxyMapModule target, string sourcePath)
    {
        if (target.IsPccBacked)
        {
            return Fail("Loose Cluster texture links are not used by PCC modules.");
        }

        var result = _clusterTextures.Stage(
            cluster,
            target,
            sourcePath,
            CaptureHistoryPresentation(cluster.Key));
        if (!result.Succeeded)
        {
            return Fail(result.Error ?? result.Message);
        }

        _navigation.PreferredInstanceTag = ActiveModule?.Tag;
        RefreshWorkspace(result.SelectionKey, CaptureView(), result.Message);
        return true;
    }

    private System.Windows.Media.ImageSource? GetClusterTexture(Cluster cluster)
    {
        var source = _clusterTextures.ResolveSource(cluster, Document);
        if (source.PendingContents is not null && source.CacheKey is not null)
        {
            return _textures.LoadTextureBytes(source.CacheKey, source.PendingContents);
        }

        if (source.Module is not null && source.LinkedClusterRowId is { } linkedClusterRowId &&
            _textures.GetModuleClusterTexture(source.Module, linkedClusterRowId) is { } moduleTexture)
        {
            return moduleTexture;
        }

        var packageModule = source.Module ?? cluster.Origin?.Module ?? GalaxyMapModule.BaseGame;
        if (_textures.GetPackageTexture(EffectiveTextureModules(packageModule), source.Background) is { } packageTexture)
        {
            return packageTexture;
        }

        return _textures.GetClusterTexture(source.Background);
    }

    private IReadOnlyList<GalaxyMapModule> EffectiveTextureModules(GalaxyMapModule? preferred = null)
    {
        var modules = Workspace?.Modules.Where(module => module.IsPccBacked)
            .OrderByDescending(module => module.LoadOrder)
            .ThenByDescending(module => module.Tag, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
        if (preferred is { IsPccBacked: true })
        {
            modules.RemoveAll(module => ReferenceEquals(module, preferred));
            modules.Insert(0, preferred);
        }
        return modules;
    }
}
