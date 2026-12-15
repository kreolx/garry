import { Page } from '@playwright/test';
import { test, expect, openPlayer, getDiag } from './helpers';

// Зимний Хогсмид рисует землю чанков в canvas-текстурах 2048×2048 (CHUNK_SIZE_PX),
// а спрайты — в атласе 1024×1024. На клиентах, где такие текстуры не помещаются
// в GPU (MAX_TEXTURE_SIZE < 2048 или битый texImage2D upload), клиент должен
// сам уйти на Phaser.CANVAS и продолжать корректно рисовать мир.
interface CanvasProbe {
  width: number;
  height: number;
  scaleX: number;
  scaleY: number;
  anchorX: number;
  anchorY: number;
  backgroundFraction: number;
  distinctColors: number;
  groundNonBackgroundFraction: number;
  groundDistinctColors: number;
  selfDistinctColors: number;
  selfNavyPixels: number;
  selfCreamPixels: number;
}

interface RegionSample {
  width: number;
  height: number;
  data: number[];
}

async function probeGameCanvas(page: Page): Promise<CanvasProbe> {
  return page.evaluate(async () => {
    const host = window.__hogsmeade;
    if (!host) throw new Error('window.__hogsmeade is not exposed');
    const diag = host.getDiagnostics();
    const scene = diag.scene;
    const canvas = document.querySelector<HTMLCanvasElement>('#game canvas');
    if (!canvas || !scene) throw new Error('game canvas or scene diagnostics unavailable');

    await new Promise<void>((resolve) => {
      requestAnimationFrame(() => requestAnimationFrame(() => resolve()));
    });

    const scaleX = canvas.width / canvas.clientWidth;
    const scaleY = canvas.height / canvas.clientHeight;
    const cam = scene.camera;
    const pos = diag.self.renderPosition;
    const anchorCssX = (pos.x - cam.scrollX) * cam.zoom;
    const anchorCssY = (pos.y - cam.scrollY) * cam.zoom;

    const off = document.createElement('canvas');
    off.width = canvas.width;
    off.height = canvas.height;
    const ctx = off.getContext('2d', { willReadFrequently: true });
    if (!ctx) throw new Error('2d probe context unavailable');
    ctx.drawImage(canvas, 0, 0);
    const full = ctx.getImageData(0, 0, off.width, off.height);

    const bg = { r: 0x0b, g: 0x14, b: 0x24 };
    const dist = (r: number, g: number, b: number) => Math.hypot(r - bg.r, g - bg.g, b - bg.b);

    const analyzeRegion = (cxCss: number, cyCss: number, wCss: number, hCss: number) => {
      const x0 = Math.max(0, Math.floor((cxCss - wCss / 2) * scaleX));
      const y0 = Math.max(0, Math.floor((cyCss - hCss / 2) * scaleY));
      const w = Math.min(full.width - x0, Math.ceil(wCss * scaleX));
      const h = Math.min(full.height - y0, Math.ceil(hCss * scaleY));
      let count = 0;
      let nonBg = 0;
      const distinct = new Set<number>();
      let navy = 0;
      let cream = 0;
      for (let y = y0; y < y0 + h; y += 1) {
        for (let x = x0; x < x0 + w; x += 1) {
          const i = (y * full.width + x) * 4;
          const r = full.data[i];
          const g = full.data[i + 1];
          const b = full.data[i + 2];
          count += 1;
          if (dist(r, g, b) > 60) nonBg += 1;
          distinct.add(((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4));
          if (b > r + 25 && r < 110 && g < 130) navy += 1;
          if (r > 225 && g > 215 && b > 160) cream += 1;
        }
      }
      return { count, nonBg, distinct: distinct.size, navy, cream };
    };

    let bgCount = 0;
    let bgTotal = 0;
    const wholeDistinct = new Set<number>();
    for (let y = 0; y < full.height; y += 6) {
      for (let x = 0; x < full.width; x += 6) {
        const i = (y * full.width + x) * 4;
        const r = full.data[i];
        const g = full.data[i + 1];
        const b = full.data[i + 2];
        bgTotal += 1;
        if (dist(r, g, b) <= 12) bgCount += 1;
        wholeDistinct.add(((r >> 4) << 8) | ((g >> 4) << 4) | (b >> 4));
      }
    }

    // Спрайт self: тело над точкой привязки; земля: полоса под ногами.
    const selfRegion = analyzeRegion(anchorCssX, anchorCssY - 18 * cam.zoom, 64, 64);
    const groundRegion = analyzeRegion(anchorCssX, anchorCssY + 50 * cam.zoom, 280, 40);

    return {
      width: full.width,
      height: full.height,
      scaleX,
      scaleY,
      anchorX: anchorCssX,
      anchorY: anchorCssY,
      backgroundFraction: bgTotal === 0 ? 1 : bgCount / bgTotal,
      distinctColors: wholeDistinct.size,
      groundNonBackgroundFraction: groundRegion.count === 0 ? 0 : groundRegion.nonBg / groundRegion.count,
      groundDistinctColors: groundRegion.distinct,
      selfDistinctColors: selfRegion.distinct,
      selfNavyPixels: selfRegion.navy,
      selfCreamPixels: selfRegion.cream,
    };
  });
}

async function sampleSelfRegion(page: Page): Promise<RegionSample> {
  return page.evaluate(async () => {
    const host = window.__hogsmeade;
    if (!host) throw new Error('window.__hogsmeade is not exposed');
    const diag = host.getDiagnostics();
    const scene = diag.scene;
    const canvas = document.querySelector<HTMLCanvasElement>('#game canvas');
    if (!canvas || !scene) throw new Error('game canvas or scene diagnostics unavailable');

    await new Promise<void>((resolve) => {
      requestAnimationFrame(() => requestAnimationFrame(() => resolve()));
    });

    const scaleX = canvas.width / canvas.clientWidth;
    const scaleY = canvas.height / canvas.clientHeight;
    const cam = scene.camera;
    const pos = diag.self.renderPosition;
    const anchorCssX = (pos.x - cam.scrollX) * cam.zoom;
    const anchorCssY = (pos.y - cam.scrollY) * cam.zoom;
    const x0 = Math.max(0, Math.floor((anchorCssX - 32) * scaleX));
    const y0 = Math.max(0, Math.floor((anchorCssY - 50) * scaleY));
    const w = Math.min(canvas.width - x0, Math.ceil(64 * scaleX));
    const h = Math.min(canvas.height - y0, Math.ceil(64 * scaleY));

    const off = document.createElement('canvas');
    off.width = canvas.width;
    off.height = canvas.height;
    const ctx = off.getContext('2d', { willReadFrequently: true });
    if (!ctx) throw new Error('2d probe context unavailable');
    ctx.drawImage(canvas, 0, 0);
    return {
      width: w,
      height: h,
      data: Array.from(ctx.getImageData(x0, y0, w, h).data),
    };
  });
}

function meanAbsDelta(a: RegionSample, b: RegionSample): number {
  const length = Math.min(a.data.length, b.data.length);
  if (length === 0) return 0;
  let sum = 0;
  for (let i = 0; i < length; i += 1) {
    sum += Math.abs(a.data[i] - b.data[i]);
  }
  return sum / length;
}

async function waitForCameraSettled(page: Page): Promise<void> {
  const readAnchor = async () => {
    const d = await getDiag(page);
    if (!d.scene) return null;
    const cam = d.scene.camera;
    const pos = d.self.renderPosition;
    return {
      x: (pos.x - cam.scrollX) * cam.zoom,
      y: (pos.y - cam.scrollY) * cam.zoom,
    };
  };
  await expect.poll(async () => {
    const first = await readAnchor();
    await page.waitForTimeout(250);
    const second = await readAnchor();
    if (!first || !second) return Number.POSITIVE_INFINITY;
    return Math.hypot(first.x - second.x, first.y - second.y);
  }, { timeout: 15_000 }).toBeLessThan(2);
}

// Общий сценарий для auto-режима с проваленным probe: реальный Canvas fallback,
// диагностика причины и пиксельная проверка, что мир всё равно рисуется.
async function expectCanvasFallbackWorld(
  page: Page,
  expected: { probe: { ok: boolean; reason: string }; probeMaxTextureSize: number | null },
): Promise<void> {
  const diag = await getDiag(page);
  expect(diag.status).toBe('connected');
  expect(diag.chunks.keys).toContain('0,0');

  const renderer = diag.scene?.renderer;
  expect(renderer).toBeTruthy();
  expect(renderer!.type).toBe('canvas');
  expect(renderer!.maxTextureSize).toBeNull();
  expect(renderer!.probeMaxTextureSize).toBe(expected.probeMaxTextureSize);
  expect(renderer!.requested).toBe('auto');
  expect(renderer!.probe).toEqual(expected.probe);
  expect(renderer!.fallback).toBe(true);
  expect(diag.lastError).toBeNull();

  await page.bringToFront();
  await waitForCameraSettled(page);
  const probe = await probeGameCanvas(page);
  expect(probe.backgroundFraction, 'канвас не должен быть залит фоном #0b1424').toBeLessThan(0.5);
  expect(probe.groundNonBackgroundFraction, 'земля под игроком должна быть отрисована').toBeGreaterThan(0.6);
  expect(probe.selfDistinctColors, 'около renderPosition должен быть виден спрайт self').toBeGreaterThanOrEqual(10);
  expect(probe.selfNavyPixels + probe.selfCreamPixels, 'ожидаются пиксели мантии/никнейма self').toBeGreaterThanOrEqual(12);
}

// WebGL недоступен совсем: probe не может создать контекст.
const NO_WEBGL_INIT = () => {
  const original = HTMLCanvasElement.prototype.getContext;
  HTMLCanvasElement.prototype.getContext = function (this: HTMLCanvasElement, contextId: string, ...args: unknown[]) {
    if (typeof contextId === 'string' && contextId.includes('webgl')) return null;
    return (original as (...a: unknown[]) => unknown).call(this, contextId, ...args);
  } as typeof HTMLCanvasElement.prototype.getContext;
};

// Исходный баг-репорт: WebGL есть, но большие текстуры в GPU не помещаются.
// Подменяем только MAX_TEXTURE_SIZE (0x0d33); остальные параметры — оригинал.
const MAX_TEXTURE_SIZE_1024_INIT = () => {
  const MAX_TEXTURE_SIZE = 0x0d33;
  const wrap = (ctor: { prototype: { getParameter(pname: number): unknown } } | undefined) => {
    if (!ctor) return;
    const original = ctor.prototype.getParameter;
    ctor.prototype.getParameter = function (this: unknown, pname: number) {
      if (pname === MAX_TEXTURE_SIZE) return 1024;
      return original.call(this, pname);
    };
  };
  wrap(window.WebGLRenderingContext);
  wrap(window.WebGL2RenderingContext);
};

test.describe('Отрисовка: принудительный Canvas fallback', () => {
  test('01: forced canvas рендерит землю и спрайт self, движение меняет пиксели и позицию', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Вера', renderer: 'canvas' });
    const instanceId = (await getDiag(a.page)).instance!.instanceId;
    const b = await openPlayer(browser, consoleGuard, { name: 'Гриша', instanceId, renderer: 'canvas' });
    try {
      const diagA = await getDiag(a.page);
      const diagB = await getDiag(b.page);
      expect(diagA.status).toBe('connected');
      expect(diagB.status).toBe('connected');

      for (const diag of [diagA, diagB]) {
        expect(diag.scene?.renderer).toBeTruthy();
        expect(diag.scene!.renderer!.type).toBe('canvas');
        expect(diag.scene!.renderer!.maxTextureSize).toBeNull();
        expect(diag.scene!.renderer!.probeMaxTextureSize).toBeNull();
        expect(diag.scene!.renderer!.requested).toBe('canvas');
        expect(diag.scene!.renderer!.probe).toEqual({ ok: false, reason: 'skipped' });
        expect(diag.scene!.renderer!.fallback).toBe(false);
      }

      await a.page.bringToFront();
      await waitForCameraSettled(a.page);
      const probeA = await probeGameCanvas(a.page);
      expect(probeA.backgroundFraction, 'канвас не должен быть залит фоном #0b1424').toBeLessThan(0.5);
      expect(probeA.groundNonBackgroundFraction, 'земля под игроком должна быть отрисована').toBeGreaterThan(0.6);
      expect(probeA.selfDistinctColors, 'около renderPosition должен быть виден спрайт self').toBeGreaterThanOrEqual(10);
      expect(probeA.selfNavyPixels + probeA.selfCreamPixels, 'ожидаются пиксели мантии/никнейма self').toBeGreaterThanOrEqual(12);

      await b.page.bringToFront();
      await waitForCameraSettled(b.page);
      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.some((p) => p.playerId === diagB.playerId)).toBe(true);
      await expect.poll(async () => (await getDiag(b.page)).latestPlayers.some((p) => p.playerId === diagA.playerId)).toBe(true);

      const probeB = await probeGameCanvas(b.page);
      expect(probeB.groundNonBackgroundFraction).toBeGreaterThan(0.6);
      expect(probeB.selfNavyPixels + probeB.selfCreamPixels).toBeGreaterThanOrEqual(12);

      const before = (await getDiag(b.page)).self.predictedPosition;
      const regionBefore = await sampleSelfRegion(b.page);
      await b.page.keyboard.down('d');
      await b.page.waitForTimeout(350);
      const regionDuring = await sampleSelfRegion(b.page);
      await b.page.waitForTimeout(250);
      await b.page.keyboard.up('d');

      const delta = meanAbsDelta(regionBefore, regionDuring);
      expect(delta, 'пиксели в районе self должны меняться при движении').toBeGreaterThan(2);

      await expect.poll(async () => (await getDiag(b.page)).self.predictedPosition.x)
        .toBeGreaterThan(before.x + 40);
      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.find((p) => p.playerId === diagB.playerId)?.x ?? before.x)
        .toBeGreaterThan(before.x + 35);

      await b.page.waitForTimeout(400);
      const probeAfter = await probeGameCanvas(b.page);
      expect(probeAfter.groundNonBackgroundFraction).toBeGreaterThan(0.6);
      expect(probeAfter.selfNavyPixels + probeAfter.selfCreamPixels).toBeGreaterThanOrEqual(12);

      const settled = await getDiag(b.page);
      expect(settled.lastError).toBeNull();
    } finally {
      await a.context.close();
      await b.context.close();
    }
  });

  test('02: renderer по умолчанию без WebGL-требований; неизвестный override сохраняет auto', async ({ browser, consoleGuard }) => {
    const c = await openPlayer(browser, consoleGuard, { name: 'Дарья' });
    try {
      const diag = await getDiag(c.page);
      const renderer = diag.scene?.renderer;
      expect(renderer).toBeTruthy();
      expect(['webgl', 'canvas']).toContain(renderer!.type);

      if (renderer!.type === 'webgl') {
        expect(renderer!.maxTextureSize).toBeGreaterThanOrEqual(2048);
        expect(renderer!.probeMaxTextureSize).toBeGreaterThanOrEqual(2048);
        expect(renderer!.probe?.ok).toBe(true);
        expect(renderer!.fallback).toBe(false);
      } else {
        expect(renderer!.maxTextureSize).toBeNull();
      }
      expect(renderer!.requested).toBe('auto');

      await c.page.bringToFront();
      await waitForCameraSettled(c.page);
      const probe = await probeGameCanvas(c.page);
      expect(probe.backgroundFraction).toBeLessThan(0.5);
      expect(probe.groundNonBackgroundFraction).toBeGreaterThan(0.6);
      expect(probe.selfNavyPixels + probe.selfCreamPixels).toBeGreaterThanOrEqual(12);
    } finally {
      await c.context.close();
    }

    const d = await openPlayer(browser, consoleGuard, { name: 'Егор', renderer: 'glsl-forever' });
    try {
      const diag = await getDiag(d.page);
      const renderer = diag.scene?.renderer;
      expect(renderer).toBeTruthy();
      expect(renderer!.requested).toBe('auto');
      expect(['webgl', 'canvas']).toContain(renderer!.type);
      expect(diag.lastError).toBeNull();
    } finally {
      await d.context.close();
    }
  });

  test('03: auto с проваленным WebGL probe сам падает в Canvas с fallback и рисует мир', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Зина', initScript: NO_WEBGL_INIT });
    try {
      await expectCanvasFallbackWorld(a.page, {
        probe: { ok: false, reason: 'no-context' },
        probeMaxTextureSize: null,
      });
    } finally {
      await a.context.close();
    }
  });

  test('04: auto при WebGL MAX_TEXTURE_SIZE=1024 падает в Canvas fallback и рисует мир', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Игорь', initScript: MAX_TEXTURE_SIZE_1024_INIT });
    try {
      await expectCanvasFallbackWorld(a.page, {
        probe: { ok: false, reason: 'max-texture-size' },
        probeMaxTextureSize: 1024,
      });
    } finally {
      await a.context.close();
    }
  });
});
