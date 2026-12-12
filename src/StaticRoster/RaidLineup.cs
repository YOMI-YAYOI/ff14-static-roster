namespace StaticRoster;

public sealed record RaidLineup(Guid Id, string Name, Dictionary<string, RaidSeat> Seats, Dictionary<string, RaidSeat> Substitutes)
{
    internal RaidSeat Seat(string slot) => Substitutes.GetValueOrDefault(slot) ?? Seats.GetValueOrDefault(slot) ?? new RaidSeat();

    internal bool CanAssign(string slot, ulong member) =>
        !Seats.Any(pair => pair.Key != slot && pair.Value.MemberId == member) &&
        !Substitutes.Any(pair => pair.Key != slot && pair.Value.MemberId == member);

    internal bool TrySubstitute(string slot, ulong member)
    {
        if (member == 0 || !Seats.TryGetValue(slot, out var original) || original.MemberId == 0 ||
            original.MemberId == member || !CanAssign(slot, member))
            return false;
        if (Seat(slot).MemberId == member)
            return false;
        Substitutes[slot] = original with { MemberId = member, Approvals = null };
        return true;
    }

    internal RaidLineup Copy(string name) => new(Guid.NewGuid(), name,
        Seats.ToDictionary(pair => pair.Key, pair => pair.Value with { Approvals = null }), []);

    internal void RemoveMember(ulong member)
    {
        foreach (var slot in Seats.Where(pair => pair.Value.MemberId == member).Select(pair => pair.Key).ToArray())
        {
            Seats.Remove(slot);
            Substitutes.Remove(slot);
        }
        foreach (var slot in Substitutes.Where(pair => pair.Value.MemberId == member).Select(pair => pair.Key).ToArray())
            Substitutes.Remove(slot);
    }
}
