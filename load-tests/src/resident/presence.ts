import type { HttpRequestOptions, HttpResponse } from '../http-client.js';
import type { HumanPlayersCounts, HumanPlayersProvider } from './population.js';

export const BOT_HOST_PRESENCE_PATH = '/internal/bot-host/presence';
export const BOT_HOST_CONTROL_KEY_ENV = 'BOT_HOST_CONTROL_KEY';
/** Server contract: BotHostPresenceCounter.MaxBotPlayerIds. */
export const MAX_PRESENCE_BOT_IDS = 512;
/** Server contract: BotHostPresenceCounter.MaxPlayerIdLength. */
export const MAX_PRESENCE_PLAYER_ID_LENGTH = 128;

export interface PresenceHttpClient {
  request<T = unknown>(
    method: string,
    path: string,
    options?: HttpRequestOptions,
  ): Promise<Pick<HttpResponse<T>, 'statusCode' | 'body'>>;
}

export class BotHostPresenceError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'BotHostPresenceError';
  }
}

/** Deduplicate/filter and bound bot player IDs to the server contract. */
export function normalizePresenceBotPlayerIds(
  ids: Iterable<string>,
): string[] {
  const result: string[] = [];
  const seen = new Set<string>();
  for (const raw of ids) {
    if (result.length >= MAX_PRESENCE_BOT_IDS) break;
    if (typeof raw !== 'string' || raw.length === 0) continue;
    if (raw.length > MAX_PRESENCE_PLAYER_ID_LENGTH) continue;
    if (seen.has(raw)) continue;
    seen.add(raw);
    result.push(raw);
  }
  return result;
}

function parseNonNegativeInteger(value: unknown, field: string): number {
  if (typeof value !== 'number' || !Number.isFinite(value) || !Number.isInteger(value) || value < 0) {
    throw new BotHostPresenceError(
      `Invalid bot-host presence response: ${field} must be a nonnegative integer`,
    );
  }
  return value;
}

/** Validate response fields and activePlayers = humanPlayers + syntheticPlayers. */
export function parseBotHostPresenceResponse(body: unknown): HumanPlayersCounts {
  if (body === null || typeof body !== 'object' || Array.isArray(body)) {
    throw new BotHostPresenceError('Invalid bot-host presence response: expected a JSON object');
  }
  const record = body as Record<string, unknown>;
  const activePlayers = parseNonNegativeInteger(record.activePlayers, 'activePlayers');
  const syntheticPlayers = parseNonNegativeInteger(record.syntheticPlayers, 'syntheticPlayers');
  const humanPlayers = parseNonNegativeInteger(record.humanPlayers, 'humanPlayers');
  if (activePlayers !== humanPlayers + syntheticPlayers) {
    throw new BotHostPresenceError(
      `Invalid bot-host presence response: activePlayers=${activePlayers} ` +
      `does not equal humanPlayers=${humanPlayers} + syntheticPlayers=${syntheticPlayers}`,
    );
  }
  return { activePlayers, syntheticPlayers, humanPlayers };
}

export interface BotHostPresenceClientOptions {
  http: PresenceHttpClient;
  controlKey: string;
  timeoutMs?: number;
}

/**
 * Internal presence client. Sends current known bot player IDs and returns the
 * validated presence counts (including the direct humanPlayers field). Never
 * logs or includes the control key in error messages.
 */
export function createBotHostPresenceClient(
  options: BotHostPresenceClientOptions,
): HumanPlayersProvider {
  const controlKey = options.controlKey.trim();
  if (!controlKey) {
    throw new BotHostPresenceError(
      `${BOT_HOST_CONTROL_KEY_ENV} is not set; set it to the same value as server ` +
      'BotHost:ControlKey to use the protected presence API',
    );
  }
  const timeoutMs = options.timeoutMs ?? 3_000;

  return async (botPlayerIds: readonly string[]): Promise<HumanPlayersCounts> => {
    const ids = normalizePresenceBotPlayerIds(botPlayerIds);
    let response: Pick<HttpResponse<unknown>, 'statusCode' | 'body'>;
    try {
      response = await options.http.request<unknown>('POST', BOT_HOST_PRESENCE_PATH, {
        json: { botPlayerIds: ids },
        headers: { Authorization: `Bearer ${controlKey}` },
        timeoutMs,
      });
    } catch (err) {
      const message = err instanceof Error ? err.message : String(err);
      throw new BotHostPresenceError(
        `Bot-host presence request failed (${message}); verify server reachability and that ` +
        `${BOT_HOST_CONTROL_KEY_ENV} matches server BotHost:ControlKey`,
      );
    }

    if (response.statusCode === 401) {
      throw new BotHostPresenceError(
        `Bot-host presence rejected the control key (HTTP 401); set ${BOT_HOST_CONTROL_KEY_ENV} ` +
        'to the same value as server BotHost:ControlKey',
      );
    }
    if (response.statusCode === 404) {
      throw new BotHostPresenceError(
        `Bot-host presence is disabled or unavailable (HTTP 404); configure server ` +
        `BotHost:ControlKey and set matching ${BOT_HOST_CONTROL_KEY_ENV}`,
      );
    }
    if (response.statusCode !== 200) {
      throw new BotHostPresenceError(
        `Bot-host presence request failed with HTTP ${response.statusCode}; ` +
        `check server BotHost:ControlKey and ${BOT_HOST_CONTROL_KEY_ENV}`,
      );
    }
    return parseBotHostPresenceResponse(response.body);
  };
}
