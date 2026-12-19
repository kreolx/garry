import { afterEach, describe, expect, it, vi } from 'vitest';
import { ErrorCode } from '../generated/game';
import {
  api,
  ApiError,
  AUTH_BOOTSTRAP_TIMEOUT_MS,
  DEFAULT_REQUEST_TIMEOUT_MS,
  requestJson,
  requestJsonWithRetry,
  RETRY_BASE_DELAY_MS,
} from './http';

function jsonResponse(body: unknown, status = 200, headers: Record<string, string> = {}): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

function pendingUntilAbort(): (path: string, init?: RequestInit) => Promise<Response> {
  return (_path, init) => new Promise<Response>((_resolve, reject) => {
    if (init?.signal?.aborted) {
      reject(new DOMException('The operation was aborted.', 'AbortError'));
      return;
    }
    init?.signal?.addEventListener('abort', () => {
      reject(new DOMException('The operation was aborted.', 'AbortError'));
    });
  });
}

describe('requestJson', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('uses a 15 second default timeout', () => {
    expect(DEFAULT_REQUEST_TIMEOUT_MS).toBe(15_000);
  });

  it('parses successful JSON responses and sends expected request options', async () => {
    const fetchMock = vi.fn(async (_path: string, _init?: RequestInit) => jsonResponse({ ok: true, value: 42 }));
    vi.stubGlobal('fetch', fetchMock);

    const result = await requestJson<{ ok: boolean; value: number }>('/api/test', {
      method: 'POST',
      body: JSON.stringify({ hello: 'world' }),
    });

    expect(result).toEqual({ ok: true, value: 42 });
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const call = fetchMock.mock.calls[0];
    expect(call[0]).toBe('/api/test');
    const init = call[1];
    expect(init?.method).toBe('POST');
    expect(init?.credentials).toBe('same-origin');
    expect(init?.signal).toBeInstanceOf(AbortSignal);
    const headers = init?.headers as Headers;
    expect(headers.get('Accept')).toBe('application/json');
    expect(headers.get('Content-Type')).toBe('application/json');
  });

  it('returns undefined for 204 responses', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => new Response(null, { status: 204 })));

    await expect(requestJson('/api/empty')).resolves.toBeUndefined();
  });

  it('aborts the request and throws ApiError status 0 on timeout', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn(pendingUntilAbort());
    vi.stubGlobal('fetch', fetchMock);

    const promise = requestJson('/api/slow', {}, 50);
    const captured = promise.catch((error: unknown) => error);
    await vi.advanceTimersByTimeAsync(50);
    const error = await captured;

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(0);
    expect((error as ApiError).message).toBe('Сервер не ответил вовремя. Попробуйте ещё раз.');
    const init = fetchMock.mock.calls[0][1];
    expect(init?.signal?.aborted).toBe(true);
  });

  it('aborts when the externally provided signal fires', async () => {
    const external = new AbortController();
    const fetchMock = vi.fn(pendingUntilAbort());
    vi.stubGlobal('fetch', fetchMock);

    const promise = requestJson('/api/slow', { signal: external.signal }, 10_000);
    const captured = promise.catch((error: unknown) => error);
    external.abort();
    const error = await captured;

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(0);
    expect(fetchMock.mock.calls[0][1]?.signal?.aborted).toBe(true);
  });

  it('does not leak timeout timers after a completed request', async () => {
    vi.useFakeTimers();
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({ ok: true })));

    await expect(requestJson('/api/fast', {}, 10_000)).resolves.toEqual({ ok: true });
    expect(vi.getTimerCount()).toBe(0);
  });

  it('parses Retry-After seconds into ApiError for 429 responses', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse(
      { message: 'Too many requests', errorCode: 6 },
      429,
      { 'Retry-After': '12' },
    )));

    const error = await requestJson('/api/limited').catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    if (error instanceof ApiError) {
      expect(error.status).toBe(429);
      expect(error.message).toBe('Too many requests');
      expect(error.code).toBe(6);
      expect(error.retryAfterSeconds).toBe(12);
    }
  });

  it('leaves retryAfterSeconds undefined when Retry-After is missing or not integer seconds', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({ message: 'Slow down' }, 429, { 'Retry-After': 'soon' })));

    const error = await requestJson('/api/limited').catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    if (error instanceof ApiError) {
      expect(error.status).toBe(429);
      expect(error.retryAfterSeconds).toBeUndefined();
    }
  });

  it('extracts error messages from non-ok JSON responses', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({ error: 'Bad input', errorCode: 'INVALID_PAYLOAD' }, 400)));

    const error = await requestJson('/api/bad').catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    if (error instanceof ApiError) {
      expect(error.status).toBe(400);
      expect(error.message).toBe('Bad input');
      expect(error.code).toBe('INVALID_PAYLOAD');
    }
  });

  it('normalizes YooKassa payment capabilities', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({
      vkVotesEnabled: 1,
      vkVotesRequiresMiniApp: 0,
      yookassaEnabled: true,
      yookassaRequiresStandalone: 1,
    })));

    await expect(api.getPaymentCapabilities()).resolves.toEqual({
      vkVotesEnabled: true,
      vkVotesRequiresMiniApp: false,
      yookassaEnabled: true,
      yookassaRequiresStandalone: true,
    });
  });

  it('normalizes passwordAuthEnabled in auth config', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({
        yandexIdEnabled: false,
        vkIdEnabled: false,
        vkMiniAppEnabled: false,
        devAuthEnabled: false,
        phoneAuthEnabled: false,
        passwordAuthEnabled: 1,
        captchaRequired: false,
      }))
      .mockResolvedValueOnce(jsonResponse({
        yandexIdEnabled: 1,
        vkIdEnabled: true,
        vkMiniAppEnabled: false,
        devAuthEnabled: false,
        phoneAuthEnabled: true,
        captchaRequired: false,
      }));
    vi.stubGlobal('fetch', fetchMock);

    await expect(api.getAuthConfig()).resolves.toEqual({
      yandexIdEnabled: false,
      vkIdEnabled: false,
      vkMiniAppEnabled: false,
      devAuthEnabled: false,
      phoneAuthEnabled: false,
      passwordAuthEnabled: true,
      captchaRequired: false,
    });
    await expect(api.getAuthConfig()).resolves.toEqual({
      yandexIdEnabled: true,
      vkIdEnabled: true,
      vkMiniAppEnabled: false,
      devAuthEnabled: false,
      phoneAuthEnabled: true,
      passwordAuthEnabled: false,
      captchaRequired: false,
    });
  });

  it('logs in with login/password and normalizes the profile response', async () => {
    const fetchMock = vi.fn(async () => jsonResponse({
      accountId: 'acc-123',
      displayName: 'Гарри',
      extra: 'ignored',
    }));
    vi.stubGlobal('fetch', fetchMock);

    await expect(api.loginWithPassword('harry', 'secret-pass')).resolves.toEqual({
      accountId: 'acc-123',
      displayName: 'Гарри',
    });

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const call = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(call[0]).toBe('/api/auth/password/login');
    expect(call[1].method).toBe('POST');
    expect(call[1].credentials).toBe('same-origin');
    expect(JSON.parse(String(call[1].body))).toEqual({ login: 'harry', password: 'secret-pass' });
  });

  it('uses short plain-text bodies and falls back to HTTP status text', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(new Response('Plain failure', { status: 500 }))
      .mockResolvedValueOnce(new Response('', { status: 503, statusText: 'Service Unavailable' }));
    vi.stubGlobal('fetch', fetchMock);

    const plainError = await requestJson('/api/plain').catch((e: unknown) => e);
    expect(plainError).toBeInstanceOf(ApiError);
    if (plainError instanceof ApiError) {
      expect(plainError.status).toBe(500);
      expect(plainError.message).toBe('Plain failure');
    }

    const fallbackError = await requestJson('/api/status').catch((e: unknown) => e);
    expect(fallbackError).toBeInstanceOf(ApiError);
    if (fallbackError instanceof ApiError) {
      expect(fallbackError.status).toBe(503);
      expect(fallbackError.message).toBe('HTTP 503 Service Unavailable');
    }
  });
});

