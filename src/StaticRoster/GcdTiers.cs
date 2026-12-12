using Lumina.Excel.Sheets;

namespace StaticRoster;

internal readonly record struct GcdTier(int Centiseconds, int? NextCentiseconds, int SpeedNeeded);

internal readonly record struct GcdProfile(GearStat SpeedStat, int BaseSpeed, int Divisor, int Haste, string? HasteLabel)
{
    internal static GcdProfile ForJob(uint job, uint level, GearStat stat, int baseSpeed, int divisor)
    {
        var (haste, label) = job switch
        {
            20 => (level >= 76 ? 20 : level >= 40 ? 15 : level >= 20 ? 10 : 5, "疾风迅雷"),
            30 when level >= 45 => (15, "忍者常驻加速"),
            34 when level >= 18 => (level >= 78 ? 13 : 10, "维持风花"),
            41 when level >= 20 => (15, "维持蝰蛇加速"),
            _ => (0, null),
        };
        return new(stat, baseSpeed, divisor, haste, label);
    }

    // Baseline 2.50-second recast, using the speed tier before applying job haste.
    private int Recast(int bonusSpeed)
    {
        var tier = 130L * bonusSpeed / Divisor;
        var milliseconds = Math.Max(0, 1000 - tier) * 2500 / 1000;
        return (int)(milliseconds * (100 - Haste) / 1000);
    }

    public GcdTier Estimate(int gearSpeed)
    {
        var recast = Recast(gearSpeed);
        if (recast == 0)
            return new(recast, null, 0);

        var next = gearSpeed + 1;
        while (Recast(next) == recast)
            next++;
        return new(recast, Recast(next), next - gearSpeed);
    }
}

internal sealed partial class GearPlans
{
    public GcdProfile? GcdFor(uint jobId, uint level, DamageBenchmark? benchmark)
    {
        if (benchmark is not { } stats || data.GetExcelSheet<ParamGrow>().GetRowOrDefault(level) is not { } row ||
            row.LevelModifier <= 0 || row.BaseSpeed <= 0)
            return null;
        var speed = stats.Weapon == GearStat.MagicDamage ? GearStat.SpellSpeed : GearStat.SkillSpeed;
        return GcdProfile.ForJob(jobId, level, speed, row.BaseSpeed, row.LevelModifier);
    }
}
