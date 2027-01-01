using System.IO;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LE1GalaxyMapEditor.Services;

/// <summary>Compare a fresh disk read of the original with the candidate before replacement.</summary>
internal static class PccSaveGuard
{
    public static void SaveTemporary(IMEPackage package, string path)
    {
        // LEC's release build can report an error via callback and return normally.
        // A partially written file must never reach the replacement step.
        string? failure = null;
        int thread = Environment.CurrentManagedThreadId;
        void OnFailure(string message)
        {
            if (Environment.CurrentManagedThreadId == thread) failure = message;
        }

        LegendaryExplorerCoreService.PackageSaveFailed += OnFailure;
        try { package.Save(path, compress: package.IsCompressed); }
        finally { LegendaryExplorerCoreService.PackageSaveFailed -= OnFailure; }
        if (failure is not null || !File.Exists(path))
            throw new IOException(failure ?? "Legendary Explorer Core did not create the temporary PCC.");
    }

    public static void Verify(IMEPackage before, IMEPackage after, IEnumerable<int> editedExports)
    {
        var edited = editedExports.ToHashSet();
        if (before.Game != MEGame.LE1 || after.Game != before.Game || before.PackageGuid != after.PackageGuid ||
            before.Platform != after.Platform || before.Flags != after.Flags)
            throw new IOException("PCC identity, platform or flags changed during save.");

        if (before is MEPackage source && after is MEPackage candidate &&
            !source.AdditionalPackagesToCook.SequenceEqual(candidate.AdditionalPackagesToCook))
            throw new IOException("Additional packages to cook changed during save.");

        // Appending names/imports is necessary for new references. Existing indices
        // must keep their meaning even in opaque exports the editor cannot parse.
        if (!before.Names.SequenceEqual(after.Names.Take(before.NameCount), StringComparer.Ordinal))
            throw new IOException("Existing PCC names were removed, renamed or reordered.");
        if (after.ImportCount < before.ImportCount || after.ExportCount < before.ExportCount)
            throw new IOException("Existing PCC entries were removed.");
        foreach (var entry in before.Imports)
        {
            if (!entry.Header.AsSpan().SequenceEqual(after.GetImport(entry.UIndex).Header))
                throw new IOException($"PCC import #{entry.UIndex} changed unexpectedly.");
        }

        foreach (var original in before.Exports)
        {
            var saved = after.GetUExport(original.UIndex);
            var left = original.Header.AsSpan();
            var right = saved.Header.AsSpan();
            // Size and file offset can move when a table or talk file changes.
            const int endOfLayout = ExportEntry.OFFSET_DataOffset + sizeof(int);
            if (!left[..ExportEntry.OFFSET_DataSize].SequenceEqual(right[..ExportEntry.OFFSET_DataSize]) ||
                !left[endOfLayout..].SequenceEqual(right[endOfLayout..]))
                throw new IOException($"PCC export #{original.UIndex} changed identity, references or flags.");

            if (!edited.Contains(original.UIndex))
            {
                if (!original.DataReadOnly.SequenceEqual(saved.DataReadOnly))
                    throw new IOException($"Unexpected change to export #{original.UIndex} ({original.ObjectName.Instanced}).");
            }
            else if (original.ClassName == "Bio2DANumberedRows" &&
                     !TableMetadata(original).AsSpan().SequenceEqual(TableMetadata(saved)))
            {
                throw new IOException($"Unexpected property change in {original.InstancedFullPath}.");
            }
        }
    }

    // The row-number array may be inserted, updated or removed. Retain the exact
    // bytes of all other properties, including any mod-specific metadata.
    private static byte[] TableMetadata(ExportEntry export)
    {
        var properties = export.GetProperties(includeNoneProperties: true);
        var bytes = export.DataReadOnly[..export.propsEnd()];
        for (int i = 0; i + 1 < properties.Count; i++)
        {
            if (properties[i] is ArrayProperty<IntProperty> rows && rows.Name == "m_lstRowNumbers")
                return [.. bytes[..rows.StartOffset], .. bytes[properties[i + 1].StartOffset..]];
        }
        return bytes.ToArray();
    }
}
