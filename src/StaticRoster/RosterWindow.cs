using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace StaticRoster;

internal sealed class RosterWindow : Window
{
    private readonly RosterConfig config;
    private readonly GameRoster game;
    private readonly GearPlans gear;
    private readonly Action save;
    private readonly Dictionary<ulong, DateTimeOffset> inviteCooldowns = [];
    private ulong owner;
    private ulong selected;
    private uint selectedJob;
    private int source;
    private string search = "";
    private bool onlyMissing;
    private bool adding;

    public RosterWindow(RosterConfig config, GameRoster game, GearPlans gear, Action save)
        : base("固定队###StaticRoster")
    {
        this.config = config;
        this.game = game;
        this.gear = gear;
        this.save = save;
        Size = new Vector2(950, 590);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new() { MinimumSize = new Vector2(540, 340), MaximumSize = new Vector2(2000, 1200) };
    }

    public override void Draw()
    {
        var view = game.View;
        SaveEquipment();
        if (view.Owner == 0)
        {
            ImGui.TextUnformatted("请先登录游戏。");
            return;
        }
        if (owner != view.Owner)
        {
            owner = view.Owner;
            selected = selectedJob = 0;
            inviteCooldowns.Clear();
            adding = false;
        }
        while (game.InviteResults.TryDequeue(out var invite))
        {
            if (invite.Owner == owner && !invite.Sent)
                inviteCooldowns.Remove(invite.Member);
        }
        if (!config.Rosters.TryGetValue(owner, out var members))
            config.Rosters[owner] = members = [];
        if (ImGui.Button("刷新全部在线状态"))
            game.RequestRefresh(owner);
        ImGui.SameLine();
        if (ImGui.Button(adding ? "关闭添加" : "添加队员"))
            adding = !adding;
        if (view.Message.Length > 0)
            ImGui.TextWrapped(view.Message);
        DrawSources(view);
        ImGui.Separator();
        if (adding)
            DrawAdd(view, members);

        if (ImGui.GetContentRegionAvail().X < 700)
        {
            DrawMembers(view, members);
            ImGui.Separator();
            DrawEquipment(view, members);
        }
        else if (ImGui.BeginTable("RosterLayout", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("成员名单", ImGuiTableColumnFlags.WidthStretch, 1.05f);
            ImGui.TableSetupColumn("装备详情", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableNextColumn();
            DrawMembers(view, members);
            ImGui.TableNextColumn();
            DrawEquipment(view, members);
            ImGui.EndTable();
        }
    }

    private static void DrawSources(GameView view)
    {
        var labels = view.SocialLists.Select((list, index) =>
        {
            var timestamp = list.ChangedAt?.ToLocalTime().ToString("HH:mm");
            var time = timestamp is null ? "" : $"（记录 {timestamp}）";
            return $"{GameRoster.SourceNames[index]} · {list.RefreshStatus}{time}";
        });
        ImGui.TextWrapped(string.Join("  /  ", labels));
    }

    private void DrawAdd(GameView view, List<RosterMember> members)
    {
        if (ImGui.BeginCombo("来源", GameRoster.SourceNames[source]))
        {
            for (var index = 0; index < GameRoster.SourceNames.Length; index++)
            {
                if (ImGui.Selectable(GameRoster.SourceNames[index], index == source))
                    source = index;
            }
            ImGui.EndCombo();
        }
        ImGui.InputTextWithHint("##FindMember", "搜索角色名", ref search, 72);
        if (ImGui.BeginChild("Contacts", new Vector2(0, 125)))
        {
            var contacts = view.SocialLists[source].Contacts;
            if (contacts.Length == 0)
                ImGui.TextUnformatted("客户端尚未提供该名单。");

            foreach (var contact in contacts.Where(entry => entry.Member.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                var member = contact.Member;
                ImGui.PushID(member.ContentId.ToString());
                var exists = members.Any(entry => entry.ContentId == member.ContentId);
                ImGui.BeginDisabled(exists);
                if (ImGui.SmallButton(exists ? "已添加" : "添加"))
                {
                    members.Add(member);
                    selected = member.ContentId;
                    selectedJob = 0;
                    save();
                }
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.TextUnformatted($"{member.Name} · {gear.WorldName(member.HomeWorld)}");
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        ImGui.Separator();
    }

    private void DrawMembers(GameView view, List<RosterMember> members)
    {
        var online = members.Count(member => GameRoster.Lookup(view, member.ContentId).Presence is Presence.Online or Presence.InParty);
        ImGui.TextUnformatted($"成员名单 · {online} 人在线 / {members.Count} 名队员");
        if (members.Count == 0)
        {
            ImGui.TextUnformatted("点击「添加队员」选择固定队成员。");
            return;
        }
        if (!ImGui.BeginTable("Members", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("队员", ImGuiTableColumnFlags.WidthStretch, 1.35f);
        ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 0.75f);
        ImGui.TableSetupColumn("装备", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("组队", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();
        foreach (var member in members)
        {
            ImGui.PushID(member.ContentId.ToString());
            var (presence, _) = GameRoster.Lookup(view, member.ContentId);
            ImGui.TableNextColumn();
            if (ImGui.Selectable(member.Name, selected == member.ContentId))
            {
                selected = member.ContentId;
                selectedJob = 0;
            }
            ImGui.TextDisabled(gear.WorldName(member.HomeWorld));
            ImGui.TableNextColumn();
            DrawPresence(presence);
            ImGui.TableNextColumn();
            var snapshot = Latest(member.ContentId);
            if (snapshot is null)
                ImGui.TextDisabled("未检查");
            else
            {
                ImGui.TextUnformatted($"装等 {gear.AverageItemLevel(snapshot)}");
                var plan = PlanFor(snapshot.JobId);
                if (plan is null)
                    ImGui.TextDisabled("未配置方案");
                else
                {
                    var targets = GearPlans.MatchTargets(snapshot, plan);
                    ImGui.TextUnformatted($"毕业 {CountMatches(snapshot, targets)}/{targets.Count}");
                }
            }
            ImGui.TableNextColumn();
            DrawInvite(view, member, presence);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void DrawInvite(GameView view, RosterMember member, Presence presence)
    {
        var waiting = presence == Presence.Online && inviteCooldowns.GetValueOrDefault(member.ContentId) > DateTimeOffset.UtcNow;
        var block = presence switch
        {
            Presence.InParty => "已在队伍",
            Presence.Offline => "成员离线",
            Presence.Unknown => "状态未知",
            _ => view.InviteBlock
        };
        ImGui.BeginDisabled(waiting || block is not null);
        if (ImGui.SmallButton(waiting ? "等待回应" : "邀请"))
        {
            inviteCooldowns[member.ContentId] = DateTimeOffset.UtcNow.AddSeconds(15);
            game.Invite(view.Owner, member);
        }
        ImGui.EndDisabled();
        if (block is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(block);
    }

    private void DrawEquipment(GameView view, List<RosterMember> members)
    {
        var member = members.FirstOrDefault(entry => entry.ContentId == selected);
        if (member is null)
        {
            ImGui.TextUnformatted("选择队员查看装备");
            return;
        }
        ImGui.TextUnformatted($"{member.Name} · 装备详情");
        var presence = GameRoster.Lookup(view, member.ContentId).Presence;
        ImGui.BeginDisabled(presence == Presence.Offline);
        if (ImGui.Button("查看装备"))
            game.Examine(view.Owner, member);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("移出名单"))
        {
            members.Remove(member);
            selected = 0;
            save();
            return;
        }

        var snapshot = Latest(member.ContentId);
        if (snapshot is null)
        {
            ImGui.TextDisabled("未检查");
            return;
        }
        var snapshots = config.Equipment[member.ContentId];
        snapshot = snapshots.GetValueOrDefault(selectedJob) ?? snapshot;
        if (snapshots.Count > 1 && ImGui.BeginCombo("记录职业", gear.JobName(snapshot.JobId)))
        {
            foreach (var job in snapshots.Keys)
            {
                if (ImGui.Selectable(gear.JobName(job), job == snapshot.JobId))
                    selectedJob = job;
            }
            ImGui.EndCombo();
        }
        ImGui.TextUnformatted($"{gear.JobName(snapshot.JobId)} · 平均装等 {gear.AverageItemLevel(snapshot)}");
        ImGui.TextDisabled($"装备记录 · {snapshot.CapturedAt.ToLocalTime():MM-dd HH:mm}");
        var plan = DrawPlans(snapshot.JobId);
        var targets = plan is null ? [] : GearPlans.MatchTargets(snapshot, plan);
        if (plan is not null)
        {
            ImGui.TextUnformatted($"毕业 {CountMatches(snapshot, targets)}/{targets.Count}");
            ImGui.Checkbox("只看待换部位", ref onlyMissing);
        }
        DrawGearTable(snapshot, targets);
        if (ImGui.CollapsingHeader("魔晶石"))
        {
            if (snapshot.Materia is not { Count: > 0 } materia)
                ImGui.TextDisabled("这份装备记录没有可用的镶嵌数据。");
            else
            {
                foreach (var (slot, name) in GearPlans.Slots)
                {
                    if (!snapshot.Items.ContainsKey(slot))
                        continue;
                    var text = !materia.TryGetValue(slot, out var melds)
                        ? "无法读取"
                        : melds.Length == 0 ? "未镶嵌" : string.Join("、", melds.Select(gear.MateriaName));
                    ImGui.TextWrapped($"{name} · {text}");
                }
            }
        }
    }

    private GearPlan? DrawPlans(uint jobId)
    {
        var available = gear.ForJob(jobId);
        var current = PlanFor(jobId);
        if (current is null)
        {
            ImGui.TextDisabled("当前职业未配置毕业方案");
            return null;
        }
        if (available.Length == 1)
            ImGui.TextUnformatted($"毕业方案 · {current.Name} · {current.Patch}");
        else if (ImGui.BeginCombo("毕业方案", $"{current.Name} · {current.Patch}"))
        {
            foreach (var plan in available)
            {
                if (!ImGui.Selectable($"{plan.Name} · {plan.Patch}##{plan.Id}", plan.Id == current.Id))
                    continue;
                config.SelectedPlans[jobId] = plan.Id;
                current = plan;
                save();
            }
            ImGui.EndCombo();
        }
        return current;
    }

    private void DrawGearTable(GearSnapshot snapshot, Dictionary<int, uint> targets)
    {
        if (!ImGui.BeginTable("Gear", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("部位", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("当前装备");
        ImGui.TableSetupColumn("目标装备");
        ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();
        foreach (var (slot, name) in GearPlans.Slots)
        {
            var item = snapshot.Items.GetValueOrDefault(slot);
            var target = targets.GetValueOrDefault(slot);
            if ((slot == 1 && item == 0 && target == 0) ||
                (targets.Count > 0 && onlyMissing && (target == 0 || target == item)))
                continue;
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(gear.ItemName(item));
            ImGui.TableNextColumn();
            ImGui.TextWrapped(gear.ItemName(target));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(target == 0 ? "—" : target == item ? "毕业" : "待换");
        }
        ImGui.EndTable();
    }

    private void SaveEquipment()
    {
        var changed = false;
        while (game.GearResults.TryDequeue(out var result))
        {
            if (!config.Equipment.TryGetValue(result.Member, out var equipment))
                config.Equipment[result.Member] = equipment = [];
            equipment[result.Snapshot.JobId] = result.Snapshot;
            if (result.Owner == owner && result.Member == selected)
                selectedJob = result.Snapshot.JobId;
            changed = true;
        }
        if (changed)
            save();
    }

    private GearSnapshot? Latest(ulong id) =>
        config.Equipment.GetValueOrDefault(id)?.Values.OrderByDescending(item => item.CapturedAt).FirstOrDefault();

    private GearPlan? PlanFor(uint jobId)
    {
        var plans = gear.ForJob(jobId);
        var preferred = config.SelectedPlans.GetValueOrDefault(jobId);
        return plans.FirstOrDefault(plan => plan.Id == preferred) ?? plans.FirstOrDefault();
    }

    private static int CountMatches(GearSnapshot snapshot, Dictionary<int, uint> targets) =>
        targets.Count(pair => pair.Value != 0 && snapshot.Items.GetValueOrDefault(pair.Key) == pair.Value);

    private static void DrawPresence(Presence presence)
    {
        switch (presence)
        {
            case Presence.Online:
                ImGui.TextColored(new Vector4(0.62f, 0.86f, 0.68f, 1), "在线");
                break;
            case Presence.InParty:
                ImGui.TextColored(new Vector4(0.65f, 0.80f, 1, 1), "已入队");
                break;
            case Presence.Offline:
                ImGui.TextDisabled("离线");
                break;
            default:
                ImGui.TextDisabled("状态未知");
                break;
        }
    }
}
