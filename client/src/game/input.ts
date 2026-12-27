import Phaser from 'phaser';
import { Direction, ErrorCode, InteractionKind } from '../generated/game';
import { MAX_INPUT_HZ, PLAYER_SPEED_PX_PER_SEC, TILE_SIZE_PX } from '../config';
import { getBroomSpeedMultiplier } from './brooms';
import { directionFromVector, directionVector, localTileFromWorld, vec2OrZero } from './math';
import { realtimeClient } from '../net/connection';
import { worldStore } from './worldStore';
import { SNOWBALL_CLICK_BUFFER_MS, SnowballCooldown } from './snowballCooldown';
import { isDownedPlayerState } from './survival';

export interface AimState {
  worldX: number;
  worldY: number;
  active: boolean;
}

export interface InputCallbacks {
  onEscape: () => void;
  onToggleMap: () => void;
  onToggleInventory: () => void;
  onToggleSpellbook: () => void;
  onToggleBroom: () => void;
  onInteract: () => void;
  onSpellCast: () => void;
}

const CLEAR_REPEAT_MS = 120;
const CLEAR_RANGE_PX = 96; // Matches server RealtimeOptions.SnowClearRangePx default
const MIN_INPUT_INTERVAL_MS = 1000 / MAX_INPUT_HZ + 1;
const IDLE_INPUT_REFRESH_MS = 500;

export class GameInputController {
  private static readonly AUTO_TARGET_RANGE_PX = 320;
  private readonly scene: Phaser.Scene;
  private readonly callbacks: InputCallbacks;
  private readonly autoTarget: boolean;
  private keys: Record<string, Phaser.Input.Keyboard.Key> = {};
  private joystickX = 0;
  private joystickY = 0;
  private aimStickX = 0;
  private aimStickY = 0;
  private aimStickActive = false;
  private mouseWorldX = 0;
  private mouseWorldY = 0;
  private hasMouseAim = false;
  private throwQueued = false;
  private throwQueuedAtMs = Number.NEGATIVE_INFINITY;
  private mouseThrowHeld = false;
  private throwPointerId: number | null = null;
  private interactQueued = false;
  private touchClearHeld = false;
  private mouseClearHeld = false;
  private clearPointerId: number | null = null;
  private clearHeld = false;
  private clearTargetWorldPos: { x: number; y: number } | null = null;
  private lastClearSentAt = 0;
  private lastClearTile = '';
  private moveAccumulatorMs = 0;
  private lastSentMoveX = 0;
  private lastSentMoveY = 0;
  private lastSentFacing: Direction = Direction.DOWN;
  private lastSentAtMs = Number.NEGATIVE_INFINITY;
  private clientTick = 0n;
  private readonly lastSpellCastAtMsBySpell = new Map<string, number>();
  private facing: Direction = Direction.DOWN;
  private enabled = true;
  private readonly scratchWorldPoint = new Phaser.Math.Vector2();
  private readonly keyDownBindings: Array<{ key: Phaser.Input.Keyboard.Key; handler: () => void }> = [];
  private readonly unsubscribeActions: () => void;

  readonly aim: AimState = { worldX: 0, worldY: 0, active: false };
  readonly snowballCooldown = new SnowballCooldown();

  get isClearing(): boolean {
    return this.clearHeld;
  }

  get clearTargetWorld(): { x: number; y: number } | null {
    if (!this.clearHeld || worldStore.interiorId !== '' || !this.clearTargetWorldPos) return null;
    return { ...this.clearTargetWorldPos };
  }

