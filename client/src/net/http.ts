import { ErrorCode, ShopItemKind } from '../generated/game';
import type { ClientSettings, QualityLevel } from '../settings';

export interface SessionInfo {
  accountId: string;
  displayName: string;
  provider?: string | null;
  vkMiniApp?: boolean;
}

export interface AuthConfigDto {
  yandexIdEnabled: boolean;
  vkIdEnabled: boolean;
  vkMiniAppEnabled: boolean;
  devAuthEnabled: boolean;
  phoneAuthEnabled: boolean;
  passwordAuthEnabled: boolean;
  captchaRequired: boolean;
}

export interface PhoneCaptchaDto {
  captchaId: string;
  image: string;
  expiresInSeconds: number;
}

export interface PhoneCodeSentDto {
  success: boolean;
  expiresInSeconds: number;
  resendAfterSeconds: number;
}

export interface AuthProfileDto {
  accountId: string;
  displayName: string;
}

export interface PlayerProfileDto {
  accountId: string;
  displayName: string;
  gender?: 'female' | 'male' | null;
  faculty?: string | null;
  profileCompleted: boolean;
  facultyDisplayName?: string | null;
  robeColor?: string | null;
  hatColor?: string | null;
  starterSpellIds: string[];
}

export interface PlayerProfileSaveResultDto {
  success: boolean;
  profile: PlayerProfileDto;
}

export interface PaymentCapabilitiesDto {
  vkVotesEnabled: boolean;
  vkVotesRequiresMiniApp: boolean;
  yookassaEnabled: boolean;
  yookassaRequiresStandalone: boolean;
}

export interface WalletDto {
  playerId: string;
  galleons: number;
  tickets: number;
  version: number;
  updatedAtUtc: string;
  updatedServerTick?: number;
}

export interface ConsumeEffectDto {
  effectKey: string;
  displayText: string;
  durationSeconds: number;
  cosmeticOnly: boolean;
  manaRestorePercent?: number | null;
}

export interface ManaStateDto {
  currentMana: number;
  maxMana: number;
  regenerationPercentPerMinute: number;
}

export interface ShopItemDto {
  itemId: string;
  title: string;
  description: string;
  kind: ShopItemKind;
  priceGalleons: number;
  priceTickets?: number | null;
  iconKey: string;
  metadataJson: string;
  maxManaBonus?: number | null;
  consumeEffect?: ConsumeEffectDto | null;
}

export interface RedeemResultDto {
  success: boolean;
  errorCode: ErrorCode;
  itemId: string;
  ticketsSpent: number;
  wallet?: WalletDto;
  ledgerEntryId?: string | null;
  message?: string | null;
  isReplay?: boolean;
}

export interface AccountSettingsDto {
  quality: QualityLevel;
  reducedMotion: boolean;
  mute: boolean;
  volume: number;
  equippedCosmetics: Record<string, string>;
  spellBar?: string[] | null;
  tutorialDone?: boolean;
  hintsSeen?: boolean;
}

/** Игровое состояние аккаунта: в PUT уходят только изменённые поля, остальные сервер сохраняет. */
export interface AccountStatePatch {
  spellBar?: string[];
  tutorialDone?: true;
  hintsSeen?: true;
}

export interface AccountSettingsResultDto {
  success: boolean;
  errorCode: ErrorCode;
  settings?: AccountSettingsDto | null;
  message?: string | null;
}

export interface ShopCatalogDto {
  catalogVersion: number;
  items: ShopItemDto[];
}

export interface InventoryItemDto {
  id: string;
  itemId: string;
  quantity: number;
  acquiredAtUtc: string;
  updatedAtUtc: string;
}

export interface LedgerEntryDto {
  id: string;
  galleonsDelta: number;
  ticketsDelta: number;
  reason: string;
  itemId?: string | null;
  referenceId?: string | null;
  createdAtUtc: string;
}

