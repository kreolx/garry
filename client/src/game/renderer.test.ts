import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  createBrowserProbeHost,
  parseRendererOverride,
  probeWebGLTextureSupport,
  resolveRendererDecision,
  ProbeHost,
  ProbeSurface,
  WebGLProbeContext,
} from './renderer';

const REQUIRED = 2048;

describe('parseRendererOverride', () => {
  it('returns auto for missing, empty and unknown values', () => {
    expect(parseRendererOverride(null)).toBe('auto');
    expect(parseRendererOverride(undefined)).toBe('auto');
    expect(parseRendererOverride('')).toBe('auto');
    expect(parseRendererOverride('   ')).toBe('auto');
    expect(parseRendererOverride('bogus')).toBe('auto');
    expect(parseRendererOverride('webgl2')).toBe('auto');
    expect(parseRendererOverride('CANVAS2')).toBe('auto');
  });

  it('accepts known overrides case-insensitively', () => {
    expect(parseRendererOverride('canvas')).toBe('canvas');
    expect(parseRendererOverride('CANVAS')).toBe('canvas');
    expect(parseRendererOverride(' webgl ')).toBe('webgl');
    expect(parseRendererOverride('auto')).toBe('auto');
  });
});

describe('resolveRendererDecision', () => {
  const okProbe = { ok: true, maxTextureSize: 8192, reason: 'ok' as const };
  const badProbe = { ok: false, maxTextureSize: 1024, reason: 'max-texture-size' as const };
  const skippedProbe = { ok: false, maxTextureSize: null, reason: 'skipped' as const };

  it('forces canvas for the canvas override even when WebGL is usable', () => {
    const decision = resolveRendererDecision('canvas', okProbe);
    expect(decision.type).toBe('canvas');
    expect(decision.fallback).toBe(false);
  });

  it('forces strict webgl for the webgl override even when the probe fails', () => {
    const decision = resolveRendererDecision('webgl', badProbe);
    expect(decision.type).toBe('webgl');
    expect(decision.fallback).toBe(false);
  });

  it('carries the skipped probe through the canvas override untouched', () => {
    const decision = resolveRendererDecision('canvas', skippedProbe);
    expect(decision.type).toBe('canvas');
    expect(decision.probe.reason).toBe('skipped');
    expect(decision.fallback).toBe(false);
  });

  it('falls back to canvas on auto when the probe fails', () => {
    const decision = resolveRendererDecision('auto', badProbe);
    expect(decision.type).toBe('canvas');
    expect(decision.fallback).toBe(true);
  });

  it('keeps auto when the probe succeeds', () => {
    const decision = resolveRendererDecision('auto', okProbe);
    expect(decision.type).toBe('auto');
    expect(decision.fallback).toBe(false);
  });
});

function makeGl(overrides: Partial<WebGLProbeContext> = {}) {
  const calls = { deleted: [] as unknown[], lost: 0 };
  const gl: WebGLProbeContext = {
    TEXTURE_2D: 0x0de1,
    TEXTURE_MIN_FILTER: 0x2801,
    NEAREST: 0x2600,
    RGBA: 0x1908,
    UNSIGNED_BYTE: 0x1401,
    MAX_TEXTURE_SIZE: 0x0d33,
    NO_ERROR: 0,
    getParameter: () => 4096,
    createTexture: () => ({}),
    bindTexture: () => undefined,
    texImage2D: () => undefined,
    deleteTexture: (texture: unknown) => { calls.deleted.push(texture); },
    getError: () => 0,
    getExtension: () => ({ loseContext: () => { calls.lost += 1; } }),
    ...overrides,
  };
  return { gl, calls };
}

interface MockHost {
  host: ProbeHost;
  surface: ProbeSurface;
  requestedIds: string[];
  attributeSets: Array<Record<string, unknown>>;
  getDisposed: () => boolean;
}