describe('requestJsonWithRetry', () => {
  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('retries a safe GET once after a transient transport failure', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn()
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(jsonResponse({ ok: true }));
    vi.stubGlobal('fetch', fetchMock);

    const promise = requestJsonWithRetry<{ ok: boolean }>('/api/retryable');
    await vi.advanceTimersByTimeAsync(RETRY_BASE_DELAY_MS * 2);

    await expect(promise).resolves.toEqual({ ok: true });
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('retries a safe GET once after a retryable 503 response', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({ message: 'Unavailable' }, 503))
      .mockResolvedValueOnce(jsonResponse({ ok: true }));
    vi.stubGlobal('fetch', fetchMock);

    const promise = requestJsonWithRetry<{ ok: boolean }>('/api/retryable');
    await vi.advanceTimersByTimeAsync(RETRY_BASE_DELAY_MS * 2);

    await expect(promise).resolves.toEqual({ ok: true });
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('does not retry POST requests', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'));
    vi.stubGlobal('fetch', fetchMock);

    const error = await requestJsonWithRetry('/api/mutate', { method: 'POST', body: '{}' }).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(0);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('does not retry 401 responses', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn(async () => jsonResponse({ message: 'Unauthorized' }, 401));
    vi.stubGlobal('fetch', fetchMock);

    const error = await requestJsonWithRetry('/api/private').catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(401);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('does not retry or leave timers behind when externally aborted during the retry delay', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'));
    vi.stubGlobal('fetch', fetchMock);
    const external = new AbortController();

    const promise = requestJsonWithRetry('/api/safe', { signal: external.signal }).catch((e: unknown) => e);
    await vi.advanceTimersByTimeAsync(0);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    external.abort();
    const error = await promise;

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(0);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('bounds auth bootstrap requests to 8 seconds per attempt including the retry', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn(pendingUntilAbort());
    vi.stubGlobal('fetch', fetchMock);

    const promise = api.getAuthConfig().catch((e: unknown) => e);
    await vi.advanceTimersByTimeAsync(AUTH_BOOTSTRAP_TIMEOUT_MS);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock.mock.calls[0][1]?.signal?.aborted).toBe(true);

    await vi.advanceTimersByTimeAsync(RETRY_BASE_DELAY_MS * 2);
    expect(fetchMock).toHaveBeenCalledTimes(2);

    await vi.advanceTimersByTimeAsync(AUTH_BOOTSTRAP_TIMEOUT_MS);
    const error = await promise;

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).status).toBe(0);
    expect((error as ApiError).message).toBe('Сервер не ответил вовремя. Попробуйте ещё раз.');
    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(vi.getTimerCount()).toBe(0);
  });

  it('does not retry when the external signal is already aborted', async () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn(pendingUntilAbort());
    vi.stubGlobal('fetch', fetchMock);
    const external = new AbortController();
    external.abort();

    const error = await requestJsonWithRetry('/api/safe', { signal: external.signal }).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiError);
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(vi.getTimerCount()).toBe(0);
  });
});

