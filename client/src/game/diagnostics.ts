import { realtimeClient } from '../net/connection';
import { worldStore } from './worldStore';

let sceneDiagnosticsProvider: (() => Record<string, unknown>) | null = null;

export function registerSceneDiagnosticsProvider(provider: (() => Record<string, unknown>) | null): void {
  sceneDiagnosticsProvider = provider;
}

function parseJson(raw: string | undefined): unknown {
  if (!raw) return null;
  try {
    return JSON.parse(raw) as unknown;
  } catch {
    return null;
  }
}

export function getDiagnostics() {
  const predicted = realtimeClient.predictor.predictedPosition;
  const render = realtimeClient.predictor.renderPosition;
  const minigame = worldStore.minigame;
  const self = worldStore.selfState;
  const manaView = worldStore.getManaView();
  const latestFrame = realtimeClient.interpolator.latestSnapshot(performance.now());

  return {
    status: worldStore.status,
    statusMessage: worldStore.statusMessage,
    playerId: worldStore.playerId,
    displayName: worldStore.displayName,
    instance: worldStore.instance
      ? {
          districtId: worldStore.instance.districtId,
          instanceId: worldStore.instance.instanceId,
          originChunkX: worldStore.instance.originChunkX,
          originChunkY: worldStore.instance.originChunkY,
          worldSeed: worldStore.instance.worldSeed.toString(),
          generatorVersion: worldStore.instance.generatorVersion,
        }
      : null,
    serverTick: worldStore.serverTick.toString(),
    latencyMs: worldStore.latencyMs,
    self: {
      serverPosition: { x: self?.position?.x ?? 0, y: self?.position?.y ?? 0 },
      predictedPosition: { x: predicted.x, y: predicted.y },
      renderPosition: { x: render.x, y: render.y },
      interiorId: worldStore.interiorId,
      seatId: worldStore.seatId,
      direction: self?.direction ?? 0,
      moving: self?.moving ?? false,
      snowballHits: (self?.snowballHits ?? 0n).toString(),
      snowballsThrown: (self?.snowballsThrown ?? 0n).toString(),
      pendingInputs: realtimeClient.predictor.pendingCount,
      mana: manaView ? { currentMana: manaView.currentMana, maxMana: manaView.maxMana } : null,
      health: self && Number.isFinite(self.healthMax) && self.healthMax > 0
        ? { current: self.healthCurrent ?? 0, max: self.healthMax }
        : null,
    },
    players: Array.from(worldStore.players.values()).map((p) => ({
      playerId: p.playerId,
      displayName: p.displayName,
      x: p.x,
      y: p.y,
      interiorId: p.interiorId,
      seatId: p.seatId,
      moving: p.moving,
      snowballHits: p.snowballHits.toString(),
      snowballsThrown: p.snowballsThrown.toString(),
      manaCurrent: p.manaCurrent,
      manaMax: p.manaMax,
      healthCurrent: p.healthCurrent ?? 0,
      healthMax: p.healthMax ?? 0,
    })),
    enemies: Array.from(worldStore.enemies.values()).map((enemy) => ({
      enemyId: enemy.enemyId,
      kind: enemy.enemyKind,
      x: enemy.position?.x ?? 0,
      y: enemy.position?.y ?? 0,
      healthCurrent: enemy.healthCurrent,
      healthMax: enemy.healthMax,
      direction: enemy.direction,
      animation: enemy.animation,
      animationStartedServerTick: enemy.animationStartedServerTick.toString(),
    })),
    latestPlayers: latestFrame
      ? Array.from(latestFrame.players.values()).map((p) => ({
          playerId: p.playerId,
          displayName: p.displayName,
          x: p.position?.x ?? 0,
          y: p.position?.y ?? 0,
          interiorId: p.interiorId,
          seatId: p.seatId,
          moving: p.moving,
          snowballHits: p.snowballHits.toString(),
          snowballsThrown: p.snowballsThrown.toString(),
          manaCurrent: p.manaCurrent,
          manaMax: p.manaMax,
          healthCurrent: p.healthCurrent ?? 0,
          healthMax: p.healthMax ?? 0,
        }))
      : [],
    snowballs: Array.from(worldStore.snowballs.values()).map((s) => ({
      snowballId: s.snowballId,
      ownerPlayerId: s.ownerPlayerId,
      x: s.x,
      y: s.y,
    })),
    chunks: {
      ...realtimeClient.chunkCache.stats(),
      keys: realtimeClient.chunkCache.keys(),
    },
    interiors: Array.from(worldStore.interiors.keys()),
    wallet: worldStore.wallet
      ? {
          galleons: worldStore.wallet.galleons.toString(),
          tickets: worldStore.wallet.tickets.toString(),
          version: worldStore.wallet.version.toString(),
        }
      : null,
    catalog: worldStore.catalog.map((item) => ({
      itemId: item.itemId,
      priceGalleons: item.priceGalleons.toString(),
    })),
    magic: worldStore.magic ? {
      activeWandId: worldStore.magic.activeWandId,
      selectedSpellId: worldStore.selectedSpellId,
      learnedSpells: worldStore.magic.spells.filter((spell) => spell.learned).map((spell) => spell.spellId),
      spellCount: worldStore.magic.spells.length,
    } : null,
    spellEffects: Array.from(worldStore.spellEffects.values()).map((effect) => ({
      effectId: effect.effectId,
      spellId: effect.spellId,
      ownerPlayerId: effect.ownerPlayerId,
      targetPlayerId: effect.targetPlayerId,
      x: effect.position?.x ?? 0,
      y: effect.position?.y ?? 0,
    })),
    interactionTarget: worldStore.interactionTarget ? { ...worldStore.interactionTarget } : null,
    minigame: minigame
      ? {
          matchId: minigame.matchId,
          gameKind: minigame.gameKind,
          stateSeq: minigame.state?.stateSeq.toString() ?? '0',
          state: parseJson(minigame.state?.stateJson),
          end: minigame.end
            ? {
                reason: minigame.end.reason,
                result: parseJson(minigame.end.resultJson),
              }
            : null,
        }
      : null,
    duel: {
      challenge: worldStore.duelChallenge ? {
        challengeId: worldStore.duelChallenge.challengeId,
        challengerPlayerId: worldStore.duelChallenge.challengerPlayerId,
        challengerDisplayName: worldStore.duelChallenge.challengerDisplayName,
        expiresAtUnixMs: worldStore.duelChallenge.expiresAtUnixMs.toString(),
      } : null,
      active: worldStore.activeDuel ? {
        duelId: worldStore.activeDuel.duelId,
        opponentPlayerId: worldStore.activeDuel.opponentPlayerId,
        opponentDisplayName: worldStore.activeDuel.opponentDisplayName,
      } : null,
      leaderboard: worldStore.duelLeaderboard ? {
        self: worldStore.duelLeaderboard.self ? {
          playerId: worldStore.duelLeaderboard.self.playerId,
          displayName: worldStore.duelLeaderboard.self.displayName,
          rating: worldStore.duelLeaderboard.self.rating,
          wins: worldStore.duelLeaderboard.self.wins,
          losses: worldStore.duelLeaderboard.self.losses,
          rank: worldStore.duelLeaderboard.self.rank,
        } : null,
        topCount: worldStore.duelLeaderboard.top.length,
      } : null,
    },
    lastError: worldStore.lastError ? { ...worldStore.lastError } : null,
    scene: sceneDiagnosticsProvider?.() ?? null,
  };
}

export type HogsmeadeDiagnostics = ReturnType<typeof getDiagnostics>;