export interface PurchaseResultDto {
  success: boolean;
  errorCode: ErrorCode;
  itemId: string;
  quantity: number;
  wallet?: WalletDto;
  ledgerEntryId?: string | null;
  message?: string | null;
  isReplay?: boolean;
}

export interface ConsumeResultDto {
  success: boolean;
  errorCode: ErrorCode;
  itemId: string;
  quantity: number;
  remainingQuantity: number;
  effect?: ConsumeEffectDto | null;
  mana?: ManaStateDto | null;
  manaRestored?: number | null;
  wallet?: WalletDto;
  ledgerEntryId?: string | null;
  message?: string | null;
  isReplay?: boolean;
}

export type PaymentOrderStatus = 'pending' | 'completed' | 'failed' | 'cancelled' | 'refunded';

export interface PaymentPackageDto {
  packageId: string;
  title: string;
  description: string;
  galleonsAmount: number;
  amountMinorUnits: number;
  currency: string;
  votesAmount?: number | null;
}

export interface PaymentOrderDto {
  orderId: string;
  playerId: string;
  packageId?: string | null;
  provider: string;
  status: PaymentOrderStatus;
  galleonsAmount: number;
  amountMinorUnits: number;
  currency: string;
  providerPaymentId?: string | null;
  confirmationUrl?: string | null;
  createdAtUtc: string;
  completedAtUtc?: string | null;
  isReplay: boolean;
  votesAmount?: number | null;
  appOrderId?: number | null;
  externalItemId?: string | null;
  isTestMode?: boolean;
  externalUserId?: string | null;
}

export interface PaymentOrderResultDto {
  success: boolean;
  errorCode: string | number;
  order?: PaymentOrderDto | null;
  message?: string | null;
}

export interface PaymentCallbackResultDto {
  success: boolean;
  errorCode: string | number;
  orderId?: string | null;
  status?: PaymentOrderStatus | null;
  wallet?: WalletDto | null;
  alreadyProcessed: boolean;
  message?: string | null;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string | number;
  readonly body?: unknown;
  readonly retryAfterSeconds?: number;

  constructor(status: number, message: string, code?: string | number, body?: unknown, retryAfterSeconds?: number) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = code;
    this.body = body;
    this.retryAfterSeconds = retryAfterSeconds;
  }

  get isUnauthorized(): boolean {
    return this.status === 401;
  }

  get isUnavailable(): boolean {
    return this.status === 404 || this.status === 501 || this.status === 503;
  }
}

const ERROR_CODE_NAMES: Record<number, ErrorCode> = {
  0: ErrorCode.UNSPECIFIED,
  1: ErrorCode.PROTOCOL_VERSION_MISMATCH,
  2: ErrorCode.UNAUTHENTICATED,
  3: ErrorCode.PERMISSION_DENIED,
  4: ErrorCode.INVALID_PAYLOAD,
  5: ErrorCode.PAYLOAD_TOO_LARGE,
  6: ErrorCode.RATE_LIMITED,
  7: ErrorCode.STALE_FENCING_SESSION,
  8: ErrorCode.INSTANCE_FULL,
  9: ErrorCode.INSTANCE_NOT_FOUND,
  10: ErrorCode.TRANSFER_TOKEN_INVALID,
  11: ErrorCode.NOT_FOUND,
  12: ErrorCode.CONFLICT,
  13: ErrorCode.INSUFFICIENT_FUNDS,
  14: ErrorCode.IDEMPOTENCY_CONFLICT,
  15: ErrorCode.RESYNC_REQUIRED,
  16: ErrorCode.INTERNAL,
  17: ErrorCode.INSUFFICIENT_MANA,
};

const ERROR_NAME_TO_CODE = new Map<string, ErrorCode>(
  Object.entries(ErrorCode)
    .filter(([, value]) => typeof value === 'number')
    .map(([name, value]) => [name.toLowerCase(), value as ErrorCode]),
);

const PAYMENT_STATUS_NAMES: Record<number, PaymentOrderStatus> = {
  0: 'pending',
  1: 'completed',
  2: 'failed',
  3: 'cancelled',
  4: 'refunded',
};

