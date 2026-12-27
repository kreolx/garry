import Phaser from 'phaser';
import {
  BuildingStyle,
  Direction,
  DoorDescriptor,
  EnemyAnimation,
  InteractionKind,
  NpcDescriptor,
  SeatDescriptor,
  SpellEffect,
} from '../generated/game';
import { CHUNK_SIZE_PX, MAX_DPR, TILE_SIZE_PX } from '../config';
import { ATLAS_KEY, WinterAtlas } from '../art/atlas';
import { resolveLocalAppearance, type ResolvedAppearance } from '../game/cosmetics';
import { chunkFromWorld, chunkKey, vec2OrZero } from '../game/math';
import { computeChunkBounds, resolveChunkRequestCenter, shouldSnapCamera, type CachedChunk, type SnowTileRef } from '../game/chunkCache';
import { isPlayableChunk } from '../game/worldTopology';
import { GUIDE_NPC, GUIDE_ROLE } from '../game/tutorial';
import { pickInteractionTarget, resolveBarInteraction } from '../game/interactions';
import { WORLD_FLAKE_DEPTH, WORLD_OVERLAY_DEPTH, worldDepth } from '../game/renderDepth';
import { ObjectPool } from '../game/pools';
import { GameInputController } from '../game/input';
import { FootstepController, footstepSurfaceAt } from '../game/footsteps';
import { estimateMana } from '../game/mana';
import { formatPlayerLabel } from '../game/progression';
import { enemyTextureKey, resolveEnemyDefinition } from '../game/enemies';
import {
  CONTENT_PRIORITY,
  enemySpriteSheetContent,
  heroSpriteSheetContent,
} from '../game/content';
import { hasLoadedHeroTexture, heroTextureKey, normalizeHeroBroom, normalizeHeroGender, normalizeHeroWand, resolveHeroAction, type HeroDirection, type HeroGender, type HeroLayer } from '../game/hero';
import {
  createBrowserProbeHost,
  parseRendererOverride,
  probeWebGLTextureSupport,
  resolveRendererDecision,
  SKIPPED_PROBE,
  type RendererDecision,
} from '../game/renderer';
import { worldStore } from '../game/worldStore';
import { realtimeClient } from '../net/connection';
import { AudioManager } from '../audio/audio';
import { ClientSettings, getEffectiveDpr } from '../settings';
import { createNpcView, destroyNpcView, NpcView, OutdoorRenderer, refreshNpcView, type FestiveEmitter } from './chunkRenderer';
import { GameContentLoader } from './GameContentLoader';
import { ForestStubRenderer } from './forestStubRenderer';
import { InteriorRenderer } from './interiorRenderer';
import { TwilightAtmosphere, TWILIGHT_BACKGROUND_COLOR } from './twilightAtmosphere';

const SHIELD_GLOW: Record<string, { frame: 'fx_glow_warm' | 'fx_glow_cool'; tint?: number }> = {
  shield_gold: { frame: 'fx_glow_warm' },
  shield_amber: { frame: 'fx_glow_warm', tint: 0xf59e0b },
  shield_green: { frame: 'fx_glow_cool', tint: 0x34d399 },
  shield_blue: { frame: 'fx_glow_cool' },
};

export interface InteractionTarget {
  type: 'door' | 'exit' | 'npc' | 'seat' | 'bar' | 'info' | 'player' | 'loot';
  id: string;
  label: string;
  x: number;
  y: number;
  npc?: NpcDescriptor;
  door?: DoorDescriptor;
  seat?: SeatDescriptor;
}

export interface WorldSceneHooks {
  isTouch: boolean;
  onReady?: (scene: WorldScene) => void;
  onInteractionTarget: (target: InteractionTarget | null) => void;
  onNpcDialogue: (npc: NpcDescriptor) => void;
  onEscape: () => void;
  onToggleMap: () => void;
  onToggleInventory: () => void;
  onToggleSpellbook: () => void;
}

export const RENDERER_INFO_REGISTRY_KEY = 'rendererInfo';

export interface RendererInfo {
  requested: RendererDecision['override'];
  decision: RendererDecision['type'];
  probeOk: boolean;
  probeReason: string;
  probeMaxTextureSize: number | null;
  fallback: boolean;
}

interface DesiredOutdoorNpc {
  descriptor: NpcDescriptor;
  chunkKey: string;
}

interface PlayerView {
  container: Phaser.GameObjects.Container;
  shadow: Phaser.GameObjects.Graphics;
  gender: HeroGender;
  baseLayer: Phaser.GameObjects.Sprite;
  robeLayer: Phaser.GameObjects.Sprite;
  hatLayer: Phaser.GameObjects.Sprite;
  wandLayer: Phaser.GameObjects.Sprite;
  broomLayer: Phaser.GameObjects.Sprite;
  nameText: Phaser.GameObjects.Text;
  hitsText: Phaser.GameObjects.Text;
  foam: Phaser.GameObjects.Image;
  scarf: Phaser.GameObjects.Image;
  manaGraphics: Phaser.GameObjects.Graphics;
  lastManaSignature: string;
  healthGraphics: Phaser.GameObjects.Graphics;
  lastHealthSignature: string;
  chargeGraphics: Phaser.GameObjects.Graphics;
  lastX: number;
  lastY: number;
}

interface EnemyView {
  container: Phaser.GameObjects.Container;
  shadow: Phaser.GameObjects.Graphics;
  sprite: Phaser.GameObjects.Sprite;
  healthGraphics: Phaser.GameObjects.Graphics;
  animationSignature: string;
  healthSignature: string;
  targetX: number;
  targetY: number;
}

interface SpellEffectView {
  container: Phaser.GameObjects.Container;
}

interface LootView {
  sprite: Phaser.GameObjects.Text;
  shadow: Phaser.GameObjects.Graphics;
}

interface Particle {
  sprite: Phaser.GameObjects.Image;
  active: boolean;
  vx: number;
  vy: number;
  life: number;
  maxLife: number;
  gravity: number;
  spin: number;
}

interface Flake {
  image: Phaser.GameObjects.Image;
  active: boolean;
  speed: number;
  sway: number;
  swayFreq: number;
  phase: number;
  baseAlpha: number;
}

const INTERACTION_RADIUS = 50;
const SEAT_RADIUS = 38;
const INTERIOR_CHUNK_RETRY_MS = 500;
const CHUNK_SYNC_INTERVAL_MS = 100;
const CHUNK_SYNC_MOVE_DISTANCE_PX = 64;
const OUTDOOR_NPC_CACHE_LIMIT = 48;
const OUTDOOR_NPC_FRAME_BUDGET_MS = 1.5;

export class WorldScene extends Phaser.Scene {
  private atlas!: WinterAtlas;
  private settings: ClientSettings;
  private audio: AudioManager;
  private hooks: WorldSceneHooks;
  private content!: GameContentLoader;

  private outdoor!: OutdoorRenderer;
  private forestStubs!: ForestStubRenderer;
  private interiorRenderer!: InteriorRenderer;
  private atmosphere!: TwilightAtmosphere;
  private inputController!: GameInputController;
  private readonly footsteps = new FootstepController();

  private readonly playerViews = new Map<string, PlayerView>();
  private readonly enemyViews = new Map<string, EnemyView>();
  private readonly heroAttackUntil = new Map<string, number>();
  private readonly outdoorNpcs = new Map<string, NpcView>();
  private tutorialNpc: NpcView | null = null;
  private tutorialNpcLeaving = false;
  private tutorialTween: Phaser.Tweens.Tween | null = null;
  private readonly outdoorNpcLastUsedAt = new Map<string, number>();
  private readonly desiredOutdoorNpcs = new Map<string, DesiredOutdoorNpc>();
  private readonly pendingOutdoorNpcs = new Set<string>();
  private outdoorNpcLruCounter = 0;
  private readonly snowballSprites = new Map<string, Phaser.GameObjects.Sprite>();
  private readonly previousSnowballPositions = new Map<string, { x: number; y: number }>();
  private readonly spellEffectViews = new Map<string, SpellEffectView>();
  private readonly lootViews = new Map<string, LootView>();

  private snowballPool!: ObjectPool<Phaser.GameObjects.Sprite>;
  private particles!: ObjectPool<Particle>;
  private flakes!: ObjectPool<Flake>;

  private aimRing!: Phaser.GameObjects.Image;
  private clearTile!: Phaser.GameObjects.Rectangle;
  private followTarget = { x: 0, y: 0 };
  private hasCameraTarget = false;
  private currentInteriorSize = { width: 0, height: 0 };
  private lastChunkSyncAt = 0;
  private lastChunkSyncX = Number.NaN;
  private lastChunkSyncY = Number.NaN;
  private lastInteriorChunkRequestAt = Number.NEGATIVE_INFINITY;
  private smokeAccumulator = 0;
  private smokeTick = 0;
  private festiveAccumulator = 0;
  private currentTarget: InteractionTarget | null = null;
  private foamUntil = 0;
  private cosmeticEffectKey = '';
  private cosmeticEffectUntil = 0;
  private cosmeticAccumulator = 0;
  private readonly unsubscribers: Array<() => void> = [];
  private desiredChunkKeys = new Set<string>();

  constructor(settings: ClientSettings, audio: AudioManager, hooks: WorldSceneHooks) {
    super('WorldScene');
    this.settings = settings;
    this.audio = audio;
    this.hooks = hooks;
  }

