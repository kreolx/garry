import assert from 'node:assert/strict';
import test from 'node:test';
import type { HttpRequestOptions } from '../http-client.js';
import {
  BOT_HOST_CONTROL_KEY_ENV,
  BOT_HOST_PRESENCE_PATH,
  MAX_PRESENCE_BOT_IDS,
  MAX_PRESENCE_PLAYER_ID_LENGTH,
  createBotHostPresenceClient,
  normalizePresenceBotPlayerIds,
  parseBotHostPresenceResponse,
  type PresenceHttpClient,
} from './presence.js';

interface RecordedRequest {
  method: string;
  path: string;
  options?: HttpRequestOptions;
}

function fakeHttp(
  respond: (method: string, path: string, options?: HttpRequestOptions) =>
    | { statusCode: number; body: unknown }
    | Promise<{ statusCode: number; body: unknown }>,
): { http: PresenceHttpClient; requests: RecordedRequest[] } {
  const requests: RecordedRequest[] = [];
  const http: PresenceHttpClient = {
    async request<T>(method: string, path: string, options?: HttpRequestOptions) {
      requests.push({ method, path, options });
      const result = await respond(method, path, options);
      return {
        statusCode: result.statusCode,
        body: result.body as T,
      };
    },
  };
  return { http, requests };
}

test('presence client sends bounded bot IDs with Bearer key and validates counts', async () => {
  const { http, requests } = fakeHttp(() => ({
    statusCode: 200,
    body: { activePlayers: 12, syntheticPlayers: 10, humanPlayers: 2 },
  }));
  const provider = createBotHostPresenceClient({ http, controlKey: 'secret-key' });
  const ids = Array.from({ length: MAX_PRESENCE_BOT_IDS + 5 }, (_, i) => `bot-${i}`);
  ids.push('bot-0', '', 'x'.repeat(MAX_PRESENCE_PLAYER_ID_LENGTH + 1));
  const result = await provider(ids);

  assert.deepEqual(result, { activePlayers: 12, syntheticPlayers: 10, humanPlayers: 2 });
  assert.equal(requests.length, 1);
  assert.equal(requests[0].method, 'POST');
  assert.equal(requests[0].path, BOT_HOST_PRESENCE_PATH);
  assert.equal(requests[0].options?.headers?.Authorization, 'Bearer secret-key');
  const body = requests[0].options?.json as { botPlayerIds: string[] };
  assert.equal(body.botPlayerIds.length, MAX_PRESENCE_BOT_IDS);
  assert.equal(new Set(body.botPlayerIds).size, MAX_PRESENCE_BOT_IDS);
  assert.ok(body.botPlayerIds.every((id) => id.length <= MAX_PRESENCE_PLAYER_ID_LENGTH));
});

test('presence client requires BOT_HOST_CONTROL_KEY and gives clear auth errors', async () => {
  const { http } = fakeHttp(() => ({ statusCode: 200, body: {} }));
  assert.throws(
    () => createBotHostPresenceClient({ http, controlKey: '   ' }),
    new RegExp(BOT_HOST_CONTROL_KEY_ENV),
  );

  const unauthorized = createBotHostPresenceClient({
    http: fakeHttp(() => ({ statusCode: 401, body: null })).http,
    controlKey: 'super-secret-value',
  });
  await assert.rejects(
    async () => unauthorized([]),
    (err: unknown) => {
      assert.ok(err instanceof Error);
      assert.match(err.message, new RegExp(BOT_HOST_CONTROL_KEY_ENV));
      assert.match(err.message, /BotHost:ControlKey/);
      assert.equal(err.message.includes('super-secret-value'), false, 'key must never leak');
      return true;
    },
  );

  const disabled = createBotHostPresenceClient({
    http: fakeHttp(() => ({ statusCode: 404, body: null })).http,
    controlKey: 'super-secret-value',
  });
  await assert.rejects(async () => disabled([]), /disabled|404/i);
});

test('presence response validation rejects malformed or inconsistent fields', () => {
  assert.deepEqual(parseBotHostPresenceResponse({
    activePlayers: 5,
    syntheticPlayers: 3,
    humanPlayers: 2,
  }), { activePlayers: 5, syntheticPlayers: 3, humanPlayers: 2 });

  assert.throws(() => parseBotHostPresenceResponse(null), /expected a JSON object/);
  assert.throws(() => parseBotHostPresenceResponse({ activePlayers: 1, syntheticPlayers: 1 }), /humanPlayers/);
  assert.throws(() => parseBotHostPresenceResponse({
    activePlayers: 5,
    syntheticPlayers: 3,
    humanPlayers: 3,
  }), /does not equal/);
  assert.throws(() => parseBotHostPresenceResponse({
    activePlayers: 1,
    syntheticPlayers: 2,
    humanPlayers: -1,
  }), /nonnegative/);
  assert.throws(() => parseBotHostPresenceResponse({
    activePlayers: 1.5,
    syntheticPlayers: 0,
    humanPlayers: 1.5,
  }), /nonnegative integer/);
});

test('normalizePresenceBotPlayerIds deduplicates and drops invalid IDs', () => {
  const longId = 'z'.repeat(MAX_PRESENCE_PLAYER_ID_LENGTH + 1);
  assert.deepEqual(
    normalizePresenceBotPlayerIds(['a', '', 'a', longId, 'b']),
    ['a', 'b'],
  );
});
