import { readdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { promisify } from 'node:util';
import { gzip } from 'node:zlib';

const gzipAsync = promisify(gzip);
const root = path.resolve(process.argv[2] ?? 'client/dist');
const compressible = /\.(?:css|html|js|json|map|svg|txt|wasm|webmanifest)$/;
let compressedFiles = 0;
let savedBytes = 0;

async function compressDirectory(directory) {
  const entries = await readdir(directory, { withFileTypes: true });
  await Promise.all(entries.map(async (entry) => {
    const file = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      await compressDirectory(file);
      return;
    }
    if (!entry.isFile() || !compressible.test(entry.name)) return;
    const source = await readFile(file);
    if (source.length < 1024) return;
    const compressed = await gzipAsync(source, { level: 9 });
    if (compressed.length >= source.length) return;
    await writeFile(`${file}.gz`, compressed);
    compressedFiles += 1;
    savedBytes += source.length - compressed.length;
  }));
}

await compressDirectory(root);
console.log(`Precompressed ${compressedFiles} client files; saved ${(savedBytes / 1024 / 1024).toFixed(2)} MiB before transfer.`);
