import { readFileSync } from 'node:fs';
import type { LoadConfig } from '../config.js';
import { extractSessionCookie } from '../http-client.js';
import {
  errorMessage,
  type BotAuthenticationResult,
  type BotAuthenticator,
  type ResidentBotIdentity,
} from './types.js';

export type ResidentAuthMode = 'dev' | 'password';

export interface PasswordCredential {
  login: string;
  password: string;
  displayName?: string;
}

export interface AuthHttpResponse<T = unknown> {
  statusCode: number;
  headers: Record<string, string | string[] | number | undefined>;
  body: T;
  rawBody?: string;
}

export interface AuthHttpClient {
  request<T = unknown>(
    method: string,
    path: string,
    options?: { json?: unknown; timeoutMs?: number },
  ): Promise<AuthHttpResponse<T>>;
}

export interface ResidentAuthProvider {
  readonly mode: ResidentAuthMode;
  identityFor(index: number): ResidentBotIdentity;
  authenticatorFor(index: number): BotAuthenticator | undefined;
  describe(): string;
  close?(): void;
}

const CONTROL_CHAR_RE = /[\u0000-\u001f\u007f]/;

function isNonEmptyString(value: unknown): value is string {
  return typeof value === 'string' && value.trim().length > 0;
}

function normalizeDisplayName(raw: unknown): string | undefined {
  if (raw === undefined || raw === null) return undefined;
  if (typeof raw !== 'string') throw new Error('displayName must be a string when provided');
  const trimmed = raw.trim();
  if (trimmed.length === 0) throw new Error('displayName must not be empty when provided');
  if (trimmed.length > 64) throw new Error('displayName must be at most 64 characters');
  if (CONTROL_CHAR_RE.test(trimmed)) throw new Error('displayName must not contain control characters');
  return trimmed;
}

/**
 * Load and validate a credentials JSON file. Supported shapes:
 *   [ { "login": "...", "password": "...", "displayName": "..." }, ... ]
 *   { "credentials": [ ...same entries... ] }
 * Secrets (login/password) are never included in error messages.
 */
export function loadPasswordCredentials(filePath: string): PasswordCredential[] {
  if (!isNonEmptyString(filePath)) {
    throw new Error('Credentials file path must not be empty');
  }
  let rawText: string;
  try {
    rawText = readFileSync(filePath, 'utf8');
  } catch (err) {
    throw new Error(`Cannot read credentials file '${filePath}': ${errorMessage(err)}`);
  }
  let parsed: unknown;
  try {
    parsed = JSON.parse(rawText);
  } catch {
    throw new Error(`Credentials file '${filePath}' is not valid JSON`);
  }

  let entries: unknown;
  if (Array.isArray(parsed)) {
    entries = parsed;
  } else if (parsed && typeof parsed === 'object' && Array.isArray((parsed as { credentials?: unknown }).credentials)) {
    entries = (parsed as { credentials: unknown[] }).credentials;
  } else {
    throw new Error('Credentials JSON must be an array of {login, password, displayName?} entries');
  }
  if (!Array.isArray(entries) || entries.length === 0) {
    throw new Error('Credentials JSON must contain at least one credential');
  }

  const result: PasswordCredential[] = [];
  const seenLogins = new Set<string>();
  for (let i = 0; i < entries.length; i += 1) {
    const entry = entries[i];
    if (!entry || typeof entry !== 'object' || Array.isArray(entry)) {
      throw new Error(`Credential entry ${i + 1} must be an object`);
    }
    const record = entry as Record<string, unknown>;
    if (!isNonEmptyString(record.login)) {
      throw new Error(`Credential entry ${i + 1}: login must be a non-empty string`);
    }
    if (CONTROL_CHAR_RE.test(record.login) || record.login.length > 256) {
      throw new Error(`Credential entry ${i + 1}: login is invalid`);
    }
    if (!isNonEmptyString(record.password)) {
      throw new Error(`Credential entry ${i + 1}: password must be a non-empty string`);
    }
    if (record.password.length > 4096 || CONTROL_CHAR_RE.test(record.password.replace(/[\r\n\t]/g, ''))) {
      throw new Error(`Credential entry ${i + 1}: password is invalid`);
    }
    const login = record.login.trim();
    const loginKey = login.toLowerCase();
    if (seenLogins.has(loginKey)) {
      throw new Error(`Credential entry ${i + 1}: duplicate login`);
    }
    seenLogins.add(loginKey);
    let displayName: string | undefined;
    try {
      displayName = normalizeDisplayName(record.displayName);
    } catch (err) {
      throw new Error(`Credential entry ${i + 1}: ${errorMessage(err)}`);
    }
    result.push({ login, password: record.password, displayName });
  }
  return result;
}

