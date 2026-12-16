import { randomBytes, pbkdf2Sync } from 'node:crypto';
import { readFileSync } from 'node:fs';

process.stdout.on('error', (error) => {
  if (error.code === 'EPIPE') {
    process.exit(0);
  }
  throw error;
});

const PBKDF2_ITERATIONS = 210000;
const PBKDF2_KEY_LENGTH = 32;
const PBKDF2_DIGEST = 'sha256';
const SALT_LENGTH = 16;
const LOGIN_MAX_LENGTH = 128;
const DISPLAY_NAME_MAX_LENGTH = 64;
const PASSWORD_MAX_LENGTH = 256;

function printUsage() {
  process.stderr.write(
    [
      'Usage: node scripts/add-password-user.mjs <login> <display-name> [<password>|-]',
      '',
      'Prints a PostgreSQL INSERT/UPDATE statement for a password-based account',
      "(provider = 'password', external_id = normalized login).",
      "If <password> is omitted or '-', the password is read from stdin",
      '(one trailing newline is stripped).',
      'Login is normalized: trimmed and lowercased.',
      '',
    ].join('\n'),
  );
}

function fail(message) {
  process.stderr.write(`Error: ${message}\n`);
  process.exit(1);
}

function hasControlChar(value) {
  for (const ch of value) {
    const code = ch.codePointAt(0);
    if (code < 32 || code === 127) {
      return true;
    }
  }
  return false;
}

function normalizeLogin(rawLogin) {
  const login = rawLogin.trim().toLowerCase();
  if (login.length === 0) {
    fail('login must not be empty.');
  }
  if (login.length > LOGIN_MAX_LENGTH) {
    fail(`login must be at most ${LOGIN_MAX_LENGTH} characters.`);
  }
  for (const ch of login) {
    if (/\s/.test(ch) || ch.codePointAt(0) < 32 || ch.codePointAt(0) === 127) {
      fail('login must not contain whitespace or control characters.');
    }
  }
  return login;
}

function normalizeDisplayName(rawDisplayName) {
  const displayName = rawDisplayName.trim();
  if (displayName.length === 0) {
    fail('display name must not be empty.');
  }
  if (displayName.length > DISPLAY_NAME_MAX_LENGTH) {
    fail(`display name must be at most ${DISPLAY_NAME_MAX_LENGTH} characters.`);
  }
  if (hasControlChar(displayName)) {
    fail('display name must not contain control characters.');
  }
  return displayName;
}

function readPasswordFromStdin() {
  let raw;
  try {
    raw = readFileSync(0, 'utf8');
  } catch (error) {
    fail(`failed to read password from stdin: ${error.message}`);
  }
  if (raw.endsWith('\r\n')) {
    return raw.slice(0, -2);
  }
  if (raw.endsWith('\n')) {
    return raw.slice(0, -1);
  }
  return raw;
}

function validatePassword(password) {
  if (password.length === 0) {
    fail('password must not be empty.');
  }
  if (password.length > PASSWORD_MAX_LENGTH) {
    fail(`password must be at most ${PASSWORD_MAX_LENGTH} characters.`);
  }
  return password;
}

function escapeSqlLiteral(value) {
  return value.replaceAll("'", "''");
}

function hashPassword(password) {
  const salt = randomBytes(SALT_LENGTH);
  const hash = pbkdf2Sync(
    Buffer.from(password, 'utf8'),
    salt,
    PBKDF2_ITERATIONS,
    PBKDF2_KEY_LENGTH,
    PBKDF2_DIGEST,
  );
  return `pbkdf2-sha256$${PBKDF2_ITERATIONS}$${salt.toString('base64')}$${hash.toString('base64')}`;
}

const args = process.argv.slice(2);
if (args.length < 2 || args.length > 3) {
  printUsage();
  process.exit(1);
}

const [rawLogin, rawDisplayName, rawPassword] = args;
const login = normalizeLogin(rawLogin);
const displayName = normalizeDisplayName(rawDisplayName);
const password = validatePassword(
  rawPassword === undefined || rawPassword === '-' ? readPasswordFromStdin() : rawPassword,
);
const passwordHash = hashPassword(password);

const sql = [
  'INSERT INTO accounts (id, provider, external_id, display_name, created_at_utc, password_hash)',
  `VALUES (gen_random_uuid(), 'password', '${escapeSqlLiteral(login)}', '${escapeSqlLiteral(displayName)}', now(), '${escapeSqlLiteral(passwordHash)}')`,
  'ON CONFLICT (provider, external_id) DO UPDATE',
  'SET display_name = EXCLUDED.display_name, password_hash = EXCLUDED.password_hash;',
].join('\n');

process.stdout.write(`${sql}\n`);