function normalizeErrorCode(value: unknown): ErrorCode {
  if (typeof value === 'number') {
    return ERROR_CODE_NAMES[value] ?? ErrorCode.UNSPECIFIED;
  }
  if (typeof value === 'string') {
    const trimmed = value.trim().toLowerCase();
    if (/^\d+$/.test(trimmed)) {
      return ERROR_CODE_NAMES[Number(trimmed)] ?? ErrorCode.UNSPECIFIED;
    }
    return ERROR_NAME_TO_CODE.get(trimmed)
      ?? ERROR_NAME_TO_CODE.get(trimmed.replace(/^error_code_/, ''))
      ?? ErrorCode.UNSPECIFIED;
  }
  return ErrorCode.UNSPECIFIED;
}

function normalizeShopKind(value: unknown): ShopItemKind {
  if (typeof value === 'number') {
    return value as ShopItemKind;
  }
  if (typeof value === 'string') {
    const normalized = value.trim().toLowerCase().replace(/^shop_item_kind_/, '');
    if (normalized === 'consumable') return ShopItemKind.CONSUMABLE;
    if (normalized === 'cosmetic') return ShopItemKind.COSMETIC;
    if (normalized === 'snowclearer' || normalized === 'snow_clearer') return ShopItemKind.SNOW_CLEARER;
  }
  return ShopItemKind.UNSPECIFIED;
}

function normalizePaymentStatus(value: unknown): PaymentOrderStatus {
  if (typeof value === 'number') {
    return PAYMENT_STATUS_NAMES[value] ?? 'pending';
  }
  if (typeof value === 'string') {
    const normalized = value.trim().toLowerCase();
    if (normalized === 'completed' || normalized === 'failed' || normalized === 'cancelled' || normalized === 'refunded') {
      return normalized;
    }
  }
  return 'pending';
}

export const DEFAULT_REQUEST_TIMEOUT_MS = 15_000;
export const AUTH_BOOTSTRAP_TIMEOUT_MS = 8_000;
export const RETRY_BASE_DELAY_MS = 300;

const REQUEST_TIMEOUT_MESSAGE = 'Сервер не ответил вовремя. Попробуйте ещё раз.';
const RETRYABLE_GET_STATUSES = new Set([0, 408, 502, 503, 504]);

function parseRetryAfterSeconds(value: string | null): number | undefined {
  if (!value) return undefined;
  const trimmed = value.trim();
  if (!/^\d+$/.test(trimmed)) return undefined;
  const seconds = Number(trimmed);
  return Number.isFinite(seconds) ? seconds : undefined;
}