  getDiagnostics(): Record<string, unknown> {
    const down: string[] = [];
    for (const [name, key] of Object.entries(this.keys)) {
      if (key?.isDown) down.push(name);
    }
    return {
      enabled: this.enabled,
      clearHeld: this.clearHeld,
      mouseClearHeld: this.mouseClearHeld,
      interactQueued: this.interactQueued,
      throwQueued: this.throwQueued,
      mouseThrowHeld: this.mouseThrowHeld,
      snowballCooldownRemainingMs: this.snowballCooldown.remainingMs(performance.now()),
      selectedSpellId: worldStore.selectedSpellId,
      spellCooldownRemainingMs: Math.max(0, Math.ceil((this.lastSpellCastAtMsBySpell.get(worldStore.selectedSpellId) ?? Number.NEGATIVE_INFINITY) + this.selectedSpellCooldownMs() - performance.now())),
      joystick: { x: this.joystickX, y: this.joystickY },
      keysDown: down,
      lastSentAgeMs: Number.isFinite(this.lastSentAtMs) ? Math.round(performance.now() - this.lastSentAtMs) : null,
    };
  }

  constructor(scene: Phaser.Scene, callbacks: InputCallbacks, autoTarget = false) {
    this.scene = scene;
    this.callbacks = callbacks;
    this.autoTarget = autoTarget;

    if (scene.input.keyboard) {
      this.keys = scene.input.keyboard.addKeys({
        W: Phaser.Input.Keyboard.KeyCodes.W,
        A: Phaser.Input.Keyboard.KeyCodes.A,
        S: Phaser.Input.Keyboard.KeyCodes.S,
        D: Phaser.Input.Keyboard.KeyCodes.D,
        UP: Phaser.Input.Keyboard.KeyCodes.UP,
        DOWN: Phaser.Input.Keyboard.KeyCodes.DOWN,
        LEFT: Phaser.Input.Keyboard.KeyCodes.LEFT,
        RIGHT: Phaser.Input.Keyboard.KeyCodes.RIGHT,
        E: Phaser.Input.Keyboard.KeyCodes.E,
        ESC: Phaser.Input.Keyboard.KeyCodes.ESC,
        M: Phaser.Input.Keyboard.KeyCodes.M,
        I: Phaser.Input.Keyboard.KeyCodes.I,
        B: Phaser.Input.Keyboard.KeyCodes.B,
        F: Phaser.Input.Keyboard.KeyCodes.F,
      }) as Record<string, Phaser.Input.Keyboard.Key>;
      this.bindKeyDown('E', () => { this.interactQueued = true; });
      this.bindKeyDown('ESC', () => this.callbacks.onEscape());
      this.bindKeyDown('M', () => this.callbacks.onToggleMap());
      this.bindKeyDown('I', () => this.callbacks.onToggleInventory());
      this.bindKeyDown('B', () => this.callbacks.onToggleSpellbook());
      this.bindKeyDown('F', () => this.callbacks.onToggleBroom());
    }

    scene.input.on('pointermove', this.onPointerMove, this);
    scene.input.on('pointerdown', this.onPointerDown, this);
    scene.input.on('pointerup', this.onPointerUp, this);
    scene.input.on('pointerupoutside', this.onPointerUp, this);
    scene.input.mouse?.disableContextMenu();

    this.unsubscribeActions = worldStore.on('action', (result) => {
      if (!result.success && result.errorCode === ErrorCode.RATE_LIMITED) {
        this.snowballCooldown.notifyServerRejected(performance.now());
      }
    });
  }

  setEnabled(enabled: boolean): void {
    this.enabled = enabled;
    if (!enabled) {
      this.moveAccumulatorMs = 0;
      this.resetClearHeld();
      this.joystickX = 0;
      this.joystickY = 0;
      this.mouseThrowHeld = false;
      this.throwPointerId = null;
      this.throwQueued = false;
    }
  }

  setJoystick(x: number, y: number): void {
    this.joystickX = clampUnit(x);
    this.joystickY = clampUnit(y);
  }

  setAimJoystick(x: number, y: number, active: boolean): void {
    this.aimStickX = clampUnit(x);
    this.aimStickY = clampUnit(y);
    this.aimStickActive = active;
    if (active && Math.hypot(x, y) > 0.35) {
      this.aim.active = true;
    }
  }

  queueThrow(): void {
    if (!this.enabled || this.throwQueued) return;
    this.throwQueued = true;
    this.throwQueuedAtMs = performance.now();
  }

