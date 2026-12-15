import { createHash, randomBytes } from 'node:crypto';
import http from 'node:http';
import https from 'node:https';
import type { Duplex } from 'node:stream';
import { performance } from 'node:perf_hooks';

const WS_GUID = '258EAFA5-E914-47DA-95CA-C5AB0DC85B11';

export interface WsTrafficCounters {
  httpUpgradeOutBytes: number;
  httpUpgradeInBytes: number;
  wsFrameOutBytes: number;
  wsFrameInBytes: number;
  payloadOutBytes: number;
  payloadInBytes: number;
  framesOut: number;
  framesIn: number;
  binaryMessagesIn: number;
  protocolErrors: number;
}

export interface WsClientOptions {
  url: string;
  cookie: string;
  origin?: string;
  headers?: Record<string, string>;
  maxMessageBytes?: number;
  handshakeTimeoutMs?: number;
  onBinary: (data: Buffer, receivedAt: number) => void;
  onClose: (code: number, reason: string, wasClean: boolean) => void;
  onError: (error: Error) => void;
  onServerPing?: () => void;
}

export class WsUpgradeError extends Error {
  constructor(
    public readonly statusCode: number,
    public readonly responseBody: string,
  ) {
    super(`WebSocket upgrade failed: HTTP ${statusCode}${responseBody ? ` (${responseBody.slice(0, 200)})` : ''}`);
    this.name = 'WsUpgradeError';
  }
}

const EMPTY_COUNTERS = (): WsTrafficCounters => ({
  httpUpgradeOutBytes: 0,
  httpUpgradeInBytes: 0,
  wsFrameOutBytes: 0,
  wsFrameInBytes: 0,
  payloadOutBytes: 0,
  payloadInBytes: 0,
  framesOut: 0,
  framesIn: 0,
  binaryMessagesIn: 0,
  protocolErrors: 0,
});

export class BinaryWebSocket {
  readonly counters: WsTrafficCounters = EMPTY_COUNTERS();
  private socket: Duplex | null = null;
  private open = false;
  private closeSent = false;
  private closedEmitted = false;
  private rxChunks: Buffer[] = [];
  private rxLength = 0;
  private fragments: Buffer[] | null = null;
  private fragmentOpcode = 0;
  private readonly maxMessageBytes: number;
  private connectStartedAt = 0;
  upgradeLatencyMs = 0;

  constructor(private readonly options: WsClientOptions) {
    this.maxMessageBytes = options.maxMessageBytes ?? 1_048_576;
  }

  get isOpen(): boolean {
    return this.open && this.socket !== null && !this.socket.destroyed;
  }

  get bufferedAmount(): number {
    return this.socket?.writableLength ?? 0;
  }

