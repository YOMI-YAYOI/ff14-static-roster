using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal sealed partial class RosterWindow
{
    private static readonly string[] SeatNames = ["MT", "ST", "H1", "H2", "D1", "D2", "D3", "D4"];
    private string? selectedSeat;
    private bool prepDifferencesOnly;

    private void DrawRaidPreparation(GameView view, IReadOnlyList<RosterMember> members)
    {
        var oldLineupId = config.ActiveRaidLineups.GetValueOrDefault(owner);
        var lineup = DrawLineupPicker();
        if (lineup.Id != oldLineupId)
            view = view with { GearScan = null };

        var lineupMembers = SeatNames.Select(lineup.Seat).Select(seat => seat.MemberId).Where(id => id != 0).ToHashSet();
        IReadOnlyList<RosterMember> scanMembers = lineupMembers.Count == 0 ? members :
            members.Where(member => member.ContentId == owner || lineupMembers.Contains(member.ContentId)).ToArray();
        DrawPartyCheck(view, scanMembers);

        if (ImGui.BeginTable("RaidSeats", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
        {
            var unit = ImGui.GetFontSize();
            ImGui.TableSetupColumn("席位", ImGuiTableColumnFlags.WidthFixed, unit * 2);
            ImGui.TableSetupColumn("队员", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn("职业", ImGuiTableColumnFlags.WidthStretch, 0.7f);
            ImGui.TableSetupColumn("开荒方案", ImGuiTableColumnFlags.WidthStretch, 1.35f);
            ImGui.TableSetupColumn("准备状态", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("装备记录", ImGuiTableColumnFlags.WidthFixed, unit * 6.8f);
            ImGui.TableHeadersRow();

            var jobs = gear.ProgressionJobs();
            var ready = 0;
            foreach (var name in SeatNames)
            {
                ImGui.PushID(name);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(name, selectedSeat == name))
                    selectedSeat = name;

                var previous = lineup.Seat(name);
                ImGui.TableNextColumn();
                var seat = DrawSeatMember(previous, name, lineup, members);
                ImGui.TableNextColumn();
                seat = DrawSeatJob(seat, jobs);
                ImGui.TableNextColumn();
                var plans = gear.ForJob(seat.JobId, true);
                seat = DrawSeatPlan(seat, plans);
                if (seat != previous)
                {
                    var assignments = lineup.Substitutes.ContainsKey(name) ? lineup.Substitutes : lineup.Seats;
                    assignments[name] = seat;
                    selectedSeat = name;
                    if (seat.MemberId != previous.MemberId)
                        game.ClearPartyGear(owner);
                    save();
                }

                var plan = plans.FirstOrDefault(entry => entry.Id == seat.PlanId);
                var snapshot = SeatSnapshot(seat);
                ImGui.TableNextColumn();
                var liveResult = view.Party.Contains(seat.MemberId) || seat.MemberId == owner
                    ? view.GearScan?.Results.FirstOrDefault(result => result.Member.ContentId == seat.MemberId) : null;
                ready += DrawSeatStatus(name, seat, snapshot, plan, liveResult) ? 1 : 0;
                ImGui.TableNextColumn();
                ImGui.TextDisabled(snapshot is null ? "—" : $"{snapshot.CapturedAt.ToLocalTime():MM-dd HH:mm}");
                ImGui.PopID();
            }
            ImGui.EndTable();
            ImGui.TextColored(ready == SeatNames.Length ? Good : Gold, $"装备已准备 {ready}/{SeatNames.Length}");
            ImGui.SameLine();
            ImGui.TextDisabled("点击席位或检查结果查看详细差异");
        }

        if (selectedSeat is { } selectedName)
            DrawSeatEquipment(view, members, lineup, selectedName, lineup.Seat(selectedName));
    }

    private RaidSeat DrawSeatMember(RaidSeat seat, string name, RaidLineup lineup,
        IReadOnlyList<RosterMember> members)
    {
        var current = members.FirstOrDefault(member => member.ContentId == seat.MemberId);
        if (lineup.Substitutes.ContainsKey(name) && current is not null)
        {
            ImGui.TextUnformatted($"{MemberDisplay(current, DetailsFor(current.ContentId))}（替补）");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("打开席位详情可以更换替补或恢复正式队员。");
            return seat;
        }
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##Member", current is null ? "未分配" : MemberDisplay(current, DetailsFor(current.ContentId))))
            return seat;

        var memberId = seat.MemberId;
        if (ImGui.Selectable("未分配", seat.MemberId == 0))
            memberId = 0;
        foreach (var member in members)
        {
            if (!lineup.CanAssign(name, member.ContentId))
                continue;
            var display = member.ContentId == owner ? "自己" : gear.WorldName(member.HomeWorld);
            if (ImGui.Selectable($"{MemberDisplay(member, DetailsFor(member.ContentId))} · {display}##{member.ContentId}", member.ContentId == seat.MemberId))
                memberId = member.ContentId;
        }
        ImGui.EndCombo();
        return memberId == seat.MemberId ? seat : seat with { MemberId = memberId, Approvals = null };
    }

    private RaidSeat DrawSeatJob(RaidSeat seat, uint[] jobs)
    {
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##Job", seat.JobId == 0 ? "未选" : gear.JobName(seat.JobId)))
            return seat;

        foreach (var job in jobs)
        {
            if (ImGui.Selectable($"{gear.JobName(job)}##{job}", job == seat.JobId) && job != seat.JobId)
                seat = seat with { JobId = job, PlanId = null, Approvals = null };
        }
        ImGui.EndCombo();
        return seat;
    }

    private RaidSeat DrawSeatPlan(RaidSeat seat, GearPlan[] plans)
    {
        var current = plans.FirstOrDefault(plan => plan.Id == seat.PlanId);
        ImGui.BeginDisabled(plans.Length == 0);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##Plan", current?.Name ?? "未选"))
        {
            foreach (var plan in plans)
            {
                if (ImGui.Selectable($"{plan.Name} · {plan.Patch}##{plan.Id}", plan.Id == seat.PlanId) && plan.Id != seat.PlanId)
                    seat = seat with { PlanId = plan.Id, Approvals = null };
                if (ImGui.IsItemHovered())
                    PlanTooltip(plan);
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        return seat;
    }

    private GearSnapshot? SeatSnapshot(RaidSeat seat) =>
        config.Equipment.GetValueOrDefault(seat.MemberId)?.GetValueOrDefault(seat.JobId);

    private static GearApproval ApprovalFor(GearSnapshot snapshot, GearPlan plan, int slot, GearTarget target) =>
        new(plan.Id, slot, target.ItemId, snapshot.Items.GetValueOrDefault(slot), snapshot.CapturedAt);

    private PreparationReplacement SeatReplacement(RaidSeat seat, GearSnapshot snapshot, GearPlan plan, int slot, GearTarget target) =>
        gear.CheckPreparationReplacement(snapshot, slot, target,
            seat.Approvals?.Contains(ApprovalFor(snapshot, plan, slot, target)) == true);

    private Dictionary<int, GearTarget> SeatTargets(RaidSeat seat, GearSnapshot snapshot, GearPlan plan) =>
        GearPlans.MatchTargets(snapshot, plan, true, (slot, target) =>
            SeatReplacement(seat, snapshot, plan, slot, target) is PreparationReplacement.HigherItemLevel or PreparationReplacement.Confirmed ? 1 : 0);

    private bool DrawSeatStatus(string name, RaidSeat seat, GearSnapshot? snapshot, GearPlan? plan, GearScanResult? scan)
    {
        var message = seat.MemberId == 0 ? "待分配" : seat.JobId == 0 ? "待选职业" : plan is null ? "待选方案" : "未检查";
        var ready = false;
        string? breakdown = null;
        if (snapshot is not null && plan is not null)
        {
            var targets = SeatTargets(seat, snapshot, plan);
            var exact = 0;
            var upgraded = 0;
            var approved = 0;
            foreach (var (slot, target) in targets)
            {
                if (GearPlans.CheckProgression(snapshot, slot, target) == ProgressionResult.Matches)
                {
                    exact++;
                    continue;
                }
                var replacement = SeatReplacement(seat, snapshot, plan, slot, target);
                if (replacement == PreparationReplacement.HigherItemLevel)
                    upgraded++;
                if (replacement == PreparationReplacement.Confirmed)
                    approved++;
            }
            var count = exact + upgraded + approved;
            var stale = DateTimeOffset.UtcNow - snapshot.CapturedAt >= TimeSpan.FromHours(24);
            ready = count == targets.Count && !stale;
            message = stale ? $"待复查 {count}/{targets.Count}" : ready ? $"就绪 {count}/{targets.Count}" : $"有差异 {count}/{targets.Count}";
            breakdown = $"符合方案 {exact} 件 · 高装等替代 {upgraded} 件 · 人工确认 {approved} 件";
        }
        if (scan?.Capture is { } capture && seat.JobId != 0 && seat.JobId != capture.JobId &&
            (snapshot is null || snapshot.CapturedAt < capture.CapturedAt))
        {
            message = "当前职业不符";
            ready = false;
            breakdown = $"刚读取的是{gear.JobName(capture.JobId)}，该席位需要{gear.JobName(seat.JobId)}。";
        }
        ImGui.PushStyleColor(ImGuiCol.Text, ready ? Good : Warn);
        if (ImGui.Selectable(message, selectedSeat == name))
            selectedSeat = name;
        ImGui.PopStyleColor();
        if (breakdown is not null && ImGui.IsItemHovered())
            ImGui.SetTooltip(breakdown);
        return ready;
    }

    private void DrawSeatEquipment(GameView view, IReadOnlyList<RosterMember> members,
        RaidLineup lineup, string name, RaidSeat seat)
    {
        var member = members.FirstOrDefault(entry => entry.ContentId == seat.MemberId);
        if (member is null)
            return;

        ImGui.Separator();
        ImGui.TextColored(Gold, $"{name} · {member.Name} · 开荒禁断");
        if (DrawSubstitute(lineup, name, members))
            return;
        ImGui.BeginDisabled(view.GearScan is { Running: true } || GameRoster.Lookup(view, member.ContentId).Presence == Presence.Offline);
        if (ImGui.Button(member.ContentId == owner ? "读取自己的装备" : "查看队员装备"))
            game.Examine(owner, member);
        ImGui.EndDisabled();

        var snapshot = SeatSnapshot(seat);
        if (snapshot is null)
        {
            ImGui.TextDisabled(seat.JobId == 0 ? "先为该席位选职业。" : $"暂无{gear.JobName(seat.JobId)}装备记录，请切到该职业后读取。");
            return;
        }

        ImGui.SameLine();
        ImGui.TextDisabled($"{gear.JobName(snapshot.JobId)} · 平均装等 {gear.AverageItemLevel(snapshot)} · 记录 {snapshot.CapturedAt.ToLocalTime():MM-dd HH:mm}");
        var plan = gear.ForJob(seat.JobId, true).FirstOrDefault(entry => entry.Id == seat.PlanId);
        ImGui.Checkbox("只看差异", ref prepDifferencesOnly);
        DrawGearTable(snapshot, plan is null ? [] : SeatTargets(seat, snapshot, plan), true, prepDifferencesOnly,
            plan is null ? null : (slot, target) => SeatReplacement(seat, snapshot, plan, slot, target),
            plan is null ? null : (slot, target, approved) =>
            {
                var approval = ApprovalFor(snapshot, plan, slot, target);
                if (ImGui.SmallButton($"{(approved ? "撤销确认" : "确认替代")}##{slot}"))
                {
                    var other = (seat.Approvals ?? []).Where(entry => entry.CapturedAt == snapshot.CapturedAt && entry.Slot != slot);
                    var assignments = lineup.Substitutes.ContainsKey(name) ? lineup.Substitutes : lineup.Seats;
                    assignments[name] = seat with { Approvals = approved ? other.ToArray() : [.. other, approval] };
                    save();
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(approved ? "替代已确认，计入当前装备记录。" : "核对装备和镶嵌后，可手动确认替代。更新装备记录后需重新确认。");
            });
    }
}
