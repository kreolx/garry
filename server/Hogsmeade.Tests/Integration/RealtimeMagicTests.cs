using System.Net;
using System.Net.Http.Json;
using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Tests.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeMagicTests
{
    [Fact]
    public async Task Join_GrantsStarterWandAndTwoSpells_AndCityHasAllTeachers()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");

        Assert.NotNull(alice.Magic);
        Assert.Equal(MagicCatalog.StarterWandId, alice.Magic.ActiveWandId);
        Assert.Equal(76, alice.Magic.Spells.Count);
        Assert.Equal(3, alice.Magic.Spells.Count(spell => spell.Learned));
        Assert.All(alice.Magic.Spells, descriptor =>
        {
            var definition = MagicCatalog.Spells.Single(spell => spell.SpellId == descriptor.SpellId);
            Assert.Equal(definition.Category, descriptor.Category);
        });

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await alice.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser);
        var teachers = chunk.Npcs.Where(npc => npc.Role == "spell_teacher").ToArray();
        Assert.Equal(15, teachers.Length);
        Assert.Equal("village", chunk.Biome);
        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal),
            teachers.Select(t => t.DialogueId).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(15, teachers.Select(t => t.NpcId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(5, alice.Magic.Spells.Count(spell => spell.TeacherId == "village_charms"));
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
        var teacher = chunk.Npcs.Single(npc => npc.Role == "spell_teacher" && npc.DialogueId == "village_charms");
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
        var teacher = chunk.Npcs.Single(npc => npc.Role == "spell_teacher" && npc.DialogueId == "village_charms");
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
            snapshot.Players.Any(player => player.PlayerId == bob.PlayerId && player.Position.X > 966f), TimeSpan.FromSeconds(10));
        var bobState = moved.Players.Single(player => player.PlayerId == bob.PlayerId);
        Assert.Equal(0UL, bobState.SnowballHits);
    }

    [Fact]
    public async Task DamageAndHealingSpells_LearnedFromTeachers_UpdateTargetHealthInSnapshots()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("CombatHealer");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        await using var bob = await server.ConnectAndJoinAsync("CombatTarget");
        await server.GrantAsync(cookie, 100);

        Assert.Equal(100.0, MagicCatalog.DefaultMaxHealth);

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var cityChunk = await alice.WaitForAsync(
            MessageType.ChunkDescriptor,
            ChunkDescriptor.Parser,
            chunk => chunk.ChunkX == 0 && chunk.ChunkY == 0);
        Assert.Equal("village", cityChunk.Biome);
        var duelingTeacher = Assert.Single(cityChunk.Npcs, npc => npc.Role == "spell_teacher" && npc.DialogueId == "village_dueling");
        var healingTeacher = Assert.Single(cityChunk.Npcs, npc => npc.Role == "spell_teacher" && npc.DialogueId == "mountain_healing");
        PlacePlayer(server, alice.PlayerId, new Vector2(duelingTeacher.Position.X + 24f, duelingTeacher.Position.Y));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = duelingTeacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = "stupefy",
        }, requestId: "learn-stupefy");
        var learnedDamage = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "learn-stupefy");
        Assert.True(learnedDamage.Success, $"{learnedDamage.ErrorCode}: {learnedDamage.Message}");

        PlacePlayer(server, alice.PlayerId, new Vector2(healingTeacher.Position.X + 24f, healingTeacher.Position.Y));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = healingTeacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = "episkey",
        }, requestId: "learn-episkey");
        var learnedHealing = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "learn-episkey");
        Assert.True(learnedHealing.Success, $"{learnedHealing.ErrorCode}: {learnedHealing.Message}");

        var magic = await WaitForMagicStateAsync(alice, state => state.Spells.Any(spell => spell.SpellId == "episkey" && spell.Learned));
        Assert.Equal(76, magic.Spells.Count);
        Assert.Contains(magic.Spells, spell => spell.SpellId == "stupefy" && spell.Learned && spell.Category == MagicCatalog.CategoryDamage);
        Assert.Contains(magic.Spells, spell => spell.SpellId == "episkey" && spell.Learned && spell.Category == MagicCatalog.CategoryHealing);
        Assert.All(magic.Spells, descriptor =>
        {
            var definition = MagicCatalog.Spells.Single(spell => spell.SpellId == descriptor.SpellId);
            Assert.Equal(definition.Category, descriptor.Category);
            Assert.Equal(definition.Power, descriptor.Power);
            Assert.Equal(definition.CooldownMs, descriptor.CooldownMs);
            Assert.Equal(definition.ManaCost, descriptor.ManaCost);
        });

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        await Task.Delay(120);
        var initialSnapshot = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, snapshot =>
            snapshot.Players.Any(player => player.PlayerId == bob.PlayerId && player.Position.X == 956f && player.Position.Y == 1040f));
        var initialTarget = initialSnapshot.Players.Single(player => player.PlayerId == bob.PlayerId);
        Assert.Equal(100.0, initialTarget.HealthCurrent, 6);
        Assert.Equal(100.0, initialTarget.HealthMax, 6);

        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "stupefy",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-stupefy");
        var stupefyResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "cast-stupefy");
        Assert.True(stupefyResult.Success, $"{stupefyResult.ErrorCode}: {stupefyResult.Message}");
        var stupefyEffect = await WaitForSpellEffectAsync(bob, effect => effect.SpellId == "stupefy" && effect.OwnerPlayerId == alice.PlayerId);
        Assert.Equal(string.Empty, stupefyEffect.TargetPlayerId);
        Assert.Equal("damage_stun", stupefyEffect.EffectKey);

        var unchangedSnapshot = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, snapshot =>
            snapshot.Players.Any(player => player.PlayerId == bob.PlayerId && player.Position.X == 956f && player.Position.Y == 1040f), TimeSpan.FromSeconds(10));
        var unchangedTarget = unchangedSnapshot.Players.Single(player => player.PlayerId == bob.PlayerId);
        Assert.Equal(100.0, unchangedTarget.HealthCurrent, 6);
        Assert.Equal(100.0, unchangedTarget.HealthMax, 6);

        await Task.Delay(1600);
        SetHealth(server, bob.PlayerId, 85.0);
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 2,
            SpellId = "episkey",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-episkey");
        var episkeyResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "cast-episkey");
        Assert.True(episkeyResult.Success, $"{episkeyResult.ErrorCode}: {episkeyResult.Message}");
        var episkeyEffect = await WaitForSpellEffectAsync(bob, effect => effect.SpellId == "episkey" && effect.OwnerPlayerId == alice.PlayerId);
        Assert.Equal(bob.PlayerId, episkeyEffect.TargetPlayerId);
        Assert.Equal("heal_minor", episkeyEffect.EffectKey);

        var healedSnapshot = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, snapshot =>
            snapshot.Players.Any(player => player.PlayerId == bob.PlayerId && player.HealthCurrent > 85.0), TimeSpan.FromSeconds(10));
        var healedTarget = healedSnapshot.Players.Single(player => player.PlayerId == bob.PlayerId);
        Assert.Equal(97.0, healedTarget.HealthCurrent, 6);
        Assert.Equal(100.0, healedTarget.HealthMax, 6);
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

    [Fact]
    public async Task Join_DeliversFullMana_NonZeroSpellCosts_AndMaxManaAtLeastBase()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("ManaJoin");

        var mana = alice.Magic!.Mana;
        Assert.Equal(100d, mana.CurrentMana);
        Assert.True(mana.MaxMana >= 100d, $"Expected MaxMana >= 100, got {mana.MaxMana}.");
        Assert.True(mana.RegenerationPercentPerMinute >= 0d);
        Assert.All(
            alice.Magic.Spells.Where(spell => spell.SpellId != "meditation"),
            spell => Assert.True(spell.ManaCost > 0, $"Spell '{spell.SpellId}' must have a non-zero mana cost."));
    }

    [Fact]
    public async Task CastSpell_SpendsExactlyCeiledBaseCostScaledByWand_AndPushesManaState()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("ManaCaster");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        var spell = alice.Magic!.Spells.Single(candidate => candidate.SpellId == "light");
        var wand = alice.Magic.Wands.Single(candidate => candidate.ItemId == alice.Magic.ActiveWandId);
        var expectedCost = Math.Ceiling(spell.ManaCost * (double)wand.ManaCostMultiplier);
        var initialMana = alice.Magic.Mana.CurrentMana;
        Assert.True(initialMana >= expectedCost, "Starter mana must afford a single light cast.");

        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "light",
            TargetPosition = new Vec2 { X = 944f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-light-mana");
        var result = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, candidate => candidate.RequestId == "cast-light-mana");
        Assert.True(result.Success, $"{result.ErrorCode}: {result.Message}");
        var mana = await WaitForManaStateAsync(alice);
        Assert.Equal(initialMana - expectedCost, mana.CurrentMana);
        Assert.Equal(alice.Magic.Mana.MaxMana, mana.MaxMana);
    }

    [Fact]
    public async Task CastSpell_RepeatedCastsReturnInsufficientMana_WithoutEffectOrSpend()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("ManaDrainer");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        var spell = alice.Magic!.Spells.Single(candidate => candidate.SpellId == "snowman");
        var wand = alice.Magic.Wands.Single(candidate => candidate.ItemId == alice.Magic.ActiveWandId);
        var cost = Math.Ceiling(spell.ManaCost * (double)wand.ManaCostMultiplier);

        var seenEffectIds = new HashSet<string>(StringComparer.Ordinal);
        void CollectEffects() =>
            CollectEffectIds(alice, seenEffectIds);

        var successes = 0;
        ActionResult? failure = null;
        ManaState? failureMana = null;
        var attempt = 0;
        var cooldownRetries = 0;
        while (failure is null && attempt < 100)
        {
            var requestId = $"drain-{attempt}";
            await alice.SendAsync(MessageType.CastSpell, new CastSpell
            {
                InputSeq = (ulong)(attempt + 1),
                SpellId = "snowman",
                TargetPosition = new Vec2 { X = 944f, Y = 1040f },
                Direction = Direction.Right,
            }, requestId: requestId);
            var result = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, candidate => candidate.RequestId == requestId);
            if (!result.Success && result.ErrorCode == ErrorCode.RateLimited)
            {
                if (++cooldownRetries > 150)
                {
                    break;
                }

                await Task.Delay(250);
                continue;
            }

            attempt++;
            if (!result.Success)
            {
                Assert.Equal(ErrorCode.InsufficientMana, result.ErrorCode);
                failure = result;
                failureMana = await alice.WaitForAsync(MessageType.ManaState, ManaState.Parser);
                break;
            }

            successes++;
            var effect = await WaitForSpellEffectAsync(alice, candidate => candidate.SpellId == "snowman" && !seenEffectIds.Contains(candidate.EffectId));
            seenEffectIds.Add(effect.EffectId);
            CollectEffects();
        }

        Assert.True(successes > 0, "Starter mana must afford at least one light cast before running dry.");
        Assert.NotNull(failure);
        Assert.NotNull(failureMana);
        Assert.True(failureMana.CurrentMana < cost, $"Expected remaining mana {failureMana.CurrentMana} to be below the cost of one cast ({cost}).");

        CollectEffects();
        var effectCountAfterFailure = seenEffectIds.Count;
        await Task.Delay(600);
        while (await alice.ReceiveAsync(TimeSpan.FromMilliseconds(200)) is { } envelope)
        {
            if (envelope.Type == MessageType.SpellEffect)
            {
                seenEffectIds.Add(SpellEffect.Parser.ParseFrom(envelope.Payload).EffectId);
            }
        }

        Assert.Equal(effectCountAfterFailure, seenEffectIds.Count);
    }

    [Fact]
    public async Task Purchase_AnySuccessfulItemRefreshesMagicStateWithRaisedMaxMana()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("ManaShopper");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();

        var wand = alice.Magic!.Wands.First(candidate => candidate.MaxManaBonus > 0);
        var initialMax = alice.Magic.Mana.MaxMana;
        await server.GrantAsync(cookie, wand.PriceGalleons);

        await alice.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = wand.ItemId,
            Quantity = 1,
            IdempotencyKey = "buy-mana-wand",
        }, requestId: "buy-mana-wand");
        var purchase = await alice.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, candidate => candidate.ItemId == wand.ItemId);
        Assert.True(purchase.Success, $"{purchase.ErrorCode}");

        var updated = await alice.WaitForAsync(MessageType.MagicState, MagicState.Parser, state => state.Mana.MaxMana != initialMax);
        Assert.Equal(initialMax + wand.MaxManaBonus, updated.Mana.MaxMana);
        Assert.True(updated.Wands.Single(candidate => candidate.ItemId == wand.ItemId).Owned);
    }

    [Fact]
    public async Task EquippingCosmeticPushesUpdatedMaxMana_AndUnequippingRestoresBase()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("Alice");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();

        Assert.Equal(100d, alice.Magic!.Mana.MaxMana);
        await server.GrantAsync(cookie, 100);

        await alice.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "robe_emerald",
            Quantity = 1,
            IdempotencyKey = "buy-robe-mana",
        }, requestId: "buy-robe-mana");
        var purchase = await alice.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, result => result.ItemId == "robe_emerald");
        Assert.True(purchase.Success, $"{purchase.ErrorCode}");

        using var http = server.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var equipRequest = new HttpRequestMessage(HttpMethod.Put, "/api/account/settings")
        {
            Content = JsonContent.Create(new
            {
                quality = "high",
                reducedMotion = false,
                mute = false,
                volume = 0.7,
                equippedCosmetics = new Dictionary<string, string> { ["robe_color"] = "robe_emerald" },
            }),
        };
        equipRequest.Headers.Add("Cookie", cookie);
        var equipResponse = await http.SendAsync(equipRequest);
        Assert.Equal(HttpStatusCode.OK, equipResponse.StatusCode);

        var equippedMana = await WaitForManaStateAsync(alice, state => state.MaxMana == 126);
        Assert.Equal(126d, equippedMana.MaxMana);
        Assert.InRange(equippedMana.CurrentMana, 100d, 126d);

        using var unequipRequest = new HttpRequestMessage(HttpMethod.Put, "/api/account/settings")
        {
            Content = JsonContent.Create(new
            {
                quality = "high",
                reducedMotion = false,
                mute = false,
                volume = 0.7,
                equippedCosmetics = new Dictionary<string, string>(),
            }),
        };
        unequipRequest.Headers.Add("Cookie", cookie);
        var unequipResponse = await http.SendAsync(unequipRequest);
        Assert.Equal(HttpStatusCode.OK, unequipResponse.StatusCode);

        var baseMana = await WaitForManaStateAsync(alice, state => state.MaxMana == 100);
        Assert.Equal(100d, baseMana.MaxMana);
        Assert.Equal(100d, baseMana.CurrentMana);
    }

    [Fact]
    public async Task ProtectionSpell_SetsShieldUntilTimer_AndTargetsCaster()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("ShieldCaster");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(alice.PlayerId)!;
        var protectionSpell = MagicCatalog.Spells.Single(spell => spell.SpellId == "protego_maxima");
        lock (player.Gate)
        {
            player.MagicItems.Add(protectionSpell.ItemId);
            player.ShieldUntilMs = 0;
        }

        var castAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = protectionSpell.SpellId,
            TargetPosition = new Vec2 { X = 944f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "cast-protection");
        var result = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "cast-protection");
        Assert.True(result.Success, $"{result.ErrorCode}: {result.Message}");

        var effect = await WaitForSpellEffectAsync(alice, e => e.SpellId == protectionSpell.SpellId);
        Assert.Equal(alice.PlayerId, effect.TargetPlayerId);
        Assert.Equal(protectionSpell.EffectKey, effect.EffectKey);

        lock (player.Gate)
        {
            Assert.True(player.ShieldUntilMs > castAt);
            Assert.True(player.ShieldUntilMs >= castAt + (long)Math.Ceiling(protectionSpell.DurationSeconds * 1000f));
        }
    }

    private static Task<ManaState> WaitForManaStateAsync(WsTestClient client, Func<ManaState, bool>? predicate = null)
    {
        var buffered = client.Skipped
            .Where(envelope => envelope.Type == MessageType.ManaState)
            .Select(envelope => ManaState.Parser.ParseFrom(envelope.Payload))
            .FirstOrDefault(predicate ?? (_ => true));
        return buffered is not null
            ? Task.FromResult(buffered)
            : client.WaitForAsync(MessageType.ManaState, ManaState.Parser, predicate);
    }

    private static Task<MagicState> WaitForMagicStateAsync(WsTestClient client, Func<MagicState, bool>? predicate = null)
    {
        var buffered = client.Skipped
            .Where(envelope => envelope.Type == MessageType.MagicState)
            .Select(envelope => MagicState.Parser.ParseFrom(envelope.Payload))
            .FirstOrDefault(predicate ?? (_ => true));
        return buffered is not null
            ? Task.FromResult(buffered)
            : client.WaitForAsync(MessageType.MagicState, MagicState.Parser, predicate);
    }

    private static void CollectEffectIds(WsTestClient client, HashSet<string> effectIds)
    {
        foreach (var envelope in client.Skipped.Where(candidate => candidate.Type == MessageType.SpellEffect))
        {
            effectIds.Add(SpellEffect.Parser.ParseFrom(envelope.Payload).EffectId);
        }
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

    private static void SetHealth(RealtimeServerFixture server, string playerId, double health)
    {
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException("Player not found.");
        lock (player.Gate)
        {
            player.HealthCurrent = health;
        }
    }

    [Fact]
    public async Task Meditation_WhenCompleted_RestoresHealthToExactMaximum()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Meditator");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(alice.PlayerId)!;
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (player.Gate)
        {
            player.HealthCurrent = 40d;
            player.MeditationHealthAtStart = 40d;
            player.MeditationManaAtStart = player.ManaCurrent;
            player.MeditationOrigin = player.Position;
            player.MeditationEndsAtMs = nowMs + 330;
            player.MeditationStartedAtMs = nowMs - 29_670;
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            lock (player.Gate)
            {
                if (player.MeditationStartedAtMs < 0)
                {
                    break;
                }
            }

            await Task.Delay(20);
        }

        lock (player.Gate)
        {
            Assert.Equal(-1, player.MeditationStartedAtMs);
            Assert.Equal(player.HealthMax, player.HealthCurrent);
        }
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
