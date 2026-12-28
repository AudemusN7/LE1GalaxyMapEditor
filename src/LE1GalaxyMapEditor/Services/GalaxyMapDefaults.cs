using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Services;

/// <summary>
/// Canonical defaults for newly-authored rows. Keeping these in one place prevents
/// the factory, clone workflow and linked-row workflow from quietly disagreeing.
/// </summary>
public static class GalaxyMapDefaults
{
    public const string AlwaysFunction = "974";
    public const string HiddenFunction = "975";

    public static string ExtraValue(GalaxyMapTable table, string column)
    {
        if (table is GalaxyMapTable.Map or GalaxyMapTable.Relay) return string.Empty;
        return (table, column.ToUpperInvariant()) switch
        {
            (_, "VISIBLECONDITIONAL" or "USABLECONDITIONAL" or "VISIBLEPARAMETER" or "USABLEPARAMETER") => "1",
            (_, "VISIBLEFUNCTION" or "USABLEFUNCTION") => AlwaysFunction,
            (GalaxyMapTable.Cluster or GalaxyMapTable.System, "COLOUR" or "COLOUR2") => "-1",
            (GalaxyMapTable.Cluster, "NEBULARDENSITY" or "CLOUDTILE") => "1",
            (GalaxyMapTable.Cluster, "SPHEREINTENSITY") => "3",
            (GalaxyMapTable.System, "FLARETINT") => "-1",
            (GalaxyMapTable.System, "EXITMAP") => "0",
            (GalaxyMapTable.Planet, "SUNCOLOR0" or "SUNCOLOR1" or "SUNCOLOR2") => "-1",
            (GalaxyMapTable.Planet, "SHADER" or "CONTINENTMASK01" or "CONTINENTMASK02" or
                "CONTINENT_TEXTURE" or "OCEAN_TEXTURE" or "ATMOSPHEREMASTER" or "CITY_EMISSIVE" or
                "NORMAL_MAP" or "EVENTMESSAGE") => string.Empty,
            (GalaxyMapTable.Planet, "USABLEPLANETFUNCTION") => HiddenFunction,
            (GalaxyMapTable.Planet, "USABLEPLANETCONDITIONAL" or "USABLEPLANETPARAMETER" or
                "EVENTPARAMETER" or "OPACITY") => "1",
            (GalaxyMapTable.Planet, _) => "0",
            _ => string.Empty
        };
    }

    public static void ApplyPlanetTemplate(Planet row, PlanetCreationTemplate template)
    {
        ArgumentNullException.ThrowIfNull(row);
        (row.OrbitRing, row.SystemLevelType, row.PlanetLevelType, row.Scale) = template switch
        {
            PlanetCreationTemplate.GenericPlanet => (1, 0, 1, 4d),
            PlanetCreationTemplate.RingedPlanet => (1, 2, 1, 5d),
            PlanetCreationTemplate.AsteroidBelt => (2, 0, 0, 0.01d),
            PlanetCreationTemplate.HiddenAnomaly or PlanetCreationTemplate.AnomalyOrShip => (0, 1, 2, 1d),
            _ => throw new ArgumentOutOfRangeException(nameof(template), template, null)
        };
        row.RingColor = -1;
    }

    public static string DefaultPlanetName(PlanetCreationTemplate template) => template switch
    {
        PlanetCreationTemplate.RingedPlanet => "New Ringed Planet",
        PlanetCreationTemplate.AsteroidBelt => "New Asteroid Belt",
        PlanetCreationTemplate.HiddenAnomaly => "New Hidden Anomaly",
        PlanetCreationTemplate.AnomalyOrShip => "New Anomaly / Ship",
        _ => "New Planet"
    };

    public static void ApplyTemplateExtraValues(Planet row, PlanetCreationTemplate template)
    {
        if (template is not PlanetCreationTemplate.HiddenAnomaly and not PlanetCreationTemplate.AsteroidBelt)
        {
            return;
        }

        // Vanilla hidden asteroid/anomaly entries and asteroid-belt anchors use
        // 975 for visibility. Hidden anomalies retain independent interaction
        // rules; every vanilla asteroid belt uses 975 for all three rule scopes.
        foreach (var scope in Enum.GetValues<AvailabilityScope>())
        {
            bool enabled = scope == AvailabilityScope.Usable && template == PlanetCreationTemplate.HiddenAnomaly;
            foreach (var (column, value) in AvailabilityPreset.ScopeValues(scope, enabled))
                row.SetExtraField(column, value);
        }
    }
}
