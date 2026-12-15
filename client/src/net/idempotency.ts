import { createId } from './protocol';

export type OperationOutcome = 'success' | 'retryable' | 'terminal';

export interface IdempotencySnapshot {
  pending: boolean;
  key: string | null;
  attempts: number;
}

type Listener = (scope: string, snapshot: IdempotencySnapshot) => void;

interface OperationRecord {
  key: string;
  pending: boolean;
  attempts: number;
}

export class IdempotencyError extends Error {
  readonly retryable: boolean;

  constructor(message: string, retryable: boolean) {
    super(message);
    this.name = 'IdempotencyError';
    this.retryable = retryable;
  }
}

export function isRetryableHttpStatus(status: number): boolean {
  return status === 0 || status === 408 || status === 425 || status === 429 || status >= 500;
}

export function isRetryableOperationError(error: unknown): boolean {
  if (typeof error !== 'object' || error === null) return false;
  const record = error as { retryable?: unknown; status?: unknown };
  if (typeof record.retryable === 'boolean') return record.retryable;
  if (typeof record.status === 'number') return isRetryableHttpStatus(record.status);
  return false;
}

export class IdempotencyController {
  private readonly operations = new Map<string, OperationRecord>();
  private readonly listeners = new Set<Listener>();
  private readonly keyFactory: () => string;

  constructor(keyFactory: () => string = createId) {
    this.keyFactory = keyFactory;
  }

  getSnapshot(scope: string): IdempotencySnapshot {
    const record = this.operations.get(scope);
    if (!record) {
      return { pending: false, key: null, attempts: 0 };
    }
    return { pending: record.pending, key: record.key, attempts: record.attempts };
  }

  isPending(scope: string): boolean {
    return this.operations.get(scope)?.pending ?? false;
  }

  getOrCreateKey(scope: string): string {
    const existing = this.operations.get(scope);
    if (existing) {
      return existing.key;
    }
    const key = this.keyFactory();
    this.operations.set(scope, { key, pending: false, attempts: 0 });
    return key;
  }

  begin(scope: string): string | null {
    const existing = this.operations.get(scope);
    if (existing?.pending) {
      return null;
    }
    const key = existing?.key ?? this.keyFactory();
    this.operations.set(scope, {
      key,
      pending: true,
      attempts: (existing?.attempts ?? 0) + 1,
    });
    this.notify(scope);
    return key;
  }

  settle(scope: string, outcome: OperationOutcome): void {
    const existing = this.operations.get(scope);
    if (!existing) {
      return;
    }
    if (outcome === 'retryable') {
      existing.pending = false;
    } else {
      this.operations.delete(scope);
    }
    this.notify(scope);
  }

  reset(scope: string): void {
    if (this.operations.delete(scope)) {
      this.notify(scope);
    }
  }

  async run<T>(
    scope: string,
    action: (idempotencyKey: string, attempt: number) => Promise<T>,
    classifyError: (error: unknown) => boolean = () => true,
  ): Promise<{ ok: true; value: T; key: string } | { ok: false; error: unknown; key: string; retryable: boolean }> {
    const existing = this.operations.get(scope);
    const attempt = (existing?.attempts ?? 0) + 1;
    const key = this.begin(scope);
    if (key === null) {
      return {
        ok: false,
        error: new IdempotencyError(`Operation "${scope}" is already pending.`, false),
        key: existing?.key ?? '',
        retryable: false,
      };
    }

    try {
      const value = await action(key, attempt);
      this.settle(scope, 'success');
      return { ok: true, value, key };
    } catch (error) {
      const retryable = classifyError(error);
      this.settle(scope, retryable ? 'retryable' : 'terminal');
      return { ok: false, error, key, retryable };
    }
  }

  subscribe(listener: Listener): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  private notify(scope: string): void {
    const snapshot = this.getSnapshot(scope);
    for (const listener of this.listeners) {
      listener(scope, snapshot);
    }
  }
}

export const purchaseOperations = new IdempotencyController();
