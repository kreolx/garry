import { describe, expect, it } from 'vitest';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { ENEMY_DEFINITIONS, enemyTextureKey, resolveEnemyDefinition } from './enemies';

describe('enemy definitions', () => {
  it('covers every documented creature with unique assets', () => {
    expect(ENEMY_DEFINITIONS).toHaveLength(21);
    expect(new Set(ENEMY_DEFINITIONS.map((enemy) => enemy.kind)).size).toBe(21);
    expect(new Set(ENEMY_DEFINITIONS.map((enemy) => enemy.assetSlug)).size).toBe(21);
    expect(ENEMY_DEFINITIONS.filter((enemy) => enemy.boss)).toHaveLength(5);
  });

  it('uses the requested kind for textures and display metadata', () => {
    const ghost = resolveEnemyDefinition('ruined_tower_ghost');
    expect(ghost.displayName).toBe('Призрак разрушенной башни');
    expect(enemyTextureKey(ghost.kind, 'up', 'death')).toBe('ruined-tower-ghost-up-death');
  });

  it('ships eight 96x96 frames for every direction and action', () => {
    for (const enemy of ENEMY_DEFINITIONS) {
      for (const direction of ['left', 'right', 'up', 'down']) {
        for (const action of ['idle', 'walk', 'attack', 'death']) {
          const file = path.resolve('public', 'enemies', enemy.assetSlug, direction, `${action}.png`);
          expect(existsSync(file), file).toBe(true);
          const png = readFileSync(file);
          expect(png.readUInt32BE(16), file).toBe(96 * 8);
          expect(png.readUInt32BE(20), file).toBe(96);
        }
      }
    }
  });
});
