import { spawn } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const args = process.argv.slice(2);
const portIdx = args.indexOf('--port');
const port = portIdx >= 0 ? args[portIdx + 1] : '8080';
const inMemory = args.includes('--in-memory');
const passthrough = args.filter((a, i) => a !== '--port' && a !== '--in-memory' && (portIdx < 0 || i !== portIdx + 1));

const env = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: 'Development',
  ASPNETCORE_URLS: `http://localhost:${port}`,
  HOGSMEADE_LOAD_SERVER_PROFILE: 'single-ip-load-profile',
  Realtime__IpConnectionsPerMinute: process.env.Realtime__IpConnectionsPerMinute ?? '100000',
  Realtime__IpMessagesPerSecond: process.env.Realtime__IpMessagesPerSecond ?? '2000000',
  'Logging__LogLevel__Microsoft.EntityFrameworkCore': process.env['Logging__LogLevel__Microsoft.EntityFrameworkCore'] ?? 'Warning',
  'Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command': process.env['Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command'] ?? 'Warning',
  'Logging__LogLevel__Microsoft.AspNetCore': process.env['Logging__LogLevel__Microsoft.AspNetCore'] ?? 'Warning',
};
if (inMemory) {
  env.Persistence__Provider = 'InMemory';
}

console.log(`[load-server] Starting unmodified Hogsmeade.Server on http://localhost:${port} (Development)`);
console.log(`[load-server] Single-IP load overrides: Realtime__IpConnectionsPerMinute=${env.Realtime__IpConnectionsPerMinute}, Realtime__IpMessagesPerSecond=${env.Realtime__IpMessagesPerSecond}`);
console.log(`[load-server] Persistence: ${inMemory ? 'InMemory' : 'configured (appsettings / env)'}`);

const child = spawn('dotnet', ['run', '--no-launch-profile', '--project', path.join(rootDir, 'server', 'Hogsmeade.Server'), ...passthrough], {
  cwd: rootDir,
  env,
  stdio: ['inherit', 'pipe', 'pipe'],
  windowsHide: false,
});

let forwardedBytes = 0;
const MAX_FORWARD_BYTES = 2 * 1024 * 1024;
function forwardCapped(stream, chunk) {
  if (forwardedBytes >= MAX_FORWARD_BYTES) return;
  forwardedBytes += chunk.length;
  if (forwardedBytes >= MAX_FORWARD_BYTES) {
    stream.write('[load-server] Server log forwarding capped at 2 MiB to prevent pipe backpressure; set Logging__LogLevel__Default=Warning to reduce volume.\n');
    return;
  }
  stream.write(chunk);
}

child.stdout.on('data', (chunk) => forwardCapped(process.stdout, chunk));
child.stderr.on('data', (chunk) => forwardCapped(process.stderr, chunk));

let shuttingDown = false;
function shutdown(signal) {
  if (shuttingDown) return;
  shuttingDown = true;
  try {
    if (process.platform === 'win32' && child.pid) {
      spawn('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore', windowsHide: true });
    } else {
      child.kill(signal);
    }
  } catch {
    // ignore
  }
  setTimeout(() => {
    if (!child.killed) {
      try { child.kill('SIGKILL'); } catch { /* ignore */ }
    }
  }, 4000).unref();
}

process.on('SIGINT', () => shutdown('SIGINT'));
process.on('SIGTERM', () => shutdown('SIGTERM'));
process.on('exit', () => shutdown('SIGTERM'));

child.on('exit', (code, signal) => {
  console.log(`[load-server] Server exited (code=${code}, signal=${signal})`);
  process.exit(code ?? 0);
});
