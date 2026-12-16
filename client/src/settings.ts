import { COSMETIC_ITEM_VALUES } from './game/cosmetics';

export type QualityLevel = 'high' | 'low';

export interface ClientSettings {
  quality: QualityLevel;
  reducedMotion: boolean;
  muted: boolean;
  volume: number;
}

const STORAGE_KEY = 'hogsmeade.settings.v1';

function detectDefaultQuality(): QualityLevel {
  if (typeof navigator !== 'undefined') {
    const cores = navigator.hardwareConcurrency ?? 4;
    const memory = (navigator as Navigator & { deviceMemory?: number }).deviceMemory ?? 4;
    if (cores <= 4 || memory <= 3) {
      return 'low';
    }
  }
  return 'high';
}

function detectReducedMotion(): boolean {
  if (typeof window !== 'undefined' && typeof window.matchMedia === 'function') {
    return window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  }
  return false;
}

export function loadSettings(): ClientSettings {
  const defaults: ClientSettings = {
    quality: detectDefaultQuality(),
    reducedMotion: detectReducedMotion(),
    muted: false,
    volume: 0.7,
  };
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) {
      return defaults;
    }
    const parsed = JSON.parse(raw) as Partial<ClientSettings>;
    return {
      quality: parsed.quality === 'low' || parsed.quality === 'high' ? parsed.quality : defaults.quality,
      reducedMotion: typeof parsed.reducedMotion === 'boolean' ? parsed.reducedMotion : defaults.reducedMotion,
      muted: typeof parsed.muted === 'boolean' ? parsed.muted : defaults.muted,
      volume: typeof parsed.volume === 'number' && Number.isFinite(parsed.volume)
        ? Math.min(1, Math.max(0, parsed.volume))
        : defaults.volume,
    };
  } catch {
    return defaults;
  }
}

export function saveSettings(settings: ClientSettings): void {
  try {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(settings));
  } catch {
    // Storage may be unavailable in private mode; settings still apply for the session.
  }
}

export function resolveLocalRobeColor(equipped: Record<string, string>, serverRobeColor: string): string {
  const robeItemId = equipped.robe_color;
  const mapping = robeItemId ? COSMETIC_ITEM_VALUES[robeItemId] : undefined;
  return (mapping?.slot === 'robe_color' ? mapping.value : undefined) || serverRobeColor;
}

export function parseCosmeticSlot(metadataJson: string): string | null {
  try {
    const parsed = JSON.parse(metadataJson) as { slot?: unknown };
    return typeof parsed.slot === 'string' && parsed.slot.trim().length > 0 ? parsed.slot.trim() : null;
  } catch {
    return null;
  }
}

export function getEffectiveDpr(quality: QualityLevel): number {
  const raw = typeof window !== 'undefined' ? window.devicePixelRatio || 1 : 1;
  const cap = quality === 'low' ? 1.5 : 2;
  return Math.min(cap, Math.max(1, raw));
}