function makeHost(options: {
  gl?: WebGLProbeContext;
  failIds?: string[];
  onDispose?: (surface: ProbeSurface) => void;
  onRelease?: (surface: ProbeSurface) => void;
} = {}): MockHost {
  const requestedIds: string[] = [];
  const attributeSets: Array<Record<string, unknown>> = [];
  let disposed = false;
  const { gl } = options.gl ? { gl: options.gl } : makeGl();
  const surface: ProbeSurface = {
    width: REQUIRED,
    height: REQUIRED,
    source: { canvas: true },
    getWebGLContext(contextId, attributes) {
      requestedIds.push(contextId);
      attributeSets.push(attributes);
      if (options.failIds?.includes(contextId)) return null;
      return gl;
    },
    releaseContext: () => { options.onRelease?.(surface); gl.getExtension('WEBGL_lose_context')?.loseContext(); },
  };
  return {
    host: {
      createSurface: () => surface,
      disposeSurface: () => { disposed = true; options.onDispose?.(surface); },
    },
    surface,
    requestedIds,
    attributeSets,
    getDisposed: () => disposed,
  };
}

describe('probeWebGLTextureSupport', () => {
  it('reports probe-unavailable without a host', () => {
    expect(probeWebGLTextureSupport(REQUIRED, null)).toEqual({
      ok: false,
      maxTextureSize: null,
      reason: 'probe-unavailable',
    });
  });

  it('reports no-context when the host cannot create a surface', () => {
    const host: ProbeHost = { createSurface: () => null, disposeSurface: () => undefined };
    expect(probeWebGLTextureSupport(REQUIRED, host).reason).toBe('no-context');
  });

  it('tries each context id in order without leaking id into GL attributes', () => {
    const { host, requestedIds, attributeSets } = makeHost({ failIds: ['webgl2', 'webgl', 'experimental-webgl'] });
    const result = probeWebGLTextureSupport(REQUIRED, host);
    expect(result).toEqual({ ok: false, maxTextureSize: null, reason: 'no-context' });
    expect(requestedIds).toEqual(['webgl2', 'webgl', 'experimental-webgl']);
    for (const attributes of attributeSets) {
      expect(attributes).not.toHaveProperty('contextId');
    }
  });

  it('stops at the first context id that works', () => {
    const { host, requestedIds } = makeHost({ failIds: ['webgl2'] });
    const result = probeWebGLTextureSupport(REQUIRED, host);
    expect(result.ok).toBe(true);
    expect(requestedIds).toEqual(['webgl2', 'webgl']);
  });

  it('fails when MAX_TEXTURE_SIZE is missing or not a number', () => {
    const { gl } = makeGl({ getParameter: () => null });
    const { host } = makeHost({ gl });
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: null,
      reason: 'invalid-max-texture-size',
    });
  });

  it('fails when MAX_TEXTURE_SIZE is smaller than the required texture', () => {
    const { gl } = makeGl({ getParameter: () => 1024 });
    const { host } = makeHost({ gl });
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: 1024,
      reason: 'max-texture-size',
    });
  });

  it('fails when texture allocation fails', () => {
    const { gl } = makeGl({ createTexture: () => null });
    const { host } = makeHost({ gl });
    const result = probeWebGLTextureSupport(REQUIRED, host);
    expect(result).toEqual({ ok: false, maxTextureSize: 4096, reason: 'texture-alloc-failed' });
  });

  it('fails when the canvas upload reports a GL error', () => {
    const { gl } = makeGl({ getError: () => 0x0502 });
    const { host } = makeHost({ gl });
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: 4096,
      reason: 'upload-error',
    });
  });

  it('succeeds for a working GL, deleting the probe texture and releasing the context', () => {
    const { gl, calls } = makeGl();
    const { host, getDisposed } = makeHost({ gl });
    const result = probeWebGLTextureSupport(REQUIRED, host);
    expect(result).toEqual({ ok: true, maxTextureSize: 4096, reason: 'ok' });
    expect(calls.deleted).toHaveLength(1);
    expect(calls.lost).toBe(1);
    expect(getDisposed()).toBe(true);
  });

  it('converts a throwing getWebGLContext into probe-unavailable', () => {
    const { host, surface } = makeHost();
    surface.getWebGLContext = () => { throw new Error('driver exploded'); };
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: null,
      reason: 'probe-unavailable',
    });
  });

  it('converts a throwing getParameter into probe-unavailable', () => {
    const { gl } = makeGl({ getParameter: () => { throw new Error('broken driver'); } });
    const { host } = makeHost({ gl });
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: null,
      reason: 'probe-unavailable',
    });
  });

  it('converts a throwing texImage2D into probe-unavailable and still deletes the texture', () => {
    const { gl, calls } = makeGl({ texImage2D: () => { throw new Error('gpu hang'); } });
    const { host } = makeHost({ gl });
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: null,
      reason: 'probe-unavailable',
    });
    expect(calls.deleted).toHaveLength(1);
  });

  it('swallows a throwing releaseContext and still returns the probe outcome', () => {
    const { host, surface, getDisposed } = makeHost();
    surface.releaseContext = () => { throw new Error('loseContext failed'); };
    const result = probeWebGLTextureSupport(REQUIRED, host);
    expect(result).toEqual({ ok: true, maxTextureSize: 4096, reason: 'ok' });
    expect(getDisposed()).toBe(true);
  });

  it('swallows a throwing disposeSurface and still returns the probe outcome', () => {
    const { surface } = makeHost();
    let released = false;
    surface.releaseContext = () => { released = true; };
    const loudHost: ProbeHost = {
      createSurface: () => surface,
      disposeSurface: () => { throw new Error('dispose failed'); },
    };
    const result = probeWebGLTextureSupport(REQUIRED, loudHost);
    expect(result).toEqual({ ok: true, maxTextureSize: 4096, reason: 'ok' });
    expect(released).toBe(true);
  });

  it('converts a throwing createSurface into probe-unavailable', () => {
    const host: ProbeHost = {
      createSurface: () => { throw new Error('out of memory'); },
      disposeSurface: () => undefined,
    };
    expect(probeWebGLTextureSupport(REQUIRED, host)).toEqual({
      ok: false,
      maxTextureSize: null,
      reason: 'probe-unavailable',
    });
  });
});

