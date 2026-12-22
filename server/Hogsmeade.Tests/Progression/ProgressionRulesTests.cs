using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Progression;

public sealed class ProgressionRulesTests
{
    [Fact]
    public void ExperienceConstants_MatchGameplayContract()
    {
        Assert.Equal(25L, ProgressionRules.MinimumEnemyExperience);
        Assert.Equal(10.0, ProgressionRules.EnemyHealthPerExperiencePoint, 6);
        Assert.Equal(100L, ProgressionRules.DuelWinnerExperience);
        Assert.Equal(25L, ProgressionRules.DuelLoserExperience);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-1000)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    public void ExperienceForEnemy_InvalidHealth_ReturnsMinimum(double maxHealth)
    {
        Assert.Equal(25L, ProgressionRules.ExperienceForEnemy(maxHealth));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(10.0)]
    [InlineData(100.0)]
    [InlineData(220.0)]
    [InlineData(249.9)]
    [InlineData(250.0)]
    public void ExperienceForEnemy_LowHealth_IsClampedToMinimum(double maxHealth)
    {
        Assert.Equal(25L, ProgressionRules.ExperienceForEnemy(maxHealth));
    }

    [Fact]
    public void ExperienceForEnemy_JustAboveBoundary_CeilsUp()
    {
        Assert.Equal(26L, ProgressionRules.ExperienceForEnemy(251.0));
    }

    [Theory]
    [InlineData(220.0, 25L)]     // ThornWolf: ceil(220/10)=22 -> clamped to 25
    [InlineData(700.0, 70L)]     // TreantRootGrabber
    [InlineData(1100.0, 110L)]   // ForestTrollBoulderer
    [InlineData(12000.0, 1200L)] // CursedForestHeart
    [InlineData(18000.0, 1800L)] // CitadelChimera
    public void ExperienceForEnemy_RealisticMaxHealth_MatchesFormula(double maxHealth, long expected)
    {
        Assert.Equal(expected, ProgressionRules.ExperienceForEnemy(maxHealth));
    }

    [Fact]
    public void ExperienceForEnemy_CeilsPartialPoints()
    {
        // 700.1 health is just past a full point boundary, so it must round up.
        Assert.Equal(71L, ProgressionRules.ExperienceForEnemy(700.1));
        // Exactly on a boundary stays put.
        Assert.Equal(70L, ProgressionRules.ExperienceForEnemy(700.0));
    }

    [Fact]
    public void ExperienceForEnemy_IsMonotonicNonDecreasing()
    {
        double[] maxHealths = [0.0, 1.0, 100.0, 220.0, 250.0, 251.0, 450.0, 700.0, 1100.0, 10_500.0, 12_000.0, 14_000.0, 15_000.0, 18_000.0];

        long previous = 0L;
        foreach (var maxHealth in maxHealths)
        {
            var experience = ProgressionRules.ExperienceForEnemy(maxHealth);
            Assert.True(experience >= previous,
                $"Experience dropped from {previous} to {experience} at max health {maxHealth}.");
            previous = experience;
        }
    }

    [Fact]
    public void ExperienceForEnemy_MatchesEnemyCatalogHealthValues()
    {
        Assert.Equal(25L, ProgressionRules.ExperienceForEnemy(EnemyCatalog.Get(EnemyCatalog.ThornWolfKind).MaxHealth));
        Assert.Equal(70L, ProgressionRules.ExperienceForEnemy(EnemyCatalog.Get(EnemyCatalog.TreantRootGrabberKind).MaxHealth));
        Assert.Equal(110L, ProgressionRules.ExperienceForEnemy(EnemyCatalog.Get(EnemyCatalog.ForestTrollBouldererKind).MaxHealth));
        Assert.Equal(1200L, ProgressionRules.ExperienceForEnemy(EnemyCatalog.Get(EnemyCatalog.CursedForestHeartKind).MaxHealth));
        Assert.Equal(1800L, ProgressionRules.ExperienceForEnemy(EnemyCatalog.Get(EnemyCatalog.CitadelChimeraKind).MaxHealth));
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