export async function requestJson<T>(
  path: string,
  init: RequestInit = {},
  timeoutMs: number = DEFAULT_REQUEST_TIMEOUT_MS,
): Promise<T> {
  const headers = new Headers(init.headers);
  if (init.body !== undefined && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  headers.set('Accept', 'application/json');

  const controller = new AbortController();
  let timedOut = false;
  const externalSignal = init.signal ?? undefined;
  let onExternalAbort: (() => void) | undefined;
  if (externalSignal) {
    if (externalSignal.aborted) {
      controller.abort(externalSignal.reason);
    } else {
      onExternalAbort = () => controller.abort(externalSignal.reason);
      externalSignal.addEventListener('abort', onExternalAbort, { once: true });
    }
  }
  const timer = timeoutMs > 0 && Number.isFinite(timeoutMs)
    ? setTimeout(() => {
        timedOut = true;
        controller.abort();
      }, timeoutMs)
    : undefined;

  try {
    let response: Response;
    try {
      response = await fetch(path, {
        ...init,
        headers,
        credentials: 'same-origin',
        signal: controller.signal,
      });
    } catch (error) {
      if (timedOut) {
        throw new ApiError(0, REQUEST_TIMEOUT_MESSAGE);
      }
      throw new ApiError(0, `Сервер недоступен (${error instanceof Error ? error.message : 'network error'})`);
    }

    if (response.status === 204) {
      return undefined as T;
    }

    let text: string;
    try {
      text = await response.text();
    } catch (error) {
      if (timedOut) {
        throw new ApiError(0, REQUEST_TIMEOUT_MESSAGE);
      }
      throw new ApiError(0, `Сервер недоступен (${error instanceof Error ? error.message : 'network error'})`);
    }
    let body: unknown = undefined;
    if (text.length > 0) {
      try {
        body = JSON.parse(text);
      } catch {
        body = text;
      }
    }

    if (!response.ok) {
      const record = typeof body === 'object' && body !== null ? body as Record<string, unknown> : undefined;
      const message = typeof record?.message === 'string'
        ? record.message
        : typeof record?.error === 'string'
          ? record.error
          : typeof body === 'string' && body.length > 0 && body.length < 300
            ? body
            : `HTTP ${response.status} ${response.statusText}`;
      const headerRetryAfter = response.status === 429
        ? parseRetryAfterSeconds(response.headers.get('Retry-After'))
        : undefined;
      const bodyRetryAfter = response.status === 429
        && typeof record?.retryAfterSeconds === 'number'
        && Number.isFinite(record.retryAfterSeconds)
        ? record.retryAfterSeconds
        : undefined;
      const retryAfterSeconds = headerRetryAfter ?? bodyRetryAfter;
      throw new ApiError(response.status, message, record?.errorCode as string | number | undefined, body, retryAfterSeconds);
    }

    return body as T;
  } finally {
    if (timer !== undefined) {
      clearTimeout(timer);
    }
    if (externalSignal && onExternalAbort) {
      externalSignal.removeEventListener('abort', onExternalAbort);
    }
  }
}

function waitForRetry(ms: number, signal?: AbortSignal): Promise<void> {
  if (!signal) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }
  if (signal.aborted) return Promise.resolve();
  return new Promise((resolve) => {
    const onAbort = (): void => {
      clearTimeout(timer);
      signal.removeEventListener('abort', onAbort);
      resolve();
    };
    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    signal.addEventListener('abort', onAbort, { once: true });
  });
}

/**
 * Retries a safe GET once after a transient transport/server failure.
 * Existing requestJson semantics remain untouched for every other caller.
 */
export async function requestJsonWithRetry<T>(
  path: string,
  init: RequestInit = {},
  timeoutMs: number = DEFAULT_REQUEST_TIMEOUT_MS,
  retryDelayMs: number = RETRY_BASE_DELAY_MS,
): Promise<T> {
  const method = (init.method ?? 'GET').toUpperCase();
  if (method !== 'GET') {
    return requestJson<T>(path, init, timeoutMs);
  }
  const externalSignal = init.signal ?? undefined;
  try {
    return await requestJson<T>(path, init, timeoutMs);
  } catch (error) {
    if (
      externalSignal?.aborted
      || !(error instanceof ApiError)
      || !RETRYABLE_GET_STATUSES.has(error.status)
    ) {
      throw error;
    }
    const baseDelay = Math.max(0, retryDelayMs);
    const jitter = baseDelay > 0 ? Math.floor(Math.random() * (baseDelay / 2)) : 0;
    await waitForRetry(baseDelay + jitter, externalSignal);
    if (externalSignal?.aborted) throw error;
    return requestJson<T>(path, init, timeoutMs);
  }
}

function normalizeWallet(raw: WalletDto | undefined | null): WalletDto | undefined {
  if (!raw) return undefined;
  return {
    playerId: String(raw.playerId ?? ''),
    galleons: Number(raw.galleons ?? 0),
    tickets: Number(raw.tickets ?? 0),
    version: Number(raw.version ?? 0),
    updatedAtUtc: String(raw.updatedAtUtc ?? ''),
    updatedServerTick: raw.updatedServerTick !== undefined ? Number(raw.updatedServerTick) : undefined,
  };
}

