interface WakeLockNavigator {
  wakeLock?: {
    request(type: 'screen'): Promise<WakeLockSentinel>;
  };
}

interface WakeLockSentinel {
  readonly released: boolean;
  release(): Promise<void>;
  onrelease?: (() => void) | null;
}

export function isWakeLockSupported(): boolean {
  if (typeof navigator === 'undefined') return false;
  const nav = navigator as Navigator & WakeLockNavigator;
  return typeof nav.wakeLock?.request === 'function';
}

export class ScreenWakeLock {
  private sentinel: WakeLockSentinel | null = null;

  async acquire(): Promise<boolean> {
    if (typeof navigator === 'undefined' || !isWakeLockSupported()) return false;
    const nav = navigator as Navigator & WakeLockNavigator;
    try {
      const sentinel = await nav.wakeLock!.request('screen');
      this.sentinel = sentinel;
      sentinel.onrelease = () => {
        if (this.sentinel === sentinel) this.sentinel = null;
      };
      return true;
    } catch {
      this.sentinel = null;
      return false;
    }
  }

  async release(): Promise<void> {
    const sentinel = this.sentinel;
    this.sentinel = null;
    if (!sentinel) return;
    try {
      await sentinel.release();
    } catch {
      // Release is best-effort; the browser also drops the lock on tab hide.
    }
  }
}

export function installScreenWakeLock(): void {
  if (typeof window === 'undefined' || typeof document === 'undefined') return;
  if (!isWakeLockSupported()) return;

  const lock = new ScreenWakeLock();

  const acquireIfVisible = (): void => {
    if (document.hidden) return;
    void lock.acquire();
  };

  // Browsers require a visible, focused page and typically a user gesture.
  const onFirstGesture = (): void => {
    window.removeEventListener('pointerdown', onFirstGesture, true);
    window.removeEventListener('touchend', onFirstGesture, true);
    acquireIfVisible();
  };
  const options: AddEventListenerOptions = { capture: true, passive: true };
  window.addEventListener('pointerdown', onFirstGesture, options);
  window.addEventListener('touchend', onFirstGesture, options);

  // Re-acquire when the tab becomes visible again; release while hidden.
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) {
      void lock.release();
    } else {
      void lock.acquire();
    }
  });

  window.addEventListener('pagehide', () => {
    void lock.release();
  });
}
