import assert from 'node:assert/strict';
import test from 'node:test';
import { defaultConfig } from '../config.js';
import {
  createDefaultStrategyRegistry,
  prepareResidentBaseConfig,
  StrategyRegistry,
} from './strategy-registry.js';
import {
  cloneLoadConfig,
  getResidentConfigFields,
  setResidentConfigFields,
} from './types.js';

test('default strategy registry exposes built-in profiles with descriptions', () => {
  const registry = createDefaultStrategyRegistry();
  assert.deepEqual(
    registry.ids(),
    ['explore', 'social', 'duel', 'minigame', 'chores'],
  );
  for (const definition of registry.list()) {
    assert.ok(definition.description.length > 0);
    assert.equal(typeof definition.configure, 'function');
    assert.equal(typeof definition.id, 'string');
    assert.ok(!/outgoing/i.test(definition.description), `${definition.id} must not advertise outgoing challenges`);
    assert.ok(/incoming/i.test(definition.description), `${definition.id} description should mention incoming duels`);
  }
  assert.ok(/never initiates/i.test(registry.get('duel').description));
  assert.throws(() => registry.get('missing'), /Unknown strategy/);
  assert.throws(() => registry.register({
    id: 'explore',
    description: 'duplicate',
    configure: () => {},
  }), /already registered/);
});

test('profiles configure a per-bot clone without mutating base or other bots', () => {
  const registry = createDefaultStrategyRegistry();
  const base = defaultConfig('custom');
  base.enableEconomy = true;
  base.mockPaymentSampleRate = 0.5;
  base.enableReconnect = true;
  base.reconnectSampleRate = 0.5;
  base.handoffSampleRate = 0.5;
  setResidentConfigFields(base, { enableOutgoingDuels: true });
  prepareResidentBaseConfig(base);

  const baseSnapshot = structuredClone(base);
  const duelConfig = registry.createConfig(base, 'duel');
  const exploreConfig = registry.createConfig(base, 'explore');

  assert.deepEqual(base, baseSnapshot, 'base config must not be mutated');
  assert.notEqual(duelConfig, exploreConfig);
  assert.notEqual(duelConfig.snowballIntervalSec, exploreConfig.snowballIntervalSec);
  assert.equal(duelConfig.enableDoors, false);
  assert.equal(exploreConfig.enableDoors, true);
  assert.equal(duelConfig.enableMiniGames, false);
  assert.equal(exploreConfig.enableMiniGames, true);
  assert.equal(duelConfig.enableEconomy, false);
  assert.equal(duelConfig.mockPaymentSampleRate, 0);
  assert.equal(duelConfig.enableReconnect, false);
  assert.equal(duelConfig.reconnectSampleRate, 0);
  assert.equal(duelConfig.handoffSampleRate, 0);
  assert.equal(getResidentConfigFields(base).enableDuels, true);
  assert.equal(getResidentConfigFields(base).enableOutgoingDuels, false);
  assert.equal(getResidentConfigFields(duelConfig).enableDuels, true);
  assert.equal(getResidentConfigFields(duelConfig).enableOutgoingDuels, false);
  assert.equal(getResidentConfigFields(exploreConfig).enableDuels, true);
  assert.equal(getResidentConfigFields(exploreConfig).enableOutgoingDuels, false);

  // Ambient snowballs are rare for persistent residents; duel smoke disables them.
  assert.ok(exploreConfig.snowballIntervalSec.min >= 25);
  assert.ok(exploreConfig.snowballIntervalSec.max >= exploreConfig.snowballIntervalSec.min);
  assert.equal(duelConfig.enableSnowballs, false);
  assert.ok(duelConfig.snowballIntervalSec.min >= 999999);

  // Mutating one bot's config must not leak into the other clone or base.
  duelConfig.enableDoors = true;
  duelConfig.snowballIntervalSec.min = 123456;
  assert.equal(exploreConfig.enableDoors, true);
  assert.notEqual(exploreConfig.snowballIntervalSec.min, 123456);
  assert.equal(base.enableDoors, true);

  // applyConfigInPlace preserves the config object reference owned by HeadlessBot.
  const target = cloneLoadConfig(exploreConfig);
  const reference = target;
  registry.applyConfigInPlace(target, base, 'duel');
  assert.equal(target, reference);
  assert.equal(target.enableDoors, false);
  assert.equal(getResidentConfigFields(target).enableDuels, true);
  assert.equal(getResidentConfigFields(target).enableOutgoingDuels, false);
  assert.equal(target.enableEconomy, false);
});