describe('economy mana payloads', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('normalizes consume results with mana, restored amount and restore percent', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({
      success: true,
      errorCode: 0,
      itemId: 'hot_cocoa',
      quantity: 1,
      remainingQuantity: 2,
      effect: { effectKey: 'warmth', displayText: 'Тепло', durationSeconds: 30, cosmeticOnly: false, manaRestorePercent: '25' },
      mana: { currentMana: '55.5', maxMana: 100, regenerationPercentPerMinute: 10 },
      manaRestored: '25',
      wallet: { playerId: 'p1', galleons: 10, tickets: 0, version: 3, updatedAtUtc: '2026-12-16T00:00:00Z' },
    })));

    const result = await api.consumeItem('hot_cocoa', 'key-1', 1);

    expect(result.success).toBe(true);
    expect(result.errorCode).toBe(ErrorCode.UNSPECIFIED);
    expect(result.effect?.manaRestorePercent).toBe(25);
    expect(result.mana).toEqual({ currentMana: 55.5, maxMana: 100, regenerationPercentPerMinute: 10 });
    expect(result.manaRestored).toBe(25);
    expect(result.wallet?.galleons).toBe(10);
  });

  it('maps string error code INSUFFICIENT_MANA in consume failures', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({
      success: false,
      errorCode: 'INSUFFICIENT_MANA',
      itemId: 'hot_cocoa',
      quantity: 1,
      remainingQuantity: 2,
      message: 'Мана уже полна.',
    })));

    const result = await api.consumeItem('hot_cocoa', 'key-2', 1);

    expect(result.success).toBe(false);
    expect(result.errorCode).toBe(ErrorCode.INSUFFICIENT_MANA);
  });

  it('normalizes catalog items with max mana bonus and mana restore percent', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonResponse({
      catalogVersion: 4,
      items: [
        {
          itemId: 'wand_elder',
          title: 'Бузина',
          description: 'Могучая палочка',
          kind: 'SHOP_ITEM_KIND_WAND',
          priceGalleons: 500,
          iconKey: 'wand_elder',
          metadataJson: '{}',
          maxManaBonus: '30',
        },
        {
          itemId: 'hot_cocoa',
          title: 'Какао',
          description: 'Согревает',
          kind: 'consumable',
          priceGalleons: 5,
          iconKey: 'hot_cocoa',
          metadataJson: '{}',
          consumeEffect: { effectKey: 'warmth', displayText: 'Тепло', durationSeconds: 30, cosmeticOnly: false, manaRestorePercent: 25 },
        },
      ],
    })));

    const catalog = await api.getCatalog();

    expect(catalog.items[0].maxManaBonus).toBe(30);
    expect(catalog.items[0].consumeEffect).toBeNull();
    expect(catalog.items[1].maxManaBonus).toBeNull();
    expect(catalog.items[1].consumeEffect?.manaRestorePercent).toBe(25);
  });

  it('fetches and normalizes the mana endpoint', async () => {
    const fetchMock = vi.fn(async (_path: string) => jsonResponse({
      currentMana: 40,
      maxMana: '130',
      regenerationPercentPerMinute: '12.5',
    }));
    vi.stubGlobal('fetch', fetchMock);

    const mana = await api.getMana();

    expect(fetchMock.mock.calls[0][0]).toBe('/api/economy/mana');
    expect(mana).toEqual({ currentMana: 40, maxMana: 130, regenerationPercentPerMinute: 12.5 });
  });
});
