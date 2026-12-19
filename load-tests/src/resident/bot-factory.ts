import { HeadlessBot } from '../bot.js';
import type { HttpClient } from '../http-client.js';
import type { MetricsRegistry } from '../metrics.js';
import type { MiniGamePairingCoordinator } from '../minigames.js';
import type { ResidentBot, ResidentBotFactory } from './types.js';
import type { TopologyCache } from '../world-cache.js';

export interface HeadlessBotFactoryDeps {
  http: HttpClient;
  topology: TopologyCache;
  metrics: MetricsRegistry;
  pairing: MiniGamePairingCoordinator;
  wsBaseUrl: string;
}

export function toWsUrl(serverUrl: string): string {
  const url = new URL(serverUrl);
  url.protocol = url.protocol === 'https:' ? 'wss:' : 'ws:';
  url.pathname = '/ws';
  url.search = '';
  return url.toString();
}

type HeadlessBotConstruct = new (
  index: number,
  config: import('../config.js').LoadConfig,
  http: HttpClient,
  topology: TopologyCache,
  metrics: MetricsRegistry,
  pairing: MiniGamePairingCoordinator,
  hooks: import('./types.js').ResidentBotHooks,
  baseWsUrl: string,
  options?: import('./types.js').ResidentHeadlessBotOptions,
) => ResidentBot;

/**
 * Default production factory. The cast keeps this module compiling while the
 * concurrent HeadlessBot branch adds the final options argument and hooks;
 * at runtime the extra argument is simply ignored by older builds.
 */
export function createHeadlessBotFactory(deps: HeadlessBotFactoryDeps): ResidentBotFactory {
  const BotCtor = HeadlessBot as unknown as HeadlessBotConstruct;
  return (context) => new BotCtor(
    context.index,
    context.config,
    deps.http,
    deps.topology,
    deps.metrics,
    deps.pairing,
    context.hooks,
    deps.wsBaseUrl,
    {
      authenticator: context.authenticator,
      selectDuelSpell: context.selectDuelSpell,
      isSyntheticPlayer: context.isSyntheticPlayer,
    },
  );
}
