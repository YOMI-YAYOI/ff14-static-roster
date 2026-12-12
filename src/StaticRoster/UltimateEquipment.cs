using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal readonly record struct RaidDuty(uint Id, string Name, uint ItemCap, uint JobCap);
internal enum SyncEffect { Unknown, None, Level, ItemLevel }

internal readonly record struct SyncedItem(uint OriginalLevel, uint? EffectiveLevel, SyncEffect Effect)
{
    public static SyncedItem Evaluate(uint itemLevel, uint equipLevel, RaidDuty duty)
    {
        if (itemLevel == 0)
            return default;
        var effective = duty.ItemCap == 0 ? (uint?)null : Math.Min(itemLevel, duty.ItemCap);
        var effect = duty.ItemCap > 0 && itemLevel > duty.ItemCap ? SyncEffect.ItemLevel :
            duty.JobCap > 0 && equipLevel > duty.JobCap ? SyncEffect.Level :
            duty.ItemCap == 0 || duty.JobCap == 0 ? SyncEffect.Unknown : SyncEffect.None;
        return new(itemLevel, effective, effect);
    }
}

internal sealed partial class RosterWindow
{
    private RaidDuty[]? ultimateDuties;
    private uint ultimateDutyId = 788;
    private ulong ultimateMember;
    private uint ultimateJob;

    private void DrawUltimate(GameView view, IReadOnlyList<RosterMember> members)
    {
        var duties = ultimateDuties ??= gear.RaidDuties();
        if (duties.Length == 0)
        {
            ImGui.TextDisabled("客户端未提供绝本数据。");
            return;
        }
        var duty = DrawDutyPicker("绝本", duties, ultimateDutyId);
        ultimateDutyId = duty.Id;
        ImGui.TextDisabled($"职业等级同步 {duty.JobCap} · {(duty.ItemCap == 0 ? "客户端未列出品级上限" : $"品级同步上限 {duty.ItemCap}")}");

        var member = members.FirstOrDefault(entry => entry.ContentId == ultimateMember) ?? members.FirstOrDefault();
        if (member is null)
            return;
        if (ImGui.BeginCombo("队员", member.Name))
        {
            foreach (var entry in members)
                if (ImGui.Selectable($"{entry.Name} · {gear.WorldName(entry.HomeWorld)}##{entry.ContentId}", entry.ContentId == member.ContentId))
                    member = entry;
            ImGui.EndCombo();
        }
        if (ultimateMember != member.ContentId)
        {
            ultimateMember = member.ContentId;
            ultimateJob = 0;
        }
        ImGui.BeginDisabled(GameRoster.Lookup(view, member.ContentId).Presence == Presence.Offline);
        if (ImGui.Button(member.ContentId == owner ? "读取自己的装备" : "查看队员装备"))
            game.Examine(owner, member);
        ImGui.EndDisabled();

        var snapshot = Latest(member.ContentId);
        if (snapshot is null)
        {
            ImGui.TextDisabled("暂无装备记录，请用准备进本的职业读取装备。");
            return;
        }
        var snapshots = config.Equipment[member.ContentId];
        snapshot = snapshots.GetValueOrDefault(ultimateJob) ?? snapshot;
        if (ImGui.BeginCombo("记录职业", gear.JobName(snapshot.JobId)))
        {
            foreach (var (job, record) in snapshots.OrderBy(entry => entry.Key))
                if (ImGui.Selectable($"{gear.JobName(job)}##{job}", job == snapshot.JobId))
                    snapshot = record;
            ImGui.EndCombo();
        }
        ultimateJob = snapshot.JobId;
        ImGui.TextDisabled($"装备记录 · {snapshot.CapturedAt.ToLocalTime():MM-dd HH:mm}");
        var plan = DrawUltimatePlan(duty, snapshot.JobId);
        DrawSyncedItems(duty, snapshot, plan);
    }

    private static RaidDuty DrawDutyPicker(string label, RaidDuty[] duties, uint currentId)
    {
        var duty = duties.FirstOrDefault(entry => entry.Id == currentId, duties[0]);
        if (!ImGui.BeginCombo(label, duty.Name))
            return duty;

        foreach (var entry in duties)
            if (ImGui.Selectable($"{entry.Name}##{entry.Id}", entry.Id == duty.Id))
                duty = entry;
        ImGui.EndCombo();
        return duty;
    }

