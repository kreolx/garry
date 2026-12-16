using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeMagicTests
{
    [Fact]
    public async Task Join_GrantsStarterWandAndTwoSpells_AndEveryChunkHasBiomeTeacher()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");

        Assert.NotNull(alice.Magic);
        Assert.Equal(MagicCatalog.StarterWandId, alice.Magic.ActiveWandId);
        Assert.Equal(52, alice.Magic.Spells.Count);
        Assert.Equal(2, alice.Magic.Spells.Count(spell => spell.Learned));

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await alice.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser);
        var teacher = Assert.Single(chunk.Npcs, npc => npc.Role == "spell_teacher");
        Assert.Equal("village", chunk.Biome);
        Assert.Equal("village_charms", teacher.DialogueId);
        Assert.Equal(5, alice.Magic.Spells.Count(spell => spell.TeacherId == teacher.DialogueId));
    }

    [Fact]
    public async Task TeacherLearning_ValidatesTeacherAndWallet_UpdatesMagic_AndActivatesPurchasedWand()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("Learner");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        await server.GrantAsync(cookie, 100);

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await alice.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser);
        var teacher = chunk.Npcs.Single(npc => npc.Role == "spell_teacher");
        var spell = alice.Magic!.Spells.Single(candidate => candidate.SpellId == "push");
        var foreignSpell = alice.Magic.Spells.First(candidate => candidate.TeacherId.Length > 0 && candidate.TeacherId != teacher.DialogueId);
        PlacePlayer(server, alice.PlayerId, new Vector2(teacher.Position.X + 24f, teacher.Position.Y));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = foreignSpell.SpellId,
        }, requestId: "wrong-teacher");
        var wrongTeacher = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "wrong-teacher");
        Assert.False(wrongTeacher.Success);
        Assert.Equal(ErrorCode.PermissionDenied, wrongTeacher.ErrorCode);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = spell.SpellId,
        }, requestId: "learn-push-realtime");
        var learned = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "learn-push-realtime");
        Assert.True(learned.Success);
        Assert.Equal(100 - spell.PriceGalleons, learned.Wallet.Galleons);
        Assert.Contains(alice.Skipped.Where(envelope => envelope.Type == MessageType.MagicState)
            .Select(envelope => MagicState.Parser.ParseFrom(envelope.Payload)), state => state.Spells.Any(s => s.SpellId == "push" && s.Learned));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = spell.SpellId,
        }, requestId: "learn-push-realtime");
        var replay = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "learn-push-realtime");
        Assert.True(replay.Success);
        Assert.Equal(learned.Wallet.Galleons, replay.Wallet.Galleons);

        await alice.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "wand_willow",
            Quantity = 1,
            IdempotencyKey = "buy-willow-realtime",
        }, requestId: "buy-willow-realtime");
        var purchase = await alice.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, result => result.ItemId == "wand_willow");
        Assert.True(purchase.Success);
        var upgraded = await alice.WaitForAsync(MessageType.MagicState, MagicState.Parser, state => state.ActiveWandId == "wand_willow");
        Assert.Contains(upgraded.Wands, wand => wand.ItemId == "wand_willow" && wand.Owned && wand.Speed > 1f);
    }

    [Fact]
    public async Task CastSpell_RequiresLearning_BroadcastsEffect_AndPushMovesTargetWithoutSnowballDamage()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("Caster");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        await using var bob = await server.ConnectAndJoinAsync("Bob");
        await server.GrantAsync(cookie, 100);

        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "push",
            TargetPosition = new Vec2 { X = 900f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "not-learned");
        var denied = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "not-learned");
        Assert.False(denied.Success);
        Assert.Equal(ErrorCode.PermissionDenied, denied.ErrorCode);

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await alice.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser);
        var teacher = chunk.Npcs.Single(npc => npc.Role == "spell_teacher");
        PlacePlayer(server, alice.PlayerId, new Vector2(teacher.Position.X + 24f, teacher.Position.Y));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = "push",
        }, requestId: "learn-for-cast");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "learn-for-cast")).Success);

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        await Task.Delay(120);
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 2,
            SpellId = "push",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-push");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "cast-push")).Success);
        var effect = await WaitForSpellEffectAsync(bob, value => value.SpellId == "push");
        Assert.Equal(alice.PlayerId, effect.OwnerPlayerId);
        Assert.Equal(bob.PlayerId, effect.TargetPlayerId);
        Assert.Equal("push", effect.EffectKey);

        var moved = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, snapshot =>
            snapshot.Players.Any(player => player.PlayerId == bob.PlayerId && player.Position.X > 966f), TimeSpan.FromSeconds(3));
        var bobState = moved.Players.Single(player => player.PlayerId == bob.PlayerId);
        Assert.Equal(0UL, bobState.SnowballHits);
    }

    [Fact]
    public async Task StarterLightAndSnowman_ProduceServerEffectsWithWandDuration()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("StarterCaster");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "light",
            TargetPosition = new Vec2 { X = 944f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-light");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "cast-light")).Success);
        var light = await WaitForSpellEffectAsync(alice, effect => effect.SpellId == "light");
        Assert.Equal("light", light.EffectKey);
        Assert.True(light.ExpiresAtUnixMs >= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 10_000);

        await Task.Delay(1300);
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 2,
            SpellId = "snowman",
            TargetPosition = new Vec2 { X = 944f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-snowman");
        var snowmanResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "cast-snowman");
        Assert.True(snowmanResult.Success, $"{snowmanResult.ErrorCode}: {snowmanResult.Message}");
        var snowman = await WaitForSpellEffectAsync(alice, effect => effect.SpellId == "snowman");
        Assert.Equal(944f, snowman.Position.X);
        Assert.Equal(1040f, snowman.Position.Y);
        Assert.True(snowman.ExpiresAtUnixMs >= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 55_000);
    }

    private static Task<SpellEffect> WaitForSpellEffectAsync(WsTestClient client, Func<SpellEffect, bool> predicate)
    {
        var buffered = client.Skipped
            .Where(envelope => envelope.Type == MessageType.SpellEffect)
            .Select(envelope => SpellEffect.Parser.ParseFrom(envelope.Payload))
            .FirstOrDefault(predicate);
        return buffered is not null
            ? Task.FromResult(buffered)
            : client.WaitForAsync(MessageType.SpellEffect, SpellEffect.Parser, predicate);
    }

    private static void PlacePlayer(RealtimeServerFixture server, string playerId, Vector2 position)
    {
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException("Player not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = string.Empty;
            player.PendingInput = null;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PushRemainingPx = 0f;
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }
}
