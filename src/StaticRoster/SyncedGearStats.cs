using Lumina.Excel.Sheets;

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

internal enum GearStat : uint
{
    Strength = 1, Dexterity = 2, Vitality = 3, Intelligence = 4, Mind = 5, Piety = 6,
    PhysicalDamage = 12, MagicDamage = 13, Tenacity = 19, DirectHit = 22, CriticalHit = 27,
    Determination = 44, SkillSpeed = 45, SpellSpeed = 46,
}

internal sealed record SyncedPiece(Dictionary<GearStat, int> Stats, string? Issue = null);

internal sealed class SyncedSet
{
    public Dictionary<int, SyncedPiece> Pieces { get; } = [];
    public Dictionary<GearStat, int> Totals { get; } = [];
    public bool IsComplete => Pieces.Values.All(piece => piece.Issue is null);

    public void Add(int slot, SyncedPiece piece)
    {
        Pieces.Add(slot, piece);
        foreach (var (stat, value) in piece.Stats)
            Totals[stat] = Totals.GetValueOrDefault(stat) + value;
    }
}

internal readonly record struct DamageBenchmark(GearStat Main, GearStat Weapon, int JobModifier, bool Tank,
    int BaseMain, int Divisor, int AttackCoefficient)
{
    /// <summary>Same-occupation direct hit proxy, normalized without buffs, trait multiplier or rotation.</summary>
    public double? Estimate(SyncedSet set, IReadOnlyDictionary<GearStat, int>? food = null)
    {
        if (!set.IsComplete || set.Totals.GetValueOrDefault(Weapon) == 0)
            return null;

        int Value(GearStat stat) => set.Totals.GetValueOrDefault(stat) + (food?.GetValueOrDefault(stat) ?? 0);
        var attack = 100 + AttackCoefficient * (BaseMain * JobModifier / 100 + Value(Main) - BaseMain) / BaseMain;
        var weapon = Value(Weapon) + BaseMain * JobModifier / 1000;
        var determination = 1000 + 140 * Value(GearStat.Determination) / Divisor;
        var tenacity = Tank ? 1000 + 112 * Value(GearStat.Tenacity) / Divisor : 1000;
        var critTier = 200 * Value(GearStat.CriticalHit) / Divisor;
        var critChance = Math.Clamp((50 + critTier) / 1000d, 0, 1);
        var dhChance = Math.Clamp((550 * Value(GearStat.DirectHit) / Divisor) / 1000d, 0, 1);

        // Integer truncation at the same stages as a normal 100-potency action.
        var baseHit = Weapon == GearStat.MagicDamage
            ? (long)weapon * (attack * determination / 1000) / 100 * tenacity / 1000
            : (long)(attack * determination / 1000) * tenacity / 1000 * weapon / 100;
        return baseHit * (1 + critChance * ((400 + critTier) / 1000d)) * (1 + dhChance * 0.25);
    }
}

internal sealed partial class GearPlans
{
    public string StatName(GearStat stat) => data.GetExcelSheet<BaseParam>().GetRow((uint)stat).Name.ToString();

    public DamageBenchmark? Benchmark(uint jobId, uint level)
    {
        if (data.GetExcelSheet<ClassJob>().GetRowOrDefault(jobId) is not { } job || job.Role == 0 || job.IsLimitedJob)
            return null;
        var main = (GearStat)job.PrimaryStat;
        var modifier = main switch
        {
            GearStat.Strength => job.ModifierStrength, GearStat.Dexterity => job.ModifierDexterity,
            GearStat.Intelligence => job.ModifierIntelligence, GearStat.Mind => job.ModifierMind, _ => 0,
        };
        var tank = job.Role == 1;
        var (baseMain, divisor, tankAttack, otherAttack) = level switch
        {
            70 => (292, 900, 105, 125), 80 => (340, 1300, 115, 165),
            90 => (390, 1900, 156, 195), 100 => (440, 2780, 190, 237), _ => default,
        };
        var weapon = main is GearStat.Intelligence or GearStat.Mind ? GearStat.MagicDamage : GearStat.PhysicalDamage;
        return modifier == 0 || divisor == 0 ? null : new(main, weapon, modifier, tank, baseMain, divisor, tank ? tankAttack : otherAttack);
    }

    public SyncedSet ReadSyncedSet(RaidDuty duty, uint jobId, IReadOnlyDictionary<int, uint> items,
        IReadOnlyDictionary<int, Meld[]>? materia, IReadOnlyDictionary<int, bool>? quality,
        IReadOnlyDictionary<int, Dictionary<GearStat, int>>? custom = null, bool isReference = false)
    {
        var result = new SyncedSet();
        if (duty.ItemCap == 0 || duty.JobCap == 0)
            return result;

        foreach (var (slot, _) in Slots)
        {
            var id = items.GetValueOrDefault(slot);
            if (slot == 1 && id == 0 && jobId is not (1 or 19))
                continue;
            bool? highQuality = isReference ? true : quality?.TryGetValue(slot, out var known) == true ? known : null;
            result.Add(slot, ReadSyncedPiece(duty, id, materia?.GetValueOrDefault(slot), highQuality,
                custom?.GetValueOrDefault(slot), isReference));
        }
        return result;
    }

