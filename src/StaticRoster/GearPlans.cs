using System.Text.Json;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace StaticRoster;

internal readonly record struct MateriaDisplay(string Name, string Attribute);
internal enum ProgressionResult { Matches, Empty, DifferentItem, UnknownQuality, NeedsHighQuality, UnknownMateria, MissingMelds, DifferentMelds }
internal enum PreparationReplacement { None, HigherItemLevel, Confirmed, NeedsReview }

internal sealed partial class GearPlans
{
    internal static readonly (int Id, string Name)[] Slots =
    [
        (0, "武器"), (1, "副手"), (2, "头部"), (3, "身体"), (4, "手部"),
        (6, "腿部"), (7, "脚部"), (8, "耳饰"), (9, "项链"), (10, "手镯"), (11, "戒指一"), (12, "戒指二")
    ];

    private readonly IDataManager data;
    private readonly GearPlan[] bisPlans;
    private readonly GearPlan[] progressionPlans;
    private readonly UltimatePlan[] ultimatePlans;

    public GearPlans(string directory, IDataManager data, IPluginLog log)
    {
        this.data = data;
        bisPlans = Load<GearPlan>(Path.Combine(directory, "Data", "gear-plans.json"), log);
        progressionPlans = Load<GearPlan>(Path.Combine(directory, "Data", "progression-plans.json"), log);
        ultimatePlans = Load<UltimatePlan>(Path.Combine(directory, "Data", "ultimate-plans.json"), log);
    }

    private static T[] Load<T>(string path, IPluginLog log)
    {
        try
        {
            return JsonSerializer.Deserialize<T[]>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log.Warning(ex, "Could not read bundled gear plans at {Path}", path);
            return [];
        }
    }

    public GearPlan[] ForJob(uint jobId, bool progression) =>
        (progression ? progressionPlans : bisPlans).Where(plan => plan.JobId == jobId).ToArray();
    public uint[] ProgressionJobs() => progressionPlans.Select(plan => plan.JobId).Distinct().Order().ToArray();
    public UltimatePlan[] ForUltimate(uint dutyId, uint jobId) =>
        ultimatePlans.Where(plan => plan.DutyId == dutyId && plan.Gear.JobId == jobId).ToArray();

    public RaidDuty[] RaidDuties(bool savage = false) => data.GetExcelSheet<ContentFinderCondition>()
        .Where(row => savage ? row.ContentType.RowId == 5 && row.Name.ToString().Contains("零式") : row.ContentType.RowId == 28)
        .Select(row => new RaidDuty(row.RowId, row.Name.ToString(), row.ItemLevelSync, row.ClassJobLevelSync))
        .OrderByDescending(duty => duty.Id).ToArray();
    public string WorldName(ushort id) => data.GetExcelSheet<World>().GetRowOrDefault(id)?.Name.ToString() ?? id.ToString();
    public string JobName(uint id) => data.GetExcelSheet<ClassJob>().GetRowOrDefault(id)?.Name.ToString() ?? id.ToString();
    public string ItemName(uint id) => id == 0 ? "—" : data.GetExcelSheet<Item>().GetRowOrDefault(id)?.Name.ToString() ?? id.ToString();
    public int? MateriaSlotCount(uint id) => data.GetExcelSheet<Item>().GetRowOrDefault(id)?.MateriaSlotCount;

    public MateriaDisplay DescribeMateria(Meld meld)
    {
        if (data.GetExcelSheet<Materia>().GetRowOrDefault(meld.Type) is not { } row || meld.Grade >= row.Item.Count)
            return new($"魔晶石 {meld.Type} / 等级 {meld.Grade + 1}", "");

        var item = data.GetExcelSheet<Item>().GetRowOrDefault(row.Item[meld.Grade].RowId);
        var attribute = meld.Grade < row.Value.Count && row.BaseParam.RowId != 0
            ? $"{row.BaseParam.Value.Name} +{row.Value[meld.Grade]}"
            : "";
        return new(item?.Name.ToString() ?? $"魔晶石 {meld.Type}", attribute);
    }

    public uint ItemLevel(uint itemId) =>
        data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.LevelItem.RowId ?? 0;