  create(): void {
    this.atlas = this.registry.get('winterAtlas') as WinterAtlas;
    this.cameras.main.setBackgroundColor(TWILIGHT_BACKGROUND_COLOR);
    this.cameras.main.setRoundPixels(true);

    this.content = new GameContentLoader(this);
    this.outdoor = new OutdoorRenderer(this, this.atlas, this.settings);
    this.forestStubs = new ForestStubRenderer(this, this.atlas);
    this.interiorRenderer = new InteriorRenderer(this, this.atlas, this.settings, this.content);
    this.atmosphere = new TwilightAtmosphere(this, () => this.settings);

    this.snowballPool = new ObjectPool<Phaser.GameObjects.Sprite>(
      () => {
        const sprite = this.add.sprite(0, 0, ATLAS_KEY, 'proj_snowball_0')
          .setOrigin(0.5)
          .setVisible(false)
          .setActive(false);
        return Object.assign(sprite, { active: false });
      },
      24,
      (sprite) => { sprite.setVisible(true).setActive(true); },
      (sprite) => { sprite.setVisible(false).setActive(false); sprite.stop(); },
    );

    this.particles = new ObjectPool<Particle>(
      () => {
        const sprite = this.add.image(0, 0, ATLAS_KEY, 'fx_sparkle').setVisible(false);
        return { sprite, active: false, vx: 0, vy: 0, life: 0, maxLife: 1, gravity: 0, spin: 0 };
      },
      this.settings.quality === 'low' ? 24 : 72,
      (p) => { p.sprite.setVisible(true); },
      (p) => { p.sprite.setVisible(false); },
    );

    this.flakes = new ObjectPool<Flake>(
      () => {
        const image = this.add.image(0, 0, ATLAS_KEY, 'fx_flake_1').setScrollFactor(0).setVisible(false);
        return { image, active: false, speed: 30, sway: 10, swayFreq: 0.001, phase: 0, baseAlpha: 0.7 };
      },
      0,
      (f) => { f.image.setVisible(true); },
      (f) => { f.image.setVisible(false); },
    );
    this.configureSnowfall();

    this.aimRing = this.add.image(0, 0, ATLAS_KEY, 'fx_aim_ring')
      .setDepth(WORLD_OVERLAY_DEPTH)
      .setVisible(false);
    this.clearTile = this.add.rectangle(0, 0, TILE_SIZE_PX - 2, TILE_SIZE_PX - 2)
      .setStrokeStyle(2, 0xfde68a, 0.8)
      .setFillStyle(0xfde68a, 0.15)
      .setDepth(WORLD_OVERLAY_DEPTH - 1)
      .setVisible(false);

    this.inputController = new GameInputController(this, {
      onEscape: () => this.hooks.onEscape(),
      onToggleMap: () => this.hooks.onToggleMap(),
      onToggleInventory: () => this.hooks.onToggleInventory(),
      onToggleSpellbook: () => this.hooks.onToggleSpellbook(),
      onToggleBroom: () => {
        const broomId = worldStore.selfState?.appearance?.broomId || worldStore.equippedCosmetics.broom_id;
        if (!normalizeHeroBroom(broomId)) {
          worldStore.emit('notice', { message: 'Сначала купите и наденьте метлу из магазина.', tone: 'warning' });
          return;
        }
        worldStore.setBroomActive(!worldStore.broomActive);
        worldStore.emit('notice', {
          message: worldStore.broomActive ? 'Метла включена: анимация полёта.' : 'Полёт на метле завершён.',
          tone: 'info',
        });
      },
      onInteract: () => this.performInteraction(),
      onSpellCast: () => {
        this.heroAttackUntil.set(worldStore.playerId, performance.now() + 800);
        this.audio.play('spell');
      },
    }, this.hooks.isTouch);

    this.unsubscribers.push(
      worldStore.on('snow', ({ chunkKeys, changes }) => {
        const now = realtimeClient.interpolator.estimateServerUnixMs();
        let tilesByKey: Map<string, readonly SnowTileRef[]> | null = null;
        if (changes) {
          tilesByKey = new Map();
          for (const change of changes) {
            tilesByKey.set(change.key, change.tiles);
          }
        }
        for (const key of chunkKeys) {
          const comma = key.indexOf(',');
          const entry = realtimeClient.chunkCache.peek(Number(key.slice(0, comma)), Number(key.slice(comma + 1)));
          if (entry) this.outdoor.refreshChunkSnow(entry, now, tilesByKey?.get(key));
        }
      }),
      worldStore.on('interior', ({ interiorId, interior }) => {
        if (interiorId && interior) {
          this.enterInterior(interior);
        } else if (!interiorId) {
          this.exitInterior();
        } else if (interiorId) {
          this.requestInteriorChunk();
        }
      }),
      worldStore.on('chunk', () => {
        // Newly arrived chunk descriptors should render on the next update,
        // not wait for the 100ms visible-chunk throttle.
        this.lastChunkSyncAt = 0;
        if (worldStore.interiorId && this.interiorRenderer.interiorId !== worldStore.interiorId) {
          const interior = worldStore.currentInterior ?? worldStore.interiors.get(worldStore.interiorId);
          if (interior) this.enterInterior(interior);
        }
      }),
      worldStore.on('hit', ({ playerId, hits }) => {
        const view = this.playerViews.get(playerId);
        if (view) {
          this.spawnBurst(view.container.x, view.container.y - 24, 'fx_star', 6, 70, 0.55, 60);
        }
        if (playerId === worldStore.playerId) {
          this.cameras.main.shake(120, 0.004);
          this.audio.play('impact', 0.9);
        } else {
          this.audio.play('hit', 0.6);
        }
        void hits;
      }),
      worldStore.on('spell-effect', (effect) => {
        if (Number(effect.expiresAtUnixMs) <= realtimeClient.interpolator.estimateServerUnixMs()) {
          return;
        }
        this.heroAttackUntil.set(effect.ownerPlayerId, performance.now() + 800);
        const pos = vec2OrZero(effect.position);
        const frame = effect.effectKey.startsWith('damage_') || effect.effectKey === 'confetti' || effect.effectKey === 'fireworks' ? 'fx_confetti'
          : effect.effectKey.startsWith('heal_') ? 'fx_sparkle'
            : effect.effectKey === 'snowflakes' || effect.effectKey === 'ice' ? 'fx_flake_2'
              : effect.effectKey === 'mist' ? 'fx_steam' : 'fx_sparkle';
        this.spawnBurst(pos.x, pos.y - 20, frame, Math.round(8 * effect.power), 65, 0.9, 30);
        if (effect.ownerPlayerId === worldStore.playerId) this.audio.play('consume', 0.65);
      }),
      worldStore.on('instance', () => {
        // District handoff / reconnect: drop desired bounds and sync on the next
        // update so placeholders appear immediately at the new location, while
        // the renderer retains and lazily evicts old views.
        this.desiredChunkKeys.clear();
        this.desiredOutdoorNpcs.clear();
        this.pendingOutdoorNpcs.clear();
        for (const view of this.outdoorNpcs.values()) {
          view.sprite.setVisible(false);
          view.label.setVisible(false);
        }
        this.lastChunkSyncAt = 0;
      }),
    );

    this.scale.on('resize', this.onResize, this);
    this.events.once('shutdown', this.cleanup, this);
    this.events.once('destroy', this.cleanup, this);

    this.onResize(this.scale.gameSize);
    this.syncInterior(performance.now());
    this.atmosphere.update(performance.now(), 0, Boolean(worldStore.interiorId));
    this.hooks.onReady?.(this);
  }

  update(time: number, deltaMs: number): void {
    const dt = Math.min(0.1, Math.max(0, deltaMs / 1000));
    const now = performance.now();

    this.inputController.update(time, deltaMs);

    if (!worldStore.interiorId) {
      const predictor = realtimeClient.predictor;
      const cam = this.cameras.main;
      const center = resolveChunkRequestCenter(
        predictor.renderPosition,
        { x: cam.worldView.centerX, y: cam.worldView.centerY },
        predictor.isInitialized,
      );
      const dx = center.x - this.lastChunkSyncX;
      const dy = center.y - this.lastChunkSyncY;
      const moved = realtimeClient.isConnected && (!Number.isFinite(dx) || !Number.isFinite(dy)
        || dx * dx + dy * dy > CHUNK_SYNC_MOVE_DISTANCE_PX * CHUNK_SYNC_MOVE_DISTANCE_PX);
      if (moved || now - this.lastChunkSyncAt > CHUNK_SYNC_INTERVAL_MS) {
        this.lastChunkSyncAt = now;
        this.syncVisibleChunks(now);
      }
    } else {
      this.syncInterior(now);
      this.interiorRenderer.update();
    }

    this.interpolatorSample(now);
    this.syncOutdoorNpcsProgress(now);
    this.renderPlayers(dt, now);
    this.renderEnemies(dt);
    this.renderLoot();
    this.renderSnowballs();
    this.renderSpellEffects();
    this.updateParticles(dt);
    this.updateSnowfall(dt, time);
    this.updateCosmeticEffects(dt, now);
    this.updateCameraAndTarget(now);
    this.updateAmbientSmoke(dt);
    this.updateAmbientFestive(dt, time);
    this.atmosphere.update(time, dt, Boolean(worldStore.interiorId));

    const predictor = realtimeClient.predictor;
    const cam = this.cameras.main;
    const focus = resolveChunkRequestCenter(
      predictor.renderPosition,
      { x: cam.worldView.centerX, y: cam.worldView.centerY },
      predictor.isInitialized,
    );
    this.outdoor.update(now, focus.x, focus.y);
  }

  getInputController(): GameInputController {
    return this.inputController;
  }

  getSceneDiagnostics(): Record<string, unknown> {
    const cam = this.cameras?.main;
    const pointer = this.input?.activePointer;
    const rendererInfo = this.registry?.get(RENDERER_INFO_REGISTRY_KEY) as RendererInfo | undefined;
    const renderer = this.game?.renderer;
    const liveRendererType = renderer?.type;
    const rendererType = liveRendererType === Phaser.WEBGL
      ? 'webgl'
      : liveRendererType === Phaser.CANVAS
        ? 'canvas'
        : `unknown-${liveRendererType ?? 'none'}`;
    let liveMaxTextureSize: number | null = null;
    if (renderer instanceof Phaser.Renderer.WebGL.WebGLRenderer) {
      try {
        const measured = renderer.gl.getParameter(renderer.gl.MAX_TEXTURE_SIZE);
        liveMaxTextureSize = typeof measured === 'number' && Number.isFinite(measured) ? measured : null;
      } catch {
        liveMaxTextureSize = null;
      }
    }
    return {
      renderer: {
        type: rendererType,
        maxTextureSize: rendererType === 'webgl' ? liveMaxTextureSize : null,
        probeMaxTextureSize: rendererInfo?.probeMaxTextureSize ?? null,
        requested: rendererInfo?.requested ?? 'auto',
        probe: rendererInfo ? { ok: rendererInfo.probeOk, reason: rendererInfo.probeReason } : null,
        fallback: rendererInfo?.fallback ?? false,
      },
      camera: {
        scrollX: cam?.scrollX ?? 0,
        scrollY: cam?.scrollY ?? 0,
        zoom: cam?.zoom ?? 1,
        width: cam?.width ?? 0,
        height: cam?.height ?? 0,
      },
      atmosphere: this.atmosphere ? this.atmosphere.getDiagnostics() : null,
      content: this.content?.getDiagnostics() ?? null,
      pointer: pointer
        ? { x: pointer.x, y: pointer.y, worldX: pointer.worldX, worldY: pointer.worldY }
        : null,
      aim: this.inputController ? { ...this.inputController.aim } : null,
      input: this.inputController?.getDiagnostics() ?? null,
      visibility: typeof document !== 'undefined' ? document.visibilityState : 'unknown',
      manaBars: Array.from(this.playerViews.entries()).map(([playerId, view]) => ({
        playerId,
        visible: view.manaGraphics.visible,
      })),
      heroPlayers: Array.from(this.playerViews.entries()).map(([playerId, view]) => ({
        playerId,
        baseTexture: view.baseLayer.texture.key,
        robeTexture: view.robeLayer.texture.key,
        hatTexture: view.hatLayer.texture.key,
        wandTexture: view.wandLayer.texture.key,
        broomTexture: view.broomLayer.texture.key,
        broomVisible: view.broomLayer.visible,
        shadowVisible: view.shadow.visible,
        shadowAlpha: view.shadow.alpha,
        animation: view.baseLayer.anims.currentAnim?.key ?? '',
      })),
      broomActive: worldStore.broomActive,
    };
  }

  setInteractionEnabled(enabled: boolean): void {
    this.inputController.setEnabled(enabled);
  }

  applySettings(settings: ClientSettings): void {
    this.settings = settings;
    // Настройки аккаунта могут прийти раньше create(): сцена возьмёт их из this.settings.
    if (!this.outdoor) return;
    this.outdoor.setSettings(settings);
    this.configureSnowfall();
    this.atmosphere?.update(performance.now(), 0, Boolean(worldStore.interiorId));
    const dpr = getEffectiveDpr(settings.quality);
    for (const view of this.playerViews.values()) {
      view.nameText.setResolution(Math.min(MAX_DPR, dpr));
      view.hitsText.setResolution(Math.min(MAX_DPR, dpr));
    }
  }

  performInteraction(): void {
    const target = this.currentTarget;
    if (!target) return;
    if (!realtimeClient.isConnected && target.npc?.role !== GUIDE_ROLE) return;
    this.audio.unlock();
    switch (target.type) {
      case 'door':
        realtimeClient.sendEnterDoor(target.id);
        this.audio.play('door');
        break;
      case 'exit':
        realtimeClient.sendExitInterior();
        this.audio.play('door');
        break;
      case 'seat':
        if (worldStore.seatId) {
          realtimeClient.sendInteraction(worldStore.seatId, InteractionKind.STAND_UP);
        } else {
          realtimeClient.sendInteraction(target.id, InteractionKind.SIT);
        }
        break;
      case 'bar':
        realtimeClient.sendInteraction(target.id, InteractionKind.BUY_DRINK, 'butterbeer');
        break;
      case 'info':
        worldStore.emit('notice', { message: target.label, tone: 'info' });
        break;
      case 'npc':
        if (target.npc) {
          if (target.npc.role !== GUIDE_ROLE) {
            realtimeClient.sendInteraction(target.id, InteractionKind.TALK);
          }
          this.hooks.onNpcDialogue(target.npc);
        }
        break;
      case 'player':
        realtimeClient.sendInteraction(target.id, InteractionKind.DUEL_CHALLENGE);
        break;
      case 'loot':
        realtimeClient.sendInteraction(target.id, InteractionKind.PICKUP_LOOT);
        break;
    }
  }