  queueInteract(): void {
    if (this.enabled) this.interactQueued = true;
  }

  setClearHeld(held: boolean): void {
    this.touchClearHeld = held && this.enabled;
    this.syncClearHeld();
  }

  update(_time: number, deltaMs: number): void {
    if (!this.enabled || !realtimeClient.isConnected || !realtimeClient.isWorldReady) {
      this.moveAccumulatorMs = 0;
      this.clearTargetWorldPos = null;
      return;
    }
    if (isTypingTarget(document.activeElement)) {
      this.moveAccumulatorMs = 0;
      this.resetClearHeld();
      return;
    }

    const keyboardX = (this.keys.D?.isDown || this.keys.RIGHT?.isDown ? 1 : 0)
      - (this.keys.A?.isDown || this.keys.LEFT?.isDown ? 1 : 0);
    const keyboardY = (this.keys.S?.isDown || this.keys.DOWN?.isDown ? 1 : 0)
      - (this.keys.W?.isDown || this.keys.UP?.isDown ? 1 : 0);

    let moveX = keyboardX !== 0 || keyboardY !== 0 ? keyboardX : this.joystickX;
    let moveY = keyboardX !== 0 || keyboardY !== 0 ? keyboardY : this.joystickY;
    const downed = isDownedPlayerState(worldStore.selfState);
    if (downed) {
      moveX = 0;
      moveY = 0;
    }
    const moveLen = Math.hypot(moveX, moveY);
    if (moveLen > 1) {
      moveX /= moveLen;
      moveY /= moveLen;
    }

    const seated = worldStore.seatId.length > 0;
    if (seated && moveLen > 0.5) {
      realtimeClient.sendInteraction(worldStore.seatId, InteractionKind.STAND_UP);
      moveX = 0;
      moveY = 0;
    }

    if (!downed) {
      if (moveLen > 0.1) {
        this.facing = directionFromVector(moveX, moveY, this.facing);
      } else if (this.aimStickActive && Math.hypot(this.aimStickX, this.aimStickY) > 0.3) {
        this.facing = directionFromVector(this.aimStickX, this.aimStickY, this.facing);
      }
    }

    const pointer = this.scene.input.activePointer;
    if (pointer && this.hasMouseAim) {
      const worldPoint = this.scene.cameras.main.getWorldPoint(pointer.x, pointer.y, this.scratchWorldPoint);
      this.mouseWorldX = worldPoint.x;
      this.mouseWorldY = worldPoint.y;
    }

    const selfPos = realtimeClient.predictor.renderPosition;
    if (this.aimStickActive && Math.hypot(this.aimStickX, this.aimStickY) > 0.2) {
      const len = Math.hypot(this.aimStickX, this.aimStickY);
      this.aim.worldX = selfPos.x + (this.aimStickX / len) * 160;
      this.aim.worldY = selfPos.y + (this.aimStickY / len) * 160;
      this.aim.active = true;
    } else if (this.hasMouseAim) {
      this.aim.worldX = this.mouseWorldX;
      this.aim.worldY = this.mouseWorldY;
      this.aim.active = true;
    } else {
      const dirVec = directionVector(this.facing);
      this.aim.worldX = selfPos.x + dirVec.x * 96;
      this.aim.worldY = selfPos.y + dirVec.y * 96;
      this.aim.active = false;
    }

    if (this.interactQueued) {
      this.interactQueued = false;
      this.callbacks.onInteract();
    }

    if (this.mouseThrowHeld && pointer && !pointer.wasTouch && !pointer.leftButtonDown()) {
      this.mouseThrowHeld = false;
      this.throwPointerId = null;
    }
    if (this.mouseClearHeld && pointer && !pointer.wasTouch && !pointer.rightButtonDown()) {
      this.mouseClearHeld = false;
      this.clearPointerId = null;
      this.syncClearHeld();
    }

    const nowMs = performance.now();
    if (this.throwQueued && nowMs - this.throwQueuedAtMs > SNOWBALL_CLICK_BUFFER_MS) {
      this.throwQueued = false;
    }
    const wantsThrow = !seated && (this.throwQueued
      || (this.mouseThrowHeld && this.hasMouseAim && !isDomOverlayTarget(pointer?.event)));
    if (wantsThrow && this.throwSnowball(selfPos.x, selfPos.y, nowMs)) {
      this.throwQueued = false;
    }

    if (this.clearHeld && !seated && worldStore.interiorId === '') {
      this.updateClearSnow(_time, selfPos.x, selfPos.y);
    } else {
      this.clearTargetWorldPos = null;
    }

    const sinceLastSent = nowMs - this.lastSentAtMs;
    const moveChanged = Math.abs(moveX - this.lastSentMoveX) > 0.001
      || Math.abs(moveY - this.lastSentMoveY) > 0.001;
    const facingChanged = this.facing !== this.lastSentFacing;
    const moving = !downed && Math.hypot(moveX, moveY) > 0.01;
    if (!seated && moving) {
      const frameDt = Math.min(0.05, Math.max(0, deltaMs) / 1000);
      const broomId = worldStore.selfState?.appearance?.broomId || worldStore.equippedCosmetics.broom_id;
      const speedMultiplier = worldStore.broomActive ? getBroomSpeedMultiplier(broomId) : 1;
      realtimeClient.predictor.speed = PLAYER_SPEED_PX_PER_SEC * speedMultiplier;
      realtimeClient.predictor.predictStep(
        moveX,
        moveY,
        frameDt,
        (x, y, r, out) => realtimeClient.getActiveColliders(x, y, r, out),
      );
      this.moveAccumulatorMs = Math.min(50, this.moveAccumulatorMs + frameDt * 1000);
    } else {
      this.moveAccumulatorMs = 0;
    }
    const shouldSend = sinceLastSent >= MIN_INPUT_INTERVAL_MS
      && (moveChanged
        || facingChanged
        || (moving && sinceLastSent >= 1000 / MAX_INPUT_HZ)
        || sinceLastSent >= IDLE_INPUT_REFRESH_MS);

    if (shouldSend) {
      const dtSeconds = moving ? this.moveAccumulatorMs / 1000 : 0;
      this.moveAccumulatorMs = 0;
      this.lastSentMoveX = moveX;
      this.lastSentMoveY = moveY;
      this.lastSentFacing = this.facing;
      this.lastSentAtMs = nowMs;
      this.clientTick += 1n;
      const input = realtimeClient.predictor.recordInput(downed || seated ? 0 : moveX, downed || seated ? 0 : moveY, this.facing, dtSeconds, this.clientTick);
      realtimeClient.sendInput(input.moveX, input.moveY, this.facing, false, input.clientTick, worldStore.broomActive);
    }
  }

