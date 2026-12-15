export type RendererOverride = 'auto' | 'canvas' | 'webgl';

export type RendererProbeReason =
  | 'ok'
  | 'skipped'
  | 'probe-unavailable'
  | 'no-context'
  | 'invalid-max-texture-size'
  | 'max-texture-size'
  | 'texture-alloc-failed'
  | 'upload-error';

export interface RendererProbeResult {
  ok: boolean;
  maxTextureSize: number | null;
  reason: RendererProbeReason;
}

export interface RendererDecision {
  /** Phaser renderer family to request: Phaser.CANVAS, Phaser.AUTO or Phaser.WEBGL. */
  type: 'canvas' | 'auto' | 'webgl';
  override: RendererOverride;
  probe: RendererProbeResult;
  /** True when WebGL was rejected by the probe and Canvas was chosen instead. */
  fallback: boolean;
}

const KNOWN_OVERRIDES: readonly RendererOverride[] = ['auto', 'canvas', 'webgl'];

export const SKIPPED_PROBE: RendererProbeResult = { ok: false, maxTextureSize: null, reason: 'skipped' };

export function parseRendererOverride(raw: string | null | undefined): RendererOverride {
  const value = (raw ?? '').trim().toLowerCase();
  return (KNOWN_OVERRIDES as readonly string[]).includes(value) ? (value as RendererOverride) : 'auto';
}

export function resolveRendererDecision(
  override: RendererOverride,
  probe: RendererProbeResult,
): RendererDecision {
  if (override === 'canvas') {
    return { type: 'canvas', override, probe, fallback: false };
  }
  if (override === 'webgl') {
    return { type: 'webgl', override, probe, fallback: false };
  }
  const fallback = !probe.ok;
  return { type: fallback ? 'canvas' : 'auto', override, probe, fallback };
}

export interface WebGLProbeContext {
  readonly TEXTURE_2D: number;
  readonly TEXTURE_MIN_FILTER: number;
  readonly NEAREST: number;
  readonly RGBA: number;
  readonly UNSIGNED_BYTE: number;
  readonly MAX_TEXTURE_SIZE: number;
  readonly NO_ERROR: number;
  getParameter(pname: number): unknown;
  createTexture(): unknown;
  bindTexture(target: number, texture: unknown): void;
  texImage2D(
    target: number,
    level: number,
    internalformat: number,
    format: number,
    type: number,
    source: unknown,
  ): void;
  deleteTexture(texture: unknown): void;
  getError(): number;
  getExtension(name: 'WEBGL_lose_context'): { loseContext(): void } | null;
}

export interface ProbeSurface {
  readonly width: number;
  readonly height: number;
  /** The object passed as texImage2D source (the underlying canvas in browsers). */
  readonly source: unknown;
  /** Attempts to create a GL context of exactly the given id; null when unsupported. */
  getWebGLContext(contextId: string, attributes: Record<string, unknown>): WebGLProbeContext | null;
  /** Frees the GL context obtained via getWebGLContext, if any. */
  releaseContext(): void;
}

export interface ProbeHost {
  createSurface(width: number, height: number): ProbeSurface | null;
  disposeSurface(surface: ProbeSurface): void;
}

export const PROBE_CONTEXT_IDS = ['webgl2', 'webgl', 'experimental-webgl'] as const;

const PROBE_CONTEXT_ATTRIBUTES: Record<string, unknown> = {
  alpha: false,
  antialias: false,
  depth: false,
  stencil: false,
  failIfMajorPerformanceCaveat: false,
  powerPreference: 'default',
};

/**
 * Probes whether WebGL can actually hold a texture of requiredSize x requiredSize.
 * Any failure (including exceptions from the host or GL calls) resolves to a
 * result with ok:false instead of throwing, so a broken driver can never
 * prevent the game from booting.
 */
export function probeWebGLTextureSupport(
  requiredSize: number,
  host: ProbeHost | null,
): RendererProbeResult {
  if (!host) {
    return { ok: false, maxTextureSize: null, reason: 'probe-unavailable' };
  }

  let surface: ProbeSurface | null = null;
  try {
    surface = host.createSurface(requiredSize, requiredSize);
    if (!surface) {
      return { ok: false, maxTextureSize: null, reason: 'no-context' };
    }

    let gl: WebGLProbeContext | null = null;
    for (const contextId of PROBE_CONTEXT_IDS) {
      gl = surface.getWebGLContext(contextId, PROBE_CONTEXT_ATTRIBUTES);
      if (gl) break;
    }
    if (!gl) {
      return { ok: false, maxTextureSize: null, reason: 'no-context' };
    }

    const maxTextureSize = gl.getParameter(gl.MAX_TEXTURE_SIZE);
    if (typeof maxTextureSize !== 'number' || !Number.isFinite(maxTextureSize)) {
      return { ok: false, maxTextureSize: null, reason: 'invalid-max-texture-size' };
    }
    if (maxTextureSize < requiredSize) {
      return { ok: false, maxTextureSize, reason: 'max-texture-size' };
    }

    const texture = gl.createTexture();
    if (!texture) {
      return { ok: false, maxTextureSize, reason: 'texture-alloc-failed' };
    }

    try {
      gl.bindTexture(gl.TEXTURE_2D, texture);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, surface.source);
      if (gl.getError() !== gl.NO_ERROR) {
        return { ok: false, maxTextureSize, reason: 'upload-error' };
      }
      return { ok: true, maxTextureSize, reason: 'ok' };
    } finally {
      try {
        gl.deleteTexture(texture);
      } catch {
        // Cleanup must never mask the probe outcome.
      }
    }
  } catch {
    return { ok: false, maxTextureSize: null, reason: 'probe-unavailable' };
  } finally {
    if (surface) {
      try {
        surface.releaseContext();
      } catch {
        // Cleanup must never mask the probe outcome.
      }
      try {
        host.disposeSurface(surface);
      } catch {
        // Cleanup must never mask the probe outcome.
      }
    }
  }
}

export function createBrowserProbeHost(): ProbeHost | null {
  if (typeof document === 'undefined') return null;
  return {
    createSurface(width, height) {
      const canvas = document.createElement('canvas');
      canvas.width = width;
      canvas.height = height;
      let context: WebGLProbeContext | null = null;
      return {
        get width() { return canvas.width; },
        get height() { return canvas.height; },
        source: canvas,
        getWebGLContext(contextId, attributes) {
          if (context) return context;
          const raw = canvas.getContext(contextId, attributes);
          if (!raw) return null;
          context = raw as unknown as WebGLProbeContext;
          return context;
        },
        releaseContext() {
          context?.getExtension('WEBGL_lose_context')?.loseContext();
        },
      };
    },
    disposeSurface(surface) {
      void surface;
    },
  };
}
