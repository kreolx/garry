import { createReadStream, existsSync } from 'node:fs';
import { mkdir, readFile, rename, stat, unlink, writeFile } from 'node:fs/promises';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const staticRoot = path.join(rootDir, 'tools', 'map-editor');
const mapRelativePath = 'server/Hogsmeade.Server/World/custom-map.json';
const mapPath = path.join(rootDir, ...mapRelativePath.split('/'));

const host = '127.0.0.1';
const parsedPort = Number.parseInt(process.env.MAP_EDITOR_PORT || '', 10);
const port = Number.isInteger(parsedPort) && parsedPort > 0 && parsedPort <= 65535 ? parsedPort : 5174;
const maxBodyBytes = 50 * 1024 * 1024;

const defaultDocument = () => ({ version: 1, enabled: false, chunks: {} });

const mimeTypes = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.webp': 'image/webp',
  '.ico': 'image/x-icon',
};

function isPlainObject(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function sendJson(res, statusCode, payload, extraHeaders = {}) {
  const body = JSON.stringify(payload);
  res.writeHead(statusCode, {
    'Content-Type': 'application/json; charset=utf-8',
    'Content-Length': Buffer.byteLength(body),
    'Cache-Control': 'no-store',
    ...extraHeaders,
  });
  res.end(body);
}

function sendText(res, statusCode, text, contentType = 'text/plain; charset=utf-8') {
  res.writeHead(statusCode, {
    'Content-Type': contentType,
    'Content-Length': Buffer.byteLength(text),
    'Cache-Control': 'no-store',
  });
  res.end(text);
}

async function readCurrentMap() {
  try {
    const text = await readFile(mapPath, 'utf8');
    return JSON.parse(text.replace(/^\uFEFF/, ''));
  } catch (error) {
    if (error && error.code === 'ENOENT') {
      return defaultDocument();
    }
    throw error;
  }
}

function validateDocument(raw) {
  if (!isPlainObject(raw)) {
    throw new Error('Корень документа должен быть JSON-объектом.');
  }
  if (raw.version !== undefined && raw.version !== 1) {
    throw new Error('Поддерживается только version: 1.');
  }
  if (raw.enabled !== undefined && typeof raw.enabled !== 'boolean') {
    throw new Error('Поле enabled должно быть boolean.');
  }
  if (!isPlainObject(raw.chunks)) {
    throw new Error('Поле chunks должно быть объектом.');
  }

  const chunks = {};
  for (const [key, chunk] of Object.entries(raw.chunks)) {
    if (!isPlainObject(chunk)) {
      throw new Error(`Чанк "${key}" должен быть объектом.`);
    }
    const normalizedChunk = { buildings: [], decor: [], paths: [] };
    for (const field of ['buildings', 'decor', 'paths']) {
      if (chunk[field] === undefined) {
        continue;
      }
      if (!Array.isArray(chunk[field])) {
        throw new Error(`chunks["${key}"].${field} должен быть массивом.`);
      }
      for (const item of chunk[field]) {
        if (!isPlainObject(item)) {
          throw new Error(`chunks["${key}"].${field} должен содержать только объекты.`);
        }
      }
      normalizedChunk[field] = chunk[field];
    }
    chunks[key] = normalizedChunk;
  }

  return {
    version: 1,
    enabled: raw.enabled === true,
    chunks,
  };
}

function countDocument(doc) {
  let chunks = 0;
  let buildings = 0;
  let decor = 0;
  let paths = 0;
  for (const chunk of Object.values(doc.chunks)) {
    chunks += 1;
    buildings += Array.isArray(chunk.buildings) ? chunk.buildings.length : 0;
    decor += Array.isArray(chunk.decor) ? chunk.decor.length : 0;
    paths += Array.isArray(chunk.paths) ? chunk.paths.length : 0;
  }
  return { chunks, buildings, decor, paths };
}

async function writeMapAtomic(doc) {
  await mkdir(path.dirname(mapPath), { recursive: true });
  const json = `${JSON.stringify(doc, null, 2)}\n`;
  const tempPath = `${mapPath}.${process.pid}.${Date.now()}.tmp`;
  try {
    await writeFile(tempPath, json, 'utf8');
    await rename(tempPath, mapPath);
  } catch (error) {
    try {
      await unlink(tempPath);
    } catch {
      // Временный файл мог не успеть создаться.
    }
    throw error;
  }
}

function readRequestBody(req, limitBytes) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let total = 0;
    let finished = false;

    req.on('data', (chunk) => {
      if (finished) {
        return;
      }
      total += chunk.length;
      if (total > limitBytes) {
        finished = true;
        const error = new Error('Размер запроса превышает лимит 50 МБ.');
        error.statusCode = 413;
        reject(error);
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => {
      if (finished) {
        return;
      }
      finished = true;
      resolve(Buffer.concat(chunks).toString('utf8'));
    });
    req.on('error', (error) => {
      if (finished) {
        return;
      }
      finished = true;
      reject(error);
    });
  });
}

function resolveStaticFile(pathname) {
  let decoded;
  try {
    decoded = decodeURIComponent(pathname);
  } catch {
    return null;
  }
  if (decoded.includes('\0')) {
    return null;
  }
  let relativePath = decoded.replace(/^[/\\]+/, '');
  if (relativePath === '') {
    relativePath = 'index.html';
  }
  const candidate = path.resolve(staticRoot, relativePath);
  const rootWithSep = staticRoot.endsWith(path.sep) ? staticRoot : `${staticRoot}${path.sep}`;
  if (candidate !== staticRoot && !candidate.startsWith(rootWithSep)) {
    return null;
  }
  return candidate;
}

