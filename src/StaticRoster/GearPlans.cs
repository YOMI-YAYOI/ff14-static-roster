using System.Text.Json;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace StaticRoster;

internal readonly record struct MateriaDisplay(string Name, string Attribute);

internal sealed class GearPlans
{
    internal static readonly (int Id, string Name)[] Slots =
    [
        (0, "武器"), (1, "副手"), (2, "头部"), (3, "身体"), (4, "手部"),
        (6, "腿部"), (7, "脚部"), (8, "耳饰"), (9, "项链"), (10, "手镯"), (11, "戒指一"), (12, "戒指二")
    ];

    private readonly IDataManager data;
    private readonly GearPlan[] plans;

    public GearPlans(string directory, IDataManager data, IPluginLog log)
    {
        this.data = data;
        try
        {
            var path = Path.Combine(directory, "Data", "gear-plans.json");
            plans = JsonSerializer.Deserialize<GearPlan[]>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            log.Warning(ex, "Could not read bundled gear plans");
            plans = [];
        }
    }

    public GearPlan[] ForJob(uint jobId) => plans.Where(plan => plan.JobId == jobId).ToArray();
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

    public int AverageItemLevel(GearSnapshot snapshot)
    {
        var total = 0;
        foreach (var (slot, _) in Slots)
        {
            var itemId = snapshot.Items.GetValueOrDefault(slot);
            var level = data.GetExcelSheet<Item>().GetRowOrDefault(itemId)?.LevelItem.RowId ?? 0;
            var weight = slot == 0 && snapshot.JobId is not (1 or 19) && snapshot.Items.GetValueOrDefault(1) == 0 ? 2 : 1;
            total += (int)level * weight;
        }
        return total / 12;
    }

    public static Dictionary<int, GearTarget> MatchTargets(GearSnapshot snapshot, GearPlan plan)
    {
        var targets = plan.Items.ToDictionary(
            entry => entry.Key,
            entry => new GearTarget(entry.Value, plan.Materia?.GetValueOrDefault(entry.Key)));
        if (targets.TryGetValue(11, out var first) && targets.TryGetValue(12, out var second))
        {
            var left = snapshot.Items.GetValueOrDefault(11);
            var right = snapshot.Items.GetValueOrDefault(12);
            var direct = (left == first.ItemId ? 1 : 0) + (right == second.ItemId ? 1 : 0);
            var swapped = (left == second.ItemId ? 1 : 0) + (right == first.ItemId ? 1 : 0);
            if (swapped > direct)
            {
                targets[11] = second;
                targets[12] = first;
            }
        }
        return targets;
    }
}
