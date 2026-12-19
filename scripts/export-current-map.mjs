import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const target = path.join(rootDir, 'server', 'Hogsmeade.Server', 'World', 'custom-map.json');
const project = path.join(rootDir, 'server', 'Hogsmeade.Server', 'Hogsmeade.Server.csproj');

const result = spawnSync(
  'dotnet',
  ['run', '--project', project, '--configuration', 'Release', '--', '--export-custom-map', target],
  {
    cwd: rootDir,
    stdio: 'inherit',
    shell: process.platform === 'win32',
  },
);

if (result.error) {
  throw result.error;
}

if (result.status !== 0) {
  process.exit(result.status ?? 1);
}
