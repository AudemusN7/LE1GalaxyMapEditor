using LegendaryExplorerCore.Packages;

namespace LE1GalaxyMapEditor.Models;

// A locale and StrRef are a lookup key, not a write address. One DLC may
// contain several GlobalTlk packages and distinct female/male exports.
internal sealed record TlkExportTarget(
    string ModuleTag,
    string PackagePath,
    GalaxyMapPackageFingerprint Fingerprint,
    MELocalization Locale,
    int ExportIndex,
    string ExportPath)
{
    public string FileName => System.IO.Path.GetFileName(PackagePath);
    public override string ToString() => $"{FileName}    ·    #{ExportIndex}  {ExportPath}";
}

internal sealed record TlkTextEdit(
    TlkExportTarget Target, int StringRef, string? PreviousText, string Text);

internal sealed record TlkAppendPlan(int StringRef, TlkExportTarget[] Targets)
{
    public IReadOnlyList<TlkExportTarget> ForExport(TlkExportTarget selected, bool both) =>
        both ? Targets : Targets.Where(t =>
            t.ExportPath.Equals(selected.ExportPath, StringComparison.OrdinalIgnoreCase)).ToArray();
}
