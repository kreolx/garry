import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';

export default function globalSetup(): void {
  if (process.env.E2E_SKIP_INFRA === '1') {
    return;
  }

  const rootDir = path.resolve(__dirname, '..');
  const envFile = path.join(rootDir, '.env');
  const composeArgs = ['compose'];
  if (fs.existsSync(envFile)) {
    composeArgs.push('--env-file', '.env');
  }
  composeArgs.push('-f', 'deploy/compose.yaml', 'up', '-d', '--wait', 'postgres', 'redis');

  execFileSync('docker', composeArgs, { cwd: rootDir, stdio: 'inherit' });
  execFileSync(
    'dotnet',
    ['ef', 'database', 'update', '--project', 'server/Hogsmeade.Server/Hogsmeade.Server.csproj'],
    { cwd: rootDir, stdio: 'inherit' },
  );
}