  private throwSnowball(fromX: number, fromY: number, nowMs: number): boolean {
    if (worldStore.seatId) return false;
    const spell = worldStore.getSelectedSpell();
    if (!spell && !this.snowballCooldown.canThrow(nowMs)) return false;
    if (spell) {
      const lastCast = this.lastSpellCastAtMsBySpell.get(spell.spellId) ?? Number.NEGATIVE_INFINITY;
      if (nowMs - lastCast < this.selectedSpellCooldownMs()) return false;
    }
    const autoTarget = this.autoTarget && spell && spell.category === 'damage'
      ? this.resolveNearestEnemyTarget(fromX, fromY)
      : null;
    const target = autoTarget ?? { x: Math.round(this.aim.worldX), y: Math.round(this.aim.worldY) };
    const dx = target.x - fromX;
    const dy = target.y - fromY;
    if (!spell && Math.hypot(dx, dy) < 8) return true;
    const throwDir = directionFromVector(dx, dy, this.facing);
    this.facing = throwDir;
    const seq = realtimeClient.predictor.lastIssuedSeq;
    if (spell) {
      if (!worldStore.getActiveWand()) return true;
      this.lastSpellCastAtMsBySpell.set(spell.spellId, nowMs);
      worldStore.setSpellCooldown(spell.spellId, this.selectedSpellCooldownMs(), nowMs);
      realtimeClient.sendCastSpell(seq, spell.spellId, target, throwDir);
      this.callbacks.onSpellCast();
    } else {
      if (!this.snowballCooldown.tryAcquire(nowMs)) return false;
      realtimeClient.sendThrowSnowball(seq, target, throwDir);
    }
    return true;
  }

