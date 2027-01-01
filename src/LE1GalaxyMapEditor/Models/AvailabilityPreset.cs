using LE1GalaxyMapEditor.Services;

namespace LE1GalaxyMapEditor.Models;

// LE1 stores three independent tests. "UsablePlanet" is the interaction
// button, so it must never leak into a mirrored PlotPlanet record.
public enum AvailabilityScope { Visible, Usable, UsablePlanet }

public readonly record struct AvailabilityPreset(AvailabilityScope? Scope, bool Always)
{
    public const string PropertyName = "AvailabilityPreset";

    public static IEnumerable<string> Columns(AvailabilityScope scope)
    {
        yield return $"{scope}Conditional";
        yield return $"{scope}Function";
        yield return $"{scope}Parameter";
    }

    public static bool? Current(GalaxyMapRow row, AvailabilityScope scope)
    {
        var fields = row.ExtraFields;
        if (fields.GetValueOrDefault($"{scope}Conditional") != "1" ||
            fields.GetValueOrDefault($"{scope}Parameter") != "1") return null;
        return fields.GetValueOrDefault($"{scope}Function") switch
        {
            GalaxyMapDefaults.AlwaysFunction => true,
            GalaxyMapDefaults.HiddenFunction => false,
            _ => null
        };
    }

    public IEnumerable<(string Column, string Value)> Values(GalaxyMapRow row)
    {
        foreach (var scope in Enum.GetValues<AvailabilityScope>())
        {
            if (Scope.HasValue && scope != Scope.Value) continue;
            if (scope == AvailabilityScope.UsablePlanet && row is not Planet) continue;
            if (!Columns(scope).All(row.ExtraFields.ContainsKey)) continue;
            foreach (var pair in ScopeValues(scope, Always)) yield return pair;
        }
    }

    internal static IEnumerable<(string Column, string Value)> ScopeValues(AvailabilityScope scope, bool enabled)
    {
        yield return ($"{scope}Conditional", "1");
        yield return ($"{scope}Function", enabled ? GalaxyMapDefaults.AlwaysFunction : GalaxyMapDefaults.HiddenFunction);
        yield return ($"{scope}Parameter", "1");
    }
}