    public SyncedItem SyncItem(uint id, RaidDuty duty)
    {
        var item = data.GetExcelSheet<Item>().GetRowOrDefault(id);
        return item is { } value ? SyncedItem.Evaluate(value.LevelItem.RowId, value.LevelEquip, duty) : default;
    }

    public int AverageItemLevel(GearSnapshot snapshot) => AverageItemLevel(snapshot.JobId, snapshot.Items);

    public int PlanItemLevel(GearPlan plan) => AverageItemLevel(plan.JobId, plan.Items);

    public int AverageItemLevel(uint jobId, IReadOnlyDictionary<int, uint> items)
    {
        var total = 0;
        foreach (var (slot, _) in Slots)
        {
            var level = (int)ItemLevel(items.GetValueOrDefault(slot));
            var weight = slot == 0 && jobId is not (1 or 19) && items.GetValueOrDefault(1) == 0 ? 2 : 1;
            total += level * weight;
        }
        return total / 12;
    }

    public static Dictionary<int, GearTarget> MatchTargets(GearSnapshot snapshot, GearPlan plan, bool checkMelds = false,
        Func<int, GearTarget, int>? replacementScore = null)
    {
        var targets = plan.Items.ToDictionary(
            entry => entry.Key,
            entry => new GearTarget(entry.Value, plan.Materia?.GetValueOrDefault(entry.Key),
                plan.HighQualitySlots?.Contains(entry.Key) == true));
        if (targets.TryGetValue(11, out var first) && targets.TryGetValue(12, out var second))
        {
            int Score(int slot, GearTarget target)
            {
                if (snapshot.Items.GetValueOrDefault(slot) != target.ItemId)
                    return replacementScore?.Invoke(slot, target) ?? 0;
                var matched = checkMelds && CheckProgression(snapshot, slot, target) == ProgressionResult.Matches;
                return replacementScore is null ? matched ? 4 : 1 : matched ? 8 : 3;
            }
            var direct = Score(11, first) + Score(12, second);
            var swapped = Score(11, second) + Score(12, first);
            if (swapped > direct)
            {
                targets[11] = second;
                targets[12] = first;
            }
        }
        return targets;
    }

    public PreparationReplacement CheckPreparationReplacement(GearSnapshot snapshot, int slot, GearTarget target, bool approved)
    {
        var id = snapshot.Items.GetValueOrDefault(slot);
        if (id == 0 || id == target.ItemId || target.ItemId == 0 || data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } current)
            return PreparationReplacement.None;
        var highQuality = !current.CanBeHq || snapshot.HighQuality?.GetValueOrDefault(slot) == true;
        return EvaluatePreparationReplacement(current.LevelItem.RowId, ItemLevel(target.ItemId), highQuality, approved);
    }

    internal static PreparationReplacement EvaluatePreparationReplacement(uint currentLevel, uint targetLevel, bool highQuality, bool approved) =>
        targetLevel == 0 || currentLevel < targetLevel ? PreparationReplacement.None :
        currentLevel > targetLevel && highQuality ? PreparationReplacement.HigherItemLevel :
        approved ? PreparationReplacement.Confirmed : PreparationReplacement.NeedsReview;

    public static ProgressionResult CheckProgression(GearSnapshot snapshot, int slot, GearTarget target)
    {
        var current = snapshot.Items.GetValueOrDefault(slot);
        if (current == 0)
            return ProgressionResult.Empty;
        if (current != target.ItemId)
            return ProgressionResult.DifferentItem;
        if (target.RequiresHighQuality)
        {
            if (snapshot.HighQuality?.TryGetValue(slot, out var isHighQuality) != true)
                return ProgressionResult.UnknownQuality;
            if (!isHighQuality)
                return ProgressionResult.NeedsHighQuality;
        }
        if (target.Materia is not { Length: > 0 } expected)
            return ProgressionResult.Matches;
        if (snapshot.Materia?.GetValueOrDefault(slot) is not { } actual)
            return ProgressionResult.UnknownMateria;
        if (actual.Length < expected.Length)
            return ProgressionResult.MissingMelds;
        return actual.OrderBy(meld => (meld.Type, meld.Grade)).SequenceEqual(expected.OrderBy(meld => (meld.Type, meld.Grade)))
            ? ProgressionResult.Matches : ProgressionResult.DifferentMelds;
    }
}
