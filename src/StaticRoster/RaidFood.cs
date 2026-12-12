using Lumina.Excel.Sheets;

namespace StaticRoster;

internal readonly record struct FoodBonus(GearStat Stat, int Value, int Cap, bool Percent)
{
    public int Gain(int beforeFood) => Percent ? Math.Min(beforeFood * Value / 100, Cap) : Value;
}

internal sealed record RaidFood(uint Id, string Name, uint ItemLevel, FoodBonus[] Normal, FoodBonus[]? HighQuality);

internal sealed partial class GearPlans
{
    private Dictionary<uint, RaidFood>? raidFoods;

    public IReadOnlyDictionary<uint, RaidFood> RaidFoods() => raidFoods ??= LoadRaidFoods();

    private Dictionary<uint, RaidFood> LoadRaidFoods()
    {
        var foods = new List<RaidFood>();
        var foodSheet = data.GetExcelSheet<ItemFood>();
        foreach (var item in data.GetExcelSheet<Item>())
        {
            if (item.ItemAction.RowId == 0)
                continue;
            var action = item.ItemAction.Value;
            if (action.Action.RowId is not (844 or 845) || foodSheet.GetRowOrDefault(action.Data[1]) is not { } normal)
                continue;

            var nq = FoodEffects(normal, false);
            var hq = item.CanBeHq ? FoodEffects(foodSheet.GetRowOrDefault(action.DataHQ[1]) ?? normal, true) : null;
            if (nq.Length != 0 || hq is { Length: > 0 })
                foods.Add(new(item.RowId, item.Name.ToString(), item.LevelItem.RowId, nq, hq));
        }
        return foods.OrderByDescending(food => food.ItemLevel).ThenBy(food => food.Id).ToDictionary(food => food.Id);
    }

    private static FoodBonus[] FoodEffects(ItemFood row, bool highQuality) => row.Params
        .Select(param => new FoodBonus((GearStat)param.BaseParam.RowId, highQuality ? param.ValueHQ : param.Value,
            highQuality ? param.MaxHQ : param.Max, param.IsRelative))
        .Where(bonus => bonus.Value > 0 && (!bonus.Percent || bonus.Cap > 0) && bonus.Stat is
            GearStat.Strength or GearStat.Dexterity or GearStat.Vitality or GearStat.Intelligence or GearStat.Mind or
            GearStat.Piety or GearStat.Tenacity or GearStat.DirectHit or GearStat.CriticalHit or GearStat.Determination or
            GearStat.SkillSpeed or GearStat.SpellSpeed)
        .ToArray();

    public Dictionary<GearStat, int> FoodGains(SyncedSet set, RaidFood? food, bool highQuality,
        uint jobId, uint level, DamageBenchmark? benchmark)
    {
        if (food is null || !set.IsComplete || benchmark is not { } stats ||
            data.GetExcelSheet<ClassJob>().GetRowOrDefault(jobId) is not { } job ||
            data.GetExcelSheet<ParamGrow>().GetRowOrDefault(level) is not { } growth)
            return [];

        int UnfedBase(GearStat stat) => stat switch
        {
            GearStat.Strength => stats.BaseMain * job.ModifierStrength / 100,
            GearStat.Dexterity => stats.BaseMain * job.ModifierDexterity / 100,
            GearStat.Vitality => stats.BaseMain * job.ModifierVitality / 100,
            GearStat.Intelligence => stats.BaseMain * job.ModifierIntelligence / 100,
            GearStat.Mind => stats.BaseMain * job.ModifierMind / 100,
            GearStat.Piety or GearStat.Determination => stats.BaseMain,
            _ => growth.BaseSpeed,
        };

        var bonuses = highQuality ? food.HighQuality ?? food.Normal : food.Normal;
        return bonuses.ToDictionary(bonus => bonus.Stat,
            bonus => bonus.Gain(UnfedBase(bonus.Stat) + set.Totals.GetValueOrDefault(bonus.Stat)));
    }
}