  private resolveNearestEnemyTarget(fromX: number, fromY: number): { x: number; y: number } | null {
    let best: { x: number; y: number } | null = null;
    let bestDist = GameInputController.AUTO_TARGET_RANGE_PX * GameInputController.AUTO_TARGET_RANGE_PX;
    for (const enemy of worldStore.enemies.values()) {
      if ((enemy.interiorId || '') !== worldStore.interiorId) continue;
      if (enemy.healthCurrent <= 0) continue;
      const pos = vec2OrZero(enemy.position);
      const dx = pos.x - fromX;
      const dy = pos.y - fromY;
      const dist = dx * dx + dy * dy;
      if (dist <= bestDist) {
        best = { x: Math.round(pos.x), y: Math.round(pos.y) };
        bestDist = dist;
      }
    }
    return best;
  }

  private selectedSpellCooldownMs(): number {
    const spell = worldStore.getSelectedSpell();
    if (!spell) return 0;
    const speed = worldStore.getActiveWand()?.speed ?? 1;
    return Math.max(275, spell.cooldownMs / Math.max(0.1, speed));
  }

  private updateClearSnow(nowMs: number, selfX: number, selfY: number): void {
    const dirVec = directionVector(this.facing);
    let targetX = selfX + dirVec.x * (TILE_SIZE_PX * 0.8);
    let targetY = selfY + dirVec.y * (TILE_SIZE_PX * 0.8);
    if (this.mouseClearHeld) {
      targetX = this.mouseWorldX;
      targetY = this.mouseWorldY;
    } else if (this.aimStickActive && Math.hypot(this.aimStickX, this.aimStickY) > 0.3) {
      const len = Math.hypot(this.aimStickX, this.aimStickY);
      targetX = selfX + (this.aimStickX / len) * TILE_SIZE_PX;
      targetY = selfY + (this.aimStickY / len) * TILE_SIZE_PX;
    }
    this.clearTargetWorldPos = {
      x: Math.floor(targetX / TILE_SIZE_PX) * TILE_SIZE_PX + TILE_SIZE_PX / 2,
      y: Math.floor(targetY / TILE_SIZE_PX) * TILE_SIZE_PX + TILE_SIZE_PX / 2,
    };
    if (Math.hypot(this.clearTargetWorldPos.x - selfX, this.clearTargetWorldPos.y - selfY) > CLEAR_RANGE_PX) {
      if (this.lastClearTile) this.flushClearCancel();
      return;
    }
    const tileInfo = localTileFromWorld(targetX, targetY);
    const key = `${tileInfo.chunkX},${tileInfo.chunkY}:${tileInfo.localX},${tileInfo.localY}`;
    if (key === this.lastClearTile && nowMs - this.lastClearSentAt < CLEAR_REPEAT_MS) {
      return;
    }
    if (this.lastClearTile && key !== this.lastClearTile) {
      this.flushClearCancel();
    }
    this.lastClearTile = key;
    this.lastClearSentAt = nowMs;
    realtimeClient.sendClearSnow(
      realtimeClient.predictor.lastIssuedSeq,
      tileInfo.chunkX,
      tileInfo.chunkY,
      tileInfo.localX,
      tileInfo.localY,
      true,
    );
  }

  private resetClearHeld(): void {
    this.touchClearHeld = false;
    this.mouseClearHeld = false;
    this.clearPointerId = null;
    this.clearTargetWorldPos = null;
    this.setClearHeld(false);
  }

