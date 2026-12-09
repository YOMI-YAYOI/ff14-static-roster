using Dalamud.Configuration;

namespace StaticRoster;

[Serializable]
public sealed class RosterConfig : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public Dictionary<ulong, List<RosterMember>> Rosters { get; set; } = [];
    public Dictionary<ulong, Dictionary<uint, GearSnapshot>> Equipment { get; set; } = [];
    public Dictionary<uint, string> SelectedPlans { get; set; } = [];
}

public sealed record RosterMember(ulong ContentId, string Name, ushort HomeWorld);

public sealed record GearSnapshot(
    uint JobId,
    DateTimeOffset CapturedAt,
    Dictionary<int, uint> Items,
    Dictionary<int, Meld[]>? Materia = null);

public sealed record Meld(ushort Type, byte Grade);

internal sealed record GearPlan(
    string Id, string Patch, uint JobId, string Name, Dictionary<int, uint> Items,
    Dictionary<int, Meld[]>? Materia = null);

internal readonly record struct GearTarget(uint ItemId, Meld[]? Materia);