  public spawnTutorialNpc(): void {
    if (this.tutorialNpc) return;
    this.tutorialNpcLeaving = false;
    const view = createNpcView(this, GUIDE_NPC, this.atlas, '', this.content);
    this.tutorialNpc = view;
    const visible = !worldStore.interiorId;
    view.sprite.setVisible(visible);
    view.label.setVisible(visible);
  }

  public completeTutorialNpc(): void {
    const view = this.tutorialNpc;
    if (!view || this.tutorialNpcLeaving) return;
    this.tutorialNpcLeaving = true;
    view.label.setVisible(false);

    const startX = view.sprite.x;
    const startY = view.sprite.y;
    let target: { x: number; y: number } | null = null;
    let bestDist = Number.POSITIVE_INFINITY;
    for (const key of this.desiredChunkKeys) {
      const comma = key.indexOf(',');
      const entry = realtimeClient.chunkCache.peek(Number(key.slice(0, comma)), Number(key.slice(comma + 1)));
      if (!entry) continue;
      for (const building of entry.descriptor.buildings) {
        if (building.style !== BuildingStyle.HOUSE || !building.footprint) continue;
        const cx = building.footprint.x + building.footprint.width / 2;
        const cy = building.footprint.y + building.footprint.height / 2;
        const dist = Math.hypot(cx - startX, cy - startY);
        if (dist < bestDist) {
          bestDist = dist;
          target = { x: cx, y: cy };
        }
      }
    }

    const finish = (): void => {
      this.tutorialTween = null;
      if (this.tutorialNpc === view) {
        destroyNpcView(this, view);
        this.tutorialNpc = null;
      }
      this.tutorialNpcLeaving = false;
    };

    if (!target) {
      this.tutorialTween = this.tweens.add({
        targets: view.sprite,
        alpha: 0,
        duration: 600,
        onComplete: finish,
      });
      return;
    }

    view.sprite.setFlipX(target.x < startX);
    this.tutorialTween = this.tweens.add({
      targets: view.sprite,
      x: target.x,
      y: target.y,
      duration: 1200,
      ease: 'Sine.easeInOut',
      onUpdate: () => {
        if (view.sprite.active) view.sprite.setDepth(worldDepth(view.sprite.y));
      },
      onComplete: finish,
    });
  }

  playConsumeEffect(effectKey: string, displayText: string, durationSeconds: number): void {
    worldStore.addEffect(effectKey, displayText, durationSeconds);
    this.cosmeticEffectKey = effectKey;
    this.cosmeticEffectUntil = performance.now() + Math.max(1, durationSeconds) * 1000;
    this.cosmeticAccumulator = 0;
    const pos = realtimeClient.predictor.renderPosition;
    if (effectKey === 'butterbeer_foam_moustache') {
      this.foamUntil = performance.now() + Math.max(1, durationSeconds) * 1000;
      this.spawnBurst(pos.x, pos.y - 28, 'fx_steam', 8, 30, 0.9, -20);
    } else if (effectKey === 'gift_confetti_burst') {
      this.spawnBurst(pos.x, pos.y - 20, 'fx_confetti', 18, 110, 1.2, 120);
    } else {
      this.spawnBurst(pos.x, pos.y - 24, 'fx_sparkle', 10, 50, 0.9, -10);
    }
    this.audio.play('consume');
  }

  private syncVisibleChunks(nowMs: number): void {
    const cam = this.cameras.main;
    const viewW = cam.worldView.width;
    const viewH = cam.worldView.height;
    const cameraCenter = { x: cam.worldView.centerX, y: cam.worldView.centerY };
    if (!Number.isFinite(cameraCenter.x) || !Number.isFinite(cameraCenter.y) || viewW <= 0 || viewH <= 0) return;

    // Prioritize requests around the predicted player position: after a handoff or
    // teleport the camera may still be lerping from the previous location.
    const predictor = realtimeClient.predictor;
    const requestCenter = resolveChunkRequestCenter(
      predictor.renderPosition,
      cameraCenter,
      predictor.isInitialized,
    );

    // Cosmetic forest ring beyond the playable grid; independent of chunk networking.
    this.forestStubs.sync(requestCenter.x, requestCenter.y, viewW, viewH);

    if (!realtimeClient.isConnected) return;

    realtimeClient.chunkCache.updateVisibleRequests(
      {
        centerX: requestCenter.x,
        centerY: requestCenter.y,
        viewWidth: viewW,
        viewHeight: viewH,
        nowMs,
        marginChunks: 2,
        maxInFlight: 8,
        worldMapOnly: true,
      },
      (cx, cy) => realtimeClient.sendChunkRequest(cx, cy),
    );

    // Both requests and desired render bounds follow the same player-centered
    // point: cam.worldView is only refreshed in preRender, so right after a
    // camera snap its center can still be the previous location for this frame.
    // Render bounds include every desired key (even uncached) so the renderer
    // can show lightweight placeholders while descriptors are in flight.
    const bounds = computeChunkBounds(requestCenter, viewW, viewH, 1);
    this.lastChunkSyncX = requestCenter.x;
    this.lastChunkSyncY = requestCenter.y;
    this.desiredChunkKeys.clear();
    const entries: CachedChunk[] = [];
    for (let cy = bounds.minChunkY; cy <= bounds.maxChunkY; cy += 1) {
      for (let cx = bounds.minChunkX; cx <= bounds.maxChunkX; cx += 1) {
        if (!isPlayableChunk(cx, cy)) continue;
        const key = chunkKey(cx, cy);
        this.desiredChunkKeys.add(key);
        const entry = realtimeClient.chunkCache.peek(cx, cy);
        if (entry) {
          entries.push(entry);
        }
      }
    }
    this.outdoor.syncChunks(entries, this.desiredChunkKeys, realtimeClient.interpolator.estimateServerUnixMs(nowMs));
    this.syncOutdoorNpcs(entries);
  }

  private syncOutdoorNpcs(entries: readonly CachedChunk[]): void {
    const nextDesired = new Map<string, DesiredOutdoorNpc>();
    for (const entry of entries) {
      if (!this.desiredChunkKeys.has(entry.key)) continue;
      for (const npc of entry.descriptor.npcs) {
        nextDesired.set(npc.npcId, { descriptor: npc, chunkKey: entry.key });
      }
    }

    this.desiredOutdoorNpcs.clear();
    this.pendingOutdoorNpcs.clear();
    for (const [npcId, desired] of nextDesired) {
      this.desiredOutdoorNpcs.set(npcId, desired);
      this.outdoorNpcLastUsedAt.set(npcId, ++this.outdoorNpcLruCounter);

      const existing = this.outdoorNpcs.get(npcId);
      if (!existing) {
        this.pendingOutdoorNpcs.add(npcId);
        continue;
      }
      if (!isSameNpcDescriptor(existing.descriptor, desired.descriptor)) {
        // Hide stale views immediately; refresh happens in the budgeted progress step.
        existing.sprite.setVisible(false);
        existing.label.setVisible(false);
        this.pendingOutdoorNpcs.add(npcId);
      } else {
        existing.descriptor = desired.descriptor;
      }
    }

    this.updateOutdoorNpcVisibility();
  }

  private syncOutdoorNpcsProgress(now: number): void {
    void now;
    for (const [npcId, view] of this.outdoorNpcs) {
      if (this.desiredOutdoorNpcs.has(npcId)) refreshNpcView(this, view, this.content);
    }
    if (this.tutorialNpc) refreshNpcView(this, this.tutorialNpc, this.content);
    const deadline = performance.now() + OUTDOOR_NPC_FRAME_BUDGET_MS;
    this.updateOutdoorNpcVisibility();

    if (!worldStore.interiorId && this.pendingOutdoorNpcs.size > 0) {
      const predictor = realtimeClient.predictor;
      const cam = this.cameras.main;
      const focus = resolveChunkRequestCenter(
        predictor.renderPosition,
        { x: cam.worldView.centerX, y: cam.worldView.centerY },
        predictor.isInitialized,
      );

      let bestId: string | null = null;
      let bestDescriptor: NpcDescriptor | null = null;
      let bestDistSq = Number.POSITIVE_INFINITY;

      for (const npcId of this.pendingOutdoorNpcs) {
        const desired = this.desiredOutdoorNpcs.get(npcId);
        if (!desired || !this.isOutdoorChunkReady(desired.chunkKey)) continue;
        const pos = vec2OrZero(desired.descriptor.position);
        const dx = pos.x - focus.x;
        const dy = pos.y - focus.y;
        const distSq = dx * dx + dy * dy;
        if (distSq < bestDistSq) {
          bestDistSq = distSq;
          bestId = npcId;
          bestDescriptor = desired.descriptor;
        }
      }

      // Create or refresh at most one NPC per frame so canvas/texture work stays off the hot path.
      if (bestId !== null && bestDescriptor && performance.now() <= deadline) {
        const existing = this.outdoorNpcs.get(bestId);
        if (existing) {
          this.updateNpcViewInPlace(existing, bestDescriptor);
          existing.sprite.setVisible(true);
          existing.label.setVisible(true);
        } else {
          this.outdoorNpcs.set(bestId, createNpcView(this, bestDescriptor, this.atlas, '', this.content));
        }
        this.outdoorNpcLastUsedAt.set(bestId, ++this.outdoorNpcLruCounter);
        this.pendingOutdoorNpcs.delete(bestId);
      }
    }

    if (this.outdoorNpcs.size > OUTDOOR_NPC_CACHE_LIMIT && performance.now() <= deadline) {
      this.evictOldestHiddenNpcView();
    }
  }

  private updateOutdoorNpcVisibility(): void {
    const indoors = Boolean(worldStore.interiorId);
    for (const [npcId, view] of this.outdoorNpcs) {
      const desired = this.desiredOutdoorNpcs.get(npcId);
      const show = !indoors
        && !this.pendingOutdoorNpcs.has(npcId)
        && desired !== undefined
        && this.isOutdoorChunkReady(desired.chunkKey);
      if (view.sprite.visible !== show) view.sprite.setVisible(show);
      if (view.label.visible !== show) view.label.setVisible(show);
    }
    const guide = this.tutorialNpc;
    if (guide) {
      const show = !indoors;
      if (guide.sprite.visible !== show) guide.sprite.setVisible(show);
      const showLabel = show && !this.tutorialNpcLeaving;
      if (guide.label.visible !== showLabel) guide.label.setVisible(showLabel);
    }
  }

  private isOutdoorChunkReady(key: string): boolean {
    const chunk = this.outdoor.activeViews.get(key);
    return Boolean(chunk && chunk.active && chunk.descriptor);
  }

  private updateNpcViewInPlace(view: NpcView, npc: NpcDescriptor): void {
    const pos = vec2OrZero(npc.position);
    view.descriptor = npc;
    view.interiorId = '';
    view.sprite.setPosition(pos.x, pos.y).setDepth(worldDepth(pos.y));
    refreshNpcView(this, view, this.content);
    view.label.setPosition(pos.x, pos.y - 66).setDepth(worldDepth(pos.y, 1));
    if (view.label.text !== npc.displayName) {
      view.label.setText(npc.displayName);
    }
  }

  private evictOldestHiddenNpcView(): void {
    let oldestId: string | null = null;
    let oldestUsedAt = Number.POSITIVE_INFINITY;

    for (const [npcId, view] of this.outdoorNpcs) {
      if (this.desiredOutdoorNpcs.has(npcId) || view.sprite.visible || view.label.visible) continue;
      const usedAt = this.outdoorNpcLastUsedAt.get(npcId) ?? 0;
      if (usedAt < oldestUsedAt) {
        oldestUsedAt = usedAt;
        oldestId = npcId;
      }
    }

    if (!oldestId) return;
    const view = this.outdoorNpcs.get(oldestId);
    if (view) destroyNpcView(this, view);
    this.outdoorNpcs.delete(oldestId);
    this.outdoorNpcLastUsedAt.delete(oldestId);
  }

