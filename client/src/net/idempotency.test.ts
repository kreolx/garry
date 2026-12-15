import { describe, expect, it, vi } from 'vitest';
import { ErrorCode } from '../generated/game';
import { ApiError } from './http';
import { RealtimeError } from './connection';
import { IdempotencyController, isRetryableHttpStatus, isRetryableOperationError } from './idempotency';

describe('IdempotencyController', () => {
  it('blocks concurrent submissions while an operation is pending', async () => {
    let counter = 0;
    const controller = new IdempotencyController(() => `key-${++counter}`);
    let release!: () => void;
    const gate = new Promise<void>((resolve) => { release = resolve; });

    const first = controller.run('buy:butterbeer', async (key) => {
      expect(key).toBe('key-1');
      await gate;
      return 'done';
    });
    expect(controller.isPending('buy:butterbeer')).toBe(true);

    const second = await controller.run('buy:butterbeer', async () => 'should-not-run');
    expect(second.ok).toBe(false);
    expect(controller.getSnapshot('buy:butterbeer').key).toBe('key-1');

    release();
    const result = await first;
    expect(result.ok).toBe(true);
    expect(controller.isPending('buy:butterbeer')).toBe(false);
  });

  it('reuses the same idempotency key after a retryable network/timeout failure', async () => {
    let counter = 0;
    const controller = new IdempotencyController(() => `key-${++counter}`);
    const keys: string[] = [];

    const first = await controller.run(
      'buy:cocoa',
      async (key) => {
        keys.push(key);
        throw new ApiError(0, 'Network timeout');
      },
      (error) => error instanceof ApiError && isRetryableHttpStatus(error.status),
    );
    expect(first.ok).toBe(false);
    if (!first.ok) expect(first.retryable).toBe(true);

    const second = await controller.run('buy:cocoa', async (key) => {
      keys.push(key);
      return 'ok';
    });
    expect(second.ok).toBe(true);
    expect(keys).toEqual(['key-1', 'key-1']);
  });

  it('rotates the key after terminal business errors (e.g. insufficient funds) and notifies subscribers', async () => {
    let counter = 0;
    const controller = new IdempotencyController(() => `key-${++counter}`);
    const listener = vi.fn();
    const unsubscribe = controller.subscribe(listener);

    const result = await controller.run(
      'buy:robe',
      async () => {
        throw new ApiError(402, 'Insufficient funds', 13);
      },
      (error) => !(error instanceof ApiError) || isRetryableHttpStatus(error.status),
    );
    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.retryable).toBe(false);
    expect(controller.getSnapshot('buy:robe').key).toBeNull();

    const key = controller.getOrCreateKey('buy:robe');
    expect(key).toBe('key-2');
    expect(listener).toHaveBeenCalled();
    unsubscribe();
  });

  it('rotates the WS purchase key after terminal 402/409 responses and keeps quantity intents separate', async () => {
    let counter = 0;
    const controller = new IdempotencyController(() => `uuid-${++counter}`);
    const keys: string[] = [];

    const qty1 = 'ws-buy:butterbeer:1';
    const terminal = await controller.run(qty1, async (key) => {
      keys.push(key);
      throw new ApiError(402, 'Insufficient funds', ErrorCode.INSUFFICIENT_FUNDS);
    }, isRetryableOperationError);
    expect(terminal.ok).toBe(false);
    if (!terminal.ok) expect(terminal.retryable).toBe(false);

    const conflict = await controller.run(qty1, async (key) => {
      keys.push(key);
      throw new ApiError(409, 'Idempotency conflict', ErrorCode.IDEMPOTENCY_CONFLICT);
    }, isRetryableOperationError);
    expect(conflict.ok).toBe(false);
    expect(keys).toEqual(['uuid-1', 'uuid-2']);

    const timeout = await controller.run(qty1, async (key) => {
      keys.push(key);
      throw new RealtimeError(ErrorCode.INTERNAL, 'timeout', false, true);
    }, isRetryableOperationError);
    expect(timeout.ok).toBe(false);
    if (!timeout.ok) expect(timeout.retryable).toBe(true);

    const qty2 = await controller.run('ws-buy:butterbeer:2', async (key) => {
      keys.push(key);
      return 'ok';
    }, isRetryableOperationError);
    expect(qty2.ok).toBe(true);
    expect(keys[3]).not.toBe(keys[2]);

    const retryQty1 = await controller.run(qty1, async (key) => {
      keys.push(key);
      return 'ok';
    }, isRetryableOperationError);
    expect(retryQty1.ok).toBe(true);
    expect(keys[4]).toBe('uuid-3');
  });
});
