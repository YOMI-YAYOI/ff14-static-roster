using System.Collections.Concurrent;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using FFXIVClientStructs.FFXIV.Client.System.String;
using OnlineStatus = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData.OnlineStatus;

namespace StaticRoster;

internal enum SocialSource { Friends, Linkshell, CrossWorldLinkshell }
internal enum Presence { Unknown, Offline, Online, InParty }

internal sealed record Contact(RosterMember Member, Presence Presence, ushort CurrentWorld);
internal sealed record SocialList(Contact[] Contacts, DateTimeOffset? ChangedAt, string RefreshStatus);
internal sealed record GameView(ulong Owner, RosterMember? Self, SocialList[] SocialLists, HashSet<ulong> Party,
    string? InviteBlock, string Message, PartyGearScan? GearScan = null);

internal sealed unsafe partial class GameRoster(
    IClientState client, IPlayerState player, IPartyList party, IObjectTable objects, IPluginLog log)
{
    internal static readonly string[] SourceNames = ["好友", "普通通讯贝", "跨服通讯贝"];
    private static readonly SocialList EmptyList = new([], null, "尚未读取到名单");
    private static readonly GameView Empty = new(0, null, [EmptyList, EmptyList, EmptyList], [], "请先登录游戏", "");
    private readonly ConcurrentQueue<Action> actions = new();
    private readonly DateTimeOffset?[] refreshDeadline = new DateTimeOffset?[SourceNames.Length];
    private DateTimeOffset nextRead;
    private DateTimeOffset nextRefresh;
    private DateTimeOffset? hideCrossWorldAfter;
    private DateTimeOffset? linkshellOpenedAt;
    private GameView view = Empty;
    private (ulong Owner, ulong Member, uint EntityId, uint JobId, DateTimeOffset Deadline, bool SeenCleared, long ScanId)? pendingInspect;
    internal readonly ConcurrentQueue<(ulong Owner, ulong Member, GearSnapshot Snapshot)> GearResults = new();
    internal readonly ConcurrentQueue<(ulong Owner, ulong Member, bool Sent)> InviteResults = new();
    public GameView View => Volatile.Read(ref view);

    public void RequestRefresh(ulong owner) => actions.Enqueue(() =>
    {
        var now = DateTimeOffset.UtcNow;
        if (owner == 0 || View.Owner != owner || now < nextRefresh)
            return;

        nextRefresh = now.AddSeconds(5);
        var lists = View.SocialLists.ToArray();
        for (var i = 0; i < lists.Length; i++)
        {
            var normalLinkshell = i == (int)SocialSource.Linkshell;
            if (normalLinkshell && IsWorldVisiting())
            {
                refreshDeadline[i] = null;
                lists[i] = RetainLinkshell(lists[i], "跨界期间不可用");
                continue;
            }
            var proxy = GetProxy(i);
            var requested = (normalLinkshell && TryLoadLinkshellViaAgent(now)) || (proxy != null && TryRequest(proxy));
            if (i == (int)SocialSource.CrossWorldLinkshell && !requested)
                requested = TryLoadCrossWorldViaAgent(now);
            refreshDeadline[i] = requested ? now.AddSeconds(4) : null;
            lists[i] = lists[i] with { RefreshStatus = requested ? "等待更新" : "请求未受理" };
        }
        view = View with { SocialLists = lists, Message = "" };
    });

    public void Invite(ulong owner, RosterMember member) => actions.Enqueue(() =>
    {
        if (View.Owner != owner || owner == 0)
            return;
        var (currentParty, block) = ReadParty();
        var current = View with { Party = currentParty, InviteBlock = block };
        var (presence, contact) = Lookup(current, member.ContentId);
        var reason = InvitationBlock(current, member.ContentId, presence, contact);
        if (reason is not null || contact is null)
        {
            FinishInvite(owner, member.ContentId, false, reason ?? "该成员当前无法邀请。");
            return;
        }

        try
        {
            var proxy = InfoProxyPartyInvite.Instance();
            var world = contact.CurrentWorld != 0 ? contact.CurrentWorld : member.HomeWorld;
            var sent = proxy != null && proxy->InviteToParty(member.ContentId, contact.Member.Name, world);
            FinishInvite(owner, member.ContentId, sent,
                sent ? $"已请求邀请 {member.Name}，等待对方回应。" : $"游戏未接受对 {member.Name} 的邀请请求。");
        }
        catch (InvalidOperationException ex)
        {
            log.Warning(ex, "Native party invite unavailable");
            FinishInvite(owner, member.ContentId, false, "当前客户端的邀请入口不可用。");
        }
    });

    internal static string? InvitationBlock(GameView state, ulong member, Presence presence, Contact? contact)
    {
        if (member == state.Owner)
            return "自己已在当前队伍";
        return presence switch
        {
            Presence.InParty => "已在队伍",
            Presence.Offline => "成员离线",
            Presence.Unknown => "状态未知",
            _ => state.InviteBlock ?? (contact is null ? "缺少可用的联系人资料" : null),
        };
    }

    public void PrepareTell(ulong owner, RosterMember member, string homeWorld) => actions.Enqueue(() =>
    {
        if (owner == 0 || View.Owner != owner || member.ContentId == owner || member.HomeWorld == 0)
            return;
        var shell = RaptureShellModule.Instance();
        if (shell == null)
        {
            SetMessage("当前无法打开密语频道。");
            return;
        }

        var identity = Lookup(View, member.ContentId).Contact?.Member ?? member;
        Utf8String* name = null;
        Utf8String* world = null;
        try
        {
            name = Utf8String.FromString(identity.Name);
            world = Utf8String.FromString(homeWorld);
            var opened = identity.HomeWorld == member.HomeWorld && name != null && world != null &&
                shell->SetContextTellTarget(name, world, identity.HomeWorld, 0, identity.ContentId, 0, true);
            SetMessage(opened ? $"密语对象已选为 {identity.Name}。" : "客户端未能打开此队员的密语频道。");
        }
        catch (InvalidOperationException ex)
        {
            log.Debug(ex, "Native tell target unavailable");
            SetMessage("当前无法打开密语频道。");
        }
        finally
        {
            if (name != null)
                name->Dtor(true);
            if (world != null)
                world->Dtor(true);
        }
    });

    public void Examine(ulong owner, RosterMember member) => actions.Enqueue(() =>
    {
        if (owner == 0 || View.Owner != owner)
            return;
        if (pendingInspect is not null || View.GearScan is { Running: true })
        {
            SetMessage("正在等待上一次装备检查。");
            return;
        }

        if (member.ContentId == owner)
        {
            FinishInspection(owner, owner, 0, ReadOwnEquipment(), "当前无法读取自身装备。");
            return;
        }

        var identity = Lookup(View, member.ContentId).Contact?.Member ?? member;
        var target = objects.OfType<IPlayerCharacter>().FirstOrDefault(character =>
            character.HomeWorld.RowId == identity.HomeWorld &&
            string.Equals(character.Name.TextValue, identity.Name, StringComparison.Ordinal));
        var issue = BeginInspect(owner, member.ContentId, target, DateTimeOffset.UtcNow, 0);
        SetMessage(issue ?? $"正在检查 {member.Name} 的装备。");
    });

    private string? BeginInspect(ulong owner, ulong member, IPlayerCharacter? target, DateTimeOffset now, long scanId)
    {
        var agent = AgentInspect.Instance();
        if (target is null || agent == null || target.ClassJob.RowId == 0)
            return "当前场景无法读取装备。";
        try
        {
            var wasReady = agent->FetchCharacterDataStatus == 2 && agent->CurrentEntityId == target.EntityId;
            agent->ExamineCharacter(target.EntityId);
            var seenCleared = !wasReady || agent->FetchCharacterDataStatus != 2;
            pendingInspect = (owner, member, target.EntityId, target.ClassJob.RowId, now.AddSeconds(8), seenCleared, scanId);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            log.Warning(ex, "Native examine unavailable");
            return "客户端的装备检查入口不可用。";
        }
    }

    public void Update(bool visible)
    {
        var owner = client.IsLoggedIn ? player.ContentId : 0;
        if (owner != View.Owner)
        {
            view = Empty with { Owner = owner };
            pendingInspect = null;
            partyGearQueue.Clear();
            hideCrossWorldAfter = null;
            linkshellOpenedAt = null;
            nextRead = nextRefresh = default;
            Array.Clear(refreshDeadline);
            while (actions.TryDequeue(out _)) { }
        }
        if (owner == 0)
            return;

        while (actions.TryDequeue(out var action))
            action();
        var now = DateTimeOffset.UtcNow;
        if (!visible && View.GearScan is { Running: true })
            StopGearScan();
        ReadEquipment(now);
        ProcessGearScan(now);
        HideCrossWorldWindow(now);
        HideTemporaryLinkshell(now);
        if (!visible || now < nextRead)
            return;

        nextRead = now.AddSeconds(1);
        var lists = View.SocialLists.Select((previous, index) => ReadList(previous, index, now)).ToArray();
        var (members, inviteBlock) = ReadParty();
        view = View with
        {
            Self = objects.LocalPlayer is { } self
                ? new(owner, self.Name.TextValue, (ushort)self.HomeWorld.RowId)
                : View.Self,
            SocialLists = lists,
            Party = members,
            InviteBlock = inviteBlock
        };
    }

    public static (Presence Presence, Contact? Contact) Lookup(GameView state, ulong id)
    {
        if (id == state.Owner)
            return (Presence.Online, null);
        var contacts = state.SocialLists.SelectMany(list => list.Contacts).Where(contact => contact.Member.ContentId == id).ToArray();
        var best = contacts.FirstOrDefault(contact => contact.Presence == Presence.Online)
            ?? contacts.FirstOrDefault(contact => contact.Presence == Presence.Offline)
            ?? contacts.FirstOrDefault();
        return state.Party.Contains(id) ? (Presence.InParty, best) : (best?.Presence ?? Presence.Unknown, best);
    }

    public RosterMember? ResolveSocialMember(int index, ulong contentId, string name, uint world)
    {
        if (contentId != 0 && world is > 0 and <= ushort.MaxValue && !string.IsNullOrWhiteSpace(name))
            return new(contentId, name, (ushort)world);

        var candidates = ReadContacts(GetProxy(index), index)
            .Select(contact => contact.Member)
            .Where(member => contentId != 0 ? member.ContentId == contentId :
                !string.IsNullOrWhiteSpace(name) && string.Equals(member.Name, name, StringComparison.Ordinal) &&
                (world == 0 || member.HomeWorld == world))
            .DistinctBy(member => member.ContentId)
            .Take(2)
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static InfoProxyCommonList* GetProxy(int index) => index switch
    {
        0 => (InfoProxyCommonList*)InfoProxyFriendList.Instance(),
        1 => (InfoProxyCommonList*)InfoProxyLinkshellMember.Instance(),
        2 => (InfoProxyCommonList*)InfoProxyCrossWorldLinkshellMember.Instance(),
        _ => null
    };

    private bool TryRequest(InfoProxyCommonList* proxy)
    {
        try { return proxy->RequestData(); }
        catch (InvalidOperationException ex)
        {
            log.Debug(ex, "Native social list refresh unavailable");
            return false;
        }
    }

    private bool TryLoadCrossWorldViaAgent(DateTimeOffset now)
    {
        var agent = AgentCrossWorldLinkshell.Instance();
        if (agent == null || hideCrossWorldAfter is not null)
            return false;
        try
        {
            if (agent->IsAddonShown() || agent->IsAgentActive() || !agent->IsActivatable())
                return false;
            agent->Show();
            hideCrossWorldAfter = now.AddSeconds(2);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            log.Debug(ex, "Native cross-world linkshell window unavailable");
            return false;
        }
    }

    private bool IsWorldVisiting() => objects.LocalPlayer is { } local && local.CurrentWorld.RowId != 0 &&
        local.HomeWorld.RowId != 0 && local.CurrentWorld.RowId != local.HomeWorld.RowId;

    private bool TryLoadLinkshellViaAgent(DateTimeOffset now)
    {
        var agent = AgentLinkshell.Instance();
        if (agent == null || linkshellOpenedAt is not null)
            return false;
        try
        {
            if (agent->IsAddonShown() || agent->IsAgentActive() || !agent->IsActivatable())
                return false;
            agent->Show();
            linkshellOpenedAt = now;
            return true;
        }
        catch (InvalidOperationException ex)
        {
            log.Debug(ex, "Native linkshell window unavailable");
            return false;
        }
    }

    private void HideTemporaryLinkshell(DateTimeOffset now)
    {
        if (linkshellOpenedAt is not { } opened || now < opened.AddSeconds(1))
            return;
        var index = (int)SocialSource.Linkshell;
        if (refreshDeadline[index] is not null && now < opened.AddSeconds(3))
            return;
        linkshellOpenedAt = null;
        var agent = AgentLinkshell.Instance();
        try
        {
            if (agent != null && agent->IsAddonReady() && agent->IsAddonShown())
                agent->HideAddon();
        }
        catch (InvalidOperationException ex)
        {
            log.Debug(ex, "Could not close the temporary linkshell window");
        }
    }

    private void HideCrossWorldWindow(DateTimeOffset now)
    {
        if (hideCrossWorldAfter is not { } deadline)
            return;
        var agent = AgentCrossWorldLinkshell.Instance();
        if (agent == null)
        {
            hideCrossWorldAfter = null;
            return;
        }
        try
        {
            if (agent->IsAddonReady() && agent->IsAddonShown())
            {
                agent->HideAddon();
                hideCrossWorldAfter = null;
            }
            else if (now >= deadline)
            {
                hideCrossWorldAfter = null;
            }
        }
        catch (InvalidOperationException ex)
        {
            hideCrossWorldAfter = null;
            log.Debug(ex, "Could not close the temporary cross-world linkshell window");
        }
    }

    private SocialList ReadList(SocialList previous, int index, DateTimeOffset now)
    {
        var ordinary = index == (int)SocialSource.Linkshell;
        if (ordinary && IsWorldVisiting())
            return RetainLinkshell(previous, "跨界期间不可用");

        var values = ReadContacts(GetProxy(index), index);
        if (ordinary && values.Length == 0)
        {
            if (refreshDeadline[index] is { } waiting && now < waiting)
                return previous;
            var attempted = refreshDeadline[index] is not null;
            refreshDeadline[index] = null;
            return previous.Contacts.Length > 0 ? RetainLinkshell(previous, "保留上次名单") :
                attempted ? previous with { RefreshStatus = "未收到名单" } : previous;
        }
        if (!values.SequenceEqual(previous.Contacts))
        {
            refreshDeadline[index] = null;
            return new(values, values.Length == 0 ? null : now, values.Length == 0 ? "暂无名单" : "已有记录");
        }
        if (refreshDeadline[index] is { } deadline && now >= deadline)
        {
            refreshDeadline[index] = null;
            return previous with { RefreshStatus = "未见变化" };
        }
        return previous;
    }

    private static SocialList RetainLinkshell(SocialList previous, string status) =>
        previous.RefreshStatus == status ? previous : previous with
        {
            Contacts = previous.Contacts.Select(contact => contact with { Presence = Presence.Unknown }).ToArray(),
            RefreshStatus = status
        };

    private Contact[] ReadContacts(InfoProxyCommonList* proxy, int source)
    {
        if (proxy == null)
            return [];
        var contacts = new List<Contact>();
        var fallbackWorld = source == (int)SocialSource.Linkshell && objects.LocalPlayer is { } local &&
            local.CurrentWorld.RowId == local.HomeWorld.RowId && local.HomeWorld.RowId <= ushort.MaxValue
            ? (ushort)local.HomeWorld.RowId : (ushort)0;
        try
        {
            var count = Math.Min(proxy->GetEntryCount(), 1024u);
            for (uint index = 0; index < count; index++)
            {
                var entry = proxy->GetEntry(index);
                if (entry == null || entry->ContentId == 0 || entry->ContentId == View.Owner)
                    continue;
                var world = entry->HomeWorld == 0 ? fallbackWorld : entry->HomeWorld;
                if (world == 0)
                    continue;
                var name = entry->NameString;
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var flags = entry->State;
                var presence = (flags & (OnlineStatus.NotFound | OnlineStatus.WaitingForFriendListApproval | OnlineStatus.WaitingForLinkshellApproval)) != 0
                    ? Presence.Unknown
                    : flags == 0 || (flags & (OnlineStatus.OfflineExd | OnlineStatus.Disconnected)) != 0
                        ? Presence.Offline
                        : Presence.Online;
                contacts.Add(new(new(entry->ContentId, name, world), presence, entry->CurrentWorld));
            }
        }
        catch (InvalidOperationException ex) { log.Debug(ex, "Native social list unavailable"); }
        return contacts.OrderBy(contact => contact.Member.ContentId).ToArray();
    }

    private (HashSet<ulong> Members, string? InviteBlock) ReadParty()
    {
        var members = party.Select(item => (ulong)item.ContentId).Where(id => id != 0).ToHashSet();
        var crossRealm = InfoProxyCrossRealm.Instance();
        if (crossRealm != null && crossRealm->IsInCrossRealmParty)
        {
            var groups = crossRealm->CrossRealmGroups;
            var index = crossRealm->LocalPlayerGroupIndex;
            if (index >= crossRealm->GroupCount || index >= groups.Length)
                return (members, "等待跨服队伍状态");
            ref var group = ref groups[index];
            var groupMembers = group.GroupMembers;
            for (var slot = 0; slot < Math.Min(group.GroupMemberCount, groupMembers.Length); slot++)
            {
                if (groupMembers[slot].ContentId != 0)
                    members.Add(groupMembers[slot].ContentId);
            }
            if (crossRealm->IsInAllianceRaid || group.GroupMemberCount >= 8)
                return (members, "队伍已满或处于团队中");
            return (members, crossRealm->IsPartyLeader ? null : "只有队长可以邀请");
        }
        if (party.IsAlliance || party.Length >= 8)
            return (members, "队伍已满或处于团队中");
        if (party.Length > 1 && (ulong)(party[(int)party.PartyLeaderIndex]?.ContentId ?? 0) != View.Owner)
            return (members, "只有队长可以邀请");
        return (members, null);
    }

    private void ReadEquipment(DateTimeOffset now)
    {
        if (pendingInspect is not { } request)
            return;
        var agent = AgentInspect.Instance();
        var ready = agent != null && agent->FetchCharacterDataStatus == 2 && agent->CurrentEntityId == request.EntityId;
        if (!ready && !request.SeenCleared)
        {
            request.SeenCleared = true;
            pendingInspect = request;
        }
        if (ready && request.SeenCleared)
        {
            var items = new Dictionary<int, uint>();
            foreach (var (slot, _) in GearPlans.Slots)
            {
                var id = agent->Items[slot].ItemId;
                if (id is >= 1000000 and < 2000000)
                    id -= 1000000;
                if (id != 0)
                    items[slot] = id;
            }
            if (items.Count > 0)
            {
                var (materia, highQuality) = ReadEquipmentDetails(InventoryType.Examine, items);
                pendingInspect = null;
                var target = objects.OfType<IPlayerCharacter>().FirstOrDefault(character => character.EntityId == request.EntityId);
                var detail = agent->InfoProxyDetail;
                var job = detail != null && detail->HasUpdateData && detail->RequestedContentId == request.Member && detail->UpdateData.ClassJobId != 0
                    ? detail->UpdateData.ClassJobId : request.JobId;
                if (target is not null && target.ClassJob.RowId != job)
                {
                    FinishInspection(request.Owner, request.Member, request.ScanId, null, "检查时职业发生变化，请重试。");
                    return;
                }
                FinishInspection(request.Owner, request.Member, request.ScanId,
                    new(job, now, items, materia, highQuality), null);
                return;
            }
        }
        if (now >= request.Deadline)
        {
            pendingInspect = null;
            FinishInspection(request.Owner, request.Member, request.ScanId, null, "未收到装备数据，保留上一次记录。");
        }
    }

    private GearSnapshot? ReadOwnEquipment()
    {
        var local = objects.LocalPlayer;
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.EquippedItems);
        if (local is null || local.ClassJob.RowId == 0 || container == null || !container->IsLoaded)
            return null;
        var items = new Dictionary<int, uint>();
        foreach (var (slot, _) in GearPlans.Slots)
        {
            var item = container->GetInventorySlot(slot);
            if (item != null && item->GetBaseItemId() is > 0 and var id)
                items[slot] = id;
        }
        if (items.Count == 0)
            return null;
        var (materia, highQuality) = ReadEquipmentDetails(InventoryType.EquippedItems, items);
        return new(local.ClassJob.RowId, DateTimeOffset.UtcNow, items, materia, highQuality);
    }

    private static (Dictionary<int, Meld[]> Materia, Dictionary<int, bool> HighQuality) ReadEquipmentDetails(
        InventoryType inventoryType, Dictionary<int, uint> items)
    {
        var result = new Dictionary<int, Meld[]>();
        var highQuality = new Dictionary<int, bool>();
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer(inventoryType);
        if (container == null || !container->IsLoaded)
            return (result, highQuality);
        foreach (var (slot, id) in items)
        {
            var item = container->GetInventorySlot(slot);
            if (item == null || item->GetBaseItemId() != id)
                continue;
            highQuality.Add(slot, item->IsHighQuality());
            var melds = new List<Meld>();
            for (byte index = 0; index < 5; index++)
            {
                var type = item->GetMateriaId(index);
                if (type != 0)
                    melds.Add(new(type, item->GetMateriaGrade(index)));
            }
            result.Add(slot, melds.ToArray());
        }
        return (result, highQuality);
    }

    private void SetMessage(string message) => view = View with { Message = message };

    private void FinishInvite(ulong owner, ulong member, bool sent, string message)
    {
        InviteResults.Enqueue((owner, member, sent));
        SetMessage(message);
    }
}
