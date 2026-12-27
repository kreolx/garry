/// <reference types="vite/client" />

interface WebkitFullscreenDocument {
  readonly webkitFullscreenElement?: Element | null;
  webkitExitFullscreen?: () => Promise<void> | void;
}

interface WebkitFullscreenElement {
  webkitRequestFullscreen?: () => Promise<void> | void;
}

interface IosNavigator {
  standalone?: boolean;
}

interface LockableScreenOrientation {
  lock?: (orientation: 'landscape') => Promise<void> | void;
}

export function isStandaloneDisplay(): boolean {
  if (typeof window === 'undefined') return false;

  try {
    if (typeof window.matchMedia === 'function') {
      const standalone = window.matchMedia('(display-mode: standalone)').matches;
      const fullscreen = window.matchMedia('(display-mode: fullscreen)').matches;
      if (standalone || fullscreen) return true;
    }
  } catch {
    // Fall through to the iOS standalone flag.
  }

  return typeof navigator !== 'undefined'
    && (navigator as Navigator & IosNavigator).standalone === true;
}

export function isFullscreenSupported(): boolean {
  if (typeof document === 'undefined') return false;

  try {
    const root = document.documentElement as (HTMLElement & WebkitFullscreenElement) | null;
    return Boolean(root && (
      typeof root.requestFullscreen === 'function'
      || typeof root.webkitRequestFullscreen === 'function'
    ));
  } catch {
    return false;
  }
}

export function isFullscreenActive(): boolean {
  if (typeof document === 'undefined') return false;

  try {
    const doc = document as Document & WebkitFullscreenDocument;
    return Boolean(doc.fullscreenElement ?? doc.webkitFullscreenElement);
  } catch {
    return false;
  }
}

let landscapeRequired = false;

function screenOrientation(): (ScreenOrientation & LockableScreenOrientation) | undefined {
  return typeof screen === 'undefined'
    ? undefined
    : screen.orientation as (ScreenOrientation & LockableScreenOrientation) | undefined;
}

async function lockLandscape(): Promise<void> {
  try {
    await screenOrientation()?.lock?.('landscape');
  } catch {
    // Orientation locking is optional and only works in fullscreen on some browsers.
  }
}

/**
 * Игра требует альбомной ориентации, экраны входа и создания персонажа — нет.
 * Класс `game-active` включает просьбу повернуть устройство (см. styles.css).
 */
export function setLandscapeRequired(required: boolean): void {
  if (typeof document === 'undefined') return;
  landscapeRequired = required;
  document.documentElement.classList.toggle('game-active', required);
  if (required) {
    if (isFullscreenActive() || isStandaloneDisplay()) void lockLandscape();
    return;
  }
  try {
    screenOrientation()?.unlock?.();
  } catch {
    // Unlocking is best-effort, like locking.
  }
}

export async function enterFullscreen(): Promise<boolean> {
  if (typeof document === 'undefined') return false;

  try {
    const root = document.documentElement as (HTMLElement & WebkitFullscreenElement) | null;
    if (!root) return false;

    if (typeof root.requestFullscreen === 'function') {
      await root.requestFullscreen({ navigationUI: 'hide' });
    } else if (typeof root.webkitRequestFullscreen === 'function') {
      await root.webkitRequestFullscreen();
    } else {
      return false;
    }
  } catch {
    return false;
  }

  if (landscapeRequired) await lockLandscape();

  return true;
}

export async function exitFullscreen(): Promise<void> {
  if (typeof document === 'undefined') return;

  try {
    const doc = document as Document & WebkitFullscreenDocument;
    if (typeof doc.exitFullscreen === 'function') {
      await doc.exitFullscreen();
    } else if (typeof doc.webkitExitFullscreen === 'function') {
      await doc.webkitExitFullscreen();
    }
  } catch {
    // Exiting fullscreen is best-effort (notably on older mobile browsers).
  }
}

export async function toggleFullscreen(): Promise<boolean> {
  if (isFullscreenActive()) {
    await exitFullscreen();
    return false;
  }
  return enterFullscreen();
}

export function installAutoFullscreenOnFirstGesture(): void {
  if (typeof window === 'undefined') return;

  try {
    const isTouchDevice = 'ontouchstart' in window
      || (typeof navigator !== 'undefined' && (navigator.maxTouchPoints ?? 0) > 0)
      || (typeof window.matchMedia === 'function' && window.matchMedia('(pointer: coarse)').matches);
    if (!isTouchDevice || !isFullscreenSupported() || isStandaloneDisplay()) return;

    const onFirstGesture = (): void => {
      window.removeEventListener('pointerdown', onFirstGesture, true);
      window.removeEventListener('touchend', onFirstGesture, true);
      void enterFullscreen();
    };
    const options: AddEventListenerOptions = { capture: true, passive: true };
    window.addEventListener('pointerdown', onFirstGesture, options);
    window.addEventListener('touchend', onFirstGesture, options);
  } catch {
    // Auto-fullscreen is an optional enhancement.
  }
}

export function registerServiceWorker(): void {
  if (!import.meta.env.PROD || typeof navigator === 'undefined' || !('serviceWorker' in navigator)) return;

  try {
    void navigator.serviceWorker.register('/sw.js').catch(() => undefined);
  } catch {
    // Registration is optional and must never block startup.
  }
}
