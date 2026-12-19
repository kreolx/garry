import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readFileSync, rmSync } from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const loadTestsDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const rootDir = path.resolve(loadTestsDir, '..');
const protoDir = path.join(rootDir, 'shared', 'proto');
const protoFile = path.join(protoDir, 'game.proto');
const outDir = path.join(loadTestsDir, 'src', 'generated');

function resolveProtoc() {
  if (process.env.PROTOC) {
    return path.resolve(process.env.PROTOC);
  }
  const protocDir = path.dirname(require.resolve('protoc/package.json'));
  const assets = JSON.parse(readFileSync(path.join(protocDir, 'assets.json'), 'utf8'));
  const asset = assets.find((entry) => entry.platform === process.platform && entry.arch === process.arch);
  if (!asset) {
    throw new Error(`No bundled protoc binary for ${process.platform}/${process.arch}. Set PROTOC to a protoc executable.`);
  }
  return path.join(protocDir, 'bin', asset.executable);
}

function resolveTsPlugin() {
  const executable = process.platform === 'win32' ? 'protoc-gen-ts.cmd' : 'protoc-gen-ts';
  const candidates = [loadTestsDir, rootDir]
    .map((dir) => path.join(dir, 'node_modules', '.bin', executable));
  const candidate = candidates.find((file) => existsSync(file));
  if (!candidate) {
    throw new Error(
      `protoc-gen-ts was not found. Checked: ${candidates.join(', ')}. ` +
      'Run `npm ci` in load-tests or in the repository root first.',
    );
  }
  return candidate;
}

if (!existsSync(protoFile)) {
  throw new Error(`Proto file not found: ${protoFile}`);
}

const protoc = resolveProtoc();
const plugin = resolveTsPlugin();

rmSync(outDir, { recursive: true, force: true });
mkdirSync(outDir, { recursive: true });

const result = spawnSync(protoc, [
  `--proto_path=${protoDir}`,
  `--plugin=protoc-gen-ts=${plugin}`,
  `--ts_out=${outDir}`,
  protoFile,
], { cwd: rootDir, stdio: 'inherit' });

if (result.error) {
  throw result.error;
}
if (result.status !== 0) {
  process.exit(result.status ?? 1);
}

console.log(`Generated load-tests protobuf contracts in ${path.relative(rootDir, outDir)}`);