test('new registry strategies can be added without touching store or supervisor code', () => {
  const registry = createDefaultStrategyRegistry();
  let configured = 0;
  registry.register({
    id: 'mob_combat',
    description: 'Reserved profile for the future mob combat packet branch.',
    configure: (config) => {
      configured += 1;
      config.enableSnowballs = true;
      setResidentConfigFields(config, { enableDuels: true, enableOutgoingDuels: true });
    },
  });
  assert.ok(registry.has('mob_combat'));

  const custom = new StrategyRegistry();
  custom.register({
    id: 'future.mob_combat',
    description: 'Namespaced custom profile',
    configure: (config) => {
      setResidentConfigFields(config, { enableOutgoingDuels: true });
    },
  });
  const config = custom.createConfig(defaultConfig('custom'), 'future.mob_combat');
  assert.equal(getResidentConfigFields(config).enableDuels, true);
  assert.equal(getResidentConfigFields(config).enableOutgoingDuels, false);
  assert.equal(config.enableEconomy, false);

  const base = defaultConfig('custom');
  setResidentConfigFields(base, { enableOutgoingDuels: true });
  prepareResidentBaseConfig(base);
  const config2 = registry.createConfig(base, 'mob_combat');
  assert.equal(configured, 1);
  assert.equal(config2.enableSnowballs, true);
  assert.equal(getResidentConfigFields(config2).enableDuels, true);
  assert.equal(getResidentConfigFields(config2).enableOutgoingDuels, false);
});

test('resident invariants enable player follow safely and bound handoff to explore', () => {
  const registry = createDefaultStrategyRegistry();
  const base = defaultConfig('custom');
  setResidentConfigFields(base, {
    enableOutgoingDuels: true,
    enablePlayerFollow: false,
    playerFollowChance: 0,
    playerFollowDurationSec: { min: 0, max: 0 },
    playerFollowDistancePx: 0,
    playerFollowLostTimeoutSec: 0,
  });
  prepareResidentBaseConfig(base);
  const baseFields = getResidentConfigFields(base);
  assert.equal(baseFields.enablePlayerFollow, true);
  assert.ok((baseFields.playerFollowChance ?? 0) > 0 && (baseFields.playerFollowChance ?? 0) <= 1);
  assert.ok((baseFields.playerFollowDurationSec?.min ?? 0) > 0);
  assert.ok((baseFields.playerFollowDurationSec?.max ?? 0) >= (baseFields.playerFollowDurationSec?.min ?? 0));
  assert.ok((baseFields.playerFollowDistancePx ?? 0) > 0);
  assert.ok((baseFields.playerFollowLostTimeoutSec ?? 0) > 0);

  const explore = registry.createConfig(base, 'explore');
  assert.ok(explore.handoffSampleRate > 0 && explore.handoffSampleRate <= 0.03);
  for (const id of ['social', 'duel', 'minigame', 'chores']) {
    const profile = registry.createConfig(base, id);
    assert.equal(profile.handoffSampleRate, 0, `${id} must not force handoff`);
    const fields = getResidentConfigFields(profile);
    assert.equal(fields.enablePlayerFollow, true);
    assert.equal(fields.enableDuels, true);
    assert.equal(fields.enableOutgoingDuels, false);
  }

  // A custom profile trying to disable follow or enable outgoing duels is overridden.
  registry.register({
    id: 'unsafe',
    description: 'Custom profile attempting unsafe flags',
    configure: (config) => {
      setResidentConfigFields(config, {
        enablePlayerFollow: false,
        enableOutgoingDuels: true,
      });
      config.handoffSampleRate = 0.9;
    },
  });
  const unsafe = registry.createConfig(base, 'unsafe');
  assert.equal(getResidentConfigFields(unsafe).enablePlayerFollow, true);
  assert.equal(getResidentConfigFields(unsafe).enableOutgoingDuels, false);
  assert.equal(unsafe.handoffSampleRate, 0);
});