  private interpolatorSample(now: number): void {
    realtimeClient.interpolator.samplePlayers(now, worldStore.players);
    realtimeClient.interpolator.sampleSnowballs(now, worldStore.snowballs);
  }

  private renderPlayers(dt: number, now: number): void {
    const activeIds = new Set<string>();
    const selfPos = realtimeClient.predictor.updateVisual(dt);
    const localInterior = worldStore.interiorId;

    if (realtimeClient.predictor.isInitialized) {
      activeIds.add(worldStore.playerId);
      const selfState = worldStore.selfState;
      const selfVel = vec2OrZero(selfState?.velocity);
      const moving = Math.hypot(selfVel.x, selfVel.y) > 8
        || realtimeClient.predictor.hasPendingMovement;
      const facing = selfState && selfState.direction !== Direction.UNSPECIFIED
        ? selfState.direction
        : Direction.DOWN;
      const appearance = resolveLocalAppearance(worldStore.equippedCosmetics, selfState?.appearance ?? {});
      const manaView = worldStore.getManaView(now);
      const localLevel = worldStore.progression?.level ?? worldStore.selfState?.level ?? 0;
      this.updatePlayerView(
        worldStore.playerId,
        worldStore.displayName || 'Вы',
        localLevel,
        selfPos.x,
        selfPos.y,
        facing,
        moving && !worldStore.seatId,
        appearance,
        worldStore.magic?.activeWandId ?? selfState?.appearance?.wandId,
        normalizeHeroGender(selfState?.appearance?.modelId),
        selfState?.appearance?.broomId || worldStore.equippedCosmetics.broom_id,
        worldStore.seatId,
        Number(selfState?.snowballHits ?? 0n),
        localInterior,
        manaView?.currentMana ?? 0,
        manaView?.maxMana ?? 0,
        selfState?.healthCurrent ?? 100,
        selfState?.healthMax ?? 100,
        worldStore.broomActive,
        now,
      );
      const stepSurface = this.footsteps.update(
        selfPos,
        moving && !worldStore.seatId && !worldStore.broomActive && realtimeClient.isConnected,
        footstepSurfaceAt(selfPos.x, selfPos.y, localInterior),
      );
      if (stepSurface) this.audio.play(`step-${stepSurface}`, 0.8);
      this.followTarget.x = selfPos.x;
      this.followTarget.y = selfPos.y - 12;
    }

    for (const [id, player] of worldStore.players) {
      if (id === worldStore.playerId) continue;
      if ((player.interiorId || '') !== localInterior) continue;
      activeIds.add(id);
      const appearance = resolveLocalAppearance({}, {
        robeColor: player.robeColor,
        scarfColor: player.scarfColor,
        hatColor: player.hatColor,
        accessoryId: player.accessoryId,
        skinId: player.skinId,
      });
      const currentMana = estimateMana(
        player.manaCurrent,
        player.manaMax,
        player.manaRegenerationPercentPerMinute,
        now - player.manaUpdatedAtMs,
      );
      this.updatePlayerView(
        id,
        player.displayName,
        player.level ?? 0,
        player.x,
        player.y,
        player.direction,
        player.moving && !player.seatId,
        appearance,
        player.wandId,
        normalizeHeroGender(player.modelId),
        player.broomId,
        player.seatId,
        Number(player.snowballHits),
        player.interiorId,
        currentMana,
        player.manaMax,
        player.healthCurrent,
        player.healthMax,
        false,
        now,
      );
    }

    for (const [id, view] of this.playerViews) {
      if (!activeIds.has(id)) {
        view.container.destroy();
        this.playerViews.delete(id);
      }
    }
  }

  private updatePlayerView(
    id: string,
    name: string,
    level: number,
    x: number,
    y: number,
    direction: Direction,
    moving: boolean,
    appearance: ResolvedAppearance,
    wandId: string | undefined,
    gender: HeroGender,
    broomId: string | undefined,
    seatId: string,
    hits: number,
    interiorId: string,
    manaCurrent: number,
    manaMax: number,
    healthCurrent: number,
    healthMax: number,
    broomActive: boolean,
    nowMs: number,
  ): void {
    let view = this.playerViews.get(id);
    if (view && view.gender !== gender) {
      view.container.destroy();
      this.playerViews.delete(id);
      view = undefined;
    }
    if (!view) {
      const shadow = createGroundShadow(this, 52, 15);
      const createLayer = (frame: string) => this.add.sprite(0, 0, ATLAS_KEY, frame)
        .setOrigin(0.5, 0.82)
        .setScale(0.75);
      const baseLayer = createLayer(heroFallbackFrame('base', appearance.robeColor, 'down'));
      const robeLayer = createLayer(heroFallbackFrame('robe', appearance.robeColor, 'down'));
      const hatLayer = createLayer(heroFallbackFrame('hat', appearance.hatColor, 'down'));
      const wandLayer = createLayer('fx_sparkle').setVisible(false);
      const broomLayer = createLayer('fx_sparkle').setVisible(false);
      const resolution = Math.min(MAX_DPR, getEffectiveDpr(this.settings.quality));
      const label = formatPlayerLabel(name, level);
      const nameText = this.add.text(0, -78, label, {
        fontFamily: 'system-ui, sans-serif',
        fontSize: id === worldStore.playerId ? '11px' : '10px',
        color: id === worldStore.playerId ? '#fef3c7' : '#e2e8f0',
        stroke: '#0f172a',
        strokeThickness: 3,
      }).setOrigin(0.5, 1).setResolution(resolution);
      const hitsText = this.add.text(0, -96, '', {
        fontFamily: 'system-ui, sans-serif',
        fontSize: '10px',
        color: '#93c5fd',
        stroke: '#0f172a',
        strokeThickness: 3,
      }).setOrigin(0.5, 1).setResolution(resolution);
      const foam = this.add.image(2, -38, ATLAS_KEY, 'fx_foam_moustache').setVisible(false);
      const scarf = this.add.image(0, -32, ATLAS_KEY, 'acc_scarf_frost_knit').setVisible(false);
      const manaGraphics = this.add.graphics();
      const healthGraphics = this.add.graphics();
      const chargeGraphics = this.add.graphics();
      const container = this.add.container(x, y, [shadow, broomLayer, baseLayer, robeLayer, hatLayer, wandLayer, scarf, foam, nameText, hitsText, manaGraphics, healthGraphics, chargeGraphics]);
      view = {
        container,
        shadow,
        gender,
        baseLayer,
        robeLayer,
        hatLayer,
        wandLayer,
        broomLayer,
        nameText,
        hitsText,
        foam,
        scarf,
        manaGraphics,
        lastManaSignature: '',
        healthGraphics,
        lastHealthSignature: '',
        chargeGraphics,
        lastX: x,
        lastY: y,
      };
      this.playerViews.set(id, view);
    }

    view.container.setPosition(x, y).setDepth(worldDepth(y));
    const label = formatPlayerLabel(name, level);
    if (view.nameText.text !== label) view.nameText.setText(label);
    const hitLabel = hits > 0 ? `Снежки: ${hits}` : '';
    if (view.hitsText.text !== hitLabel) view.hitsText.setText(hitLabel);

    const hasMana = Number.isFinite(manaMax) && manaMax > 0;
    view.manaGraphics.setVisible(hasMana);
    if (hasMana) {
      const clamped = Math.min(manaMax, Math.max(0, Number.isFinite(manaCurrent) ? manaCurrent : 0));
      const percent = (clamped / manaMax) * 100;
      const low = percent > 0 && percent < 25;
      const signature = percent.toFixed(1);
      if (view.lastManaSignature !== signature) {
        view.lastManaSignature = signature;
        const g = view.manaGraphics;
        g.clear();
        g.fillStyle(0x0f172a, 0.82);
        g.fillRoundedRect(-28, -72, 56, 7, 3.5);
        g.lineStyle(1, 0x93c5fd, 0.55);
        g.strokeRoundedRect(-28, -72, 56, 7, 3.5);
        const fillWidth = 54 * (percent / 100);
        if (fillWidth > 0.5) {
          g.fillStyle(low ? 0xfbbf24 : 0x60a5fa, 1);
          g.fillRoundedRect(-27, -71, fillWidth, 5, 2.5);
        }
      }
    }

    const hasHealth = Number.isFinite(healthMax) && healthMax > 0;
    view.healthGraphics.setVisible(hasHealth);
    if (hasHealth) {
      const clamped = Math.min(healthMax, Math.max(0, Number.isFinite(healthCurrent) ? healthCurrent : 0));
      const percent = clamped / healthMax;
      const healthSignature = percent.toFixed(3);
      if (view.lastHealthSignature !== healthSignature) {
        view.lastHealthSignature = healthSignature;
        const g = view.healthGraphics;
        g.clear();
        g.fillStyle(0x0f172a, 0.82);
        g.fillRoundedRect(-28, -63, 56, 7, 3.5);
        g.lineStyle(1, 0x86efac, 0.45);
        g.strokeRoundedRect(-28, -63, 56, 7, 3.5);
        const fillWidth = 54 * percent;
        if (fillWidth > 0.5) {
          g.fillStyle(percent > 0.3 ? 0x22c55e : 0xfbbf24, 1);
          g.fillRoundedRect(-27, -62, fillWidth, 5, 2.5);
        }
      }
    }

    const meditating = id === worldStore.playerId && !this.settings.reducedMotion && this.isLocalPlayerMeditating();
    view.chargeGraphics.setVisible(meditating);
    if (meditating) {
      this.drawChargeShimmer(view.chargeGraphics, nowMs);
    } else {
      view.chargeGraphics.clear();
    }

    const { robeColor, hatColor } = appearance;
    const dirName = directionToName(direction);
    const wand = normalizeHeroWand(wandId);
    const broom = normalizeHeroBroom(broomId);
    const action = resolveHeroAction(
      healthCurrent,
      broomActive && Boolean(broom),
      (this.heroAttackUntil.get(id) ?? 0) > nowMs,
      moving && !seatId,
    );
    const layers: Array<{ sprite: Phaser.GameObjects.Sprite; layer: HeroLayer; variant: string }> = [
      { sprite: view.baseLayer, layer: 'base', variant: 'base' },
      { sprite: view.robeLayer, layer: 'robe', variant: robeColor },
      { sprite: view.hatLayer, layer: 'hat', variant: hatColor },
      { sprite: view.wandLayer, layer: 'wand', variant: wand },
    ];
    if (action === 'broom' && broom) {
      layers.push({ sprite: view.broomLayer, layer: 'broom', variant: broom });
    }
    const priority = id === worldStore.playerId ? CONTENT_PRIORITY.localHero : CONTENT_PRIORITY.remoteHero;
    for (const layer of layers) {
      const key = heroTextureKey(gender, layer.layer, layer.variant, dirName, action);
      this.content.ensure(heroSpriteSheetContent(
        gender,
        layer.layer,
        layer.variant,
        dirName,
        action,
        priority,
      ));
      if (this.anims.exists(key)) {
        layer.sprite.setVisible(true);
        if (layer.sprite.anims.currentAnim?.key !== key) layer.sprite.play(key);
      } else if (!hasLoadedHeroTexture(layer.sprite.texture.key)) {
        setHeroFallback(layer.sprite, layer.layer, layer.variant === 'base' ? robeColor : layer.variant, dirName, action === 'walk');
      }
    }
    const broomReady = action === 'broom' && Boolean(broom)
      && this.anims.exists(heroTextureKey(gender, 'broom', broom, dirName, action));
    view.broomLayer.setVisible(broomReady);
    if (action === 'broom') {
      view.shadow.setAlpha(0.38).setScale(1.15, 0.78).setPosition(0, 7);
    } else if (action === 'death') {
      view.shadow.setAlpha(0.45).setScale(1.3, 0.82).setPosition(0, 4);
    } else {
      view.shadow.setAlpha(1).setScale(1).setPosition(0, 4);
    }

    const hasFoam = id === worldStore.playerId && this.foamUntil > performance.now();
    view.foam.setVisible(hasFoam && !worldStore.seatId);
    const hasFrostScarf = appearance.accessoryId === 'scarf_frost_knit';
    view.scarf.setVisible(hasFrostScarf && !seatId);
    void interiorId;
  }

