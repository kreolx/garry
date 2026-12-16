import Phaser from 'phaser';
import { ATLAS_KEY, buildWinterAtlas } from '../art/atlas';
import { HAT_COLORS, ROBE_COLORS, SCARF_COLORS } from '../game/cosmetics';

export class BootScene extends Phaser.Scene {
  constructor() {
    super('BootScene');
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

    this.scene.start('WorldScene');
  }
}