    private SyncedPiece ReadSyncedPiece(RaidDuty duty, uint id, Meld[]? melds, bool? highQuality,
        Dictionary<GearStat, int>? custom, bool isReference)
    {
        if (id == 0)
            return new([], "该部位未装备");
        if (data.GetExcelSheet<Item>().GetRowOrDefault(id) is not { } item)
            return new([], "客户端缺少该物品资料");

        var sync = SyncedItem.Evaluate(item.LevelItem.RowId, item.LevelEquip, duty);
        var slot = item.EquipSlotCategory.RowId;
        if (sync.EffectiveLevel is not { } level || slot is 0 or > 13 || item.SubStatCategory == 2 ||
            data.GetExcelSheet<ItemLevel>().GetRowOrDefault(level) is not { } capRow)
            return new([], "特殊装备的属性上限待核对");

        var stats = new Dictionary<GearStat, int>();
        void Add(GearStat stat, int value)
        {
            if (value != 0 && Enum.IsDefined(stat))
                stats[stat] = stats.GetValueOrDefault(stat) + value;
        }

        Add(GearStat.PhysicalDamage, item.DamagePhys);
        Add(GearStat.MagicDamage, item.DamageMag);
        for (var i = 0; i < item.BaseParam.Count; i++)
            Add((GearStat)item.BaseParam[i].RowId, item.BaseParamValue[i]);
        var weaponOrShield = slot is 1 or 2 or 13;
        var variable = weaponOrShield && item.Rarity == 4 && item.LevelItem.RowId > 1 &&
            stats.ContainsKey(GearStat.Vitality) && stats.Keys.Count(stat => stat is not (GearStat.PhysicalDamage or GearStat.MagicDamage)) == 2;
        var issue = item.CanBeHq && highQuality is null ? "HQ 状态待读取" : null;
        if (item.CanBeHq && highQuality == true)
            for (var i = 0; i < item.BaseParamSpecial.Count; i++)
                Add((GearStat)item.BaseParamSpecial[i].RowId, item.BaseParamValueSpecial[i]);
        if (custom is not null)
        {
            foreach (var (stat, value) in custom)
                stats[stat] = value;
        }
        else if (variable)
        {
            issue ??= "自定义武器属性待核对";
        }

        if (sync.Effect is SyncEffect.ItemLevel or SyncEffect.Level)
        {
            foreach (var stat in stats.Keys.ToArray())
                stats[stat] = Math.Min(stats[stat], Cap(capRow, stat, slot, item.BaseParamModifier));
        }
        else if (item.MateriaSlotCount > 0)
        {
            if (melds is null && !isReference)
                issue ??= "镶嵌记录待读取";
            foreach (var meld in melds ?? [])
            {
                if (data.GetExcelSheet<Materia>().GetRowOrDefault(meld.Type) is not { } row || meld.Grade >= row.Value.Count)
                {
                    issue ??= "有魔晶石资料无法读取";
                    continue;
                }
                var stat = (GearStat)row.BaseParam.RowId;
                if (!Enum.IsDefined(stat))
                    continue;
                var before = stats.GetValueOrDefault(stat);
                var upper = Cap(capRow, stat, slot, item.BaseParamModifier);
                stats[stat] = Math.Max(before, Math.Min(upper, before + row.Value[meld.Grade]));
            }
        }
        return new(stats, issue);
    }

    private int Cap(ItemLevel row, GearStat stat, uint slot, int modifier)
    {
        var baseParam = data.GetExcelSheet<BaseParam>().GetRow((uint)stat);
        var basis = stat switch
        {
            GearStat.Strength => row.Strength, GearStat.Dexterity => row.Dexterity, GearStat.Vitality => row.Vitality,
            GearStat.Intelligence => row.Intelligence, GearStat.Mind => row.Mind, GearStat.Piety => row.Piety,
            GearStat.PhysicalDamage => row.PhysicalDamage, GearStat.MagicDamage => row.MagicalDamage,
            GearStat.Tenacity => row.Tenacity, GearStat.DirectHit => row.DirectHitRate, GearStat.CriticalHit => row.CriticalHit,
            GearStat.Determination => row.Determination, GearStat.SkillSpeed => row.SkillSpeed, GearStat.SpellSpeed => row.SpellSpeed,
            _ => 0,
        };
        var slotPercent = slot switch
        {
            1 => baseParam.OneHandWeaponPercent, 2 => baseParam.OffHandPercent, 3 => baseParam.HeadPercent,
            4 => baseParam.ChestPercent, 5 => baseParam.HandsPercent, 6 => baseParam.WaistPercent,
            7 => baseParam.LegsPercent, 8 => baseParam.FeetPercent, 9 => baseParam.EarringPercent,
            10 => baseParam.NecklacePercent, 11 => baseParam.BraceletPercent, 12 => baseParam.RingPercent,
            13 => baseParam.TwoHandWeaponPercent, _ => 0,
        };
        var rolePercent = modifier < baseParam.MeldParam.Count ? baseParam.MeldParam[modifier] : 100;
        return (basis * rolePercent / 100 * slotPercent / 100 + 5) / 10;
    }
}