  private isLocalPlayerMeditating(): boolean {
    for (const effect of worldStore.spellEffects.values()) {
      if (effect.effectKey === 'meditation' && effect.targetPlayerId === worldStore.playerId) {
        return true;
      }
    }
    return false;
  }

  private drawChargeShimmer(g: Phaser.GameObjects.Graphics, nowMs: number): void {
    g.clear();
    const phase = (nowMs % 1600) / 1600;
    const bandX = -28 + phase * 56;
    for (const barY of [-72, -63]) {
      g.fillStyle(0xfde68a, 0.12);
      g.fillRoundedRect(-28, barY, 56, 7, 3.5);
      g.fillStyle(0xffffff, 0.55);
      g.fillRoundedRect(bandX - 6, barY + 1, 12, 5, 2.5);
    }
  }

  private renderEnemies(dt: number): void {
    const activeIds = new Set<string>();
    const blend = 1 - Math.exp(-dt * 14);
    for (const [id, enemy] of worldStore.enemies) {
      if ((enemy.interiorId || '') !== worldStore.interiorId) continue;
      activeIds.add(id);
      const position = vec2OrZero(enemy.position);
      const definition = resolveEnemyDefinition(enemy.enemyKind);
      let view = this.enemyViews.get(id);
      if (!view) {
        const shadow = createGroundShadow(this, definition.boss ? 76 : 50, definition.boss ? 20 : 15);
        const sprite = this.add.sprite(0, 0, ATLAS_KEY, 'decor_snowman')
          .setOrigin(0.5, 0.82)
          .setScale(definition.scale);
        const nameText = this.add.text(0, definition.boss ? -82 : -66, definition.displayName, {
          fontFamily: 'system-ui, sans-serif',
          fontSize: '10px',
          color: '#fecaca',
          stroke: '#0f172a',
          strokeThickness: 3,
        }).setOrigin(0.5, 1).setResolution(Math.min(MAX_DPR, getEffectiveDpr(this.settings.quality)));
        const healthGraphics = this.add.graphics();
        const container = this.add.container(position.x, position.y, [shadow, sprite, nameText, healthGraphics]);
        view = {
          container,
          shadow,
          sprite,
          healthGraphics,
          animationSignature: '',
          healthSignature: '',
          targetX: position.x,
          targetY: position.y,
        };
        this.enemyViews.set(id, view);
      }

      view.targetX = position.x;
      view.targetY = position.y;
      const x = Phaser.Math.Linear(view.container.x, view.targetX, blend);
      const y = Phaser.Math.Linear(view.container.y, view.targetY, blend);
      view.container.setPosition(x, y).setDepth(worldDepth(y));
      const animation = enemy.animation === EnemyAnimation.ATTACK ? 'attack'
        : enemy.animation === EnemyAnimation.DEATH ? 'death'
          : enemy.animation === EnemyAnimation.WALK ? 'walk' : 'idle';
      const textureDirection = enemy.direction === Direction.UP ? 'up'
        : enemy.direction === Direction.DOWN ? 'down'
          : enemy.direction === Direction.RIGHT ? 'right' : 'left';
      const animationKey = enemyTextureKey(enemy.enemyKind, textureDirection, animation);
      this.content.ensure(enemySpriteSheetContent(enemy.enemyKind, textureDirection, animation));
      const signature = `${enemy.enemyKind}:${textureDirection}:${animation}:${enemy.animationStartedServerTick}`;
      if (this.anims.exists(animationKey) && view.animationSignature !== signature) {
        view.sprite.play(animationKey);
        view.animationSignature = signature;
        if (animation === 'attack') {
          this.audio.play('enemy-attack', definition.boss ? 1.15 : 0.85);
        }
      }

      if (animation === 'death') {
        view.shadow.setAlpha(0.4).setScale(1.3, 0.82);
      } else {
        view.shadow.setAlpha(1).setScale(1);
      }

      const current = Math.max(0, enemy.healthCurrent);
      const maximum = Math.max(1, enemy.healthMax);
      const percent = Math.min(1, current / maximum);
      const healthSignature = `${current}/${maximum}`;
      if (view.healthSignature !== healthSignature) {
        view.healthSignature = healthSignature;
        view.healthGraphics.clear();
        const healthY = definition.boss ? -74 : -58;
        view.healthGraphics.fillStyle(0x0f172a, 0.85);
        view.healthGraphics.fillRoundedRect(-27, healthY, 54, 7, 3);
        view.healthGraphics.fillStyle(percent > 0.3 ? 0xef4444 : 0xfbbf24, 1);
        if (percent > 0) view.healthGraphics.fillRoundedRect(-26, healthY + 1, 52 * percent, 5, 2);
      }
    }

    for (const [id, view] of this.enemyViews) {
      if (!activeIds.has(id)) {
        view.container.destroy();
        this.enemyViews.delete(id);
      }
    }
  }

  private renderLoot(): void {
    if (worldStore.interiorId) {
      for (const view of this.lootViews.values()) {
        view.sprite.destroy();
        view.shadow.destroy();
      }
      this.lootViews.clear();
      return;
    }

    const nowMs = performance.now();
    const activeIds = new Set<string>();
    for (const [lootId, loot] of worldStore.loot) {
      activeIds.add(lootId);
      const position = vec2OrZero(loot.position);
      let view = this.lootViews.get(lootId);
      if (!view) {
        const shadow = createGroundShadow(this, 28, 9);
        const sprite = this.add.text(position.x, position.y - 14, '', {
          fontFamily: 'system-ui, sans-serif',
          fontSize: '12px',
          stroke: '#0f172a',
          strokeThickness: 2,
        }).setOrigin(0.5, 1);
        view = { sprite, shadow };
        this.lootViews.set(lootId, view);
      }

      const icon = loot.lootKind === 'galleon' ? '🪙' : '🧪';
      if (view.sprite.text !== icon) view.sprite.setText(icon);
      const bob = this.settings.reducedMotion ? 0 : Math.sin(nowMs / 320 + lootId.length) * 2;
      view.shadow.setPosition(position.x, position.y).setDepth(worldDepth(position.y));
      view.sprite.setPosition(position.x, position.y - 14 + bob).setDepth(worldDepth(position.y, 1));
    }

    for (const [lootId, view] of this.lootViews) {
      if (!activeIds.has(lootId)) {
        view.sprite.destroy();
        view.shadow.destroy();
        this.lootViews.delete(lootId);
      }
    }
  }

  private renderSnowballs(): void {
    const currentInterior = worldStore.interiorId;
    const active = new Set<string>();
    for (const [id, ball] of worldStore.snowballs) {
      active.add(id);
      let sprite = this.snowballSprites.get(id);
      if (!sprite) {
        sprite = this.snowballPool.acquire();
        sprite.play('snowball_spin');
        this.snowballSprites.set(id, sprite);
      }
      const owner = worldStore.players.get(ball.ownerPlayerId);
      const ownerInterior = ball.ownerPlayerId === worldStore.playerId ? currentInterior : owner?.interiorId ?? '';
      const visible = ownerInterior === currentInterior;
      sprite.setVisible(visible);
      sprite.setPosition(ball.x, ball.y - 14).setDepth(worldDepth(ball.y, 200));
      this.previousSnowballPositions.set(id, { x: ball.x, y: ball.y });
    }

    for (const [id, sprite] of this.snowballSprites) {
      if (!active.has(id)) {
        const last = this.previousSnowballPositions.get(id);
        if (last && Math.hypot(last.x - this.followTarget.x, last.y - this.followTarget.y) < 600) {
          this.spawnBurst(last.x, last.y - 12, 'fx_puff_0', 1, 0, 0.35, 0);
        }
        this.previousSnowballPositions.delete(id);
        this.snowballSprites.delete(id);
        this.snowballPool.release(sprite);
      }
    }
  }

  private renderSpellEffects(): void {
    const nowUnixMs = realtimeClient.interpolator.estimateServerUnixMs();
    for (const [id, effect] of worldStore.spellEffects) {
      if (Number(effect.expiresAtUnixMs) <= nowUnixMs) {
        worldStore.spellEffects.delete(id);
        this.spellEffectViews.get(id)?.container.destroy();
        this.spellEffectViews.delete(id);
        continue;
      }

      let view = this.spellEffectViews.get(id);
      if (!view) {
        view = { container: this.createSpellEffectView(effect) };
        this.spellEffectViews.set(id, view);
      }

      let position = vec2OrZero(effect.position);
      if (effect.effectKey === 'light') {
        position = effect.ownerPlayerId === worldStore.playerId
          ? { ...realtimeClient.predictor.renderPosition }
          : worldStore.players.get(effect.ownerPlayerId) ?? position;
      } else if (effect.targetPlayerId) {
        const target = effect.targetPlayerId === worldStore.playerId
          ? realtimeClient.predictor.renderPosition
          : worldStore.players.get(effect.targetPlayerId);
        if (target) position = target;
      }
      view.container.setPosition(position.x, position.y).setDepth(worldDepth(position.y, 400));
      const remaining = Number(effect.expiresAtUnixMs) - nowUnixMs;
      view.container.setAlpha(remaining < 700 ? Math.max(0, remaining / 700) : 1);
    }

    for (const [id, view] of this.spellEffectViews) {
      if (!worldStore.spellEffects.has(id)) {
        view.container.destroy();
        this.spellEffectViews.delete(id);
      }
    }
  }

  private createSpellEffectView(effect: SpellEffect): Phaser.GameObjects.Container {
    if (effect.effectKey === 'snowman') {
      const snowman = this.add.image(0, 0, ATLAS_KEY, 'decor_snowman').setOrigin(0.5, 0.92);
      return this.add.container(0, 0, [snowman]);
    }

    const spell = worldStore.magic?.spells.find((candidate) => candidate.spellId === effect.spellId);
    const children: Phaser.GameObjects.GameObject[] = [];
    if (effect.effectKey === 'light') {
      const glow = this.add.image(0, -38, ATLAS_KEY, 'fx_glow_warm')
        .setScale(0.65 * Math.max(0.8, effect.power))
        .setBlendMode(Phaser.BlendModes.ADD)
        .setAlpha(0.85);
      children.push(glow);
    }
    if (effect.effectKey.startsWith('shield_')) {
      const config = SHIELD_GLOW[effect.effectKey] ?? { frame: 'fx_glow_warm' as const };
      const glow = this.add.image(0, -22, ATLAS_KEY, config.frame)
        .setScale(0.95)
        .setBlendMode(Phaser.BlendModes.ADD)
        .setAlpha(0.4);
      if (config.tint !== undefined) glow.setTint(config.tint);
      children.push(glow);
      if (!this.settings.reducedMotion) {
        this.tweens.add({
          targets: glow,
          alpha: 0.62,
          duration: 720,
          yoyo: true,
          repeat: -1,
          ease: 'Sine.easeInOut',
        });
      }
    }
    const icon = this.add.text(0, effect.effectKey === 'light' ? -44 : -24, spell?.iconKey ?? '✨', {
      fontFamily: 'system-ui, sans-serif',
      fontSize: `${Math.round(22 * Math.min(1.8, Math.max(0.8, effect.power)))}px`,
    }).setOrigin(0.5);
    if (effect.effectKey.startsWith('damage_')) {
      icon.setColor('#fca5a5');
    } else if (effect.effectKey.startsWith('heal_')) {
      icon.setColor('#86efac');
    }
    children.push(icon);
    const container = this.add.container(0, 0, children);
    if (!this.settings.reducedMotion) {
      this.tweens.add({ targets: icon, y: icon.y - 7, duration: 700, yoyo: true, repeat: -1 });
    }
    return container;
  }

