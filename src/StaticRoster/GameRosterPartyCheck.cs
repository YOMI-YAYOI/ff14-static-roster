using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace StaticRoster;

internal enum GearScanStatus { Queued, Reading, Recorded, Unavailable, Cancelled }

internal sealed record GearScanResult(RosterMember Member, GearScanStatus Status, GearSnapshot? Capture = null, string? Issue = null);
internal sealed record PartyGearScan(long Id, GearScanResult[] Results, bool Running);

internal sealed unsafe partial class GameRoster
{
    private readonly Queue<RosterMember> partyGearQueue = new();
    private DateTimeOffset nextPartyCheck;
    private long partyCheckId;

    public void CheckPartyGear(ulong owner, RosterMember[] roster) => actions.Enqueue(() =>
    {
        if (owner == 0 || View.Owner != owner || View.GearScan is { Running: true })
            return;

        var (partyMembers, _) = ReadParty();
        var targets = ScanTargets(owner, roster, partyMembers);
        partyGearQueue.Clear();
        foreach (var member in targets)
            partyGearQueue.Enqueue(member);
        nextPartyCheck = DateTimeOffset.UtcNow;
        view = View with { GearScan = new(++partyCheckId, targets.Select(member => new GearScanResult(member, GearScanStatus.Queued)).ToArray(), targets.Length > 0) };
    });

    internal static RosterMember[] ScanTargets(ulong owner, RosterMember[] roster, HashSet<ulong> partyMembers)
    {
        var teammates = roster.Where(member => member.ContentId != owner && partyMembers.Contains(member.ContentId))
            .DistinctBy(member => member.ContentId).ToArray();
        if (teammates.Length == 0)
            return [];
        return [.. roster.Where(member => member.ContentId == owner).Take(1), .. teammates];
    }

    public void CancelPartyGear(ulong owner) => actions.Enqueue(() =>
    {
        if (owner != 0 && owner == View.Owner)
            StopGearScan();
    });

    public void ClearPartyGear(ulong owner) => actions.Enqueue(() =>
    {
        if (owner == 0 || View.Owner != owner)
            return;
        StopGearScan();
        view = View with { GearScan = null };
    });

    private void StopGearScan()
    {
        if (View.GearScan is not { Running: true } scan)
            return;
        partyGearQueue.Clear();
        var results = scan.Results.Select(result => result.Status is GearScanStatus.Queued or GearScanStatus.Reading
            ? result with { Status = GearScanStatus.Cancelled } : result).ToArray();
        view = View with { GearScan = scan with { Results = results, Running = false } };
    }

    private void ProcessGearScan(DateTimeOffset now)
    {
        if (View.GearScan is not { Running: true } scan || pendingInspect is not null)
            return;
        if (partyGearQueue.Count == 0)
        {
            view = View with { GearScan = scan with { Running = false } };
            return;
        }
        if (now < nextPartyCheck)
            return;

        var member = partyGearQueue.Dequeue();
        var owner = View.Owner;
        nextPartyCheck = now.AddMilliseconds(600);
        if (member.ContentId == owner)
        {
            FinishInspection(owner, owner, scan.Id, ReadOwnEquipment(), "当前无法读取自身装备。");
            return;
        }

        var target = FindPartyCharacter(member.ContentId, out var available);
        var issue = available ? BeginInspect(owner, member.ContentId, target, now, scan.Id) : "已离开当前队伍。";
        if (issue is null)
            UpdateScanResult(member.ContentId, GearScanStatus.Reading);
        else
            FinishInspection(owner, member.ContentId, scan.Id, null, issue);
    }

    private IPlayerCharacter? FindPartyCharacter(ulong id, out bool available)
    {
        available = ReadParty().Members.Contains(id);
        if (!available)
            return null;
        var member = party.FirstOrDefault(entry => entry.ContentId == id);
        if (member?.GameObject is IPlayerCharacter local)
            return local;

        var entity = member?.EntityId ?? 0;
        if (entity is 0 or 0xE0000000)
        {
            var crossRealm = InfoProxyCrossRealm.Instance();
            var group = crossRealm != null && crossRealm->IsInCrossRealmParty ? InfoProxyCrossRealm.GetMemberByContentId(id) : null;
            entity = group == null ? 0 : group->EntityId;
        }
        return entity is 0 or 0xE0000000 ? null : objects.OfType<IPlayerCharacter>().FirstOrDefault(actor => actor.EntityId == entity);
    }

    private void FinishInspection(ulong owner, ulong member, long scanId, GearSnapshot? snapshot, string? issue)
    {
        if (scanId != 0)
        {
            if (View.GearScan is not { Running: true } scan || scan.Id != scanId)
                return;
            if (member != owner && snapshot is not null && !ReadParty().Members.Contains(member))
            {
                snapshot = null;
                issue = "已离开当前队伍。";
            }
            UpdateScanResult(member, snapshot is null ? GearScanStatus.Unavailable : GearScanStatus.Recorded, snapshot, issue);
        }
        else
            SetMessage(snapshot is null ? issue ?? "当前无法读取装备。" : "装备记录已更新。");
        if (snapshot is not null)
            GearResults.Enqueue((owner, member, snapshot));
    }

    private void UpdateScanResult(ulong id, GearScanStatus status, GearSnapshot? capture = null, string? issue = null)
    {
        if (View.GearScan is not { Running: true } scan)
            return;
        var results = scan.Results.Select(result => result.Member.ContentId == id
            ? result with { Status = status, Capture = capture, Issue = capture is null ? issue : null } : result).ToArray();
        view = View with { GearScan = scan with { Results = results } };
    }
}
