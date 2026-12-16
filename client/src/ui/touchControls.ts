import { GameInputController } from '../game/input';
import { el } from './dom';
import { worldStore } from '../game/worldStore';

export function detectTouchDevice(): boolean {
  if (typeof window === 'undefined') return false;
  return ('ontouchstart' in window)
    || (navigator.maxTouchPoints ?? 0) > 0
    || (typeof window.matchMedia === 'function' && window.matchMedia('(pointer: coarse)').matches);
}

export class TouchControls {
  private readonly root: HTMLElement;
  private readonly input: GameInputController;
  private joystickPointerId: number | null = null;
  private aimPointerId: number | null = null;
  private moveKnob!: HTMLElement;
  private aimKnob!: HTMLElement;
  private clearBtn!: HTMLButtonElement;
  private interactBtn!: HTMLButtonElement;
  private throwBtn!: HTMLButtonElement;
  private readonly unsubscribeMagic: () => void;
  private readonly unsubscribeSelection: () => void;

  constructor(root: HTMLElement, input: GameInputController) {
    this.root = root;
    this.input = input;
    this.unsubscribeMagic = worldStore.on('magic', () => this.refreshThrowButton());
    this.unsubscribeSelection = worldStore.on('magic-selection', () => this.refreshThrowButton());
  }

  mount(): void {
    const wrap = el('div', 'touch-controls');

    const moveStick = el('div', 'joystick');
    moveStick.setAttribute('aria-label', 'Джойстик движения');
    moveStick.dataset.testid = 'touch-move-stick';
    this.moveKnob = el('div', 'joystick__knob');
    moveStick.append(this.moveKnob);

    const aimStick = el('div', 'joystick joystick--aim');
    aimStick.setAttribute('aria-label', 'Джойстик прицеливания');
    aimStick.dataset.testid = 'touch-aim-stick';
    this.aimKnob = el('div', 'joystick__knob');
    aimStick.append(this.aimKnob);

    const actions = el('div', 'touch-actions');
    this.interactBtn = el('button', 'touch-btn touch-btn--interact', 'E') as HTMLButtonElement;
    this.interactBtn.type = 'button';
    this.interactBtn.setAttribute('aria-label', 'Взаимодействовать');
    this.interactBtn.dataset.testid = 'touch-interact';

    this.throwBtn = el('button', 'touch-btn touch-btn--throw', '❄') as HTMLButtonElement;
    this.throwBtn.type = 'button';
    this.throwBtn.dataset.testid = 'touch-throw';
    this.refreshThrowButton();

    this.clearBtn = el('button', 'touch-btn touch-btn--clear', '🧹') as HTMLButtonElement;
    this.clearBtn.type = 'button';
    this.clearBtn.setAttribute('aria-label', 'Удерживать для очистки снега');
    this.clearBtn.dataset.testid = 'touch-clear';

    actions.append(this.interactBtn, this.throwBtn, this.clearBtn);
    wrap.append(moveStick, aimStick, actions);
    this.root.append(wrap);

    this.bindStick(moveStick, this.moveKnob, (x, y, active) => {
      if (active) this.input.setJoystick(x, y);
      else this.input.setJoystick(0, 0);
    }, (id) => { this.joystickPointerId = id; }, () => this.joystickPointerId, 42);

    this.bindStick(aimStick, this.aimKnob, (x, y, active) => {
      this.input.setAimJoystick(x, y, active);
    }, (id) => { this.aimPointerId = id; }, () => this.aimPointerId, 34, true);

    this.bindButton(this.interactBtn, () => this.input.queueInteract());
    this.bindButton(this.throwBtn, () => this.input.queueThrow());
    this.bindHoldButton(this.clearBtn, (held) => this.input.setClearHeld(held));
  }

  setContextLabel(label: string): void {
    if (this.interactBtn) this.interactBtn.textContent = label;
  }

  private refreshThrowButton(): void {
    if (!this.throwBtn) return;
    const spell = worldStore.getSelectedSpell();
    this.throwBtn.textContent = spell?.iconKey ?? '❄';
    this.throwBtn.setAttribute('aria-label', spell ? `Применить заклинание: ${spell.name}` : 'Бросить снежок');
  }

  private bindStick(
    zone: HTMLElement,
    knob: HTMLElement,
    onChange: (x: number, y: number, active: boolean) => void,
    setPointerId: (id: number | null) => void,
    getPointerId: () => number | null,
    radius: number,
    throwOnRelease = false,
  ): void {
    const updateFromEvent = (e: PointerEvent) => {
      const rect = zone.getBoundingClientRect();
      const cx = rect.left + rect.width / 2;
      const cy = rect.top + rect.height / 2;
      let dx = e.clientX - cx;
      let dy = e.clientY - cy;
      const dist = Math.hypot(dx, dy);
      if (dist > radius) {
        dx = (dx / dist) * radius;
        dy = (dy / dist) * radius;
      }
      knob.style.transform = `translate(${dx}px, ${dy}px)`;
      onChange(dx / radius, dy / radius, true);
    };

    zone.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      e.stopPropagation();
      if (getPointerId() !== null) return;
      setPointerId(e.pointerId);
      zone.setPointerCapture(e.pointerId);
      updateFromEvent(e);
    });

    zone.addEventListener('pointermove', (e) => {
      if (getPointerId() !== e.pointerId) return;
      e.preventDefault();
      updateFromEvent(e);
    });

    const end = (e: PointerEvent) => {
      if (getPointerId() !== e.pointerId) return;
      e.preventDefault();
      setPointerId(null);
      knob.style.transform = 'translate(0px, 0px)';
      if (throwOnRelease) {
        const rect = zone.getBoundingClientRect();
        const dist = Math.hypot(e.clientX - (rect.left + rect.width / 2), e.clientY - (rect.top + rect.height / 2));
        if (dist > radius * 0.55) {
          this.input.queueThrow();
        }
      }
      onChange(0, 0, false);
    };

    zone.addEventListener('pointerup', end);
    zone.addEventListener('pointercancel', end);
  }

  private bindButton(btn: HTMLButtonElement, action: () => void): void {
    btn.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      e.stopPropagation();
      btn.classList.add('is-active');
      action();
    });
    const release = (e: Event) => {
      e.preventDefault();
      btn.classList.remove('is-active');
    };
    btn.addEventListener('pointerup', release);
    btn.addEventListener('pointercancel', release);
  }

  private bindHoldButton(btn: HTMLButtonElement, onHold: (held: boolean) => void): void {
    btn.addEventListener('pointerdown', (e) => {
      e.preventDefault();
      e.stopPropagation();
      btn.setPointerCapture(e.pointerId);
      btn.classList.add('is-active');
      onHold(true);
    });
    const stop = (e: Event) => {
      e.preventDefault();
      btn.classList.remove('is-active');
      onHold(false);
    };
    btn.addEventListener('pointerup', stop);
    btn.addEventListener('pointercancel', stop);
    btn.addEventListener('lostpointercapture', stop);
  }

  destroy(): void {
    this.unsubscribeMagic();
    this.unsubscribeSelection();
    this.input.setJoystick(0, 0);
    this.input.setClearHeld(false);
  }
}
