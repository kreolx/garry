using Hogsmeade.Server.Modules.Progression;

namespace Hogsmeade.Tests.Progression;

public sealed class ProgressionRulesTests
{
    [Fact]
    public void ExperienceConstants_MatchGameplayContract()
    {
        Assert.Equal(25L, ProgressionRules.RegularMobExperience);
        Assert.Equal(250L, ProgressionRules.BossExperience);
        Assert.Equal(100L, ProgressionRules.DuelWinnerExperience);
        Assert.Equal(25L, ProgressionRules.DuelLoserExperience);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(1, 150)]
    [InlineData(2, 200)]
    [InlineData(7, 450)]
    public void ExperienceRequiredForLevel_IsLinear(int level, long expected)
    {
        Assert.Equal(expected, ProgressionRules.ExperienceRequiredForLevel(level));
    }

    [Fact]
    public void ExperienceRequiredForLevel_ClampsNegativeLevelsToZero()
    {
        Assert.Equal(100L, ProgressionRules.ExperienceRequiredForLevel(-5));
    }

    [Fact]
    public void GetBonuses_LevelZero_IsIdentity()
    {
        var bonuses = ProgressionRules.GetBonuses(0);

        Assert.Equal(0.0, bonuses.MaxManaBonus, 6);
        Assert.Equal(0.0, bonuses.ManaRegenerationBonusPercentPerMinute, 6);
        Assert.Equal(1.0, bonuses.DamageMultiplier, 6);
        Assert.Equal(1.0, bonuses.HealingMultiplier, 6);
        Assert.Equal(1.0, bonuses.DurationMultiplier, 6);
        Assert.Equal(0.0, bonuses.ShieldDamageReductionBonus, 6);
    }

    [Fact]
    public void GetBonuses_NonZeroLevel_ScalesLinearly()
    {
        // Level 2: +10 max mana, +1%/min regen, x1.04 damage/healing, x1.02 duration.
        var bonuses = ProgressionRules.GetBonuses(2);

        Assert.Equal(10.0, bonuses.MaxManaBonus, 6);
        Assert.Equal(1.0, bonuses.ManaRegenerationBonusPercentPerMinute, 6);
        Assert.Equal(1.04, bonuses.DamageMultiplier, 6);
        Assert.Equal(1.04, bonuses.HealingMultiplier, 6);
        Assert.Equal(1.02, bonuses.DurationMultiplier, 6);
        Assert.Equal(0.02, bonuses.ShieldDamageReductionBonus, 6);
    }

    [Fact]
    public void GetBonuses_ShieldReduction_IsCappedAtQuarter()
    {
        Assert.Equal(0.25, ProgressionRules.GetBonuses(25).ShieldDamageReductionBonus, 6);
        Assert.Equal(0.25, ProgressionRules.GetBonuses(1000).ShieldDamageReductionBonus, 6);
        Assert.Equal(0.10, ProgressionRules.GetBonuses(10).ShieldDamageReductionBonus, 6);
    }

    [Fact]
    public void GetBonuses_ClampsNegativeLevelsToZero()
    {
        var bonuses = ProgressionRules.GetBonuses(-3);
        Assert.Equal(0.0, bonuses.MaxManaBonus, 6);
        Assert.Equal(1.0, bonuses.DamageMultiplier, 6);
    }
}
