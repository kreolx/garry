namespace Hogsmeade.Server.Modules.Progression;

public static class ProgressionRules
{
    public const long MinimumEnemyExperience = 25;
    public const double EnemyHealthPerExperiencePoint = 10.0;
    public const long DuelWinnerExperience = 100;
    public const long DuelLoserExperience = 25;

    public static long ExperienceForEnemy(double maxHealth)
    {
        if (!double.IsFinite(maxHealth) || maxHealth <= 0)
        {
            return MinimumEnemyExperience;
        }

        var experience = Math.Ceiling(maxHealth / EnemyHealthPerExperiencePoint);
        if (experience >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return Math.Max(MinimumEnemyExperience, (long)experience);
    }

    public static long ExperienceRequiredForLevel(int level)
    {
        var clampedLevel = Math.Max(0, level);
        var required = 100L + 50L * clampedLevel;
        return required;
    }

    public static ProgressionBonuses GetBonuses(int level)
    {
        var clampedLevel = Math.Max(0, level);
        var l = (double)clampedLevel;
        return new ProgressionBonuses(
            MaxManaBonus: 5.0 * l,
            ManaRegenerationBonusPercentPerMinute: 0.5 * l,
            DamageMultiplier: 1.0 + 0.02 * l,
            HealingMultiplier: 1.0 + 0.02 * l,
            DurationMultiplier: 1.0 + 0.01 * l,
            ShieldDamageReductionBonus: Math.Min(0.25, 0.01 * l));
    }
}
