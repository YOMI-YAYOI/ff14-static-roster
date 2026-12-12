using Dalamud.Configuration;

namespace StaticRoster;

[Serializable]
public sealed class RosterConfig : IPluginConfiguration
{
    public int Version { get; set; } = 3;
    public Dictionary<ulong, List<RosterMember>> Rosters { get; set; } = [];
    public Dictionary<ulong, Dictionary<ulong, RosterMemberDetails>> MemberDetails { get; set; } = [];
    public Dictionary<ulong, Dictionary<uint, GearSnapshot>> Equipment { get; set; } = [];
    public Dictionary<uint, string> SelectedPlans { get; set; } = [];
    public Dictionary<uint, string> SelectedProgressions { get; set; } = [];
    public Dictionary<ulong, Dictionary<string, RaidSeat>> RaidSeats { get; set; } = [];
    public Dictionary<ulong, List<RaidLineup>> RaidLineups { get; set; } = [];
    public Dictionary<ulong, Guid> ActiveRaidLineups { get; set; } = [];
    public Dictionary<uint, Dictionary<uint, string>> SelectedUltimatePlans { get; set; } = [];
    public Dictionary<ulong, Dictionary<uint, RaidTacticsCard>> RaidTactics { get; set; } = [];

    /// <summary>装备详情默认的检查方式：bis 毕业检查 / progression 开荒检查。</summary>
    public string CheckMode { get; set; } = "bis";

    internal bool EnsureLineups(ulong owner)
    {
        if (RaidLineups.TryGetValue(owner, out var existing) && existing.Count > 0)
            return false;

        var seats = RaidSeats.TryGetValue(owner, out var original) ? new Dictionary<string, RaidSeat>(original) : [];
        var initial = new RaidLineup(Guid.NewGuid(), "默认阵容", seats, []);
        RaidLineups[owner] = [initial];
        ActiveRaidLineups[owner] = initial.Id;
        Version = Math.Max(Version, 3);
        return true;
    }

    internal void RemoveFromLineups(ulong owner, ulong member)
    {
        if (RaidSeats.TryGetValue(owner, out var legacy))
            foreach (var slot in legacy.Where(pair => pair.Value.MemberId == member).Select(pair => pair.Key).ToArray())
                legacy.Remove(slot);
        if (RaidLineups.TryGetValue(owner, out var lineups))
            foreach (var lineup in lineups)
                lineup.RemoveMember(member);
    }
}

public sealed record RosterMember(ulong ContentId, string Name, ushort HomeWorld);

public sealed record RosterMemberDetails(string Nickname = "", string[]? Tags = null, string Note = "", bool Pinned = false);

public sealed record RaidSeat(ulong MemberId = 0, uint JobId = 0, string? PlanId = null,
    GearApproval[]? Approvals = null);

public sealed record GearApproval(string PlanId, int Slot, uint TargetItemId, uint ItemId, DateTimeOffset CapturedAt);

public sealed record GearSnapshot(
    uint JobId,
    DateTimeOffset CapturedAt,
    Dictionary<int, uint> Items,
    Dictionary<int, Meld[]>? Materia = null,
    Dictionary<int, bool>? HighQuality = null);

public sealed record Meld(ushort Type, byte Grade);

internal sealed record GearPlan(
    string Id, string Patch, uint JobId, string Name, Dictionary<int, uint> Items,
    Dictionary<int, Meld[]>? Materia = null, string Source = "", int[]? HighQualitySlots = null);

internal readonly record struct GearTarget(uint ItemId, Meld[]? Materia, bool RequiresHighQuality = false);

internal sealed record UltimatePlan(uint DutyId, GearPlan Gear, Dictionary<int, Dictionary<GearStat, int>>? CustomStats = null,
    uint FoodItemId = 0);
