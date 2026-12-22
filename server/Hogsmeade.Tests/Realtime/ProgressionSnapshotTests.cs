using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Realtime;

public sealed class ProgressionSnapshotTests
{
    private static PlayerRuntimeState CreatePlayer() => new()
    {
        PlayerId = "p1",
        AccountId = Guid.NewGuid(),
        DisplayName = "Wizard",
        Level = 0,
    };

    [Fact]
    public void PlayerRuntimeState_ToProto_ExposesLevel()
    {
        var player = CreatePlayer();
        player.Level = 3;

        var proto = player.ToProto();

        Assert.Equal(3u, proto.Level);
    }

    [Fact]
    public void PlayerRuntimeState_WriteToProto_ExposesLevel()
    {
        var player = CreatePlayer();
        var target = new Hogsmeade.Contracts.Protocol.PlayerState { Level = 9 };

        player.Level = 4;
        player.WriteToProto(target);

        Assert.Equal(4u, target.Level);
        Assert.Equal(player.PlayerId, target.PlayerId);
    }

    [Fact]
    public void PlayerRuntimeState_NegativeLevel_SerializesAsZero()
    {
        var player = CreatePlayer();
        player.Level = -2;

        Assert.Equal(0u, player.ToProto().Level);

        var target = new Hogsmeade.Contracts.Protocol.PlayerState();
        player.WriteToProto(target);
        Assert.Equal(0u, target.Level);
        Assert.Equal(0, player.ToMarker().Level);
    }

    [Fact]
    public void PlayerRuntimeState_ChangingOnlyLevel_ChangesMarker()
    {
        var player = CreatePlayer();
        var before = player.ToMarker();

        player.Level = 1;
        var after = player.ToMarker();

        Assert.NotEqual(before, after);
        Assert.Equal(1, after.Level);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(before.HealthCurrent, after.HealthCurrent);
        Assert.Equal(before.ManaMax, after.ManaMax);
    }

    [Fact]
    public void ProgressionSnapshot_ToProto_MapsLevelExperienceAndOffer()
    {
        var playerId = Guid.NewGuid();
        var offerId = Guid.NewGuid();
        var snapshot = new ProgressionSnapshot(
            playerId,
            Level: 2,
            TotalExperience: 260,
            Experience: 10,
            ExperienceRequired: 200,
            PendingOffer: new ProgressionOfferRecord(
                offerId.ToString("D"),
                [
                    new ProgressionSpellChoiceRecord("push", "Толчок", "Отталкивает цель.", "icon_push", "joke"),
                    new ProgressionSpellChoiceRecord("stupefy", "Оглушение", "Оглушает цель.", "icon_stupefy", "damage"),
                    new ProgressionSpellChoiceRecord("episkey", "Эпискей", "Лечит цель.", "icon_heal", "healing"),
                ]));

        var proto = snapshot.ToProto();

        Assert.Equal(playerId.ToString("D"), proto.PlayerId);
        Assert.Equal(2u, proto.Level);
        Assert.Equal(260UL, proto.TotalExperience);
        Assert.Equal(10UL, proto.Experience);
        Assert.Equal(200UL, proto.ExperienceRequired);
        Assert.Equal(offerId.ToString("D"), proto.OfferId);
        Assert.Equal(3, proto.SpellChoices.Count);
        Assert.Equal("push", proto.SpellChoices[0].SpellId);
        Assert.Equal("Толчок", proto.SpellChoices[0].Name);
        Assert.Equal("icon_push", proto.SpellChoices[0].IconKey);
        Assert.Equal("joke", proto.SpellChoices[0].Category);
    }

    [Fact]
    public void ProgressionSnapshot_ToProto_WithoutOffer_EmitsEmptyOfferId()
    {
        var snapshot = new ProgressionSnapshot(
            Guid.NewGuid(),
            Level: 1,
            TotalExperience: 100,
            Experience: 0,
            ExperienceRequired: 150,
            PendingOffer: null);

        var proto = snapshot.ToProto();

        Assert.Equal(string.Empty, proto.OfferId);
        Assert.Empty(proto.SpellChoices);
        Assert.Equal(1u, proto.Level);
        Assert.Equal(150UL, proto.ExperienceRequired);
    }
}
