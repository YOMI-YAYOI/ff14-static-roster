using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace StaticRoster;

internal sealed partial class RosterWindow : Window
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
    private bool progression;
    private bool focusSearch;
    private bool openAddRequested;
    private const string AddPopup = "添加队员###StaticRosterAdd";
    private static readonly Vector4 Gold = new(0.91f, 0.78f, 0.56f, 1);
    private static readonly Vector4 Good = new(0.62f, 0.86f, 0.68f, 1);
    private static readonly Vector4 Warn = new(0.95f, 0.76f, 0.42f, 1);
    private static readonly Vector4 Bad = new(0.96f, 0.55f, 0.50f, 1);
    private static readonly Vector4 Panel = new(0.105f, 0.13f, 0.17f, 1);
    private static readonly (ImGuiCol Slot, Vector4 Color)[] Colors =
    [
        (ImGuiCol.Text, new(0.95f, 0.93f, 0.89f, 1)),
        (ImGuiCol.TextDisabled, new(0.65f, 0.69f, 0.75f, 1)),
        (ImGuiCol.WindowBg, new(0.077f, 0.095f, 0.12f, 1)),
        (ImGuiCol.ChildBg, Panel),
        (ImGuiCol.PopupBg, Panel),
        (ImGuiCol.Border, new(0.26f, 0.29f, 0.34f, 1)),
        (ImGuiCol.TitleBg, new(0.16f, 0.14f, 0.12f, 1)),
        (ImGuiCol.TitleBgActive, new(0.23f, 0.19f, 0.14f, 1)),
        (ImGuiCol.TitleBgCollapsed, new(0.16f, 0.14f, 0.12f, 1)),
        (ImGuiCol.Button, new(0.20f, 0.24f, 0.29f, 1)),
        (ImGuiCol.ButtonHovered, new(0.31f, 0.27f, 0.20f, 1)),
        (ImGuiCol.ButtonActive, new(0.38f, 0.31f, 0.23f, 1)),
        (ImGuiCol.FrameBg, new(0.15f, 0.18f, 0.23f, 1)),
        (ImGuiCol.Header, new(0.29f, 0.23f, 0.16f, 1)),
        (ImGuiCol.HeaderHovered, new(0.34f, 0.28f, 0.20f, 1)),
        (ImGuiCol.HeaderActive, new(0.38f, 0.31f, 0.23f, 1)),
        (ImGuiCol.TableHeaderBg, new(0.15f, 0.18f, 0.22f, 1)),
        (ImGuiCol.TableRowBgAlt, new(0.12f, 0.15f, 0.19f, 1)),
        (ImGuiCol.TableBorderLight, new(0.21f, 0.24f, 0.28f, 1))
    ];

    public RosterWindow(RosterConfig config, GameRoster game, GearPlans gear, Action save)
        : base("固定队###StaticRoster")
    {
        this.config = config;
        this.game = game;
        this.gear = gear;
        this.save = save;
        progression = string.Equals(config.CheckMode, "progression", StringComparison.OrdinalIgnoreCase);
        Size = new Vector2(950, 590);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new() { MinimumSize = new Vector2(540, 340), MaximumSize = new Vector2(2000, 1200) };
    }

    public override void PreDraw()
    {
        foreach (var (slot, color) in Colors)
            ImGui.PushStyleColor(slot, color);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(9, 5));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(9, 8));
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(8, 5));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 7);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 7);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar(7);
        ImGui.PopStyleColor(Colors.Length);
    }

    public bool Contains(ulong character, ulong member) =>
        config.Rosters.GetValueOrDefault(character)?.Any(entry => entry.ContentId == member) == true;

    public bool TryAddMember(ulong character, RosterMember member)
    {
        if (member.ContentId == character || Contains(character, member.ContentId))
            return false;
        if (!config.Rosters.TryGetValue(character, out var members))
            config.Rosters[character] = members = [];
        members.Add(member);
        if (owner == character)
        {
            selected = member.ContentId;
            selectedJob = 0;
        }
        save();
        return true;
    }

    public override void Draw()
    {
        var view = game.View;
        if (view.Owner == 0)
        {
            ImGui.TextUnformatted("请先登录游戏。");
            return;
        }
        if (owner != view.Owner)
        {
            owner = view.Owner;
            selected = owner;
            selectedJob = 0;
            selectedSeat = null;
            ultimateMember = owner;
            ultimateJob = 0;
            inviteCooldowns.Clear();
            rosterSearch = "";
            onlyInvitable = false;
            editingMember = 0;
            openMemberDetails = false;
        }
        while (game.InviteResults.TryDequeue(out var invite))
        {
            if (invite.Owner == owner && !invite.Sent)
                inviteCooldowns.Remove(invite.Member);
        }
        if (!config.Rosters.TryGetValue(owner, out var members))
            config.Rosters[owner] = members = [];
        IReadOnlyList<RosterMember> displayMembers = view.Self is { } self ? [self, .. members] : members;
        if (ImGui.BeginTabBar("RosterTabs"))
        {
            if (ImGui.BeginTabItem("成员名单"))
            {
                DrawRoster(view, displayMembers);
                if (openAddRequested)
                {
                    openAddRequested = false;
                    ImGui.OpenPopup(AddPopup);
                }
                DrawAdd(view, members);
                DrawMemberDetailsEditor(members);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("开打前总览"))
            {
                DrawRaidPreparation(view, displayMembers);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("绝本同步"))
            {
                DrawUltimate(view, displayMembers);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("打法与进度"))
            {
                DrawTactics();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
    }

    private void DrawRoster(GameView view, IReadOnlyList<RosterMember> displayMembers)
    {
        var stacked = ImGui.GetContentRegionAvail().X < ImGui.GetFontSize() * 52;
        if (stacked)
        {
            DrawMembers(view, displayMembers);
            ImGui.Separator();
            DrawEquipment(view, displayMembers);
        }
        else if (ImGui.BeginTable("RosterLayout", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("成员名单", ImGuiTableColumnFlags.WidthStretch, 1.05f);
            ImGui.TableSetupColumn("装备详情", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableNextColumn();
            DrawMembers(view, displayMembers);
            ImGui.TableNextColumn();
            ImGui.PushStyleColor(ImGuiCol.ChildBg, Panel);
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 5);
            if (ImGui.BeginChild("EquipmentPane", Vector2.Zero, false, ImGuiWindowFlags.AlwaysUseWindowPadding))
                DrawEquipment(view, displayMembers);
            ImGui.EndChild();
            ImGui.PopStyleVar();
            ImGui.PopStyleColor();
            ImGui.EndTable();
        }
    }

    private static void DrawSources(GameView view)
    {
        for (var index = 0; index < view.SocialLists.Length; index++)
        {
            if (index != 0 && ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 31)
                ImGui.SameLine();
            var list = view.SocialLists[index];
            var status = list.RefreshStatus == "尚未读取到名单" ? "暂无名单" : list.RefreshStatus;
            ImGui.TextDisabled($"{GameRoster.SourceNames[index]} · {status}");
            if (!ImGui.IsItemHovered())
                continue;
            var detail = status switch
            {
                "请求未受理" => "客户端未接受这次刷新请求。",
                "未见变化" => "未看到名单变化，暂时无法确认有无收到新数据。",
                "等待更新" => "已发出请求，正在观察客户端名单。",
                "已有记录" => "正在显示客户端最近提供的名单。",
                "未收到名单" => "未收到普通通讯贝当前分组的成员名单。",
                "保留上次名单" => "保留已读取的成员，当前在线状态待确认。",
                "跨界期间不可用" => "回到所属服务器后可以刷新普通通讯贝。",
                _ => "客户端目前没有提供可用的名单。"
            };
            if (list.ChangedAt is { } timestamp)
                detail += $" 最近记录 {timestamp.ToLocalTime():HH:mm}。";
            ImGui.SetTooltip(detail);
        }
    }

    private void DrawAdd(GameView view, List<RosterMember> members)
    {
        ImGui.SetNextWindowSize(new Vector2(590, 425), ImGuiCond.Appearing);
        var opened = true;
        if (!ImGui.BeginPopupModal(AddPopup, ref opened))
            return;

        ImGui.SetNextItemWidth(-1);
        if (focusSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusSearch = false;
        }
        ImGui.InputTextWithHint("##FindMember", "搜索角色名或服务器", ref search, 128);
        string[] sources = ["全部", .. GameRoster.SourceNames];
        for (var index = 0; index < sources.Length; index++)
        {
            if (index != 0)
                ImGui.SameLine();
            if (source == index)
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.32f, 0.26f, 0.18f, 1));
            var selectedSource = source == index;
            if (ImGui.Button(sources[index]))
                source = index;
            if (selectedSource)
                ImGui.PopStyleColor();
        }

        var query = search.Trim();
        var entries = view.SocialLists.SelectMany((list, index) => list.Contacts.Select(contact => (contact, index)))
            .Where(entry => source == 0 || entry.index == source - 1)
            .GroupBy(entry => entry.contact.Member.ContentId)
            .Select(group =>
            {
                var member = group.First().contact.Member;
                var world = gear.WorldName(member.HomeWorld);
                var origins = string.Join("、", group.Select(entry => GameRoster.SourceNames[entry.index]).Distinct());
                return (Member: member, World: world, Origins: origins, Added: members.Any(item => item.ContentId == member.ContentId));
            })
            .Where(entry => entry.Member.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                entry.World.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.Added)
            .ThenBy(entry => entry.Member.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (entries.Length == 0)
            ImGui.TextDisabled(query.Length == 0 ? "客户端尚未提供这个来源的名单。" : "没有找到匹配的角色或服务器。");

        if (ImGui.BeginChild("Contacts", new Vector2(0, -ImGui.GetFrameHeightWithSpacing())))
        {
            foreach (var entry in entries)
            {
                ImGui.PushID(entry.Member.ContentId.ToString());
                ImGui.BeginDisabled(entry.Added);
                if (ImGui.Selectable($"+  {entry.Member.Name}  ·  {entry.World}"))
                {
                    if (TryAddMember(view.Owner, entry.Member))
                        ImGui.CloseCurrentPopup();
                }
                ImGui.EndDisabled();
                ImGui.Indent();
                ImGui.TextDisabled(entry.Added ? $"{entry.Origins} · 已在固定队" : entry.Origins);
                ImGui.Unindent();
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        if (ImGui.Button("关闭"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawMembers(GameView view, IReadOnlyList<RosterMember> members)
    {
        var online = members.Count(member => GameRoster.Lookup(view, member.ContentId).Presence is Presence.Online or Presence.InParty);
        ImGui.TextColored(Gold, "成员名单");
        ImGui.SameLine();
        ImGui.TextDisabled($"{online} 人在线 / {members.Count} 名队员");
        if (ImGui.Button("刷新全部在线状态"))
            game.RequestRefresh(owner);
        ImGui.SameLine();
        if (ImGui.Button("+ 添加队员"))
        {
            source = 0;
            search = "";
            focusSearch = true;
            openAddRequested = true;
        }
        if (view.Message.Length > 0)
            ImGui.TextWrapped(view.Message);
        DrawSources(view);
        DrawRosterFilters(view);
        ImGui.Separator();
        if (members.Count == 0)
        {
            ImGui.TextUnformatted("点击「添加队员」选择固定队成员。");
            return;
        }
        var rows = GetRosterRows(view, members);
        if (rows.Length == 0)
        {
            ImGui.TextDisabled(onlyInvitable ? view.InviteBlock ?? "当前没有可邀请的固定队员。" : "未找到符合搜索条件的队员。");
            return;
        }
        if (!ImGui.BeginTable("Members", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("队员", ImGuiTableColumnFlags.WidthStretch, 1.35f);
        ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthStretch, 0.75f);
        ImGui.TableSetupColumn("装备", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("组队", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();
        foreach (var row in rows)
        {
            var member = row.Member;
            ImGui.PushID(member.ContentId.ToString());
            ImGui.TableNextColumn();
            var isSelf = member.ContentId == owner;
            var name = MemberDisplay(member, row.Details);
            var label = isSelf ? $"{name}（自己）" : row.Details.Pinned ? $"★ {name}" : name;
            if (ImGui.Selectable(label, selected == member.ContentId))
            {
                selected = member.ContentId;
                selectedJob = 0;
            }
            if (!isSelf)
                DrawMemberActions(view, member, row.Details);
            ImGui.TextDisabled(MemberCaption(member, row.Details));
            ImGui.TableNextColumn();
            DrawPresence(row.Presence);
            ImGui.TableNextColumn();
            var snapshot = Latest(member.ContentId);
            if (snapshot is null)
                ImGui.TextDisabled("未检查");
            else
            {
                ImGui.TextUnformatted($"装等 {gear.AverageItemLevel(snapshot)}");
                var plan = PlanFor(snapshot.JobId);
                if (plan is null)
                    ImGui.TextDisabled(progression ? "未配置开荒方案" : "未配置方案");
                else
                {
                    var targets = GearPlans.MatchTargets(snapshot, plan, progression);
                    ImGui.TextUnformatted($"{Metric} {Reached(snapshot, targets)}/{targets.Count}");
                }
            }
            ImGui.TableNextColumn();
            if (isSelf)
                ImGui.TextDisabled("—");
            else
                DrawInvite(view, member, row.InviteBlock);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void DrawInvite(GameView view, RosterMember member, string? block)
    {
        ImGui.BeginDisabled(block is not null);
        if (ImGui.SmallButton(block == InviteWaiting ? InviteWaiting : "邀请"))
        {
            inviteCooldowns[member.ContentId] = DateTimeOffset.UtcNow.AddSeconds(15);
            game.Invite(view.Owner, member);
        }
        ImGui.EndDisabled();
        if (block is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(block);
    }

    private void DrawEquipment(GameView view, IReadOnlyList<RosterMember> members)
    {
        var member = members.FirstOrDefault(entry => entry.ContentId == selected);
        if (member is null)
        {
            ImGui.TextUnformatted("选择队员查看装备");
            return;
        }
        ImGui.TextColored(Gold, $"{member.Name} · 装备详情");
        var presence = GameRoster.Lookup(view, member.ContentId).Presence;
        ImGui.BeginDisabled(presence == Presence.Offline);
        var isSelf = member.ContentId == owner;
        if (ImGui.Button(isSelf ? "读取自己的装备" : "查看装备"))
            game.Examine(view.Owner, member);
        ImGui.EndDisabled();
        if (!isSelf)
        {
            ImGui.SameLine();
            if (ImGui.Button("编辑队员"))
                EditMemberDetails(member);
            ImGui.SameLine();
            if (ImGui.Button("移出名单"))
            {
                config.Rosters[owner].Remove(member);
                config.MemberDetails.GetValueOrDefault(owner)?.Remove(member.ContentId);
                if (config.RaidSeats.TryGetValue(owner, out var seats))
                    foreach (var seat in seats.Where(pair => pair.Value.MemberId == member.ContentId).Select(pair => pair.Key).ToArray())
                        seats.Remove(seat);
                selected = owner;
                save();
                return;
            }
        }

        DrawMode();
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
        var targets = plan is null ? [] : GearPlans.MatchTargets(snapshot, plan, progression);
        if (plan is not null)
        {
            var done = Reached(snapshot, targets);
            ImGui.TextDisabled($"对比目标 · 方案装等 {gear.PlanItemLevel(plan)} · {plan.Patch}");
            ImGui.SameLine();
            ImGui.TextColored(done == targets.Count ? Good : Gold,
                $"{(progression ? "符合方案" : "毕业")} {done}/{targets.Count}");
            ImGui.SameLine();
            ImGui.Checkbox(progression ? "只看差异" : "只看待换", ref onlyMissing);
        }
        DrawGearTable(snapshot, targets);
    }

    private void DrawMode()
    {
        if (ImGui.RadioButton("毕业检查", !progression))
            SetMode(false);
        ImGui.SameLine();
        if (ImGui.RadioButton("开荒禁断", progression))
            SetMode(true);
    }

    private void SetMode(bool value)
    {
        if (progression == value)
            return;
        progression = value;
        config.CheckMode = value ? "progression" : "bis";
        onlyMissing = false;
        save();
    }

    /// <summary>当前检查方式对应的方案选择表。</summary>
    private Dictionary<uint, string> SelectedPlans() =>
        progression ? config.SelectedProgressions : config.SelectedPlans;

    private string Metric => progression ? "开荒符合" : "毕业";

    private GearPlan? DrawPlans(uint jobId)
    {
        var available = gear.ForJob(jobId, progression);
        var current = PlanFor(jobId);
        if (current is null)
        {
            ImGui.TextDisabled(progression ? "当前职业未配置开荒方案" : "当前职业未配置毕业方案");
            return null;
        }
        var label = progression ? "对比开荒禁断" : "对比毕业方案";
        if (available.Length == 1)
        {
            ImGui.TextUnformatted($"{label} · {current.Name} · {current.Patch}");
            if (ImGui.IsItemHovered())
                PlanTooltip(current);
        }
        else if (ImGui.BeginCombo(label, $"{current.Name} · {current.Patch}"))
        {
            foreach (var plan in available)
            {
                if (ImGui.Selectable($"{plan.Name} · {plan.Patch}##{plan.Id}", plan.Id == current.Id))
                {
                    SelectedPlans()[jobId] = plan.Id;
                    current = plan;
                    save();
                }
                if (ImGui.IsItemHovered())
                    PlanTooltip(plan);
            }
            ImGui.EndCombo();
        }
        return current;
    }

    private void PlanTooltip(GearPlan plan)
    {
        ImGui.BeginTooltip();
        ImGui.TextUnformatted($"{plan.Name} · {plan.Patch}");
        ImGui.TextDisabled($"方案装等 {gear.PlanItemLevel(plan)}");
        if (plan.Source.Length > 0)
            ImGui.TextDisabled(plan.Source);
        ImGui.EndTooltip();
    }

    private void DrawGearTable(GearSnapshot snapshot, Dictionary<int, GearTarget> targets,
        bool? checkProgression = null, bool? differencesOnly = null,
        Func<int, GearTarget, PreparationReplacement>? checkReplacement = null, Action<int, GearTarget, bool>? drawApproval = null)
    {
        var isProgression = checkProgression ?? progression;
        var comparing = targets.Count > 0;
        var lineHeight = ImGui.GetTextLineHeight();
        var dotStep = lineHeight * 0.72f;
        if (!ImGui.BeginTable("Gear", comparing ? 5 : 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        var labelWidth = ImGui.CalcTextSize("戒指二").X;
        ImGui.TableSetupColumn("部位", ImGuiTableColumnFlags.WidthFixed, labelWidth);
        ImGui.TableSetupColumn("当前装备", ImGuiTableColumnFlags.WidthStretch, 1.2f);
        ImGui.TableSetupColumn("镶嵌", ImGuiTableColumnFlags.WidthFixed, dotStep * 5);
        if (comparing)
        {
            ImGui.TableSetupColumn(isProgression ? "开荒目标" : "毕业目标", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthFixed, labelWidth * 1.7f);
        }
        ImGui.TableHeadersRow();
        foreach (var (slot, name) in GearPlans.Slots)
        {
            var item = snapshot.Items.GetValueOrDefault(slot);
            var target = targets.GetValueOrDefault(slot);
            if (slot == 1 && item == 0 && target.ItemId == 0)
                continue;
            var itemLevel = gear.ItemLevel(item);
            var targetLevel = gear.ItemLevel(target.ItemId);
            var result = isProgression && target.ItemId != 0 ? GearPlans.CheckProgression(snapshot, slot, target) : default;
            var replacement = checkReplacement?.Invoke(slot, target) ?? PreparationReplacement.None;
            var reached = target.ItemId != 0 && (isProgression
                ? result == ProgressionResult.Matches || replacement is PreparationReplacement.HigherItemLevel or PreparationReplacement.Confirmed
                : item == target.ItemId);
            if (comparing && (differencesOnly ?? onlyMissing) && (target.ItemId == 0 || reached))
                continue;
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.TextUnformatted(name);
            ImGui.TableSetColumnIndex(1);
            var hq = isProgression && snapshot.HighQuality?.GetValueOrDefault(slot) == true ? " HQ" : "";
            ImGui.TextWrapped(isProgression && item != 0 ? $"{gear.ItemName(item)}{hq} · {itemLevel}" : gear.ItemName(item));
            ImGui.TableSetColumnIndex(2);
            if (snapshot.Materia?.GetValueOrDefault(slot) is { Length: > 0 } melds)
                DrawMateriaDots(melds, gear.MateriaSlotCount(item), dotStep, lineHeight);
            if (!comparing)
                continue;
            ImGui.TableSetColumnIndex(3);
            ImGui.TextWrapped(target.ItemId != 0 && isProgression
                ? $"{gear.ItemName(target.ItemId)}{(target.RequiresHighQuality ? " HQ" : "")} · {targetLevel}"
                : gear.ItemName(target.ItemId));
            if (target.Materia is { Length: > 0 } targetMelds && ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                foreach (var meld in targetMelds)
                    DrawMateriaDetails(gear.DescribeMateria(meld));
                ImGui.EndTooltip();
            }
            ImGui.TableSetColumnIndex(4);
            if (replacement == PreparationReplacement.HigherItemLevel)
            {
                ImGui.TextColored(Good, "高装等达标");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("当前装备装等高于方案，计入零式开荒准备。技速档位和镶嵌可继续在详情核对。");
            }
            else if (replacement is PreparationReplacement.Confirmed or PreparationReplacement.NeedsReview)
            {
                var approved = replacement == PreparationReplacement.Confirmed;
                ImGui.TextColored(approved ? Good : Warn, approved ? "已确认替代" : "替代待确认");
                drawApproval?.Invoke(slot, target, approved);
            }
            else
            {
                DrawCompareStatus(item, itemLevel, target.ItemId, targetLevel, result, isProgression,
                    (target.Materia?.Length ?? 0) - (snapshot.Materia?.GetValueOrDefault(slot)?.Length ?? 0));
            }
        }
        ImGui.EndTable();
    }

    private void DrawCompareStatus(uint item, uint itemLevel, uint targetId, uint targetLevel,
        ProgressionResult result, bool isProgression, int missingMelds)
    {
        if (targetId == 0)
        {
            ImGui.TextDisabled("—");
            return;
        }
        if (!isProgression)
        {
            ImGui.TextUnformatted(item == targetId ? "毕业" : "待换");
            return;
        }
        var (label, color) = result switch
        {
            ProgressionResult.Matches => ("符合", Good),
            ProgressionResult.Empty => ("未穿", Bad),
            ProgressionResult.DifferentItem when itemLevel > targetLevel => ("高装等替代", Gold),
            ProgressionResult.DifferentItem => ("装备不同", Warn),
            ProgressionResult.UnknownQuality => ("HQ 待读取", Warn),
            ProgressionResult.NeedsHighQuality => ("需要 HQ", Warn),
            ProgressionResult.UnknownMateria => ("镶嵌待读取", Warn),
            ProgressionResult.MissingMelds => ($"少 {missingMelds} 颗", Warn),
            _ => ("镶嵌不同", Warn)
        };
        ImGui.TextColored(color, label);
    }

    private void DrawMateriaDots(Meld[] melds, int? regularSlots, float step, float height)
    {
        var drawList = ImGui.GetWindowDrawList();
        for (var index = 0; index < melds.Length; index++)
        {
            if (index > 0)
                ImGui.SameLine(0, 0);
            ImGui.Dummy(new Vector2(step, height));
            var center = ImGui.GetItemRectMin() + new Vector2(step / 2, height / 2);
            var overmeld = regularSlots is { } slots && index >= slots;
            // Meld.Grade is zero-based. The larger mark denotes an even-numbered grade.
            var radius = step * ((melds[index].Grade & 1) == 1 ? 0.43f : 0.32f);
            var glow = overmeld ? new Vector4(0.98f, 0.37f, 0.29f, 0.24f) : new Vector4(0.20f, 0.69f, 0.98f, 0.22f);
            var ring = overmeld ? new Vector4(0.96f, 0.40f, 0.32f, 0.90f) : new Vector4(0.23f, 0.76f, 0.94f, 0.84f);
            var core = overmeld ? new Vector4(1f, 0.84f, 0.76f, 1f) : new Vector4(0.80f, 0.97f, 1f, 1f);
            drawList.AddCircleFilled(center, radius, ImGui.GetColorU32(glow));
            drawList.AddCircleFilled(center, radius * 0.76f, ImGui.GetColorU32(ring));
            drawList.AddCircleFilled(center, radius * 0.42f, ImGui.GetColorU32(core));
            if (ImGui.IsItemHovered())
                DrawMateriaTooltip(gear.DescribeMateria(melds[index]));
        }
    }

    private void DrawMateriaTooltip(MateriaDisplay entry)
    {
        ImGui.BeginTooltip();
        DrawMateriaDetails(entry);
        ImGui.EndTooltip();
    }

    private static void DrawMateriaDetails(MateriaDisplay entry)
    {
        ImGui.TextUnformatted(entry.Name);
        if (entry.Attribute.Length > 0)
        {
            ImGui.SameLine(0, ImGui.GetTextLineHeight());
            ImGui.TextDisabled(entry.Attribute);
        }
    }

    public void SaveEquipment()
    {
        var changed = false;
        while (game.GearResults.TryDequeue(out var result))
        {
            if (!config.Equipment.TryGetValue(result.Member, out var equipment))
                config.Equipment[result.Member] = equipment = [];
            equipment[result.Snapshot.JobId] = result.Snapshot;
            if (result.Owner == owner && result.Member == selected)
                selectedJob = result.Snapshot.JobId;
            if (result.Owner == owner && result.Member == ultimateMember)
                ultimateJob = result.Snapshot.JobId;
            changed = true;
        }
        if (changed)
            save();
    }

    private GearSnapshot? Latest(ulong id) =>
        config.Equipment.GetValueOrDefault(id)?.Values.OrderByDescending(item => item.CapturedAt).FirstOrDefault();

    private GearPlan? PlanFor(uint jobId)
    {
        var plans = gear.ForJob(jobId, progression);
        var preferred = SelectedPlans().GetValueOrDefault(jobId);
        return plans.FirstOrDefault(plan => plan.Id == preferred) ?? plans.FirstOrDefault();
    }

    private int Reached(GearSnapshot snapshot, Dictionary<int, GearTarget> targets) =>
        progression ? CountProgression(snapshot, targets) : CountMatches(snapshot, targets);

    private static int CountMatches(GearSnapshot snapshot, Dictionary<int, GearTarget> targets) =>
        targets.Count(pair => pair.Value.ItemId != 0 && snapshot.Items.GetValueOrDefault(pair.Key) == pair.Value.ItemId);

    private static int CountProgression(GearSnapshot snapshot, Dictionary<int, GearTarget> targets) =>
        targets.Count(pair => pair.Value.ItemId != 0 &&
            GearPlans.CheckProgression(snapshot, pair.Key, pair.Value) == ProgressionResult.Matches);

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