  private syncInterior(now: number): void {
    const interiorId = worldStore.interiorId;
    if (!interiorId) return;

    const interior = worldStore.currentInterior ?? worldStore.interiors.get(interiorId);
    if (interior) {
      if (this.interiorRenderer.interiorId !== interiorId) {
        this.enterInterior(interior);
      }
      return;
    }

    // Snapshot may have arrived before Phaser registered store listeners (e.g. on
    // reload inside a building), or the initial request may have been dropped.
    if (now - this.lastInteriorChunkRequestAt >= INTERIOR_CHUNK_RETRY_MS) {
      this.requestInteriorChunk(now);
    }
  }

  private requestInteriorChunk(now = performance.now()): void {
    if (!worldStore.interiorId || !realtimeClient.isConnected || !realtimeClient.isWorldReady) return;
    // Indoors selfState.position is local to the interior, so this is normally (0, 0),
    // which the server resolves as an alias for the interior's owning building chunk.
    const spawn = worldStore.selfState?.position;
    const { chunkX, chunkY } = spawn ? chunkFromWorld(spawn.x, spawn.y) : { chunkX: 0, chunkY: 0 };
    if (realtimeClient.sendChunkRequest(chunkX, chunkY)) {
      this.lastInteriorChunkRequestAt = now;
    }
  }

  private enterInterior(interior: import('../generated/game').InteriorDescriptor): void {
    this.outdoor.setVisible(false);
    this.forestStubs.setVisible(false);
    for (const npc of this.outdoorNpcs.values()) {
      npc.sprite.setVisible(false);
      npc.label.setVisible(false);
    }
    if (this.tutorialNpc) {
      this.tutorialNpc.sprite.setVisible(false);
      this.tutorialNpc.label.setVisible(false);
    }
    const building = this.findBuildingStyle(interior.buildingId);
    const info = this.interiorRenderer.show(interior, building);
    this.currentInteriorSize = { width: info.width, height: info.height };
    const cam = this.cameras.main;
    cam.setBounds(0, 0, info.width, info.height);
    const spawn = vec2OrZero(interior.spawnPoint);
    if (!realtimeClient.predictor.isInitialized || !worldStore.selfState) {
      realtimeClient.predictor.reset(spawn.x, spawn.y);
    }
    cam.centerOn(realtimeClient.predictor.renderPosition.x, realtimeClient.predictor.renderPosition.y);
    this.hasCameraTarget = true;
  }

  private exitInterior(): void {
    this.interiorRenderer.hide();
    this.currentInteriorSize = { width: 0, height: 0 };
    this.outdoor.setVisible(true);
    this.forestStubs.setVisible(true);
    this.updateOutdoorNpcVisibility();
    const cam = this.cameras.main;
    cam.setBounds(-10_000_000, -10_000_000, 20_000_000, 20_000_000);
    cam.centerOn(realtimeClient.predictor.renderPosition.x, realtimeClient.predictor.renderPosition.y);
    this.lastChunkSyncAt = 0;
  }

  private findBuildingStyle(buildingId: string): BuildingStyle {
    for (const view of this.outdoor.activeViews.values()) {
      const chunk = realtimeClient.chunkCache.peek(view.chunkX, view.chunkY);
      const found = chunk?.descriptor.buildings.find((b) => b.buildingId === buildingId);
      if (found) return found.style;
    }
    return BuildingStyle.INN;
  }

  private updateCameraAndTarget(now: number): void {
    const cam = this.cameras.main;
    const predictor = realtimeClient.predictor;
    const pos = predictor.renderPosition;
    const inInterior = Boolean(worldStore.interiorId);
    let cameraJustInitialized = false;

    if (inInterior && this.currentInteriorSize.width > 0) {
      const scaledW = this.currentInteriorSize.width * cam.zoom;
      const scaledH = this.currentInteriorSize.height * cam.zoom;
      if (scaledW <= cam.width && scaledH <= cam.height) {
        cam.useBounds = false;
        this.followTarget.x = this.currentInteriorSize.width / 2;
        this.followTarget.y = this.currentInteriorSize.height / 2;
      } else {
        cam.useBounds = true;
        this.followTarget.x = pos.x;
        this.followTarget.y = pos.y - 12;
      }
      if (!this.hasCameraTarget) {
        cam.centerOn(this.followTarget.x, this.followTarget.y);
        cam.startFollow(this.followTarget, true, 0.16, 0.16);
        this.hasCameraTarget = true;
        cameraJustInitialized = true;
      }
    } else if (!this.hasCameraTarget && predictor.isInitialized) {
      cam.centerOn(pos.x, pos.y - 12);
      cam.startFollow(this.followTarget, true, 0.14, 0.14);
      this.hasCameraTarget = true;
      cameraJustInitialized = true;
    }

    if (!cameraJustInitialized && this.hasCameraTarget && predictor.isInitialized
      && shouldSnapCamera({ x: cam.worldView.centerX, y: cam.worldView.centerY }, this.followTarget)) {
      // Teleport / district handoff: jump straight to the player rather than
      // lerping across the world, and refresh visible chunks immediately.
      cam.centerOn(this.followTarget.x, this.followTarget.y);
      if (!inInterior) {
        this.syncVisibleChunks(now);
        this.lastChunkSyncAt = now;
      }
    }

    const targetZoom = computeZoom(cam.width, cam.height, inInterior, this.currentInteriorSize);
    if (Math.abs(cam.zoom - targetZoom) > 0.01) {
      cam.setZoom(Phaser.Math.Linear(cam.zoom, targetZoom, 0.12));
    }

    const target = this.findInteractionTarget();
    if (target?.id !== this.currentTarget?.id || target?.type !== this.currentTarget?.type) {
      this.currentTarget = target;
      this.hooks.onInteractionTarget(target);
    }

    const aiming = this.inputController.aim.active && !worldStore.seatId && realtimeClient.isConnected;
    this.aimRing.setVisible(aiming && !this.inputController.isClearing);
    if (aiming) {
      this.aimRing.setPosition(this.inputController.aim.worldX, this.inputController.aim.worldY);
      this.aimRing.setRotation(now / 600);
    }

    const clearing = this.inputController.isClearing && !worldStore.interiorId;
    this.clearTile.setVisible(clearing);
    if (clearing) {
      const clearTarget = this.inputController.clearTargetWorld;
      if (clearTarget) {
        this.clearTile.setPosition(clearTarget.x, clearTarget.y);
      } else {
        const dir = worldStore.selfState?.direction ?? Direction.DOWN;
        const ox = dir === Direction.LEFT ? -1 : dir === Direction.RIGHT ? 1 : 0;
        const oy = dir === Direction.UP ? -1 : dir === Direction.DOWN ? 1 : 0;
        const tx = Math.floor((pos.x + ox * 24) / TILE_SIZE_PX) * TILE_SIZE_PX + TILE_SIZE_PX / 2;
        const ty = Math.floor((pos.y + oy * 24) / TILE_SIZE_PX) * TILE_SIZE_PX + TILE_SIZE_PX / 2;
        this.clearTile.setPosition(tx, ty);
      }
    }
  }

  private findInteractionTarget(): InteractionTarget | null {
    if (!realtimeClient.predictor.isInitialized) return null;
    const pos = realtimeClient.predictor.renderPosition;

    if (worldStore.seatId) {
      return { type: 'seat', id: worldStore.seatId, label: 'Встать', x: pos.x, y: pos.y };
    }

    if (worldStore.interiorId) {
      const interior = worldStore.currentInterior;
      if (!interior) return null;
      for (const exit of interior.exits) {
        const ep = vec2OrZero(exit.position);
        if (Math.hypot(ep.x - pos.x, ep.y - pos.y) <= INTERACTION_RADIUS + 8) {
          return { type: 'exit', id: exit.doorId, label: 'Выйти на улицу', x: ep.x, y: ep.y, door: exit };
        }
      }
      for (const npc of interior.npcs) {
        const np = vec2OrZero(npc.position);
        if (Math.hypot(np.x - pos.x, np.y - pos.y) <= INTERACTION_RADIUS) {
          return {
            type: 'npc',
            id: npc.npcId,
            label: npc.role === 'barkeeper' ? `${npc.displayName} (пиво / разговор)` : npc.role === 'spell_teacher' ? `Учиться: ${npc.displayName}` : `Поговорить: ${npc.displayName}`,
            x: np.x,
            y: np.y,
            npc,
          };
        }
      }
      for (const seat of interior.seats) {
        if (seat.occupiedByPlayerId && seat.occupiedByPlayerId !== worldStore.playerId) continue;
        const sp = vec2OrZero(seat.position);
        if (Math.hypot(sp.x - pos.x, sp.y - pos.y) <= SEAT_RADIUS) {
          return { type: 'seat', id: seat.seatId, label: 'Сесть за стол', x: sp.x, y: sp.y, seat };
        }
      }
      for (const decor of interior.decor) {
        if (decor.templateId !== 'bar_counter') continue;
        const dp = vec2OrZero(decor.position);
        if (Math.hypot(dp.x - pos.x, dp.y - pos.y) <= INTERACTION_RADIUS + 10) {
          const bar = resolveBarInteraction(pos, interior);
          return {
            type: bar.canBuy ? 'bar' : 'info',
            id: bar.canBuy && bar.npcId ? bar.npcId : decor.decorId,
            label: bar.label,
            x: dp.x,
            y: dp.y,
          };
        }
      }
      let bestPlayer: InteractionTarget | null = null;
      let bestPlayerDist = INTERACTION_RADIUS + 1;
      for (const [playerKey, player] of worldStore.players) {
        const playerId = player.playerId || playerKey;
        if (playerId === worldStore.playerId) continue;
        if ((player.interiorId || '') !== worldStore.interiorId) continue;
        const dist = Math.hypot(player.x - pos.x, player.y - pos.y);
        if (dist <= INTERACTION_RADIUS && dist < bestPlayerDist) {
          bestPlayerDist = dist;
          bestPlayer = {
            type: 'player',
            id: playerId,
            label: `Вызвать на дуэль: ${player.displayName}`,
            x: player.x,
            y: player.y,
          };
        }
      }
      return bestPlayer;
    }

    let bestDoor: InteractionTarget | null = null;
    let bestDoorDist = INTERACTION_RADIUS + 6;
    let bestNpc: InteractionTarget | null = null;
    let bestNpcDist = INTERACTION_RADIUS;

    for (const key of this.desiredChunkKeys) {
      const comma = key.indexOf(',');
      const entry = realtimeClient.chunkCache.peek(Number(key.slice(0, comma)), Number(key.slice(comma + 1)));
      if (!entry) continue;
      for (const door of entry.descriptor.doors) {
        if (!door.targetInteriorId) continue;
        const dp = vec2OrZero(door.position);
        const approach = door.approachTile;
        const ax = (approach?.x ?? 0) * TILE_SIZE_PX + TILE_SIZE_PX / 2;
        const ay = (approach?.y ?? 0) * TILE_SIZE_PX + TILE_SIZE_PX / 2;
        const dist = Math.min(Math.hypot(dp.x - pos.x, dp.y - pos.y), Math.hypot(ax - pos.x, ay - pos.y));
        if (dist < bestDoorDist) {
          bestDoorDist = dist;
          const building = entry.descriptor.buildings.find((b) => b.buildingId === door.buildingId);
          bestDoor = {
            type: 'door',
            id: door.doorId,
            label: `Войти: ${building?.displayName ?? 'здание'}`,
            x: dp.x,
            y: dp.y,
            door,
          };
        }
      }
    }

    for (const view of this.outdoorNpcs.values()) {
      if (!view.sprite.visible || !view.label.visible) continue;
      const np = vec2OrZero(view.descriptor.position);
      const dist = Math.hypot(np.x - pos.x, np.y - pos.y);
      if (dist < bestNpcDist) {
        bestNpcDist = dist;
        bestNpc = {
          type: 'npc',
          id: view.npcId,
          label: view.descriptor.role === 'spell_teacher' ? `Учиться: ${view.descriptor.displayName}` : `Поговорить: ${view.descriptor.displayName}`,
          x: np.x,
          y: np.y,
          npc: view.descriptor,
        };
      }
    }

    const guide = this.tutorialNpc;
    if (guide && guide.sprite.visible && guide.label.visible) {
      const gp = vec2OrZero(GUIDE_NPC.position);
      const dist = Math.hypot(gp.x - pos.x, gp.y - pos.y);
      if (dist < bestNpcDist) {
        bestNpcDist = dist;
        bestNpc = {
          type: 'npc',
          id: GUIDE_NPC.npcId,
          label: 'Поговорить: ' + GUIDE_NPC.displayName,
          x: gp.x,
          y: gp.y,
          npc: GUIDE_NPC,
        };
      }
    }

    let bestPlayer: InteractionTarget | null = null;
    let bestPlayerDist = INTERACTION_RADIUS + 1;
    for (const [playerKey, player] of worldStore.players) {
      const playerId = player.playerId || playerKey;
      if (playerId === worldStore.playerId) continue;
      if ((player.interiorId || '') !== '') continue;
      const dist = Math.hypot(player.x - pos.x, player.y - pos.y);
      if (dist <= INTERACTION_RADIUS && dist < bestPlayerDist) {
        bestPlayerDist = dist;
        bestPlayer = {
          type: 'player',
          id: playerId,
          label: `Вызвать на дуэль: ${player.displayName}`,
          x: player.x,
          y: player.y,
        };
      }
    }

    let bestLoot: InteractionTarget | null = null;
    let bestLootDist = INTERACTION_RADIUS;
    for (const loot of worldStore.loot.values()) {
      const lp = vec2OrZero(loot.position);
      const dist = Math.hypot(lp.x - pos.x, lp.y - pos.y);
      if (dist <= INTERACTION_RADIUS && dist < bestLootDist) {
        bestLootDist = dist;
        bestLoot = { type: 'loot', id: loot.lootId, label: 'Подобрать добычу (E)', x: lp.x, y: lp.y };
      }
    }

    const candidates: Array<{ target: InteractionTarget; dist: number }> = [];
    if (bestDoor) candidates.push({ target: bestDoor, dist: bestDoorDist });
    if (bestNpc) candidates.push({ target: bestNpc, dist: bestNpcDist });
    if (bestPlayer) candidates.push({ target: bestPlayer, dist: bestPlayerDist });
    if (bestLoot) candidates.push({ target: bestLoot, dist: bestLootDist });
    return pickInteractionTarget(candidates);
  }

