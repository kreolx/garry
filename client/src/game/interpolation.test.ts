import { describe, expect, it } from 'vitest';
import { Direction, PlayerState, Snapshot } from '../generated/game';
import { InterpolatedPlayer, SnapshotInterpolator } from './interpolation';

function player(id: string, x: number, y: number): PlayerState {
  return {
    playerId: id,
    displayName: id,
    position: { x, y },
    velocity: { x: 0, y: 0 },
    direction: Direction.RIGHT,
    moving: true,
    appearance: { skinId: 'default', robeColor: 'blue', accessoryId: '', scarfColor: 'ember', hatColor: 'midnight', wandId: 'wand_rowan', modelId: 'female', broomId: '' },
    interiorId: '',
    fencingSessionId: 1n,
    snowballHits: 0n,
    snowballsThrown: 0n,
    seatId: '',
    manaCurrent: 100,
    manaMax: 100,
    manaRegenerationPercentPerMinute: 0,
    healthCurrent: 100,
    healthMax: 100,
    level: 0,
  };
}

function snapshot(tick: bigint, players: PlayerState[], removed: string[] = []): Snapshot {
  return {
    baseTick: tick - 1n,
    isFull: false,
    lastProcessedInputSeq: 0n,
    players,
    snowballs: [],
    removedPlayerIds: removed,
    removedSnowballIds: [],
    snowUpdates: [],
    enemies: [],
    removedEnemyIds: [],
    loot: [],
    removedLootIds: [],
  };
}