  private syncClearHeld(): void {
    const nextClearHeld = this.enabled && (this.touchClearHeld || this.mouseClearHeld);
    if (nextClearHeld === this.clearHeld) return;
    this.clearHeld = nextClearHeld;
    if (!this.clearHeld) {
      this.clearTargetWorldPos = null;
      this.flushClearCancel();
    }
  }

  private flushClearCancel(): void {
    if (!this.lastClearTile) return;
    const [chunkPart, tilePart] = this.lastClearTile.split(':');
    const [cx, cy] = chunkPart.split(',').map(Number);
    const [tx, ty] = tilePart.split(',').map(Number);
    this.lastClearTile = '';
    realtimeClient.sendClearSnow(realtimeClient.predictor.lastIssuedSeq, cx, cy, tx, ty, false);
  }

  private onPointerMove(pointer: Phaser.Input.Pointer): void {
    if (isDomOverlayTarget(pointer.event)) return;
    if (!pointer.wasTouch) {
      this.hasMouseAim = true;
    }
  }

  private onPointerDown(pointer: Phaser.Input.Pointer): void {
    if (isDomOverlayTarget(pointer.event)) return;
    if (!pointer.wasTouch && pointer.leftButtonDown()) {
      this.hasMouseAim = true;
      this.mouseThrowHeld = true;
      this.throwPointerId = pointer.id;
      this.queueThrow();
    }
    if (this.enabled && !pointer.wasTouch && pointer.rightButtonDown()) {
      this.hasMouseAim = true;
      this.mouseClearHeld = true;
      this.clearPointerId = pointer.id;
      this.syncClearHeld();
    }
  }

  private onPointerUp(pointer: Phaser.Input.Pointer): void {
    if (this.throwPointerId === null || pointer.id === this.throwPointerId) {
      this.mouseThrowHeld = false;
      this.throwPointerId = null;
    }
    if (this.clearPointerId === null || pointer.id === this.clearPointerId || (!pointer.wasTouch && !pointer.rightButtonDown())) {
      this.mouseClearHeld = false;
      this.clearPointerId = null;
      this.syncClearHeld();
    }
  }

  private bindKeyDown(name: string, action: () => void): void {
    const key = this.keys[name];
    if (!key) return;
    const handler = () => {
      if (!this.enabled || isTypingTarget(document.activeElement)) return;
      action();
    };
    key.on('down', handler);
    this.keyDownBindings.push({ key, handler });
  }

  destroy(): void {
    this.resetClearHeld();
    this.flushClearCancel();
    this.unsubscribeActions();
    this.mouseThrowHeld = false;
    this.throwPointerId = null;
    this.throwQueued = false;
    this.scene.input.off('pointermove', this.onPointerMove, this);
    this.scene.input.off('pointerdown', this.onPointerDown, this);
    this.scene.input.off('pointerup', this.onPointerUp, this);
    this.scene.input.off('pointerupoutside', this.onPointerUp, this);
    for (const { key, handler } of this.keyDownBindings) {
      key.off('down', handler);
    }
    this.keyDownBindings.length = 0;
    if (this.scene.input.keyboard) {
      for (const key of Object.values(this.keys)) {
        if (key) this.scene.input.keyboard.removeKey(key);
      }
    }
  }
}

function clampUnit(value: number): number {
  if (!Number.isFinite(value)) return 0;
  return Math.max(-1, Math.min(1, value));
}

function isTypingTarget(element: Element | null): boolean {
  if (!element) return false;
  const tag = element.tagName.toLowerCase();
  return tag === 'input' || tag === 'textarea' || tag === 'select' || (element as HTMLElement).isContentEditable;
}

function isDomOverlayTarget(event: Event | undefined): boolean {
  const target = event?.target as HTMLElement | null | undefined;
  if (!target || target.tagName === 'CANVAS') return false;
  return Boolean(target.closest('.ui-layer, .modal-backdrop, .touch-controls, button, input, select, textarea, a'));
}

export function getPlayerWorldPosition(player: { position?: { x: number; y: number } }): { x: number; y: number } {
  return vec2OrZero(player.position);
}