function normalizeConsumeEffect(raw: ConsumeEffectDto | undefined | null): ConsumeEffectDto | null {
  if (!raw) return null;
  return {
    effectKey: String(raw.effectKey ?? ''),
    displayText: String(raw.displayText ?? ''),
    durationSeconds: Number(raw.durationSeconds ?? 0),
    cosmeticOnly: Boolean(raw.cosmeticOnly),
    manaRestorePercent: raw.manaRestorePercent === undefined || raw.manaRestorePercent === null
      ? null
      : Number(raw.manaRestorePercent),
  };
}

export function normalizeManaState(raw: ManaStateDto | undefined | null): ManaStateDto | null {
  if (!raw) return null;
  const currentMana = Number(raw.currentMana ?? 0);
  const maxMana = Number(raw.maxMana ?? 0);
  const regenerationPercentPerMinute = Number(raw.regenerationPercentPerMinute ?? 0);
  return {
    currentMana: Number.isFinite(currentMana) ? currentMana : 0,
    maxMana: Number.isFinite(maxMana) ? Math.max(0, maxMana) : 0,
    regenerationPercentPerMinute: Number.isFinite(regenerationPercentPerMinute) ? Math.max(0, regenerationPercentPerMinute) : 0,
  };
}

function normalizeShopItem(raw: ShopItemDto): ShopItemDto {
  return {
    itemId: raw.itemId,
    title: raw.title,
    description: raw.description,
    kind: normalizeShopKind(raw.kind),
    priceGalleons: Number(raw.priceGalleons ?? 0),
    priceTickets: raw.priceTickets === undefined || raw.priceTickets === null ? null : Number(raw.priceTickets),
    iconKey: raw.iconKey,
    metadataJson: raw.metadataJson ?? '{}',
    maxManaBonus: raw.maxManaBonus === undefined || raw.maxManaBonus === null ? null : Number(raw.maxManaBonus),
    consumeEffect: normalizeConsumeEffect(raw.consumeEffect),
  };
}

function normalizeAccountSettingsResult(raw: AccountSettingsResultDto): AccountSettingsResultDto {
  if (!raw?.settings) return { ...raw, errorCode: normalizeErrorCode(raw?.errorCode) };
  const s = raw.settings;
  return {
    ...raw,
    errorCode: normalizeErrorCode(raw.errorCode),
    settings: {
      quality: s.quality === 'low' ? 'low' : 'high',
      reducedMotion: Boolean(s.reducedMotion),
      mute: Boolean(s.mute),
      volume: Math.min(1, Math.max(0, Number(s.volume ?? 0.7))),
      equippedCosmetics: { ...(s.equippedCosmetics ?? {}) },
      spellBar: Array.isArray(s.spellBar) ? s.spellBar.map((id) => (typeof id === 'string' ? id : '')) : null,
      tutorialDone: s.tutorialDone === true,
      hintsSeen: s.hintsSeen === true,
    },
  };
}

function normalizeOrder(raw: PaymentOrderDto): PaymentOrderDto {
  return {
    ...raw,
    status: normalizePaymentStatus(raw.status),
    galleonsAmount: Number(raw.galleonsAmount ?? 0),
    amountMinorUnits: Number(raw.amountMinorUnits ?? 0),
    isReplay: Boolean(raw.isReplay),
    votesAmount: raw.votesAmount === undefined || raw.votesAmount === null ? null : Number(raw.votesAmount),
    appOrderId: raw.appOrderId === undefined || raw.appOrderId === null ? null : Number(raw.appOrderId),
    externalItemId: raw.externalItemId ?? null,
    isTestMode: Boolean(raw.isTestMode),
    externalUserId: raw.externalUserId ?? null,
  };
}