  connect(): Promise<void> {
    this.connectStartedAt = performance.now();
    const parsed = new URL(this.options.url);
    const isTls = parsed.protocol === 'wss:' || parsed.protocol === 'https:';
    const port = parsed.port ? Number(parsed.port) : isTls ? 443 : 80;
    const key = randomBytes(16).toString('base64');
    const expectedAccept = createHash('sha1').update(key + WS_GUID).digest('base64');
    const pathWithQuery = `${parsed.pathname || '/'}${parsed.search}`;

    const headers: Record<string, string | number> = {
      Host: parsed.host,
      Connection: 'Upgrade',
      Upgrade: 'websocket',
      'Sec-WebSocket-Version': '13',
      'Sec-WebSocket-Key': key,
      'User-Agent': 'hogsmeade-load-bot/1.0 (node22-rfc6455)',
      ...this.options.headers,
    };
    if (this.options.cookie) {
      headers.Cookie = this.options.cookie;
    }
    if (this.options.origin) {
      headers.Origin = this.options.origin;
    }

    const req = (isTls ? https : http).request({
      hostname: parsed.hostname,
      port,
      path: pathWithQuery,
      method: 'GET',
      headers,
      timeout: this.options.handshakeTimeoutMs ?? 10_000,
    });

    const headerLines = [
      `GET ${pathWithQuery} HTTP/1.1`,
      ...Object.entries(headers).map(([k, v]) => `${k}: ${v}`),
      '',
      '',
    ];
    this.counters.httpUpgradeOutBytes += Buffer.byteLength(headerLines.join('\r\n'));

    return new Promise<void>((resolve, reject) => {
      let settled = false;
      const fail = (err: Error): void => {
        if (settled) return;
        settled = true;
        req.destroy();
        reject(err);
      };

      req.on('timeout', () => {
        fail(new Error(`WebSocket upgrade timed out after ${this.options.handshakeTimeoutMs ?? 10_000}ms`));
      });

      req.on('error', (err) => {
        if (!settled) {
          fail(err);
        } else {
          this.options.onError(err);
        }
      });

      req.on('response', (res) => {
        const chunks: Buffer[] = [];
        res.on('data', (chunk: Buffer) => chunks.push(chunk));
        res.on('end', () => {
          const body = Buffer.concat(chunks).toString('utf8');
          const statusLine = `HTTP/1.1 ${res.statusCode ?? 0} ${res.statusMessage ?? ''}\r\n`;
          const headerText = Object.entries(res.headers)
            .map(([k, v]) => `${k}: ${Array.isArray(v) ? v.join(', ') : v ?? ''}\r\n`)
            .join('');
          this.counters.httpUpgradeInBytes += Buffer.byteLength(statusLine + headerText + '\r\n') + Buffer.concat(chunks).length;
          fail(new WsUpgradeError(res.statusCode ?? 0, body));
        });
      });

      req.on('upgrade', (res, socket, head) => {
        if (settled) {
          socket.destroy();
          return;
        }
        const accept = res.headers['sec-websocket-accept'];
        if (res.statusCode !== 101 || accept !== expectedAccept) {
          socket.destroy();
          fail(new Error(`Invalid WebSocket 101 handshake (status=${res.statusCode}, accept=${String(accept)})`));
          return;
        }

        const rawHeader = res.rawHeaders.map((v, i) => (i % 2 === 0 ? `${v}: ` : `${v}\r\n`)).join('');
        this.counters.httpUpgradeInBytes += Buffer.byteLength(`HTTP/1.1 101 Switching Protocols\r\n${rawHeader}\r\n`);

        settled = true;
        this.socket = socket;
        this.open = true;
        this.upgradeLatencyMs = performance.now() - this.connectStartedAt;
        socket.setNoDelay(true);
        socket.setKeepAlive(true, 10_000);

        socket.on('data', (chunk: Buffer) => this.onData(chunk));
        socket.on('error', (err) => {
          this.options.onError(err);
          this.emitClose(1006, err.message, false);
        });
        socket.on('close', () => {
          this.open = false;
          this.emitClose(1006, 'socket closed', false);
        });
        socket.on('end', () => {
          this.open = false;
        });

        if (head && head.length > 0) {
          this.counters.wsFrameInBytes += head.length;
          this.onData(head);
        }
        resolve();
      });

      req.end();
    });
  }

  sendBinary(data: Uint8Array): boolean {
    const socket = this.socket;
    if (!this.open || !socket || socket.destroyed) {
      return false;
    }
    const frame = encodeClientFrame(data, 0x2);
    this.counters.wsFrameOutBytes += frame.length;
    this.counters.payloadOutBytes += data.byteLength;
    this.counters.framesOut += 1;
    try {
      socket.write(frame);
      return true;
    } catch (err) {
      this.options.onError(err as Error);
      return false;
    }
  }

  ping(payload: Buffer = Buffer.alloc(0)): boolean {
    const socket = this.socket;
    if (!this.open || !socket || socket.destroyed) return false;
    const frame = encodeClientFrame(payload.subarray(0, 125), 0x9);
    this.counters.wsFrameOutBytes += frame.length;
    this.counters.framesOut += 1;
    socket.write(frame);
    return true;
  }

  close(code = 1000, reason = ''): void {
    if (this.closeSent) return;
    this.closeSent = true;
    const socket = this.socket;
    if (!socket || socket.destroyed) return;
    const reasonBuf = Buffer.from(reason.slice(0, 120), 'utf8');
    const payload = Buffer.allocUnsafe(2 + reasonBuf.length);
    payload.writeUInt16BE(code, 0);
    reasonBuf.copy(payload, 2);
    const frame = encodeClientFrame(payload, 0x8);
    this.counters.wsFrameOutBytes += frame.length;
    this.counters.framesOut += 1;
    try {
      socket.write(frame, () => {
        socket.end();
      });
      setTimeout(() => {
        if (!socket.destroyed) socket.destroy();
      }, 1500).unref();
    } catch {
      socket.destroy();
    }
  }

