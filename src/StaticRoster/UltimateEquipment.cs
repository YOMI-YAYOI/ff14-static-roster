using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal sealed partial class RosterWindow
{
    private RaidDuty[]? ultimateDuties;
    private uint ultimateDutyId = 788;
    private ulong ultimateMember;
    private uint ultimateJob;
    private (RaidDuty Duty, GearSnapshot Snapshot, UltimatePlan? Plan)? comparisonKey;
    private SyncedSet? currentSynced;
    private SyncedSet? referenceSynced;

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
        var targets = plan is null ? [] : GearPlans.MatchTargets(snapshot, plan.Gear, true);
        if (comparisonKey != (duty, snapshot, plan))
        {
            comparisonKey = (duty, snapshot, plan);
            currentSynced = gear.ReadSyncedSet(duty, snapshot.JobId, snapshot.Items, snapshot.Materia, snapshot.HighQuality);
            referenceSynced = plan is null ? null : gear.ReadSyncedSet(duty, snapshot.JobId,
                targets.ToDictionary(pair => pair.Key, pair => pair.Value.ItemId),
                targets.ToDictionary(pair => pair.Key, pair => pair.Value.Materia ?? []), null, plan.CustomStats, true);
        }
        if (currentSynced is { Pieces.Count: > 0 } current)
            DrawSyncedSummary(snapshot.JobId, duty.JobCap, current, referenceSynced, plan);
        DrawSyncedItems(duty, snapshot, targets, currentSynced!, referenceSynced);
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

    private void DrawSyncedItems(RaidDuty duty, GearSnapshot snapshot, Dictionary<int, GearTarget> targets,
        SyncedSet current, SyncedSet? reference)
    {
        if (!ImGui.BeginTable("UltimateItems", reference is null ? 4 : 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        var unit = ImGui.GetFontSize();
        ImGui.TableSetupColumn("部位", ImGuiTableColumnFlags.WidthFixed, unit * 3);
        ImGui.TableSetupColumn("当前装备", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("品级同步", ImGuiTableColumnFlags.WidthFixed, unit * 7);
        ImGui.TableSetupColumn("魔晶石", ImGuiTableColumnFlags.WidthFixed, unit * 6);
        if (reference is not null)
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
            var actualStats = current.Pieces.GetValueOrDefault(slot);
            var referenceStats = reference?.Pieces.GetValueOrDefault(slot);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(gear.ItemName(id));
            if (actualStats is not null && ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                DrawPieceStats(actualStats);
                ImGui.EndTooltip();
            }
            ImGui.TableNextColumn();
            var level = item.Effect == SyncEffect.ItemLevel ? $"{item.OriginalLevel} → {item.EffectiveLevel}" :
                item.EffectiveLevel is { } effective ? $"{effective}{(item.Effect == SyncEffect.Level ? "（等级同步）" : "")}" :
                item.OriginalLevel != 0 ? $"{item.OriginalLevel} · 上限未知" : "—";
            ImGui.TextWrapped(level);
            ImGui.TableNextColumn();
            DrawSyncedMateria(id, item.Effect, melds);
            if (reference is null)
                continue;
            ImGui.TableNextColumn();
            var target = targets.GetValueOrDefault(slot);
            ImGui.TextWrapped(gear.ItemName(target.ItemId));
            if (referenceStats is not null && ImGui.IsItemHovered())
            {
                ImGui.BeginTooltip();
                DrawPieceStats(referenceStats);
                ImGui.EndTooltip();
            }
            ImGui.TableNextColumn();
            var known = actualStats is { Issue: null } && referenceStats is { Issue: null };
            var hasDelta = known && StatDifference(actualStats!, referenceStats!).Any();
            var (message, color) = id == 0 ? ("未穿", Bad) : target.ItemId == 0 ? ("—", Gold) :
                !known ? ("属性待核", Warn) : hasDelta ? ("查看属性差", Gold) : ("属性相同", Good);
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextWrapped(message);
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered() && (hasDelta || !known))
            {
                ImGui.BeginTooltip();
                if (known)
                {
                    ImGui.TextColored(Gold, "同步后 · 当前减参考");
                    foreach (var (stat, delta) in StatDifference(actualStats!, referenceStats!))
                        ImGui.TextUnformatted($"{gear.StatName(stat)} {delta:+0;-0}");
                }
                else
                {
                    if (actualStats?.Issue is { } actualIssue)
                        ImGui.TextUnformatted($"当前 · {actualIssue}");
                    if (referenceStats?.Issue is { } referenceIssue)
                        ImGui.TextUnformatted($"参考 · {referenceIssue}");
                }
                ImGui.EndTooltip();
            }
        }
        ImGui.EndTable();
    }

    private void DrawSyncedSummary(uint jobId, uint dutyLevel, SyncedSet current, SyncedSet? reference, UltimatePlan? plan)
    {
        var benchmark = gear.Benchmark(jobId, dutyLevel);
        DrawFoodPicker("现穿食物", ref currentFoodChoice, null, false);
        var workbookFood = GetRaidFood(plan?.FoodItemId ?? 0);
        if (reference is not null)
            DrawFoodPicker("参考食物", ref referenceFoodChoice, workbookFood, true);
        var (currentMeal, currentHq) = ResolveFood(currentFoodChoice, null);
        var (referenceMeal, referenceHq) = ResolveFood(referenceFoodChoice, workbookFood);
        var currentFood = gear.FoodGains(current, currentMeal, currentHq, jobId, dutyLevel, benchmark);
        var referenceFood = reference is null ? [] : gear.FoodGains(reference, referenceMeal, referenceHq, jobId, dutyLevel, benchmark);
        var currentDamage = benchmark?.Estimate(current, currentFood);
        var referenceDamage = reference is null ? null : benchmark?.Estimate(reference, referenceFood);
        if (currentDamage is { } actual && referenceDamage is > 0)
        {
            var delta = (actual / referenceDamage.Value - 1) * 100;
            ImGui.TextColored(Math.Abs(delta) < 0.005 ? Gold : delta > 0 ? Good : Warn,
                $"理论单击伤害 · 对比参考 {delta:+0.00;-0.00;0.00}%");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("同职业的普通 100 威力技能，计入所选食物并按暴击与直击期望估算。药水、队伍增益和技能循环另计。");
        }
        else if (reference is not null)
        {
            var issues = current.Pieces.Values.Concat(reference.Pieces.Values).Select(piece => piece.Issue)
                .OfType<string>().Distinct().ToArray();
            ImGui.TextColored(Warn, $"伤害差暂不可估算 · {(issues.Length == 0 ? "职业或武器性能待核对" : string.Join("、", issues))}");
        }

        DrawGcdComparison(gear.GcdFor(jobId, dutyLevel, benchmark), current, reference, currentFood, referenceFood);

        if (!ImGui.CollapsingHeader("同步后属性", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        var partial = !current.IsComplete || reference is { IsComplete: false };
        if (partial)
            ImGui.TextDisabled("有部位资料待核对，暂显示已知部分。");
        GearStat[] display = [benchmark?.Weapon ?? GearStat.PhysicalDamage, benchmark?.Main ?? GearStat.Strength,
            GearStat.Vitality, GearStat.CriticalHit, GearStat.DirectHit, GearStat.Determination,
            GearStat.SkillSpeed, GearStat.SpellSpeed, GearStat.Tenacity, GearStat.Piety];
        if (!ImGui.BeginTable("SyncedStats", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("属性");
        ImGui.TableSetupColumn("当前");
        ImGui.TableSetupColumn("参考");
        ImGui.TableSetupColumn("当前减参考");
        ImGui.TableHeadersRow();
        foreach (var stat in display)
        {
            var currentBonus = currentFood.GetValueOrDefault(stat);
            var referenceBonus = referenceFood.GetValueOrDefault(stat);
            var value = current.Totals.GetValueOrDefault(stat) + currentBonus;
            var target = reference?.Totals.GetValueOrDefault(stat) + referenceBonus;
            if (value == 0 && target.GetValueOrDefault() == 0)
                continue;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(gear.StatName(stat));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(currentBonus != 0 ? $"{value}（食物 +{currentBonus}）" : value.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(referenceBonus != 0 ? $"{target}（食物 +{referenceBonus}）" : target?.ToString() ?? "—");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(!partial && target is { } known ? (value - known).ToString("+0;-0;0") : "—");
        }
        ImGui.EndTable();
    }

    private void DrawGcdComparison(GcdProfile? profile, SyncedSet current, SyncedSet? reference,
        IReadOnlyDictionary<GearStat, int> currentFood, IReadOnlyDictionary<GearStat, int> referenceFood)
    {
        if (profile is not { } model)
            return;
        var title = model.SpeedStat == GearStat.SkillSpeed ? "常用武技 GCD" : "常用法术 GCD";
        ImGui.TextColored(Gold, model.HasteLabel is { } haste ? $"{title} · {haste}" : title);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("按基础复唱 2.50 秒计算。固定复唱的技能、临时加速与队伍增益另计。");

        void DrawTier(string label, SyncedSet set, IReadOnlyDictionary<GearStat, int> food)
        {
            if (!set.IsComplete)
            {
                ImGui.TextDisabled($"{label} · 待核对装备属性");
                return;
            }
            var bonus = set.Totals.GetValueOrDefault(model.SpeedStat) + food.GetValueOrDefault(model.SpeedStat);
            var value = model.Estimate(bonus);
            var progress = value.NextCentiseconds is { } next
                ? $" · 再加 {value.SpeedNeeded} 到 {next / 100d:F2}s" : "";
            ImGui.TextUnformatted($"{label} {value.Centiseconds / 100d:F2}s · {gear.StatName(model.SpeedStat)} {model.BaseSpeed + bonus}{progress}");
        }

        DrawTier("当前", current, currentFood);
        if (reference is not null)
        {
            if (ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 55)
                ImGui.SameLine(0, ImGui.GetFontSize() * 1.5f);
            DrawTier("参考", reference, referenceFood);
        }
    }

    private void DrawPieceStats(SyncedPiece piece)
    {
        ImGui.TextColored(Gold, "同步后属性");
        foreach (var (stat, value) in piece.Stats.Where(pair => pair.Value != 0))
            ImGui.TextUnformatted($"{gear.StatName(stat)} {value}");
        if (piece.Issue is { } issue)
            ImGui.TextColored(Warn, issue);
    }

    private static IEnumerable<(GearStat Stat, int Delta)> StatDifference(SyncedPiece current, SyncedPiece reference) =>
        current.Stats.Keys.Union(reference.Stats.Keys)
            .Select(stat => (Stat: stat, Delta: current.Stats.GetValueOrDefault(stat) - reference.Stats.GetValueOrDefault(stat)))
            .Where(pair => pair.Delta != 0);

    private void DrawSyncedMateria(uint itemId, SyncEffect effect, Meld[]? melds)
    {
        var text = itemId == 0 ? "—" : effect is SyncEffect.ItemLevel or SyncEffect.Level ? "进本不生效" :
            melds is null ? "待读取" : melds.Length == 0 ? "未镶嵌" :
            effect == SyncEffect.None ? $"{melds.Length} 颗保留" : "待确认";
        ImGui.TextWrapped(text);
        if (melds is not { Length: > 0 } || !ImGui.IsItemHovered())
            return;
        ImGui.BeginTooltip();
        if (effect is SyncEffect.ItemLevel or SyncEffect.Level)
            ImGui.TextDisabled("进本前的镶嵌属性");
        foreach (var meld in melds)
            DrawMateriaDetails(gear.DescribeMateria(meld));
        ImGui.EndTooltip();
    }
}
