using System.IO;
using LE1GalaxyMapEditor.Models;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME1;
using LegendaryExplorerCore.Unreal;

namespace LE1GalaxyMapEditor.Services;

/// <summary>One verified replacement for all edited BioTlkFile exports in a DLC PCC.</summary>
internal static class TlkPackageWriter
{
    // Pinnacle Station, for example, has hundreds of identical empty slots.
    // Keep every one in the physical TLK, but never index them as editable text.
    internal static bool IsPadding(TLKStringRef entry) => entry is { StringID: 0, Flags: 0 };

    // LEC decodes only flag 1, yet its compressor writes text for every nonzero
    // flag. Recompressing an unknown flag would silently substitute "-1".
    internal static bool IsSupported(TLKStringRef entry) =>
        entry.Flags == 0 || (entry.Flags == 1 && entry.Data is not null);

    internal static bool IsWritableTarget(GalaxyMapModule module, TlkExportTarget target)
    {
        if (module is not { IsPccBacked: true, IsReadOnly: false, IsBaseGame: false, FolderPath: { } folder } ||
            !module.Tag.Equals(target.ModuleTag, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(folder, LE1Directory.CookedPCPath, StringComparison.OrdinalIgnoreCase) ||
            !folder.Equals(Path.GetDirectoryName(target.PackagePath), StringComparison.OrdinalIgnoreCase) ||
            target.PackagePath.Equals(module.GalaxyMapPackagePath, StringComparison.OrdinalIgnoreCase) ||
            module.ResourcePackagePaths.Contains(target.PackagePath, StringComparer.OrdinalIgnoreCase))
            return false;

        // Only a module's own locale-identified GlobalTlk packages are candidates.
        // A codec-reported default locale on an unrelated file is not sufficient.
        var stem = Path.GetFileNameWithoutExtension(target.PackagePath);
        return target.PackagePath.EndsWith(".pcc", StringComparison.OrdinalIgnoreCase) &&
               (stem.EndsWith("GlobalTlk", StringComparison.OrdinalIgnoreCase) ||
                stem.Contains("GlobalTlk_", StringComparison.OrdinalIgnoreCase)) &&
               (GalaxyMapTlkService.ResolvePackageLocale(target.PackagePath, MELocalization.None) ??
                GalaxyMapTlkService.VariantLocale(target.PackagePath)) == target.Locale;
    }

    internal static void CheckSource(GalaxyMapModule module, TlkExportTarget target)
    {
        if (!IsWritableTarget(module, target))
            throw new InvalidOperationException($"'{target.FileName}' is not an editable GlobalTlk in {module.Tag}.");
        if (GalaxyMapPackageFingerprint.Capture(target.PackagePath) != target.Fingerprint)
            throw new InvalidOperationException($"'{target.FileName}' changed outside the editor. Refresh before editing its TLK.");
    }

    internal static void Write(GalaxyMapModule module, IReadOnlyList<TlkTextEdit> changes)
    {
        if (changes.Count == 0) return;
        var target = changes[0].Target;
        var path = target.PackagePath;
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".tlk-{Guid.NewGuid():N}.commit.pcc");
        CheckSource(module, target);
        try
        {
            var expected = new Dictionary<int, List<TLKStringRef>>();
            using (var package = MEPackageHandler.OpenLE1Package(path, forceLoadFromDisk: true))
            {
                if (package.Game != MEGame.LE1) throw new InvalidOperationException("Expected an LE1 talk package.");
                foreach (var group in changes.GroupBy(edit => edit.Target))
                {
                    var location = group.Key;
                    if (!IsWritableTarget(module, location) || location.PackagePath != path ||
                        location.Fingerprint != target.Fingerprint)
                        throw new InvalidOperationException("Conflicting GlobalTlk write targets. Refresh the workspace.");

                    var export = package.GetUExport(location.ExportIndex);
                    if (export.IsDefaultObject || export.ClassName != GalaxyMapTlkService.TalkFileClassName ||
                        export.InstancedFullPath != location.ExportPath)
                        throw new InvalidOperationException($"The selected TLK export has changed in {target.FileName}.");

                    var original = new ME1TalkFile(export).StringRefs;
                    if (!original.All(IsSupported))
                        throw new InvalidOperationException($"Unsupported or unreadable StrRefs in {location}.");
                    var strings = original.Where(entry => !IsPadding(entry)).ToDictionary(entry => entry.StringID);
                    foreach (var edit in group)
                    {
                        if (edit.StringRef <= 0 || edit.Text.Contains('\0') ||
                            strings.GetValueOrDefault(edit.StringRef)?.Data != edit.PreviousText)
                            throw new InvalidOperationException($"Invalid or stale StrRef {edit.StringRef} in {location}.");
                        // A previously unused, flags=0 slot must become a real string.
                        strings[edit.StringRef] = new TLKStringRef(edit.StringRef, edit.Text);
                    }

                    var entries = original.Where(IsPadding).Concat(strings.Values).OrderBy(entry => entry.CalculatedID).ToList();
                    var compressor = new HuffmanCompression();
                    compressor.LoadInputData(entries);
                    compressor.SerializeTalkfileToExport(export, savePackage: false);
                    expected.Add(location.ExportIndex, entries);
                }
                PccSaveGuard.SaveTemporary(package, temporary);
            }

            Verify(path, temporary, expected);
            CheckSource(module, target);
            File.Replace(temporary, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        catch (Exception exception)
        {
            throw new GalaxyMapLoadException($"Could not commit {target.FileName}. {exception.Message}", exception);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void Verify(string original, string temporary, Dictionary<int, List<TLKStringRef>> expected)
    {
        using var before = MEPackageHandler.OpenLE1Package(original, forceLoadFromDisk: true);
        using var after = MEPackageHandler.OpenLE1Package(temporary, forceLoadFromDisk: true);
        PccSaveGuard.Verify(before, after, expected.Keys);
        if (before.Exports.Count != after.Exports.Count || before.Imports.Count != after.Imports.Count)
            throw new InvalidOperationException("GlobalTlk package entry count changed during verification.");

        foreach (var (index, entries) in expected)
        {
            var source = before.GetUExport(index);
            var saved = after.GetUExport(index);
            var strings = new ME1TalkFile(saved).StringRefs;
            var hash = saved.GetProperty<IntProperty>("m_nHashTableSize");
            if (hash is null || hash.Value != entries.Count || strings.Count != entries.Count)
                throw new InvalidOperationException($"Unexpected StrRef count in {saved.InstancedFullPath}.");

            // The compressor rewrites every property. Only the hash count may be
            // changed or inserted. Preserve the remaining bytes, including pre-properties.
            var previousHash = source.GetProperty<IntProperty>("m_nHashTableSize");
            var originalProps = source.DataReadOnly[..source.propsEnd()];
            var savedProps = saved.DataReadOnly[..saved.propsEnd()];
            var start = previousHash?.ValueOffset ?? hash.StartOffset;
            var end = previousHash is null ? start : start + sizeof(int);
            if (!originalProps[..start].SequenceEqual(savedProps[..start]) ||
                !originalProps[end..].SequenceEqual(savedProps[(hash.ValueOffset + sizeof(int))..]))
                throw new InvalidOperationException($"Unexpected property change in {saved.InstancedFullPath}.");

            foreach (var (entry, actual) in entries.Zip(strings))
            {
                if (actual.StringID != entry.StringID ||
                    actual.Flags != entry.Flags || actual.Data != entry.Data)
                    throw new InvalidOperationException($"Could not verify StrRef {entry.StringID} in {saved.InstancedFullPath}.");
            }
        }
    }
}