  terminate(): void {
    this.open = false;
    this.socket?.destroy();
    this.emitClose(1006, 'terminated by client', false);
  }

  private emitClose(code: number, reason: string, wasClean: boolean): void {
    if (this.closedEmitted) return;
    this.closedEmitted = true;
    this.open = false;
    this.options.onClose(code, reason, wasClean);
  }

  private onData(chunk: Buffer): void {
    this.counters.wsFrameInBytes += chunk.length;
    this.rxChunks.push(chunk);
    this.rxLength += chunk.length;

    try {
      while (this.rxLength >= 2) {
        const header = this.peek(2);
        const fin = (header[0] & 0x80) !== 0;
        const rsv = header[0] & 0x70;
        const opcode = header[0] & 0x0f;
        const masked = (header[1] & 0x80) !== 0;
        let payloadLen = header[1] & 0x7f;
        let offset = 2;

        if (rsv !== 0) {
          throw new Error(`RSV bits set without negotiated extension (rsv=${rsv})`);
        }

        if (payloadLen === 126) {
          if (this.rxLength < offset + 2) return;
          const ext = this.peek(offset + 2);
          payloadLen = ext.readUInt16BE(offset);
          offset += 2;
        } else if (payloadLen === 127) {
          if (this.rxLength < offset + 8) return;
          const ext = this.peek(offset + 8);
          const big = ext.readBigUInt64BE(offset);
          if (big > BigInt(this.maxMessageBytes)) {
            throw new Error(`Frame length ${big} exceeds maxMessageBytes ${this.maxMessageBytes}`);
          }
          payloadLen = Number(big);
          offset += 8;
        }

        if (payloadLen > this.maxMessageBytes) {
          throw new Error(`Frame length ${payloadLen} exceeds maxMessageBytes ${this.maxMessageBytes}`);
        }

        const maskLen = masked ? 4 : 0;
        const total = offset + maskLen + payloadLen;
        if (this.rxLength < total) return;

        let framePayload: Buffer;
        if (this.rxChunks.length === 1 && this.rxChunks[0].length >= total) {
          const raw = this.rxChunks[0].subarray(offset, total);
          framePayload = masked ? unmaskCopy(raw, this.rxChunks[0].subarray(offset, offset + 4)) : raw;
          this.consume(total);
        } else {
          const all = this.readExact(total);
          framePayload = all.subarray(offset, total);
          if (masked) {
            const maskKey = all.subarray(offset, offset + 4);
            framePayload = unmaskCopy(framePayload, maskKey);
          }
        }

        this.counters.framesIn += 1;

        if (opcode >= 0x8) {
          if (!fin || payloadLen > 125) {
            throw new Error(`Invalid control frame (opcode=${opcode}, fin=${fin}, len=${payloadLen})`);
          }
          if (opcode === 0x8) {
            const code = framePayload.length >= 2 ? framePayload.readUInt16BE(0) : 1005;
            const reason = framePayload.length > 2 ? framePayload.subarray(2).toString('utf8') : '';
            if (!this.closeSent) {
              this.closeSent = true;
              try {
                this.socket?.write(encodeClientFrame(framePayload, 0x8));
              } catch {
                // ignore
              }
            }
            this.socket?.end();
            this.open = false;
            this.emitClose(code, reason, true);
            return;
          }
          if (opcode === 0x9) {
            this.options.onServerPing?.();
            try {
              this.socket?.write(encodeClientFrame(framePayload, 0xa));
            } catch {
              // ignore
            }
          }
          continue;
        }

        if (opcode === 0x0) {
          if (!this.fragments) {
            throw new Error('Continuation frame without initial fragment');
          }
          this.fragments.push(framePayload);
          if (fin) {
            const complete = Buffer.concat(this.fragments);
            const firstOpcode = this.fragmentOpcode;
            this.fragments = null;
            this.fragmentOpcode = 0;
            if (complete.length > this.maxMessageBytes) {
              throw new Error('Fragmented message exceeds maxMessageBytes');
            }
            this.deliver(firstOpcode, complete);
          }
          continue;
        }

        if (opcode !== 0x1 && opcode !== 0x2) {
          throw new Error(`Unsupported WebSocket opcode ${opcode}`);
        }

        if (this.fragments) {
          throw new Error('New data frame while fragmented message is incomplete');
        }

        if (!fin) {
          this.fragments = [framePayload];
          this.fragmentOpcode = opcode;
        } else {
          this.deliver(opcode, framePayload);
        }
      }
    } catch (err) {
      this.counters.protocolErrors += 1;
      const error = err as Error;
      this.options.onError(error);
      this.terminate();
    }
  }