export const api = {
  async getAuthConfig(): Promise<AuthConfigDto> {
    const raw = await requestJsonWithRetry<AuthConfigDto>('/api/auth/config', {}, AUTH_BOOTSTRAP_TIMEOUT_MS);
    return {
      yandexIdEnabled: Boolean(raw?.yandexIdEnabled),
      vkIdEnabled: Boolean(raw?.vkIdEnabled),
      vkMiniAppEnabled: Boolean(raw?.vkMiniAppEnabled),
      devAuthEnabled: Boolean(raw?.devAuthEnabled),
      phoneAuthEnabled: Boolean(raw?.phoneAuthEnabled),
      passwordAuthEnabled: Boolean(raw?.passwordAuthEnabled),
      captchaRequired: Boolean(raw?.captchaRequired),
    };
  },

  async getPhoneCaptcha(): Promise<PhoneCaptchaDto> {
    const raw = await requestJson<PhoneCaptchaDto>('/api/auth/phone/captcha');
    return {
      captchaId: String(raw?.captchaId ?? ''),
      image: String(raw?.image ?? ''),
      expiresInSeconds: Number(raw?.expiresInSeconds ?? 0),
    };
  },

  async sendPhoneCode(phone: string, captchaId: string, captchaAnswer: string): Promise<PhoneCodeSentDto> {
    const raw = await requestJson<PhoneCodeSentDto>('/api/auth/phone/send-code', {
      method: 'POST',
      body: JSON.stringify({ phone, captchaId, captchaAnswer }),
    });
    return {
      success: Boolean(raw?.success),
      expiresInSeconds: Number(raw?.expiresInSeconds ?? 0),
      resendAfterSeconds: Number(raw?.resendAfterSeconds ?? 0),
    };
  },

  async verifyPhoneCode(phone: string, code: string): Promise<AuthProfileDto> {
    const raw = await requestJson<AuthProfileDto>('/api/auth/phone/verify', {
      method: 'POST',
      body: JSON.stringify({ phone, code }),
    });
    return {
      accountId: String(raw?.accountId ?? ''),
      displayName: String(raw?.displayName ?? ''),
    };
  },

  async loginWithPassword(login: string, password: string): Promise<AuthProfileDto> {
    const raw = await requestJson<AuthProfileDto>('/api/auth/password/login', {
      method: 'POST',
      body: JSON.stringify({ login, password }),
    });
    return {
      accountId: String(raw?.accountId ?? ''),
      displayName: String(raw?.displayName ?? ''),
    };
  },

  async updateProfile(displayName: string): Promise<AuthProfileDto> {
    const raw = await requestJson<AuthProfileDto>('/api/auth/profile', {
      method: 'PUT',
      body: JSON.stringify({ displayName }),
    });
    return {
      accountId: String(raw?.accountId ?? ''),
      displayName: String(raw?.displayName ?? ''),
    };
  },

  async loginVkMiniApp(launchParams: string, displayName?: string): Promise<{ accountId: string; displayName: string }> {
    return requestJson('/api/auth/vk-mini-app/session', {
      method: 'POST',
      body: JSON.stringify({
        launchParams,
        displayName: displayName?.trim() || undefined,
      }),
    });
  },

  async getSession(): Promise<SessionInfo | null> {
    try {
      return await requestJsonWithRetry<SessionInfo>('/api/auth/session', {}, AUTH_BOOTSTRAP_TIMEOUT_MS);
    } catch (error) {
      if (error instanceof ApiError && error.status === 401) {
        return null;
      }
      throw error;
    }
  },

  async getPlayerProfile(): Promise<PlayerProfileDto> {
    return requestJson<PlayerProfileDto>('/api/account/profile/');
  },

  async savePlayerProfile(input: { displayName: string; gender: 'female' | 'male'; faculty: string }): Promise<PlayerProfileSaveResultDto> {
    return requestJson<PlayerProfileSaveResultDto>('/api/account/profile/', {
      method: 'PUT',
      body: JSON.stringify(input),
    });
  },

  async devLogin(displayName: string): Promise<{ displayName: string }> {
    return requestJson('/api/auth/dev-login', {
      method: 'POST',
      body: JSON.stringify({ displayName }),
    });
  },

  async logout(): Promise<void> {
    await requestJson('/api/auth/logout', { method: 'POST' });
  },

  async getCatalog(): Promise<ShopCatalogDto> {
    const raw = await requestJson<ShopCatalogDto>('/api/economy/catalog');
    return {
      catalogVersion: Number(raw.catalogVersion ?? 1),
      items: (raw.items ?? []).map(normalizeShopItem),
    };
  },

  async getWallet(): Promise<WalletDto> {
    const raw = await requestJsonWithRetry<WalletDto>('/api/economy/wallet');
    return normalizeWallet(raw)!;
  },

  async getInventory(): Promise<InventoryItemDto[]> {
    return requestJson('/api/economy/inventory');
  },

  async getLedger(limit = 50): Promise<LedgerEntryDto[]> {
    return requestJson(`/api/economy/ledger?limit=${encodeURIComponent(String(limit))}`);
  },

  async consumeItem(itemId: string, idempotencyKey: string, quantity = 1): Promise<ConsumeResultDto> {
    const raw = await requestJson<ConsumeResultDto>('/api/economy/consume', {
      method: 'POST',
      headers: { 'Idempotency-Key': idempotencyKey },
      body: JSON.stringify({ itemId, quantity, idempotencyKey }),
    });
    return {
      ...raw,
      errorCode: normalizeErrorCode(raw.errorCode),
      effect: normalizeConsumeEffect(raw.effect),
      mana: normalizeManaState(raw.mana),
      manaRestored: raw.manaRestored === undefined || raw.manaRestored === null ? null : Number(raw.manaRestored),
      wallet: normalizeWallet(raw.wallet),
    };
  },

  async getMana(): Promise<ManaStateDto> {
    const raw = await requestJson<ManaStateDto>('/api/economy/mana');
    return normalizeManaState(raw) ?? { currentMana: 0, maxMana: 0, regenerationPercentPerMinute: 0 };
  },

  async redeemItem(itemId: string, idempotencyKey: string): Promise<RedeemResultDto> {
    const raw = await requestJson<RedeemResultDto>('/api/economy/redeem', {
      method: 'POST',
      headers: { 'Idempotency-Key': idempotencyKey },
      body: JSON.stringify({ itemId, idempotencyKey }),
    });
    return { ...raw, errorCode: normalizeErrorCode(raw.errorCode), wallet: normalizeWallet(raw.wallet) };
  },

  async getAccountSettings(): Promise<AccountSettingsResultDto> {
    const raw = await requestJsonWithRetry<AccountSettingsResultDto>('/api/account/settings');
    return normalizeAccountSettingsResult(raw);
  },

  async putAccountSettings(
    settings: ClientSettings,
    // null — оставить надетое как есть.
    equippedCosmetics: Record<string, string> | null,
    accountState: AccountStatePatch = {},
  ): Promise<AccountSettingsResultDto> {
    const raw = await requestJson<AccountSettingsResultDto>('/api/account/settings', {
      method: 'PUT',
      // Запрос должен дойти, даже если страница закрывается.
      keepalive: true,
      body: JSON.stringify({
        quality: settings.quality,
        reducedMotion: settings.reducedMotion,
        mute: settings.muted,
        volume: settings.volume,
        equippedCosmetics,
        ...accountState,
      }),
    });
    return normalizeAccountSettingsResult(raw);
  },

  async devGrant(galleons: number, tickets: number, idempotencyKey: string): Promise<PurchaseResultDto> {
    const raw = await requestJson<PurchaseResultDto>('/api/economy/dev/grant', {
      method: 'POST',
      headers: { 'Idempotency-Key': idempotencyKey },
      body: JSON.stringify({ galleons, tickets, idempotencyKey }),
    });
    return { ...raw, errorCode: normalizeErrorCode(raw.errorCode), wallet: normalizeWallet(raw.wallet) };
  },

  async getPaymentPackages(): Promise<PaymentPackageDto[]> {
    const raw = await requestJson<PaymentPackageDto[]>('/api/payments/packages');
    return (raw ?? []).map((pkg) => ({
      ...pkg,
      galleonsAmount: Number(pkg.galleonsAmount ?? 0),
      amountMinorUnits: Number(pkg.amountMinorUnits ?? 0),
      votesAmount: pkg.votesAmount === undefined || pkg.votesAmount === null ? null : Number(pkg.votesAmount),
    }));
  },

  async getPaymentCapabilities(): Promise<PaymentCapabilitiesDto> {
    const raw = await requestJsonWithRetry<PaymentCapabilitiesDto>('/api/payments/capabilities');
    return {
      vkVotesEnabled: Boolean(raw?.vkVotesEnabled),
      vkVotesRequiresMiniApp: Boolean(raw?.vkVotesRequiresMiniApp),
      yookassaEnabled: Boolean(raw?.yookassaEnabled),
      yookassaRequiresStandalone: Boolean(raw?.yookassaRequiresStandalone),
    };
  },

  async createPaymentOrder(packageId: string, idempotencyKey: string, provider = 'mock'): Promise<PaymentOrderResultDto> {
    const raw = await requestJson<PaymentOrderResultDto>('/api/payments/orders', {
      method: 'POST',
      headers: { 'Idempotency-Key': idempotencyKey },
      body: JSON.stringify({ packageId, idempotencyKey, provider }),
    });
    return { ...raw, order: raw.order ? normalizeOrder(raw.order) : raw.order };
  },

  async getPaymentOrder(orderId: string): Promise<PaymentOrderDto> {
    const raw = await requestJson<PaymentOrderDto>(`/api/payments/orders/${encodeURIComponent(orderId)}`);
    return normalizeOrder(raw);
  },

  async mockPaymentCallback(orderId: string): Promise<PaymentCallbackResultDto> {
    const raw = await requestJson<PaymentCallbackResultDto>(
      `/api/payments/orders/${encodeURIComponent(orderId)}/mock-callback`,
      { method: 'POST', body: '{}' },
    );
    return { ...raw, wallet: normalizeWallet(raw.wallet), status: raw.status ? normalizePaymentStatus(raw.status) : raw.status };
  },
};