describe('createBrowserProbeHost', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns null outside the browser', () => {
    vi.stubGlobal('document', undefined);
    expect(createBrowserProbeHost()).toBeNull();
  });

  it('creates surfaces from DOM canvases with a releasable GL context and clean attributes', () => {
    const created: Array<{ width: number; height: number; lost: boolean }> = [];
    const calls: Array<{ id: string; attributes: unknown }> = [];
    const fakeCanvas = {
      width: 0,
      height: 0,
      getContext(id: string, attributes: unknown) {
        calls.push({ id, attributes });
        if (!id.includes('webgl')) return null;
        return {
          TEXTURE_2D: 0x0de1,
          TEXTURE_MIN_FILTER: 0x2801,
          NEAREST: 0x2600,
          RGBA: 0x1908,
          UNSIGNED_BYTE: 0x1401,
          MAX_TEXTURE_SIZE: 0x0d33,
          NO_ERROR: 0,
          getParameter: () => 4096,
          createTexture: () => ({}),
          bindTexture: () => undefined,
          texImage2D: () => undefined,
          deleteTexture: () => undefined,
          getError: () => 0,
          getExtension: () => ({ loseContext: () => { created[created.length - 1].lost = true; } }),
        };
      },
    };
    vi.stubGlobal('document', {
      createElement: (tag: string) => {
        if (tag !== 'canvas') throw new Error(`unexpected element ${tag}`);
        const entry = { width: 0, height: 0, lost: false };
        created.push(entry);
        return fakeCanvas;
      },
    });

    const host = createBrowserProbeHost();
    expect(host).not.toBeNull();
    const result = probeWebGLTextureSupport(REQUIRED, host);
    expect(result).toEqual({ ok: true, maxTextureSize: 4096, reason: 'ok' });
    expect(fakeCanvas.width).toBe(REQUIRED);
    expect(fakeCanvas.height).toBe(REQUIRED);
    expect(created).toHaveLength(1);
    expect(created[0].lost).toBe(true);
    expect(calls).toHaveLength(1);
    expect(calls[0].id).toBe('webgl2');
    expect(calls[0].attributes).not.toHaveProperty('contextId');
  });
});
