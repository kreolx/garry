import Phaser from 'phaser';
import { ATLAS_KEY, buildWinterAtlas, ROBE_PALETTES } from '../art/atlas';

export class BootScene extends Phaser.Scene {
  constructor() {
    super('BootScene');
  }

  create(): void {
    const atlas = buildWinterAtlas(this);
    this.registry.set('winterAtlas', atlas);

    const dirs = ['down', 'left', 'right', 'up'] as const;
    for (const robe of Object.keys(ROBE_PALETTES)) {
      for (const dir of dirs) {
        this.anims.create({
          key: `walk_${robe}_${dir}`,
          frames: [
            { key: ATLAS_KEY, frame: `char_${robe}_${dir}_walk0` },
            { key: ATLAS_KEY, frame: `char_${robe}_${dir}_idle` },
            { key: ATLAS_KEY, frame: `char_${robe}_${dir}_walk1` },
            { key: ATLAS_KEY, frame: `char_${robe}_${dir}_idle` },
          ],
          frameRate: 7,
          repeat: -1,
        });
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