  private deliver(opcode: number, data: Buffer): void {
    if (opcode === 0x1) {
      this.counters.protocolErrors += 1;
      this.options.onError(new Error('Received text WebSocket frame; expected binary protobuf'));
      return;
    }
    this.counters.binaryMessagesIn += 1;
    this.counters.payloadInBytes += data.length;
    this.options.onBinary(data, performance.now());
  }

  private peek(n: number): Buffer {
    if (this.rxChunks.length === 1) {
      return this.rxChunks[0];
    }
    const first = this.rxChunks[0];
    if (first.length >= n) {
      return first;
    }
    const out = Buffer.allocUnsafe(n);
    let written = 0;
    for (const part of this.rxChunks) {
      const take = Math.min(part.length, n - written);
      part.copy(out, written, 0, take);
      written += take;
      if (written >= n) break;
    }
    return out;
  }

  private consume(n: number): void {
    let remaining = n;
    while (remaining > 0 && this.rxChunks.length > 0) {
      const first = this.rxChunks[0];
      if (first.length <= remaining) {
        remaining -= first.length;
        this.rxLength -= first.length;
        this.rxChunks.shift();
      } else {
        this.rxChunks[0] = first.subarray(remaining);
        this.rxLength -= remaining;
        remaining = 0;
      }
    }
    if (this.rxLength === 0) {
      this.rxChunks.length = 0;
    }
  }

  private readExact(n: number): Buffer {
    const out = Buffer.allocUnsafe(n);
    let written = 0;
    while (written < n && this.rxChunks.length > 0) {
      const first = this.rxChunks[0];
      const take = Math.min(first.length, n - written);
      first.copy(out, written, 0, take);
      written += take;
      this.consume(take);
    }
    return out;
  }
}

export function encodeClientFrame(payload: Uint8Array, opcode: number): Buffer {
  const len = payload.byteLength;
  let headerLen: number;
  if (len <= 125) {
    headerLen = 2;
  } else if (len <= 65_535) {
    headerLen = 4;
  } else {
    headerLen = 10;
  }
  const frame = Buffer.allocUnsafe(headerLen + 4 + len);
  frame[0] = 0x80 | (opcode & 0x0f);
  if (len <= 125) {
    frame[1] = 0x80 | len;
  } else if (len <= 65_535) {
    frame[1] = 0x80 | 126;
    frame.writeUInt16BE(len, 2);
  } else {
    frame[1] = 0x80 | 127;
    frame.writeBigUInt64BE(BigInt(len), 2);
  }

  const maskOffset = headerLen;
  const payloadOffset = headerLen + 4;
  const mask = randomBytes(4);
  mask.copy(frame, maskOffset);

  if (len >= 64) {
    const m0 = mask[0];
    const m1 = mask[1];
    const m2 = mask[2];
    const m3 = mask[3];
    let i = 0;
    const src = payload;
    for (; i + 4 <= len; i += 4) {
      frame[payloadOffset + i] = src[i] ^ m0;
      frame[payloadOffset + i + 1] = src[i + 1] ^ m1;
      frame[payloadOffset + i + 2] = src[i + 2] ^ m2;
      frame[payloadOffset + i + 3] = src[i + 3] ^ m3;
    }
    for (; i < len; i += 1) {
      frame[payloadOffset + i] = src[i] ^ mask[i & 3];
    }
  } else {
    for (let i = 0; i < len; i += 1) {
      frame[payloadOffset + i] = payload[i] ^ mask[i & 3];
    }
  }

  return frame;
}

function unmaskCopy(payload: Buffer, mask: Buffer): Buffer {
  const out = Buffer.allocUnsafe(payload.length);
  for (let i = 0; i < payload.length; i += 1) {
    out[i] = payload[i] ^ mask[i & 3];
  }
  return out;
}