  private spawnBurst(x: number, y: number, frame: string, count: number, speed: number, life: number, gravity: number): void {
    const budget = this.settings.quality === 'low' ? Math.ceil(count * 0.45) : count;
    for (let i = 0; i < budget; i += 1) {
      const particle = this.particles.acquire();
      const angle = Math.random() * Math.PI * 2;
      const velocity = speed * (0.4 + Math.random() * 0.8);
      particle.sprite.setTexture(ATLAS_KEY, frame);
      particle.sprite.setPosition(x, y).setDepth(worldDepth(y, 500)).setAlpha(1).setScale(0.8 + Math.random() * 0.6).setRotation(Math.random() * 3);
      particle.sprite.setTint(frame === 'fx_confetti' ? [0xec4899, 0xfbbf24, 0x60a5fa, 0x34d399][i % 4] : 0xffffff);
      particle.vx = Math.cos(angle) * velocity;
      particle.vy = Math.sin(angle) * velocity - (gravity > 0 ? 20 : 0);
      particle.life = life * (0.7 + Math.random() * 0.5);
      particle.maxLife = particle.life;
      particle.gravity = gravity;
      particle.spin = (Math.random() - 0.5) * 6;
    }
  }

  private updateParticles(dt: number): void {
    this.particles.forEachActive((p) => {
      p.life -= dt;
      if (p.life <= 0) {
        this.particles.release(p);
        return;
      }
      p.vy += p.gravity * dt;
      p.sprite.x += p.vx * dt;
      p.sprite.y += p.vy * dt;
      p.sprite.rotation += p.spin * dt;
      const t = p.life / p.maxLife;
      p.sprite.setAlpha(Math.min(1, t * 2));
      if (p.sprite.frame.name.startsWith('fx_puff')) {
        const frameIdx = Math.min(2, Math.floor((1 - t) * 3));
        p.sprite.setFrame(`fx_puff_${frameIdx}`);
      }
    });
  }

  private configureSnowfall(): void {
    this.flakes?.releaseAll();
    if (this.settings.reducedMotion) return;
    const count = this.settings.quality === 'low' ? 34 : 110;
    const { width, height } = this.scale;
    for (let i = 0; i < count; i += 1) {
      const flake = this.flakes.acquire();
      const sizeRoll = Math.random();
      const frame = sizeRoll > 0.82 ? 'fx_flake_2' : sizeRoll > 0.5 ? 'fx_flake_1' : 'fx_flake_0';
      flake.image.setFrame(frame);
      flake.image.setPosition(Math.random() * width, Math.random() * height);
      flake.baseAlpha = 0.35 + Math.random() * 0.55;
      flake.image.setAlpha(flake.baseAlpha);
      flake.image.setDepth(WORLD_FLAKE_DEPTH);
      flake.speed = 20 + Math.random() * 40;
      flake.sway = 8 + Math.random() * 20;
      flake.swayFreq = 0.0007 + Math.random() * 0.0008;
      flake.phase = Math.random() * Math.PI * 2;
    }
  }

  private updateSnowfall(dt: number, time: number): void {
    if (this.settings.reducedMotion) return;
    const indoors = Boolean(worldStore.interiorId);
    const { width, height } = this.scale;
    const wind = Math.sin(time / 1700) * 14 + Math.sin(time / 5300) * 9;
    this.flakes.forEachActive((flake) => {
      if (flake.image.visible === indoors) {
        flake.image.setVisible(!indoors);
      }
      if (indoors) return;
      flake.image.y += flake.speed * dt;
      flake.image.x += (Math.sin(time * flake.swayFreq + flake.phase) * flake.sway + wind) * dt;
      const twinkle = 0.82 + 0.18 * Math.sin(time / 650 + flake.phase * 1.3);
      flake.image.setAlpha(flake.baseAlpha * twinkle);
      if (flake.image.y > height + 8) {
        flake.image.y = -8;
        flake.image.x = Math.random() * width;
      } else if (flake.image.x < -10) {
        flake.image.x = width + 8;
      } else if (flake.image.x > width + 10) {
        flake.image.x = -8;
      }
    });
  }

  private updateCosmeticEffects(dt: number, now: number): void {
    if (!this.cosmeticEffectKey || now >= this.cosmeticEffectUntil) return;
    if (this.settings.reducedMotion) return;
    this.cosmeticAccumulator += dt;
    if (this.cosmeticAccumulator < 0.14) return;
    this.cosmeticAccumulator = 0;
    const pos = realtimeClient.predictor.renderPosition;
    if (this.cosmeticEffectKey === 'cocoa_steam_sparkle') {
      this.spawnBurst(pos.x + (Math.random() - 0.5) * 16, pos.y - 34, Math.random() > 0.5 ? 'fx_steam' : 'fx_sparkle', 1, 14, 0.9, -24);
    } else if (this.cosmeticEffectKey === 'gingerbread_crumb_trail') {
      this.spawnBurst(pos.x + (Math.random() - 0.5) * 12, pos.y - 6, 'fx_crumb', 2, 24, 0.7, 90);
    } else if (this.cosmeticEffectKey === 'butterbeer_foam_moustache') {
      this.spawnBurst(pos.x + 2, pos.y - 28, 'fx_sparkle', 1, 10, 0.6, -12);
    }
  }

  private updateAmbientSmoke(dt: number): void {
    if (this.settings.quality === 'low' || this.settings.reducedMotion || worldStore.interiorId) return;
    this.smokeAccumulator += dt;
    if (this.smokeAccumulator < 0.55) return;
    this.smokeAccumulator = 0;
    if (this.particles.activeCount >= 72) return;

    const cam = this.cameras.main;
    const viewLeft = cam.worldView.left;
    const viewRight = cam.worldView.right;
    const viewTop = cam.worldView.top;
    const viewBottom = cam.worldView.bottom;
    const predictorPos = realtimeClient.predictor.renderPosition;
    const focusX = Number.isFinite(predictorPos.x) ? predictorPos.x : cam.worldView.centerX;
    const focusY = Number.isFinite(predictorPos.y) ? predictorPos.y : cam.worldView.centerY;

    const candidates: Array<{ x: number; y: number; distSq: number }> = [];
    for (const view of this.outdoor.activeViews.values()) {
      if (!view.active) continue;
      for (const chimney of view.chimneys) {
        if (chimney.x < viewLeft - 40 || chimney.x > viewRight + 40) continue;
        if (chimney.y < viewTop - 80 || chimney.y > viewBottom + 80) continue;
        const dx = chimney.x - focusX;
        const dy = chimney.y - focusY;
        candidates.push({ x: chimney.x, y: chimney.y, distSq: dx * dx + dy * dy });
      }
    }
    if (candidates.length === 0) return;
    candidates.sort((a, b) => a.distSq - b.distSq);

    this.smokeTick += 1;
    let emitted = 0;
    for (let i = 0; i < candidates.length && emitted < 6; i += 1) {
      // Deterministic thinning keeps dense city skylines readable without particle bursts.
      if ((this.smokeTick + i) % 3 === 0) continue;
      if (this.particles.activeCount >= 72) break;
      const chimney = candidates[i];
      const p = this.particles.acquire();
      p.sprite.setTexture(ATLAS_KEY, Math.random() > 0.5 ? 'fx_smoke_0' : 'fx_smoke_1');
      p.sprite.clearTint();
      p.sprite.setPosition(chimney.x + (Math.random() - 0.5) * 4, chimney.y - 12);
      p.sprite.setDepth(worldDepth(chimney.y, 300)).setAlpha(0.55).setScale(0.8);
      p.vx = 8 + Math.random() * 8;
      p.vy = -18 - Math.random() * 10;
      p.life = 2.2;
      p.maxLife = 2.2;
      p.gravity = -2;
      p.spin = 0.4;
      emitted += 1;
    }
  }

  private updateAmbientFestive(dt: number, nowMs: number): void {
    if (this.settings.quality === 'low' || this.settings.reducedMotion || worldStore.interiorId) return;
    this.festiveAccumulator += dt;
    if (this.festiveAccumulator < 0.2) return;
    this.festiveAccumulator = 0;
    const activeLimit = 60;
    if (this.particles.activeCount >= activeLimit) return;

    const cam = this.cameras.main;
    const viewLeft = cam.worldView.left - 100;
    const viewRight = cam.worldView.right + 100;
    const viewTop = cam.worldView.top - 100;
    const viewBottom = cam.worldView.bottom + 100;
    const predictorPos = realtimeClient.predictor.renderPosition;
    const focusX = Number.isFinite(predictorPos.x) ? predictorPos.x : cam.worldView.centerX;
    const focusY = Number.isFinite(predictorPos.y) ? predictorPos.y : cam.worldView.centerY;

    const candidates: Array<{ emitter: FestiveEmitter; distSq: number }> = [];
    for (const view of this.outdoor.activeViews.values()) {
      if (!view.active) continue;
      for (const emitter of view.festiveEmitters) {
        if (emitter.x < viewLeft || emitter.x > viewRight || emitter.y < viewTop || emitter.y > viewBottom) continue;
        const dx = emitter.x - focusX;
        const dy = emitter.y - focusY;
        candidates.push({ emitter, distSq: dx * dx + dy * dy });
      }
    }
    if (candidates.length === 0) return;
    candidates.sort((a, b) => a.distSq - b.distSq);

    const budget = Math.min(3, candidates.length);
    for (let i = 0; i < budget; i += 1) {
      if (this.particles.activeCount >= activeLimit) break;
      this.spawnFestiveParticle(candidates[i].emitter, nowMs);
    }
  }

