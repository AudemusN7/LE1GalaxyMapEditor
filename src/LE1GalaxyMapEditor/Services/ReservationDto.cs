using LE1GalaxyMapEditor.Models;

namespace LE1GalaxyMapEditor.Services;

// Keep the same start/end pairs in profiles, manifests and folder workspaces.
// Rebuild RowIdRange on read so malformed ranges still fail validation.
internal sealed record ReservationDto(
    RangeDto? Cluster, RangeDto? System, RangeDto? Planet, RangeDto? Map, RangeDto? Relay)
{
    public static ReservationDto From(ModuleIdReservations value) => new(
        RangeDto.From(value.Cluster), RangeDto.From(value.System), RangeDto.From(value.Planet),
        RangeDto.From(value.Map), RangeDto.From(value.Relay));

    public ModuleIdReservations ToModel() => new(
        Cluster?.ToModel(), System?.ToModel(), Planet?.ToModel(), Map?.ToModel(), Relay?.ToModel());
}

internal sealed record RangeDto(int Start, int End)
{
    public static RangeDto? From(RowIdRange? range) => range is { } r ? new(r.Start, r.End) : null;
    public RowIdRange ToModel() => new(Start, End);
}