describe('SnapshotInterpolator', () => {
  it('interpolates remote players 120ms behind the latest snapshot', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);

    // tick 10 => 1000ms, tick 12 => 1100ms (20 Hz => 50ms/tick)
    interp.pushSnapshot(snapshot(10n, [player('p1', 0, 0)]), 10n, 0);
    interp.pushSnapshot(snapshot(12n, [player('p1', 100, 0)]), 12n, 50);

    const out = new Map<string, InterpolatedPlayer>();
    // At localNow=70, latest received at 50 => elapsed 20 => render server time = 1100 + 20 - 120 = 1000 => x=0
    interp.samplePlayers(70, out);
    expect(out.get('p1')?.x).toBeCloseTo(0, 3);

    // At localNow=120 => render server time = 1100 + 70 - 120 = 1050 => halfway x=50
    interp.samplePlayers(120, out);
    expect(out.get('p1')?.x).toBeCloseTo(50, 3);

    // At localNow=170 => render server time = 1100 + 120 - 120 = 1100 => x=100
    interp.samplePlayers(170, out);
    expect(out.get('p1')?.x).toBeCloseTo(100, 3);
  });

  it('reuses entity objects across samples and drops removed players', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    interp.pushSnapshot(snapshot(10n, [player('p1', 0, 0)]), 10n, 0);
    interp.pushSnapshot(snapshot(12n, [player('p1', 40, 0)]), 12n, 50);

    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(120, out);
    const ref = out.get('p1');
    expect(ref).toBeDefined();
    interp.samplePlayers(130, out);
    expect(out.get('p1')).toBe(ref);

    interp.pushSnapshot(snapshot(14n, [], ['p1']), 14n, 100);
    interp.samplePlayers(400, out);
    expect(out.has('p1')).toBe(false);
  });

  it('snaps on teleports instead of interpolating across the map', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    interp.pushSnapshot(snapshot(10n, [player('p1', 0, 0)]), 10n, 0);
    interp.pushSnapshot(snapshot(12n, [player('p1', 2_000, 2_000)]), 12n, 50);
    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(120, out);
    expect(out.get('p1')?.x).toBe(2_000);
    expect(out.get('p1')?.y).toBe(2_000);
  });

  it('retains stationary remote players across delta snapshots that omit them', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    const full: Snapshot = { ...snapshot(10n, [player('self', 0, 0), player('idle', 200, 0), player('mover', 300, 0)]), isFull: true, baseTick: 0n };
    interp.pushSnapshot(full, 10n, 0);
    interp.pushSnapshot(snapshot(12n, [player('self', 0, 0), player('mover', 340, 0)]), 12n, 50);
    interp.pushSnapshot(snapshot(14n, [player('self', 0, 0), player('mover', 380, 0)]), 14n, 100);

    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(170, out);
    expect(out.get('idle')?.x).toBe(200);
    expect(out.get('mover')?.x).toBe(360);

    interp.samplePlayers(500, out);
    expect(out.get('idle')?.x).toBe(200);
    expect(out.get('mover')?.x).toBe(380);

    interp.pushSnapshot(snapshot(16n, [], ['idle']), 16n, 150);
    interp.samplePlayers(600, out);
    expect(out.has('idle')).toBe(false);
  });

  it('ignores out-of-order snapshots and clamps clock drift', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    expect(interp.pushSnapshot(snapshot(12n, [player('p1', 10, 0)]), 12n, 50)).toBe(true);
    expect(interp.pushSnapshot(snapshot(11n, [player('p1', 999, 0)]), 11n, 40)).toBe(false);
    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(500, out);
    expect(out.get('p1')?.x).toBe(10);
  });

  it('propagates appearance updates without position changes', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    const first = player('p1', 50, 50);
    first.appearance = {
      skinId: 'default',
      robeColor: 'navy',
      scarfColor: 'ember',
      hatColor: 'midnight',
      accessoryId: 'none',
      wandId: 'wand_rowan', modelId: 'female', broomId: '',
    };
    interp.pushSnapshot(snapshot(10n, [first]), 10n, 0);

    const second = player('p1', 50, 50);
    second.appearance = {
      skinId: 'default',
      robeColor: 'festive_burgundy',
      scarfColor: 'gold',
      hatColor: 'burgundy',
      accessoryId: 'scarf_frost_knit',
      wandId: 'wand_elder',
      modelId: 'male',
      broomId: 'broom_phoenix',
    };
    interp.pushSnapshot(snapshot(12n, [second]), 12n, 50);

    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(500, out);
    const entity = out.get('p1');
    expect(entity?.robeColor).toBe('festive_burgundy');
    expect(entity?.scarfColor).toBe('gold');
    expect(entity?.hatColor).toBe('burgundy');
    expect(entity?.accessoryId).toBe('scarf_frost_knit');
    expect(entity?.wandId).toBe('wand_elder');
    expect(entity?.modelId).toBe('male');
    expect(entity?.broomId).toBe('broom_phoenix');
    expect(entity?.skinId).toBe('default');
  });

  it('propagates mana values and refreshes manaUpdatedAtMs only when mana changes', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    const first = player('p1', 0, 0);
    first.manaCurrent = 80;
    first.manaMax = 120;
    first.manaRegenerationPercentPerMinute = 10;
    interp.pushSnapshot(snapshot(10n, [first]), 10n, 0);

    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(100, out);
    const entity = out.get('p1');
    expect(entity).toBeDefined();
    expect(entity?.manaCurrent).toBe(80);
    expect(entity?.manaMax).toBe(120);
    expect(entity?.manaRegenerationPercentPerMinute).toBe(10);
    expect(entity?.manaUpdatedAtMs).toBe(100);

    // Unchanged mana in a newer snapshot must preserve the timestamp so local regen keeps growing.
    const unchanged = player('p1', 0, 0);
    unchanged.manaCurrent = 80;
    unchanged.manaMax = 120;
    unchanged.manaRegenerationPercentPerMinute = 10;
    interp.pushSnapshot(snapshot(12n, [unchanged]), 12n, 50);
    interp.samplePlayers(200, out);
    expect(out.get('p1')).toBe(entity);
    expect(entity?.manaCurrent).toBe(80);
    expect(entity?.manaUpdatedAtMs).toBe(100);

    // Changed mana resets the timestamp to the local sample time.
    const updated = player('p1', 0, 0);
    updated.manaCurrent = 45;
    updated.manaMax = 150;
    updated.manaRegenerationPercentPerMinute = 20;
    interp.pushSnapshot(snapshot(14n, [updated]), 14n, 100);
    interp.samplePlayers(250, out);
    expect(entity?.manaCurrent).toBe(45);
    expect(entity?.manaMax).toBe(150);
    expect(entity?.manaRegenerationPercentPerMinute).toBe(20);
    expect(entity?.manaUpdatedAtMs).toBe(250);

    interp.samplePlayers(400, out);
    expect(entity?.manaUpdatedAtMs).toBe(250);
  });

  it('propagates health values and updates them when later snapshots change health', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    const first = player('p1', 0, 0);
    first.healthCurrent = 75;
    first.healthMax = 120;
    interp.pushSnapshot(snapshot(10n, [first]), 10n, 0);

    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(100, out);
    const entity = out.get('p1');
    expect(entity).toBeDefined();
    expect(entity?.healthCurrent).toBe(75);
    expect(entity?.healthMax).toBe(120);

    // Unchanged health in a newer snapshot keeps the same entity and values.
    const unchanged = player('p1', 0, 0);
    unchanged.healthCurrent = 75;
    unchanged.healthMax = 120;
    interp.pushSnapshot(snapshot(12n, [unchanged]), 12n, 50);
    interp.samplePlayers(200, out);
    expect(out.get('p1')).toBe(entity);
    expect(entity?.healthCurrent).toBe(75);
    expect(entity?.healthMax).toBe(120);

    // Changed health is copied onto the reused entity.
    const updated = player('p1', 0, 0);
    updated.healthCurrent = 30;
    updated.healthMax = 150;
    interp.pushSnapshot(snapshot(14n, [updated]), 14n, 100);
    interp.samplePlayers(250, out);
    expect(out.get('p1')).toBe(entity);
    expect(entity?.healthCurrent).toBe(30);
    expect(entity?.healthMax).toBe(150);
  });

  it('propagates a level-only delta onto the reused interpolated player', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_000, 10n, 0, 0);
    interp.pushSnapshot(snapshot(10n, [player('p1', 0, 0)]), 10n, 0);

    const out = new Map<string, InterpolatedPlayer>();
    interp.samplePlayers(100, out);
    const entity = out.get('p1');
    expect(entity).toBeDefined();
    expect(entity?.level).toBe(0);

    // A later delta that changes only the level must update the same entity object.
    const leveled = player('p1', 0, 0);
    leveled.level = 3;
    interp.pushSnapshot(snapshot(12n, [leveled]), 12n, 50);

    interp.samplePlayers(200, out);
    expect(out.get('p1')).toBe(entity);
    expect(entity?.level).toBe(3);
  });

  it('estimates server unix time using best-RTT clock offset', () => {
    const interp = new SnapshotInterpolator(120);
    interp.syncClock(1_700_000_000_000, 10n, 5_000, 40);
    expect(interp.estimateServerUnixMs(5_500)).toBe(1_700_000_000_520);
    interp.reset();
    expect(interp.estimateServerUnixMs(6_000)).toBe(1_700_000_001_020);
  });
});