  private spawnFestiveParticle(emitter: FestiveEmitter, nowMs: number): void {
    const kind = emitter.kind;
    if (kind === 'ride' || kind === 'stall' || kind === 'lamp') {
      // Keep light-attached sparkles occasional rather than a continuous stream.
      if ((Math.floor(nowMs / 200) + Math.floor(emitter.phase * 10)) % 3 === 0) return;
    }
    const p = this.particles.acquire();
    const sprite = p.sprite;
    sprite.clearTint();

    switch (kind) {
      case 'tree': {
        const colors = [0xfde68a, 0xfca5a5, 0x86efac, 0xfbbf24];
        const x = emitter.x + (Math.random() - 0.5) * 48;
        const y = emitter.y + (Math.random() - 0.5) * 60;
        sprite.setTexture(ATLAS_KEY, Math.random() < 0.25 ? 'fx_star' : 'fx_sparkle');
        sprite.setPosition(x, y).setDepth(worldDepth(y, 400)).setAlpha(0.9)
          .setScale(0.32 + Math.random() * 0.32).setRotation(Math.random() * 3);
        sprite.setTint(colors[Math.floor(Math.random() * colors.length)]);
        p.vx = (Math.random() - 0.5) * 12;
        p.vy = 8 + Math.random() * 14;
        p.gravity = 4;
        p.spin = (Math.random() - 0.5) * 2;
        p.life = 1.2 + Math.random() * 0.6;
        p.maxLife = p.life;
        return;
      }
      case 'fountain': {
        const colors = [0xbfdbfe, 0xe0f2fe, 0xffffff];
        const x = emitter.x + (Math.random() - 0.5) * 54;
        const y = emitter.y + (Math.random() - 0.5) * 16;
        sprite.setTexture(ATLAS_KEY, 'fx_sparkle');
        sprite.setPosition(x, y).setDepth(worldDepth(y, 400)).setAlpha(0.6)
          .setScale(0.32 + Math.random() * 0.28).setRotation(Math.random() * 3);
        sprite.setTint(colors[Math.floor(Math.random() * colors.length)]);
        p.vx = (Math.random() - 0.5) * 14;
        p.vy = -25;
        p.gravity = 60;
        p.spin = (Math.random() - 0.5) * 2;
        p.life = 0.9 + Math.random() * 0.5;
        p.maxLife = p.life;
        return;
      }
      case 'rink': {
        const colors = [0xdbeafe, 0xe0f2fe, 0xbfdbfe];
        const x = emitter.x + (Math.random() - 0.5) * 140;
        const y = emitter.y + (Math.random() - 0.5) * 70;
        sprite.setTexture(ATLAS_KEY, Math.random() < 0.3 ? 'fx_sparkle' : 'fx_flake_1');
        sprite.setPosition(x, y).setDepth(worldDepth(y, 400)).setAlpha(0.55)
          .setScale(0.38 + Math.random() * 0.28).setRotation(Math.random() * 3);
        sprite.setTint(colors[Math.floor(Math.random() * colors.length)]);
        p.vx = (Math.random() - 0.5) * 8;
        p.vy = (Math.random() - 0.5) * 6;
        p.gravity = 0;
        p.spin = (Math.random() - 0.5) * 1.4;
        p.life = 1.2 + Math.random() * 0.6;
        p.maxLife = p.life;
        return;
      }
      default: {
        const colors = [0xfde68a, 0xfbbf24, 0xfef3c7];
        const spread = kind === 'lamp' ? 6 : kind === 'stall' ? 24 : 30;
        const x = emitter.x + (Math.random() - 0.5) * spread;
        const y = emitter.y + (Math.random() - 0.5) * spread;
        sprite.setTexture(ATLAS_KEY, 'fx_sparkle');
        sprite.setPosition(x, y).setDepth(worldDepth(y, 400)).setAlpha(0.82)
          .setScale(0.28 + Math.random() * 0.24).setRotation(Math.random() * 3);
        sprite.setTint(colors[Math.floor(Math.random() * colors.length)]);
        p.vx = (Math.random() - 0.5) * 8;
        p.vy = -(8 + Math.random() * 10);
        p.gravity = -2;
        p.spin = (Math.random() - 0.5) * 1.5;
        p.life = 1.0 + Math.random() * 0.6;
        p.maxLife = p.life;
        return;
      }
    }
  }

  private onResize(gameSize: Phaser.Structs.Size): void {
    const width = gameSize.width;
    const height = gameSize.height;
    const cam = this.cameras.main;
    cam.setViewport(0, 0, width, height);
    cam.setZoom(computeZoom(width, height, Boolean(worldStore.interiorId), this.currentInteriorSize));
    this.atmosphere?.resize(width, height);
    this.flakes?.forEachActive((flake) => {
      if (flake.image.x > width) flake.image.x = Math.random() * width;
      if (flake.image.y > height) flake.image.y = Math.random() * height;
    });
  }

  private cleanup(): void {
    for (const unsubscribe of this.unsubscribers) unsubscribe();
    this.unsubscribers.length = 0;
    this.scale.off('resize', this.onResize, this);
    this.inputController?.destroy();
    this.content?.destroy();
    this.outdoor?.destroy();
    this.forestStubs?.destroy();
    this.interiorRenderer?.destroy();
    this.atmosphere?.destroy();
    for (const view of this.playerViews.values()) view.container.destroy();
    this.playerViews.clear();
    for (const view of this.enemyViews.values()) view.container.destroy();
    this.enemyViews.clear();
    for (const npc of this.outdoorNpcs.values()) destroyNpcView(this, npc);
    this.outdoorNpcs.clear();
    if (this.tutorialTween) {
      this.tutorialTween.stop();
      this.tutorialTween = null;
    }
    if (this.tutorialNpc) {
      destroyNpcView(this, this.tutorialNpc);
      this.tutorialNpc = null;
    }
    this.tutorialNpcLeaving = false;
    this.outdoorNpcLastUsedAt.clear();
    this.desiredOutdoorNpcs.clear();
    this.pendingOutdoorNpcs.clear();
    for (const view of this.spellEffectViews.values()) view.container.destroy();
    this.spellEffectViews.clear();
    for (const view of this.lootViews.values()) {
      view.sprite.destroy();
      view.shadow.destroy();
    }
    this.lootViews.clear();
  }
}

function heroFallbackFrame(layer: HeroLayer, variant: string, direction: HeroDirection): string {
  const prefix = layer === 'hat' ? 'char_hat' : 'char_body';
  return `${prefix}_${variant}_${direction}_idle`;
}

function setHeroFallback(
  sprite: Phaser.GameObjects.Sprite,
  layer: HeroLayer,
  variant: string,
  direction: HeroDirection,
  walking: boolean,
): void {
  if (layer === 'wand' || layer === 'broom') {
    sprite.setVisible(false);
    return;
  }
  sprite.setVisible(true);
  const fallbackLayer = layer === 'hat' ? 'hat' : 'body';
  if (walking) {
    const key = `walk_${fallbackLayer}_${variant}_${direction}`;
    if (sprite.anims.currentAnim?.key !== key) sprite.play(key);
    return;
  }
  const frame = heroFallbackFrame(layer, variant, direction);
  if (sprite.texture.key !== ATLAS_KEY || sprite.frame.name !== frame) {
    sprite.stop();
    sprite.setTexture(ATLAS_KEY, frame);
  }
}

function createGroundShadow(scene: Phaser.Scene, width: number, height: number): Phaser.GameObjects.Graphics {
  const shadow = scene.add.graphics();
  shadow.setPosition(0, 4);
  shadow.fillStyle(0x0f172a, 0.045);
  shadow.fillEllipse(0, 0, width, height);
  shadow.fillStyle(0x0f172a, 0.065);
  shadow.fillEllipse(0, 0, width * 0.78, height * 0.72);
  shadow.fillStyle(0x0f172a, 0.09);
  shadow.fillEllipse(0, 0, width * 0.52, height * 0.44);
  return shadow;
}

function isSameNpcDescriptor(current: NpcDescriptor, next: NpcDescriptor): boolean {
  const currentPos = vec2OrZero(current.position);
  const nextPos = vec2OrZero(next.position);
  return currentPos.x === nextPos.x
    && currentPos.y === nextPos.y
    && current.displayName === next.displayName
    && current.role === next.role
    && current.facing === next.facing
    && current.gender === next.gender;
}

function directionToName(direction: Direction): 'down' | 'left' | 'right' | 'up' {
  switch (direction) {
    case Direction.LEFT: return 'left';
    case Direction.RIGHT: return 'right';
    case Direction.UP: return 'up';
    default: return 'down';
  }
}

function computeZoom(
  width: number,
  height: number,
  inInterior: boolean,
  interiorSize: { width: number; height: number },
): number {
  let zoom = Math.min(1.2, Math.max(0.72, Math.min(width / 960, height / 620)));
  if (inInterior && interiorSize.width > 0 && interiorSize.height > 0) {
    zoom = Math.min(2.0, Math.max(0.5, Math.min((width - 24) / interiorSize.width, (height - 24) / interiorSize.height)));
  }
  return Math.round(zoom * 100) / 100;
}

export function createPhaserGameConfig(
  parent: HTMLElement,
  settings: ClientSettings,
  scene: Phaser.Scene[],
): Phaser.Types.Core.GameConfig {
  const dpr = getEffectiveDpr(settings.quality);
  const rendererOverride = parseRendererOverride(
    typeof window !== 'undefined' ? new URLSearchParams(window.location.search).get('renderer') : null,
  );
  const rendererProbe = rendererOverride === 'auto'
    ? probeWebGLTextureSupport(CHUNK_SIZE_PX, createBrowserProbeHost())
    : SKIPPED_PROBE;
  const rendererDecision = resolveRendererDecision(rendererOverride, rendererProbe);
  const rendererInfo: RendererInfo = {
    requested: rendererDecision.override,
    decision: rendererDecision.type,
    probeOk: rendererDecision.probe.ok,
    probeReason: rendererDecision.probe.reason,
    probeMaxTextureSize: rendererDecision.probe.maxTextureSize,
    fallback: rendererDecision.fallback,
  };
  return {
    type: rendererDecision.type === 'canvas'
      ? Phaser.CANVAS
      : rendererDecision.type === 'webgl'
        ? Phaser.WEBGL
        : Phaser.AUTO,
    parent,
    width: parent.clientWidth || window.innerWidth,
    height: parent.clientHeight || window.innerHeight,
    backgroundColor: TWILIGHT_BACKGROUND_COLOR,
    pixelArt: true,
    roundPixels: true,
    antialias: false,
    disableContextMenu: true,
    render: {
      pixelArt: true,
      antialias: false,
      roundPixels: true,
    },
    scale: {
      mode: Phaser.Scale.RESIZE,
      autoCenter: Phaser.Scale.NO_CENTER,
      width: parent.clientWidth || window.innerWidth,
      height: parent.clientHeight || window.innerHeight,
    },
    fps: {
      target: 60,
      min: 30,
      smoothStep: true,
    },
    input: {
      activePointers: 3,
    },
    loader: {
      maxParallelDownloads: 4,
      maxRetries: 2,
      timeout: 12_000,
      imageLoadType: 'HTMLImageElement',
      crossOrigin: import.meta.env.VITE_CDN_URL ? 'anonymous' : undefined,
    },
    scene,
    callbacks: {
      postBoot: (game) => {
        game.registry.set(RENDERER_INFO_REGISTRY_KEY, rendererInfo);
        game.canvas.style.imageRendering = 'pixelated';
        game.canvas.style.touchAction = 'none';
        game.canvas.setAttribute('aria-label', 'Игровое поле Зимнего Хогсмида');
        if (dpr > 1) {
          game.canvas.dataset.dpr = String(dpr);
        }
      },
    },
  };
}

export { CHUNK_SIZE_PX };
