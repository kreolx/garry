export type EnemyDirection = 'left' | 'right' | 'up' | 'down';
export type EnemyAction = 'idle' | 'walk' | 'attack' | 'death';

export interface EnemyDefinition {
  kind: string;
  assetSlug: string;
  displayName: string;
  texturePrefix: string;
  version: number;
  scale: number;
  boss: boolean;
}

const definition = (
  kind: string,
  assetSlug: string,
  displayName: string,
  options: { boss?: boolean; texturePrefix?: string; version?: number } = {},
): EnemyDefinition => ({
  kind,
  assetSlug,
  displayName,
  texturePrefix: options.texturePrefix ?? assetSlug,
  version: options.version ?? 1,
  scale: options.boss ? 0.95 : 0.75,
  boss: options.boss ?? false,
});

export const ENEMY_DEFINITIONS = [
  definition('thorn_wolf', 'thorn-wolf', 'Шипастый волк', { texturePrefix: 'thorn-wolf-v2', version: 2 }),
  definition('stoneback_boar', 'stoneback-boar', 'Каменноспинный кабан'),
  definition('webweaver_spider', 'webweaver-spider', 'Паук-тенетник'),
  definition('forest_pixie_swarm', 'forest-pixie-swarm', 'Рой лесных пикси'),
  definition('marsh_wisp', 'marsh-wisp', 'Болотный огонёк'),
  definition('mushroom_herbalist', 'mushroom-herbalist', 'Грибной знахарь'),
  definition('treant_root_grabber', 'treant-root-grabber', 'Древень-корнехват'),
  definition('forest_troll_boulderer', 'forest-troll-boulderer', 'Лесной тролль-валуномет'),
  definition('animated_knight_armor', 'animated-knight-armor', 'Оживлённые рыцарские доспехи'),
  definition('ruined_tower_ghost', 'ruined-tower-ghost', 'Призрак разрушенной башни'),
  definition('winged_gargoyle', 'winged-gargoyle', 'Крылатая гаргулья'),
  definition('cursed_rat_swarm', 'cursed-rat-swarm', 'Рой проклятых крыс'),
  definition('skeletal_warlock', 'skeletal-warlock', 'Костяной чародей'),
  definition('portrait_sentinel', 'portrait-sentinel', 'Портрет-дозорный'),
  definition('marauder_crossbowman', 'marauder-crossbowman', 'Мародёр с арбалетом'),
  definition('echo_devourer', 'echo-devourer', 'Пожиратель эха'),
  definition('cursed_forest_heart', 'cursed-forest-heart', 'Сердце Проклятого Бора', { boss: true }),
  definition('web_thicket_mother', 'web-thicket-mother', 'Мать Паутинной Чащи', { boss: true }),
  definition('unbending_castellan', 'unbending-castellan', 'Несгибаемый Кастелян', { boss: true }),
  definition('empty_halls_king', 'empty-halls-king', 'Король Пустых Залов', { boss: true }),
  definition('citadel_chimera', 'citadel-chimera', 'Трёхглавый Страж Разрушенной Цитадели', { boss: true }),
] as const;

const definitionsByKind = new Map<string, EnemyDefinition>(
  ENEMY_DEFINITIONS.map((enemy) => [enemy.kind, enemy]),
);

export function resolveEnemyDefinition(kind: string): EnemyDefinition {
  return definitionsByKind.get(kind) ?? ENEMY_DEFINITIONS[0];
}

export function enemyTextureKey(kind: string, direction: EnemyDirection, action: EnemyAction): string {
  return `${resolveEnemyDefinition(kind).texturePrefix}-${direction}-${action}`;
}
