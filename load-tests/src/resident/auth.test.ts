import assert from 'node:assert/strict';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import type { HeadlessBot } from '../bot.js';
import { defaultConfig } from '../config.js';
import {
  DevAuthProvider,
  loadPasswordCredentials,
  PasswordAuthProvider,
  type AuthHttpClient,
  type AuthHttpResponse,
} from './auth.js';

function tempDir(): string {
  return mkdtempSync(path.join(os.tmpdir(), 'resident-auth-'));
}

test('loadPasswordCredentials validates array and wrapped shapes without leaking values', () => {
  const dir = tempDir();
  try {
    const validPath = path.join(dir, 'valid.json');
    writeFileSync(validPath, JSON.stringify([
      { login: 'alice', password: 'secret-alice', displayName: 'Alice' },
      { login: 'bob', password: 'secret-bob' },
    ]), 'utf8');
    const valid = loadPasswordCredentials(validPath);
    assert.equal(valid.length, 2);
    assert.deepEqual(valid[0], { login: 'alice', password: 'secret-alice', displayName: 'Alice' });
    assert.deepEqual(valid[1], { login: 'bob', password: 'secret-bob', displayName: undefined });

    const wrappedPath = path.join(dir, 'wrapped.json');
    writeFileSync(wrappedPath, JSON.stringify({
      credentials: [{ login: 'carol', password: 'secret-carol' }],
    }), 'utf8');
    assert.equal(loadPasswordCredentials(wrappedPath).length, 1);

    const invalidCases: Array<{ name: string; text: string; pattern: RegExp }> = [
      { name: 'bad-json', text: '{oops', pattern: /not valid JSON/ },
      { name: 'empty-array', text: '[]', pattern: /at least one credential/ },
      { name: 'not-object', text: '123', pattern: /must be an array/ },
      { name: 'missing-login', text: JSON.stringify([{ password: 'super-secret-value' }]), pattern: /login must be a non-empty string/ },
      { name: 'missing-password', text: JSON.stringify([{ login: 'alice' }]), pattern: /password must be a non-empty string/ },
      { name: 'duplicate-login', text: JSON.stringify([
        { login: 'alice', password: 'secret-one' },
        { login: 'ALICE', password: 'secret-two' },
      ]), pattern: /duplicate login/ },
      { name: 'long-display-name', text: JSON.stringify([
        { login: 'alice', password: 'secret-one', displayName: 'x'.repeat(65) },
      ]), pattern: /at most 64/ },
      { name: 'control-display-name', text: JSON.stringify([
        { login: 'alice', password: 'secret-one', displayName: 'bad\u0000name' },
      ]), pattern: /control characters/ },
    ];
    for (const item of invalidCases) {
      const file = path.join(dir, `${item.name}.json`);
      writeFileSync(file, item.text, 'utf8');
      assert.throws(
        () => loadPasswordCredentials(file),
        (err: unknown) => {
          const message = err instanceof Error ? err.message : String(err);
          assert.match(message, item.pattern);
          assert.ok(!message.includes('super-secret-value'));
          assert.ok(!message.includes('secret-one'));
          assert.ok(!message.includes('secret-two'));
          return true;
        },
        item.name,
      );
    }
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

interface RecordedCall {
  method: string;
  path: string;
  options?: { json?: unknown; timeoutMs?: number };
}

function mockHttp(handler: (call: RecordedCall) => AuthHttpResponse): {
  client: AuthHttpClient;
  calls: RecordedCall[];
} {
  const calls: RecordedCall[] = [];
  return {
    calls,
    client: {
      async request<T = unknown>(
        method: string,
        requestPath: string,
        options?: { json?: unknown; timeoutMs?: number },
      ): Promise<AuthHttpResponse<T>> {
        const call = { method, path: requestPath, options };
        calls.push(call);
        return handler(call) as AuthHttpResponse<T>;
      },
    },
  };
}

test('password provider requires enough distinct credentials and never maps slots by modulo', () => {
  const credentials = [
    { login: 'wizard1', password: 'secret-pass-1', displayName: 'Wizard One' },
    { login: 'wizard2', password: 'secret-pass-2' },
  ];
  const { client } = mockHttp(() => ({
    statusCode: 200,
    headers: {},
    body: { accountId: 'acc-1' },
  }));
  assert.throws(
    () => new PasswordAuthProvider({ credentials, botCount: 3, http: client }),
    (err: unknown) => {
      const message = err instanceof Error ? err.message : String(err);
      assert.match(message, /at least one distinct credential per bot/i);
      assert.match(message, /3 bot\(s\).*2 credential\(s\)/);
      assert.ok(!message.includes('wizard1'));
      assert.ok(!message.includes('secret-pass-1'));
      return true;
    },
  );
});

test('password provider logs in via /api/auth/password/login and extracts session cookie', async () => {
  const credentials = [
    { login: 'wizard1', password: 'secret-pass-1', displayName: 'Wizard One' },
    { login: 'wizard2', password: 'secret-pass-2' },
    { login: 'wizard3', password: 'secret-pass-3', displayName: 'Wizard One' },
    { login: 'wizard4', password: 'secret-pass-4', displayName: 'Wizard Four' },
  ];
  const { client, calls } = mockHttp(() => ({
    statusCode: 200,
    headers: { 'set-cookie': ['other=x; Path=/', 'hogsmeade_session=abc123; Path=/; HttpOnly'] },
    body: { accountId: 'acc-1', displayName: 'Server Name' },
  }));
  const provider = new PasswordAuthProvider({
    credentials,
    botCount: 4,
    http: client,
    timeoutMs: 5000,
  });

  assert.equal(provider.identityFor(0).displayName, 'Wizard One');
  assert.equal(provider.identityFor(1).displayName, 'Bot_002');
  assert.equal(provider.identityFor(2).displayName, 'Wizard One_003');
  assert.equal(provider.identityFor(2).key, 'Wizard One_003');
  assert.equal(provider.identityFor(3).displayName, 'Wizard Four');

  const auth = provider.authenticatorFor(1);
  assert.ok(auth);
  const result = await auth({} as unknown as HeadlessBot, defaultConfig('custom'));
  assert.deepEqual(result, { cookie: 'hogsmeade_session=abc123', accountId: 'acc-1' });
  assert.equal(calls.length, 1);
  assert.equal(calls[0].method, 'POST');
  assert.equal(calls[0].path, '/api/auth/password/login');
  assert.deepEqual(calls[0].options?.json, {
    login: 'wizard2',
    password: 'secret-pass-2',
  });
  assert.equal(calls[0].options?.timeoutMs, 5000);

  // Slot 3 uses its own credential, never wrapping back to another slot's account.
  const other = await provider.authenticatorFor(3)!({} as unknown as HeadlessBot, defaultConfig('custom'));
  assert.equal(other.accountId, 'acc-1');
  assert.deepEqual(calls[1].options?.json, {
    login: 'wizard4',
    password: 'secret-pass-4',
  });
});

test('password provider ignores extra credentials beyond bot count', () => {
  const credentials = [
    { login: 'wizard1', password: 'secret-pass-1' },
    { login: 'wizard2', password: 'secret-pass-2' },
    { login: 'wizard3', password: 'secret-pass-3' },
  ];
  const { client } = mockHttp(() => ({
    statusCode: 200,
    headers: {},
    body: { accountId: 'acc-1' },
  }));
  const provider = new PasswordAuthProvider({ credentials, botCount: 2, http: client });
  assert.equal(provider.identityFor(1).displayName, 'Bot_002');
  assert.throws(() => provider.identityFor(2), /No password identity configured/);
  assert.throws(() => provider.authenticatorFor(2), /No password credential configured/);
});

test('password provider rejects HTTP errors, missing cookie/accountId and never includes secrets', async () => {
  const credentials = [{ login: 'wizard1', password: 'secret-pass-1' }];
  const config = defaultConfig('custom');

  const httpError = mockHttp(() => ({
    statusCode: 401,
    headers: {},
    body: { message: 'invalid_credentials' },
  }));
  const providerHttp = new PasswordAuthProvider({ credentials, botCount: 1, http: httpError.client });
  await assert.rejects(
    () => providerHttp.authenticatorFor(0)!({} as unknown as HeadlessBot, config),
    (err: unknown) => {
      const message = err instanceof Error ? err.message : String(err);
      assert.match(message, /HTTP 401/);
      assert.ok(!message.includes('wizard1'));
      assert.ok(!message.includes('secret-pass-1'));
      return true;
    },
  );

  const noCookie = mockHttp(() => ({
    statusCode: 200,
    headers: {},
    body: { accountId: 'acc-1' },
  }));
  const providerNoCookie = new PasswordAuthProvider({ credentials, botCount: 1, http: noCookie.client });
  await assert.rejects(
    () => providerNoCookie.authenticatorFor(0)!({} as unknown as HeadlessBot, config),
    /did not return hogsmeade_session cookie/,
  );

  const noAccount = mockHttp(() => ({
    statusCode: 200,
    headers: { 'set-cookie': 'hogsmeade_session=abc; Path=/' },
    body: {},
  }));
  const providerNoAccount = new PasswordAuthProvider({ credentials, botCount: 1, http: noAccount.client });
  await assert.rejects(
    () => providerNoAccount.authenticatorFor(0)!({} as unknown as HeadlessBot, config),
    /missing accountId/,
  );

  const network: AuthHttpClient = {
    async request<T = unknown>(): Promise<AuthHttpResponse<T>> {
      throw new Error('network down');
    },
  };
  const providerNetwork = new PasswordAuthProvider({ credentials, botCount: 1, http: network });
  await assert.rejects(
    () => providerNetwork.authenticatorFor(0)!({} as unknown as HeadlessBot, config),
    /network error/,
  );
});

test('dev provider uses deterministic Bot_### names and existing dev-login path', () => {
  const provider = new DevAuthProvider(3);
  assert.equal(provider.mode, 'dev');
  assert.deepEqual(provider.identityFor(0), { index: 0, key: 'Bot_001', displayName: 'Bot_001' });
  assert.deepEqual(provider.identityFor(2), { index: 2, key: 'Bot_003', displayName: 'Bot_003' });
  assert.equal(provider.authenticatorFor(0), undefined);
});