export function httpStatusForErrorCode(code: ErrorCode): number {
  switch (code) {
    case ErrorCode.UNSPECIFIED: return 200;
    case ErrorCode.UNAUTHENTICATED: return 401;
    case ErrorCode.PERMISSION_DENIED: return 403;
    case ErrorCode.NOT_FOUND: return 404;
    case ErrorCode.INSUFFICIENT_FUNDS: return 402;
    case ErrorCode.IDEMPOTENCY_CONFLICT:
    case ErrorCode.CONFLICT:
    case ErrorCode.STALE_FENCING_SESSION: return 409;
    case ErrorCode.RATE_LIMITED: return 429;
    case ErrorCode.INTERNAL: return 500;
    default: return 400;
  }
}

export function describeErrorCode(code: ErrorCode): string {
  switch (code) {
    case ErrorCode.INSUFFICIENT_FUNDS:
      return 'Недостаточно галлеонов.';
    case ErrorCode.INSUFFICIENT_MANA:
      return 'Недостаточно маны. Подождите восстановления или используйте еду и зелья.';
    case ErrorCode.IDEMPOTENCY_CONFLICT:
      return 'Конфликт ключа идемпотентности: операция уже выполнена с другими параметрами.';
    case ErrorCode.RATE_LIMITED:
      return 'Слишком много запросов. Подождите немного.';
    case ErrorCode.PERMISSION_DENIED:
      return 'Действие недоступно.';
    case ErrorCode.NOT_FOUND:
      return 'Предмет или операция не найдены.';
    case ErrorCode.UNAUTHENTICATED:
      return 'Сессия истекла. Войдите снова.';
    case ErrorCode.CONFLICT:
      return 'Операция конфликтует с текущим состоянием.';
    default:
      return 'Операция не выполнена.';
  }
}
