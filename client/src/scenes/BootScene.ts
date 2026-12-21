import Phaser from 'phaser';
import { ATLAS_KEY, buildWinterAtlas } from '../art/atlas';
import { HAT_COLORS, ROBE_COLORS, SCARF_COLORS } from '../game/cosmetics';
import { ENEMY_DEFINITIONS, enemyTextureKey } from '../game/enemies';
import { NPC_MODELS, npcAssetPath, npcModelTextureKey } from '../game/npcs';
import {
  HERO_ANIMATION_SETTINGS,
  HERO_DIRECTIONS,
  heroAssetPath,
  heroActionsForLayer,
  heroLayerVariants,
  heroTextureKey,
} from '../game/hero';

const CONTENT_RELOAD_KEY = 'hogsmeade.contentReloads';
const MAX_CONTENT_RELOADS = 3;

function scheduleContentReload(reason: string): void {
  let attempts = 0;
  try {
    attempts = Number.parseInt(sessionStorage.getItem(CONTENT_RELOAD_KEY) ?? '0', 10) || 0;
  } catch {
    // sessionStorage may be unavailable; fall through and reload once below.
  }
  if (attempts >= MAX_CONTENT_RELOADS) {
    console.error('[boot] giving up after repeated content load failures:', reason);
    return;
  }
  try {
    sessionStorage.setItem(CONTENT_RELOAD_KEY, String(attempts + 1));
  } catch {
    // ignore storage errors
  }
  console.warn(`[boot] content load failed, reloading (${attempts + 1}/${MAX_CONTENT_RELOADS}):`, reason);
  window.setTimeout(() => window.location.reload(), 250);
}

export class BootScene extends Phaser.Scene {
  constructor() {
    super('BootScene');
  }

  init(): void {
    this.load.on('loaderror', (file: Phaser.Loader.File) => {
      scheduleContentReload(file?.src ?? 'unknown asset');
    });
  }

  preload(): void {
    for (const enemy of ENEMY_DEFINITIONS) {
      for (const direction of ['left', 'right', 'up', 'down'] as const) {
        for (const action of ['idle', 'walk', 'attack', 'death'] as const) {
          this.load.spritesheet(
            enemyTextureKey(enemy.kind, direction, action),
            `/enemies/${enemy.assetSlug}/${direction}/${action}.png?v=${enemy.version}`,
            { frameWidth: 96, frameHeight: 96 },
          );
        }
      }
    }
    for (const model of NPC_MODELS) {
      for (const direction of HERO_DIRECTIONS) {
        this.load.spritesheet(
          npcModelTextureKey(model, direction),
          `${npcAssetPath(model, direction)}?v=1`,
          { frameWidth: 96, frameHeight: 96 },
        );
      }
    }
    for (const gender of ['female', 'male'] as const) {
      for (const layer of ['base', 'robe', 'hat', 'wand', 'broom'] as const) {
        for (const variant of heroLayerVariants(layer)) {
          for (const direction of HERO_DIRECTIONS) {
            for (const action of heroActionsForLayer(layer)) {
              this.load.spritesheet(
                heroTextureKey(gender, layer, variant, direction, action),
                `${heroAssetPath(gender, layer, variant, direction, action)}?v=10`,
                { frameWidth: 96, frameHeight: 96 },
              );
            }
          }
        }
      }
    }
  }

  create(): void {
    const atlas = buildWinterAtlas(this);
    this.registry.set('winterAtlas', atlas);

    const dirs = ['down', 'left', 'right', 'up'] as const;
    const layers: Array<[string, string, Record<string, unknown>]> = [
      ['body', 'char_body', ROBE_COLORS],
      ['scarf', 'char_scarf', SCARF_COLORS],
      ['hat', 'char_hat', HAT_COLORS],
    ];
    for (const [layer, framePrefix, colors] of layers) {
      for (const colorKey of Object.keys(colors)) {
        for (const dir of dirs) {
          this.anims.create({
            key: `walk_${layer}_${colorKey}_${dir}`,
            frames: [
              { key: ATLAS_KEY, frame: `${framePrefix}_${colorKey}_${dir}_walk0` },
              { key: ATLAS_KEY, frame: `${framePrefix}_${colorKey}_${dir}_idle` },
              { key: ATLAS_KEY, frame: `${framePrefix}_${colorKey}_${dir}_walk1` },
              { key: ATLAS_KEY, frame: `${framePrefix}_${colorKey}_${dir}_idle` },
            ],
            frameRate: 7,
            repeat: -1,
          });
        }
      }
    }

    this.anims.create({
      key: 'fire_anim',
      frames: [0, 1, 2].map((i) => ({ key: ATLAS_KEY, frame: `fire_${i}` })),
      frameRate: 8,
      repeat: -1,
    });

    this.anims.create({
      key: 'snowball_spin',
      frames: [0, 1, 2].map((i) => ({ key: ATLAS_KEY, frame: `proj_snowball_${i}` })),
      frameRate: 12,
      repeat: -1,
    });

    const enemyAnimations = [
      { action: 'idle', frameRate: 7, repeat: -1 },
      { action: 'walk', frameRate: 10, repeat: -1 },
      { action: 'attack', frameRate: 11, repeat: 0 },
      { action: 'death', frameRate: 7, repeat: 0 },
    ] as const;
    for (const enemy of ENEMY_DEFINITIONS) {
      for (const direction of ['left', 'right', 'up', 'down'] as const) {
        for (const animation of enemyAnimations) {
          const key = enemyTextureKey(enemy.kind, direction, animation.action);
          this.anims.create({
            key,
            frames: this.anims.generateFrameNumbers(key, { start: 0, end: 7 }),
            frameRate: animation.frameRate,
            repeat: animation.repeat,
          });
        }
      }
    }

    for (const model of NPC_MODELS) {
      for (const direction of HERO_DIRECTIONS) {
        const key = npcModelTextureKey(model, direction);
        this.anims.create({
          key,
          frames: this.anims.generateFrameNumbers(key, { start: 0, end: 7 }),
          frameRate: 6,
          repeat: -1,
        });
      }
    }

    for (const gender of ['female', 'male'] as const) {
      for (const layer of ['base', 'robe', 'hat', 'wand', 'broom'] as const) {
        for (const variant of heroLayerVariants(layer)) {
          for (const direction of HERO_DIRECTIONS) {
            for (const action of heroActionsForLayer(layer)) {
              const key = heroTextureKey(gender, layer, variant, direction, action);
              const settings = HERO_ANIMATION_SETTINGS[action];
              this.anims.create({
                key,
                frames: this.anims.generateFrameNumbers(key, { start: 0, end: 7 }),
                frameRate: settings.frameRate,
                repeat: settings.repeat,
              });
            }
          }
        }
      }
    }

    this.scene.start('WorldScene');
  }
}