async function serveStatic(req, res, pathname) {
  if (req.method !== 'GET' && req.method !== 'HEAD') {
    res.writeHead(405, { Allow: 'GET, HEAD', 'Content-Type': 'text/plain; charset=utf-8' });
    res.end('Method Not Allowed');
    return;
  }

  const filePath = resolveStaticFile(pathname);
  if (!filePath) {
    sendText(res, 403, 'Доступ запрещён');
    return;
  }

  let fileStat;
  try {
    fileStat = await stat(filePath);
  } catch {
    sendText(res, 404, 'Файл не найден');
    return;
  }
  if (!fileStat.isFile()) {
    sendText(res, 404, 'Файл не найден');
    return;
  }

  const extension = path.extname(filePath).toLowerCase();
  const contentType = mimeTypes[extension] || 'application/octet-stream';
  res.writeHead(200, {
    'Content-Type': contentType,
    'Content-Length': fileStat.size,
    'Cache-Control': 'no-store',
  });
  if (req.method === 'HEAD') {
    res.end();
    return;
  }
  const stream = createReadStream(filePath);
  stream.on('error', () => {
    if (!res.headersSent) {
      sendText(res, 500, 'Ошибка чтения файла');
    } else {
      res.destroy();
    }
  });
  stream.pipe(res);
}

async function handleApi(req, res, pathname) {
  if (pathname === '/api/config') {
    if (req.method !== 'GET' && req.method !== 'HEAD') {
      sendJson(res, 405, { ok: false, error: 'Метод не поддерживается' }, { Allow: 'GET, HEAD' });
      return true;
    }
    const payload = JSON.stringify({ mapPath: mapRelativePath });
    res.writeHead(200, {
      'Content-Type': 'application/json; charset=utf-8',
      'Content-Length': Buffer.byteLength(payload),
      'Cache-Control': 'no-store',
    });
    res.end(req.method === 'HEAD' ? undefined : payload);
    return true;
  }

  if (pathname === '/api/map') {
    if (req.method === 'GET' || req.method === 'HEAD') {
      try {
        const doc = await readCurrentMap();
        if (req.method === 'HEAD') {
          const body = JSON.stringify(doc);
          res.writeHead(200, {
            'Content-Type': 'application/json; charset=utf-8',
            'Content-Length': Buffer.byteLength(body),
            'Cache-Control': 'no-store',
          });
          res.end();
          return true;
        }
        sendJson(res, 200, doc);
      } catch (error) {
        sendJson(res, 500, {
          ok: false,
          error: `Не удалось прочитать файл карты: ${error instanceof Error ? error.message : String(error)}`,
        });
      }
      return true;
    }

    if (req.method === 'POST') {
      let rawText;
      try {
        rawText = await readRequestBody(req, maxBodyBytes);
      } catch (error) {
        const statusCode = error && error.statusCode === 413 ? 413 : 400;
        sendJson(res, statusCode, {
          ok: false,
          error: error instanceof Error ? error.message : String(error),
        });
        return true;
      }

      let parsed;
      try {
        parsed = JSON.parse(rawText.replace(/^\uFEFF/, ''));
      } catch (error) {
        sendJson(res, 400, {
          ok: false,
          error: `Некорректный JSON: ${error instanceof Error ? error.message : String(error)}`,
        });
        return true;
      }

      let normalized;
      try {
        normalized = validateDocument(parsed);
      } catch (error) {
        sendJson(res, 400, {
          ok: false,
          error: error instanceof Error ? error.message : String(error),
        });
        return true;
      }

      try {
        await writeMapAtomic(normalized);
      } catch (error) {
        sendJson(res, 500, {
          ok: false,
          error: `Не удалось записать файл карты: ${error instanceof Error ? error.message : String(error)}`,
        });
        return true;
      }

      sendJson(res, 200, {
        ok: true,
        path: mapRelativePath,
        counts: countDocument(normalized),
      });
      return true;
    }

    sendJson(res, 405, { ok: false, error: 'Метод не поддерживается' }, { Allow: 'GET, POST' });
    return true;
  }

  if (pathname.startsWith('/api/')) {
    sendJson(res, 404, { ok: false, error: 'API-метод не найден' });
    return true;
  }

  return false;
}

const server = http.createServer(async (req, res) => {
  let pathname;
  try {
    pathname = new URL(req.url || '/', `http://${host}:${port}`).pathname;
  } catch {
    sendText(res, 400, 'Некорректный URL');
    return;
  }

  try {
    const handled = await handleApi(req, res, pathname);
    if (handled) {
      return;
    }
    await serveStatic(req, res, pathname);
  } catch (error) {
    if (!res.headersSent) {
      if (pathname.startsWith('/api/')) {
        sendJson(res, 500, {
          ok: false,
          error: error instanceof Error ? error.message : String(error),
        });
      } else {
        sendText(res, 500, 'Внутренняя ошибка сервера');
      }
    } else {
      res.destroy();
    }
  }
});

server.on('error', (error) => {
  if (error && error.code === 'EADDRINUSE') {
    console.error(`Порт ${port} уже занят. Укажите другой через MAP_EDITOR_PORT.`);
  } else {
    console.error('Ошибка сервера редактора карты:', error);
  }
  process.exitCode = 1;
});

if (!existsSync(staticRoot)) {
  console.error(`Каталог редактора не найден: ${staticRoot}`);
  process.exit(1);
}

server.listen(port, host, () => {
  console.log(`Редактор карты Хогсмида: http://${host}:${port}`);
  console.log(`Файл карты: ${mapPath}`);
});