function buildIdentities(names: readonly string[]): ResidentBotIdentity[] {
  const used = new Set<string>();
  const identities: ResidentBotIdentity[] = [];
  for (let index = 0; index < names.length; index += 1) {
    const base = names[index]?.trim() || `Bot_${String(index + 1).padStart(3, '0')}`;
    let displayName = base;
    let suffix = 2;
    while (used.has(displayName.toLowerCase())) {
      displayName = `${base}_${String(index + 1).padStart(3, '0')}`;
      if (used.has(displayName.toLowerCase())) {
        displayName = `${base}_${suffix}`;
        suffix += 1;
      }
    }
    used.add(displayName.toLowerCase());
    identities.push({ index, key: displayName, displayName });
  }
  return identities;
}

export class DevAuthProvider implements ResidentAuthProvider {
  readonly mode = 'dev' as const;
  private readonly identities: ResidentBotIdentity[];

  constructor(botCount: number) {
    if (!Number.isInteger(botCount) || botCount <= 0) {
      throw new Error('botCount must be a positive integer');
    }
    this.identities = buildIdentities(
      Array.from({ length: botCount }, (_, i) => `Bot_${String(i + 1).padStart(3, '0')}`),
    );
  }

  identityFor(index: number): ResidentBotIdentity {
    const identity = this.identities[index];
    if (!identity) throw new Error(`No dev identity configured for bot index ${index}`);
    return identity;
  }

  authenticatorFor(_index: number): BotAuthenticator | undefined {
    // Explicit dev mode uses HeadlessBot's existing dev-login path.
    return undefined;
  }

  describe(): string {
    return `dev auth (${this.identities.length} deterministic Bot_### display names)`;
  }
}

export interface PasswordAuthProviderOptions {
  credentials: readonly PasswordCredential[];
  botCount: number;
  http: AuthHttpClient;
  timeoutMs?: number;
}

export class PasswordAuthProvider implements ResidentAuthProvider {
  readonly mode = 'password' as const;
  private readonly credentials: readonly PasswordCredential[];
  private readonly identities: ResidentBotIdentity[];
  private readonly http: AuthHttpClient;
  private readonly timeoutMs?: number;

  constructor(options: PasswordAuthProviderOptions) {
    if (!Number.isInteger(options.botCount) || options.botCount <= 0) {
      throw new Error('botCount must be a positive integer');
    }
    if (!options.credentials || options.credentials.length === 0) {
      throw new Error('At least one password credential is required');
    }
    if (options.credentials.length < options.botCount) {
      throw new Error(
        `Password auth requires at least one distinct credential per bot: ` +
        `${options.botCount} bot(s) requested but only ${options.credentials.length} credential(s) provided`,
      );
    }
    this.credentials = options.credentials;
    this.http = options.http;
    this.timeoutMs = options.timeoutMs;
    const names = Array.from({ length: options.botCount }, (_, index) => {
      const credential = this.credentials[index];
      return credential.displayName ?? `Bot_${String(index + 1).padStart(3, '0')}`;
    });
    this.identities = buildIdentities(names);
    // Additional credentials beyond botCount are intentionally ignored.
  }

  identityFor(index: number): ResidentBotIdentity {
    const identity = this.identities[index];
    if (!identity) throw new Error(`No password identity configured for bot index ${index}`);
    return identity;
  }

  authenticatorFor(index: number): BotAuthenticator {
    if (!Number.isInteger(index) || index < 0 || index >= this.identities.length) {
      throw new Error(`No password credential configured for bot index ${index}`);
    }
    const credential = this.credentials[index];
    return async (_bot, config: LoadConfig): Promise<BotAuthenticationResult> => {
      const timeoutMs = this.timeoutMs ?? config.handshakeTimeoutMs ?? 12_000;
      let response: AuthHttpResponse<{ accountId?: unknown; displayName?: unknown }>;
      try {
        response = await this.http.request<{ accountId?: unknown; displayName?: unknown }>(
          'POST',
          '/api/auth/password/login',
          {
            json: { login: credential.login, password: credential.password },
            timeoutMs,
          },
        );
      } catch {
        throw new Error('password login request failed (network error)');
      }
      if (response.statusCode !== 200) {
        throw new Error(`password login failed (HTTP ${response.statusCode})`);
      }
      const setCookie = response.headers['set-cookie'];
      const cookie = extractSessionCookie(
        typeof setCookie === 'string' || Array.isArray(setCookie)
          ? setCookie
          : undefined,
      );
      if (!cookie) {
        throw new Error('password login did not return hogsmeade_session cookie');
      }
      const accountId = typeof response.body?.accountId === 'string'
        ? response.body.accountId.trim()
        : '';
      if (!accountId) {
        throw new Error('password login response missing accountId');
      }
      return { cookie, accountId };
    };
  }

  describe(): string {
    return `password auth (${this.credentials.length} credential(s), ${this.identities.length} bot slot(s))`;
  }
}
