using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK.ME1;

namespace LE1GalaxyMapEditor.Services;

public sealed record GalaxyMapTlkLookup(
    MELocalization Locale,
    int StringRef,
    string Text,
    string SourcePackage,
    int SourceExportUIndex,
    string SourceExportName,
    int Priority,
    bool IsOverride,
    bool IsStaged = false,
    bool IsModuleSource = false);

/// <summary>Mount-ordered DLC talk files, then Legendary Explorer's read-only TLK selection.</summary>
public sealed class GalaxyMapTlkService
{
    public const string TalkFileClassName = "BioTlkFile";
    private IReadOnlyDictionary<(MELocalization Locale, int StringRef), GalaxyMapTlkLookup> _index
        = new ReadOnlyDictionary<(MELocalization, int), GalaxyMapTlkLookup>(
            new Dictionary<(MELocalization, int), GalaxyMapTlkLookup>());
    private IReadOnlyList<string> _diagnostics = [];
    private IReadOnlyList<MountedExport> _mounted = [];
    private (string Tag, string Folder, int Priority)[]? _sourceMounts;
    private Dictionary<(TlkExportTarget Target, int Id), string> _staged = [];
    private readonly Dictionary<(MELocalization Locale, int StringRef), GalaxyMapTlkLookup> _preview = [];

    public GalaxyMapTlkService(string? cachePath = null)
    {
        CachePath = string.IsNullOrWhiteSpace(cachePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "LegendaryExplorer",
                "LE1LoadedTLKs.JSON")
            : Path.GetFullPath(cachePath);
    }

    public string CachePath { get; }
    public IReadOnlyList<string> Diagnostics => _diagnostics;
    public IReadOnlySet<MELocalization> AvailableLocales { get; private set; }
        = new HashSet<MELocalization>();

