import http from 'node:http';
import https from 'node:https';
import { performance } from 'node:perf_hooks';

export interface HttpRequestOptions {
  cookie?: string;
  json?: unknown;
  idempotencyKey?: string;
  timeoutMs?: number;
  correlationId?: string;
  /**
   * Extra request headers (for example internal Authorization). Header names
   * and values are validated; framing/hop-by-hop headers managed by
   * HttpClient cannot be overridden.
   */
  headers?: Record<string, string>;
}

const RESERVED_REQUEST_HEADERS = new Set([
  'host',
  'connection',
  'content-length',
  'transfer-encoding',
  'expect',
  'upgrade',
]);

export interface HttpResponse<T = unknown> {
  statusCode: number;
  headers: http.IncomingHttpHeaders;
  body: T;
  rawBody: string;
  latencyMs: number;
  requestBytes: number;
  responseBytes: number;
}

export interface HttpTotals {
  requests: number;
  requestBytes: number;
  responseBytes: number;
  statusCounts: Record<string, number>;
  networkErrors: number;
}

export class HttpClient {
  private readonly agent: http.Agent;
  private readonly parsedBase: URL;
  readonly totals: HttpTotals = {
    requests: 0,
    requestBytes: 0,
    responseBytes: 0,
    statusCounts: {},
    networkErrors: 0,
  };

  constructor(baseUrl: string, maxSockets = 512) {
    this.parsedBase = new URL(baseUrl);
    const isTls = this.parsedBase.protocol === 'https:';
    this.agent = new (isTls ? https.Agent : http.Agent)({
      keepAlive: true,
      maxSockets,
      maxFreeSockets: Math.min(64, maxSockets),
      scheduling: 'lifo',
    });
  }

  get origin(): string {
    return this.parsedBase.origin;
  }

  request<T = unknown>(method: string, path: string, options: HttpRequestOptions = {}): Promise<HttpResponse<T>> {
    const started = performance.now();
    const isTls = this.parsedBase.protocol === 'https:';
    const payload = options.json !== undefined ? JSON.stringify(options.json) : undefined;
    const payloadBytes = payload ? Buffer.byteLength(payload) : 0;
    const headers: Record<string, string | number> = {
      Host: this.parsedBase.host,
      Accept: 'application/json',
      'User-Agent': 'hogsmeade-load-bot/1.0',
      Connection: 'keep-alive',
    };
    if (payload !== undefined) {
      headers['Content-Type'] = 'application/json';
      headers['Content-Length'] = payloadBytes;
    }
    if (options.cookie) {
      headers.Cookie = options.cookie;
    }
    if (options.idempotencyKey) {
      headers['Idempotency-Key'] = options.idempotencyKey;
    }
    if (options.correlationId) {
      headers['X-Correlation-Id'] = options.correlationId;
    }
    if (options.headers) {
      for (const [name, value] of Object.entries(options.headers)) {
        if (!/^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/.test(name)) {
          throw new Error(`Invalid HTTP header name '${name}'`);
        }
        if (typeof value !== 'string' || /[\r\n\0]/.test(value)) {
          throw new Error(`Invalid HTTP header value for '${name}'`);
        }
        const lower = name.toLowerCase();
        if (RESERVED_REQUEST_HEADERS.has(lower)) {
          throw new Error(`HTTP header '${name}' is managed by HttpClient`);
        }
        for (const existing of Object.keys(headers)) {
          if (existing.toLowerCase() === lower) delete headers[existing];
        }
        headers[name] = value;
      }
    }

    const headerBytes = Buffer.byteLength(
      `${method} ${path} HTTP/1.1\r\n` +
      Object.entries(headers).map(([k, v]) => `${k}: ${v}\r\n`).join('') +
      '\r\n',
    ) + payloadBytes;

    return new Promise<HttpResponse<T>>((resolve, reject) => {
      const req = (isTls ? https : http).request({
        hostname: this.parsedBase.hostname,
        port: this.parsedBase.port ? Number(this.parsedBase.port) : isTls ? 443 : 80,
        path,
        method,
        headers,
        agent: this.agent,
        timeout: options.timeoutMs ?? 15_000,
      }, (res) => {
        const chunks: Buffer[] = [];
        let bodyBytes = 0;
        res.on('data', (chunk: Buffer) => {
          chunks.push(chunk);
          bodyBytes += chunk.length;
        });
        res.on('end', () => {
          const latencyMs = performance.now() - started;
          const rawBody = Buffer.concat(chunks).toString('utf8');
          const statusCode = res.statusCode ?? 0;
          const statusLine = `HTTP/1.1 ${statusCode} ${res.statusMessage ?? ''}\r\n`;
          const respHeaderBytes = Object.entries(res.headers)
            .map(([k, v]) => `${k}: ${Array.isArray(v) ? v.join(', ') : v ?? ''}\r\n`)
            .join('');
          const responseBytes = Buffer.byteLength(statusLine + respHeaderBytes + '\r\n') + bodyBytes;

          this.totals.requests += 1;
          this.totals.requestBytes += headerBytes;
          this.totals.responseBytes += responseBytes;
          const statusKey = String(statusCode);
          this.totals.statusCounts[statusKey] = (this.totals.statusCounts[statusKey] ?? 0) + 1;

          let parsed: unknown = null;
          if (rawBody.length > 0) {
            const contentType = String(res.headers['content-type'] ?? '');
            if (contentType.includes('application/json') || rawBody.trimStart().startsWith('{') || rawBody.trimStart().startsWith('[')) {
              try {
                parsed = JSON.parse(rawBody);
              } catch {
                parsed = rawBody;
              }
            } else {
              parsed = rawBody;
            }
          }

          resolve({
            statusCode,
            headers: res.headers,
            body: parsed as T,
            rawBody,
            latencyMs,
            requestBytes: headerBytes,
            responseBytes,
          });
        });
      });

      req.on('timeout', () => {
        req.destroy(new Error(`HTTP ${method} ${path} timed out`));
      });

      req.on('error', (err) => {
        this.totals.networkErrors += 1;
        reject(err);
      });

      if (payload !== undefined) {
        req.write(payload);
      }
      req.end();
    });
  }

  close(): void {
    this.agent.destroy();
  }
}

export function extractSessionCookie(setCookie: string[] | string | undefined): string {
  if (!setCookie) return '';
  const list = Array.isArray(setCookie) ? setCookie : [setCookie];
  for (const entry of list) {
    const first = entry.split(';')[0]?.trim();
    if (first && first.startsWith('hogsmeade_session=') && first.length > 'hogsmeade_session='.length) {
      return first;
    }
  }
  return '';
}