    private UltimatePlan? DrawUltimatePlan(RaidDuty duty, uint jobId)
    {
        var plans = gear.ForUltimate(duty.Id, jobId);
        if (plans.Length == 0)
        {
            ImGui.TextDisabled("该绝本与职业暂无内置配装，仍可检查品级同步与魔晶石。");
            return null;
        }

        if (!config.SelectedUltimatePlans.TryGetValue(duty.Id, out var selections))
            config.SelectedUltimatePlans[duty.Id] = selections = [];
        var current = plans.FirstOrDefault(plan => plan.Gear.Id == selections.GetValueOrDefault(jobId)) ?? plans[0];
        if (ImGui.BeginCombo("Excel 参考配装", current.Gear.Name))
        {
            foreach (var plan in plans)
            {
                if (ImGui.Selectable($"{plan.Gear.Name}##{plan.Gear.Id}", plan == current))
                {
                    current = plan;
                    selections[jobId] = plan.Gear.Id;
                    save();
                }
                if (ImGui.IsItemHovered())
                    PlanTooltip(plan.Gear);
            }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered())
            PlanTooltip(current.Gear);
        return current;
    }

    private void DrawSyncedItems(RaidDuty duty, GearSnapshot snapshot, UltimatePlan? plan)
    {
        var targets = plan is null ? [] : GearPlans.MatchTargets(snapshot, plan.Gear, true);
        if (!ImGui.BeginTable("UltimateItems", plan is null ? 4 : 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        var unit = ImGui.GetFontSize();
        ImGui.TableSetupColumn("部位", ImGuiTableColumnFlags.WidthFixed, unit * 3);
        ImGui.TableSetupColumn("当前装备", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("品级同步", ImGuiTableColumnFlags.WidthFixed, unit * 7);
        ImGui.TableSetupColumn("魔晶石", ImGuiTableColumnFlags.WidthFixed, unit * 6);
        if (plan is not null)
        {
            ImGui.TableSetupColumn("参考装备", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("对照", ImGuiTableColumnFlags.WidthFixed, unit * 5.5f);
        }
        ImGui.TableHeadersRow();
        foreach (var (slot, name) in GearPlans.Slots)
        {
            var id = snapshot.Items.GetValueOrDefault(slot);
            if (slot == 1 && id == 0 && snapshot.JobId is not (1 or 19))
                continue;
            var item = gear.SyncItem(id, duty);
            var melds = snapshot.Materia?.GetValueOrDefault(slot);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(gear.ItemName(id));
            ImGui.TableNextColumn();
            var level = item.Effect == SyncEffect.ItemLevel ? $"{item.OriginalLevel} → {item.EffectiveLevel}" :
                item.EffectiveLevel is { } known ? $"{known}{(item.Effect == SyncEffect.Level ? "（等级同步）" : "")}" :
                item.OriginalLevel != 0 ? $"{item.OriginalLevel} · 上限未知" : "—";
            ImGui.TextWrapped(level);
            ImGui.TableNextColumn();
            DrawSyncedMateria(id, item.Effect, melds);
            if (plan is null)
                continue;
            ImGui.TableNextColumn();
            var target = targets.GetValueOrDefault(slot);
            ImGui.TextWrapped(gear.ItemName(target.ItemId));
            if (target.Materia is { Length: > 0 } recommended && ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                foreach (var meld in recommended)
                    DrawMateriaDetails(gear.DescribeMateria(meld));
                ImGui.EndTooltip();
            }
            ImGui.TableNextColumn();
            var (message, color) = id == 0 ? ("未穿", Bad) : target.ItemId == 0 ? ("—", Gold) :
                id != target.ItemId ? ("待比属性", Warn) : plan.CustomStatSlots.Contains(slot) ? ("肝武属性待核", Warn) :
                item.Effect == SyncEffect.None && GearPlans.CheckProgression(snapshot, slot, target) != ProgressionResult.Matches ? ("镶嵌待核", Warn) :
                item.Effect == SyncEffect.Unknown ? ("同步待核", Warn) : ("符合参考", Good);
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextWrapped(message);
            ImGui.PopStyleColor();
        }
        ImGui.EndTable();
    }

    private void DrawSyncedMateria(uint itemId, SyncEffect effect, Meld[]? melds)
    {
        var text = itemId == 0 ? "—" : effect is SyncEffect.ItemLevel or SyncEffect.Level ? "同步失效" :
            melds is null ? "待读取" : melds.Length == 0 ? "未镶嵌" :
            effect == SyncEffect.None ? $"{melds.Length} 颗保留" : "待确认";
        ImGui.TextWrapped(text);
        if (melds is not { Length: > 0 } || !ImGui.IsItemHovered())
            return;
        ImGui.BeginTooltip();
        foreach (var meld in melds)
            DrawMateriaDetails(gear.DescribeMateria(meld));
        ImGui.EndTooltip();
    }
}