    public void Reload(IEnumerable<GalaxyMapModule>? modules = null, bool onlyIfMountsChanged = false)
    {
        // Remember the scanned mounts, including DLCs with no readable exports.
        // A history restore clones layers even when their lookup sources match.
        var sources = (modules ?? [])
            .Where(module => module.IsPccBacked && !string.IsNullOrWhiteSpace(module.FolderPath))
            .OrderBy(module => module.LoadOrder)
            .ThenBy(module => module.Tag, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var mounts = sources.Select(module =>
            (module.Tag, module.FolderPath!.ToUpperInvariant(), module.LoadOrder)).ToArray();
        if (onlyIfMountsChanged && _sourceMounts is not null && _sourceMounts.SequenceEqual(mounts)) return;
        _sourceMounts = mounts;

        var diagnostics = new List<string>();
        var loaded = new List<LoadedTlkSource>();
        LoadModuleTalkFiles(sources, loaded, diagnostics);

        if (!File.Exists(CachePath))
        {
            diagnostics.Add($"Legendary Explorer's LE1 TLK cache was not found: {CachePath}");
            Publish(loaded, diagnostics);
            return;
        }

        IReadOnlyList<TlkCacheEntry> entries;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(CachePath));
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("The root value must be an array.");
            }
            entries = document.RootElement.EnumerateArray()
                .Select((element, index) => ParseEntry(element, index))
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            diagnostics.Add($"Legendary Explorer's LE1 TLK cache could not be read: {exception.Message}");
            Publish(loaded, diagnostics);
            return;
        }

        foreach (var entry in entries)
        {
            if (!entry.IsValid)
            {
                diagnostics.Add(entry.Error!);
                continue;
            }
            if (!File.Exists(entry.PackagePath))
            {
                diagnostics.Add($"TLK selection {entry.Index + 1} points to a missing PCC: {entry.PackagePath}");
                continue;
            }

            try
            {
                using var package = MEPackageHandler.OpenLE1Package(entry.PackagePath!, forceLoadFromDisk: true);
                var export = package.GetUExport(entry.ExportUIndex);
                if (!string.Equals(export.ClassName, TalkFileClassName, StringComparison.Ordinal))
                {
                    throw new GalaxyMapLoadException(
                        $"export {entry.ExportUIndex} is {export.ClassName}, not {TalkFileClassName}");
                }
                var talkFile = new ME1TalkFile(export);
                var locale = ResolvePackageLocale(entry.PackagePath!, talkFile.Localization);
                if (locale is null)
                {
                    diagnostics.Add(
                        $"TLK selection {entry.Index + 1} has unsupported/unknown locale in package name: " +
                        entry.PackagePath);
                    continue;
                }
                loaded.Add(new LoadedTlkSource(talkFile, locale.Value, entry.Index, IsModuleSource: false));
            }
            catch (Exception exception)
            {
                diagnostics.Add(
                    $"TLK selection {entry.Index + 1} could not be loaded from '{entry.PackagePath}', " +
                    $"export {entry.ExportUIndex}: {exception.Message}");
            }
        }

        Publish(loaded, diagnostics);
    }

    public GalaxyMapTlkLookup? Find(MELocalization locale, int stringRef)
        => _preview.GetValueOrDefault((locale, stringRef)) ?? _index.GetValueOrDefault((locale, stringRef));

    internal string? MapName(MELocalization locale, int id) =>
        id > 0 && Find(locale, id) is { IsModuleSource: true, Text: var text } &&
        !string.IsNullOrWhiteSpace(text) ? text : null;

    internal IReadOnlyList<TlkExportTarget> Targets(GalaxyMapModule? module)
        => module is null ? [] : _mounted.Where(item => item.Editable).Select(item => item.Target)
            .Where(target => TlkPackageWriter.IsWritableTarget(module, target)).ToArray();

    internal static TlkExportTarget? Counterpart(TlkExportTarget target, IReadOnlyList<TlkExportTarget> targets)
    {
        var otherPath = PairedPath(target.ExportPath);
        var matches = targets.Where(item => item.PackagePath == target.PackagePath && item.Locale == target.Locale &&
            string.Equals(item.ExportPath, otherPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static string PairedPath(string path) =>
        path.EndsWith("_M", StringComparison.OrdinalIgnoreCase) ? path[..^2] : path + "_M";

    internal TlkAppendPlan? PlanAppend(TlkExportTarget selected, IReadOnlyList<TlkExportTarget> writable)
    {
        // Foo_GlobalTlk, Foo_GlobalTlk_FR and Foo_GlobalTlk_FE belong together.
        // Other talk tables in the same DLC may have completely different IDs.
        static string Family(TlkExportTarget target)
        {
            var name = Path.GetFileNameWithoutExtension(target.PackagePath);
            return name.EndsWith("GlobalTlk", StringComparison.OrdinalIgnoreCase)
                ? name : name[..name.LastIndexOf('_')];
        }

        var family = Family(selected);
        var otherPath = PairedPath(selected.ExportPath);
        var targets = writable.Where(t =>
            t.ModuleTag.Equals(selected.ModuleTag, StringComparison.OrdinalIgnoreCase) &&
            Family(t).Equals(family, StringComparison.OrdinalIgnoreCase) &&
            (t.ExportPath.Equals(selected.ExportPath, StringComparison.OrdinalIgnoreCase) ||
             t.ExportPath.Equals(otherPath, StringComparison.OrdinalIgnoreCase))).ToArray();

        // Count unused positive slots, staged additions and both genders even if
        // the user only wants to write one. Never reuse an existing translation.
        var last = _mounted.Where(source => targets.Contains(source.Target))
            .SelectMany(source => source.Strings.Keys)
            .Concat(_staged.Keys.Where(key => targets.Contains(key.Target)).Select(key => key.Id))
            .Append(0).Max();
        return last == int.MaxValue ? null : new TlkAppendPlan(last + 1, targets);
    }

    internal string? OriginalText(TlkExportTarget target, int id)
        => _mounted.Single(source => source.Target == target).Strings.GetValueOrDefault(id);

    internal string? Text(TlkExportTarget target, int id)
        => _staged.GetValueOrDefault((target, id)) ?? OriginalText(target, id);

    internal IEnumerable<int> StringRefs(TlkExportTarget target)
        => _mounted.Single(source => source.Target == target).Strings.Keys
            .Concat(_staged.Keys.Where(key => key.Target == target).Select(key => key.Id))
            .Where(id => id > 0).Distinct().Order();

    internal bool IsStaged(TlkExportTarget target, int id) => _staged.ContainsKey((target, id));

    internal void SetStagedTexts(IReadOnlyCollection<TlkTextEdit> changes)
    {
        if (_staged.Count == changes.Count && changes.All(edit =>
                _staged.GetValueOrDefault((edit.Target, edit.StringRef)) == edit.Text)) return;
        _staged = changes.ToDictionary(edit => (edit.Target, edit.StringRef), edit => edit.Text);
        RebuildPreview();
    }

    private void RebuildPreview()
    {
        _preview.Clear();
        foreach (var (target, id) in _staged.Keys)
        {
            // Use the same winner order as the on-disk index. An edit to the
            // lower instance must not hide a later module's unchanged text.
            foreach (var source in _mounted)
            {
                if (source.IsVariant || source.Target.Locale != target.Locale) continue;
                if (_staged.TryGetValue((source.Target, id), out var text))
                {
                    _preview[(target.Locale, id)] = new(target.Locale, id, text, source.Target.PackagePath,
                        source.Target.ExportIndex, source.Target.ExportPath, source.Priority, source.Override,
                        IsStaged: true, IsModuleSource: true);
                    break;
                }
                if (source.Strings.GetValueOrDefault(id) is not null) break;
            }
        }
    }

    private void Publish(
        IReadOnlyList<LoadedTlkSource> loaded,
        IReadOnlyList<string> diagnostics)
    {
        var result = new Dictionary<(MELocalization, int), GalaxyMapTlkLookup>();
        var mounted = loaded.Where(item => item.IsModuleSource)
            .OrderBy(item => item.Export!.IsVariant)
            .ThenByDescending(item => item.Priority)
            .ThenByDescending(item => item.TalkFile.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(item => item.TalkFile.UIndex).ToArray();
        _mounted = mounted.Where(item => item.Export is not null).Select(item => item.Export!).ToArray();
        AddInPriorityOrder(mounted.Where(item => !item.Export!.IsVariant));
        AddInPriorityOrder(loaded.Where(item => !item.IsModuleSource && item.TalkFile.IsLE1OverrideTLK)
            .OrderByDescending(item => item.Priority));
        AddInPriorityOrder(loaded.Where(item => !item.IsModuleSource && !item.TalkFile.IsLE1OverrideTLK)
            .OrderByDescending(item => item.Priority));
        _index = new ReadOnlyDictionary<(MELocalization, int), GalaxyMapTlkLookup>(result);
        RebuildPreview();
        _diagnostics = diagnostics.ToArray();
        AvailableLocales = loaded.Where(item => item.Export?.IsVariant != true).Select(item => item.Locale).ToHashSet();
        return;

        void AddInPriorityOrder(IEnumerable<LoadedTlkSource> sources)
        {
            foreach (var source in sources)
            {
                var talkFile = source.TalkFile;
                foreach (var stringRef in talkFile.StringRefs)
                {
                    if (stringRef.Flags != 1) continue;
                    var key = (source.Locale, stringRef.StringID);
                    result.TryAdd(key, new GalaxyMapTlkLookup(
                        source.Locale,
                        stringRef.StringID,
                        stringRef.Data ?? string.Empty,
                        talkFile.FilePath,
                        talkFile.UIndex,
                        talkFile.Name,
                        source.Priority,
                        talkFile.IsLE1OverrideTLK,
                        IsModuleSource: source.IsModuleSource));
                }
            }
        }
    }

    private static void LoadModuleTalkFiles(
        IEnumerable<GalaxyMapModule> modules,
        ICollection<LoadedTlkSource> loaded,
        ICollection<string> diagnostics)
    {
        foreach (var module in modules)
        {
            string[] packagePaths;
            try
            {
                packagePaths = Directory.EnumerateFiles(module.FolderPath!, "*.pcc", SearchOption.TopDirectoryOnly)
                    .Where(path => Path.GetFileNameWithoutExtension(path)
                        .Contains("GlobalTlk", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add($"Could not inspect {module.Name} [{module.Tag}] for GlobalTlk PCCs: {exception.Message}");
                continue;
            }

            foreach (var packagePath in packagePaths)
            {
                try
                {
                    var fingerprint = GalaxyMapPackageFingerprint.Capture(packagePath);
                    using var package = MEPackageHandler.OpenLE1Package(packagePath, forceLoadFromDisk: true);
                    if (package.Game != MEGame.LE1)
                        throw new GalaxyMapLoadException("Expected an LE1 package.");
                    var packageSources = new List<LoadedTlkSource>();
                    var exports = package.Exports
                        .Where(export => !export.IsDefaultObject && string.Equals(export.ClassName, TalkFileClassName, StringComparison.Ordinal))
                        .OrderBy(export => export.UIndex)
                        .ToArray();
                    if (exports.Length == 0)
                    {
                        diagnostics.Add($"GlobalTlk PCC for {module.Name} [{module.Tag}] has no {TalkFileClassName} export: {packagePath}");
                        continue;
                    }

                    foreach (var export in exports)
                    {
                        var talkFile = new ME1TalkFile(export);
                        var variant = VariantLocale(packagePath);
                        var locale = variant ?? ResolvePackageLocale(packagePath, talkFile.Localization);
                        if (locale is null)
                        {
                            diagnostics.Add(
                                $"GlobalTlk export {export.UIndex} for {module.Name} [{module.Tag}] has " +
                                $"an unsupported/unknown locale suffix: {packagePath}");
                            continue;
                        }
                        var target = new TlkExportTarget(module.Tag, packagePath, fingerprint, locale.Value,
                            export.UIndex, export.InstancedFullPath);
                        var entries = new Dictionary<int, string?>();
                        string? issue = null;
                        foreach (var entry in talkFile.StringRefs)
                        {
                            if (TlkPackageWriter.IsPadding(entry)) continue;
                            if (!TlkPackageWriter.IsSupported(entry))
                                issue ??= $"unsupported or unreadable StrRef {entry.StringID}";
                            if (!entries.TryAdd(entry.StringID, entry.Data)) issue ??= "duplicate StrRefs";
                        }
                        if (issue is not null)
                            diagnostics.Add($"{target} has {issue} and cannot be edited.");
                        var details = new MountedExport(target, module.LoadOrder, talkFile.IsLE1OverrideTLK,
                            entries, issue is null, variant is not null);
                        packageSources.Add(new LoadedTlkSource(talkFile, locale.Value, module.LoadOrder, true, details));
                    }
                    if (GalaxyMapPackageFingerprint.Capture(packagePath) != fingerprint)
                        throw new GalaxyMapLoadException("The GlobalTlk package changed while loading.");
                    foreach (var source in packageSources) loaded.Add(source);
                }
                catch (Exception exception)
                {
                    diagnostics.Add(
                        $"GlobalTlk PCC for {module.Name} [{module.Tag}] could not be loaded from " +
                        $"'{packagePath}': {exception.Message}");
                }
            }
        }
    }

    // Some DLCs ship additional language packages alongside the normal ones.
    // Expose them as distinct edit targets without changing the map's lookup order.
    internal static MELocalization? VariantLocale(string packagePath)
    {
        var name = Path.GetFileNameWithoutExtension(packagePath);
        var marker = name.LastIndexOf("GlobalTlk_", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return null;
        return name[(marker + "GlobalTlk_".Length)..].ToUpperInvariant() switch
        {
            "FE" => MELocalization.FRA,
            "GE" => MELocalization.DEU,
            "IE" => MELocalization.ITA,
            "PLPC" => MELocalization.POL,
            "RA" => MELocalization.RUS,
            "JPN" => MELocalization.JPN,
            _ => null
        };
    }

    /// <summary>
    /// LE1 package names are the authoritative locale boundary. This avoids
    /// Legendary Explorer's legacy GE/DE naming and prevents optional HU files
    /// from being indexed as INT when their embedded metadata is ambiguous.
    /// Unsuffixed GlobalTlk packages retain their parsed locale (normally INT).
    /// </summary>
    public static MELocalization? ResolvePackageLocale(string packagePath, MELocalization parsedLocale)
    {
        var name = Path.GetFileNameWithoutExtension(packagePath);
        var marker = name.LastIndexOf("GlobalTlk_", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            if (name.EndsWith("GlobalTlk", StringComparison.OrdinalIgnoreCase))
            {
                return MELocalization.INT;
            }
            return GalaxyMapModule.SupportedTlkLocales.Contains(parsedLocale) ? parsedLocale : null;
        }

        var suffix = name[(marker + "GlobalTlk_".Length)..].ToUpperInvariant();
        return suffix switch
        {
            "INT" => MELocalization.INT,
            "DE" => MELocalization.DEU,
            "ES" => MELocalization.ESN,
            "FR" => MELocalization.FRA,
            "IT" => MELocalization.ITA,
            "JA" or "JP" => MELocalization.JPN,
            "PL" => MELocalization.POL,
            "RU" => MELocalization.RUS,
            _ => null
        };
    }

    private static TlkCacheEntry ParseEntry(JsonElement element, int index)
    {
        try
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                var values = element.EnumerateArray().ToArray();
                return values.Length >= 2
                    ? Valid(index, values[0].GetInt32(), values[1].GetString())
                    : Invalid(index, "must contain an export UIndex and PCC path");
            }
            if (element.ValueKind != JsonValueKind.Object)
            {
                return Invalid(index, "must be an object or two-item array");
            }

            int? exportIndex = null;
            string? packagePath = null;
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name.Equals("Item1", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("uindex", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("exportnum", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("exportUIndex", StringComparison.OrdinalIgnoreCase))
                {
                    exportIndex = property.Value.GetInt32();
                }
                else if (property.Name.Equals("Item2", StringComparison.OrdinalIgnoreCase) ||
                         property.Name.Equals("filename", StringComparison.OrdinalIgnoreCase) ||
                         property.Name.Equals("filePath", StringComparison.OrdinalIgnoreCase) ||
                         property.Name.Equals("packagePath", StringComparison.OrdinalIgnoreCase))
                {
                    packagePath = property.Value.GetString();
                }
            }
            return exportIndex is null
                ? Invalid(index, "has no export UIndex")
                : Valid(index, exportIndex.Value, packagePath);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or
                                           OverflowException or ArgumentException or IOException or NotSupportedException)
        {
            return Invalid(index, exception.Message);
        }
    }

    private static TlkCacheEntry Valid(int index, int exportUIndex, string? packagePath)
        => exportUIndex <= 0 || string.IsNullOrWhiteSpace(packagePath)
            ? Invalid(index, "contains an invalid export UIndex or PCC path")
            : new(index, exportUIndex, Path.GetFullPath(packagePath), null);

    private static TlkCacheEntry Invalid(int index, string message)
        => new(index, 0, null, $"TLK selection {index + 1} {message}.");

    private sealed record TlkCacheEntry(
        int Index,
        int ExportUIndex,
        string? PackagePath,
        string? Error)
    {
        public bool IsValid => Error is null;
    }

    private sealed record LoadedTlkSource(
        ME1TalkFile TalkFile,
        MELocalization Locale,
        int Priority,
        bool IsModuleSource,
        MountedExport? Export = null);

    private sealed record MountedExport(TlkExportTarget Target, int Priority, bool Override,
        IReadOnlyDictionary<int, string?> Strings, bool Editable, bool IsVariant);
}
