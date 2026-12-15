import { GobstonesBallDto, GobstonesBoardDto, MiniGameStateDto, MinigameViewDeps, MinigameViewHandle, reasonText } from './types';
import { formatRewardLabel } from './rematchState';
import { button, el, formatDuration } from '../dom';

const TABLE_OFFSET_Y = 30;
const FRICTION = 140;
const WALL_RESTITUTION = 0.78;

interface LocalBall extends GobstonesBallDto {
  renderX: number;
  renderY: number;
}

export class GobstonesView implements MinigameViewHandle {
  private readonly deps: MinigameViewDeps;
  private readonly root: HTMLElement;
  private readonly canvas: HTMLCanvasElement;
  private readonly ctx: CanvasRenderingContext2D;
  private readonly statusBar: HTMLElement;
  private readonly timerPill: HTMLElement;
  private readonly infoBar: HTMLElement;

  private state: MiniGameStateDto<GobstonesBoardDto> | null = null;
  private receivedAtMs = 0;
  private selectedBallId = '';
  private aiming = false;
  private aimX = 0;
  private aimY = 0;
  private localBalls = new Map<string, LocalBall>();
  private removedIds = new Set<string>();
  private lastResultReason = '';

  constructor(container: HTMLElement, deps: MinigameViewDeps) {
    this.deps = deps;
    this.root = el('div', 'arena-layout');

    const top = el('div', 'arena-topbar');
    this.statusBar = el('div', 'chip', 'Загрузка стола…');
    this.statusBar.dataset.testid = 'gobstones-status';
    this.timerPill = el('div', 'timer-pill', '0:30');
    top.append(this.statusBar, this.timerPill);

    const wrap = el('div', 'gobstones-wrap');
    this.canvas = el('canvas', 'gobstones-canvas') as HTMLCanvasElement;
    this.canvas.dataset.testid = 'gobstones-canvas';
    this.canvas.width = 800;
    this.canvas.height = 460;
    const ctx = this.canvas.getContext('2d');
    if (!ctx) throw new Error('Canvas 2D is not supported.');
    this.ctx = ctx;
    wrap.append(this.canvas);

    this.infoBar = el('div', 'hint', 'Выберите свой шар и потяните в сторону удара. Длина линии — сила броска (60..600 px/s).');

    this.root.append(top, wrap, this.infoBar);
    container.append(this.root);

    this.canvas.addEventListener('pointerdown', this.onPointerDown);
    this.canvas.addEventListener('pointermove', this.onPointerMove);
    this.canvas.addEventListener('pointerup', this.onPointerUp);
    this.canvas.addEventListener('pointercancel', this.onPointerUp);
  }

  update(raw: MiniGameStateDto, receivedAtMs: number): void {
    if (raw.game !== 'gobstones' || !raw.board || !Array.isArray((raw.board as GobstonesBoardDto).balls)) return;
    const state = raw as MiniGameStateDto<GobstonesBoardDto>;
    const prevMoving = this.state?.board.ballsMoving ?? false;
    this.state = state;
    this.receivedAtMs = receivedAtMs;

    for (const ball of state.board.balls) {
      const existing = this.localBalls.get(ball.id);
      if (!existing) {
        this.localBalls.set(ball.id, { ...ball, renderX: ball.x, renderY: ball.y });
      } else {
        const jumped = Math.hypot(existing.renderX - ball.x, existing.renderY - ball.y) > 80;
        Object.assign(existing, ball);
        if (jumped || !state.board.ballsMoving) {
          existing.renderX = ball.x;
          existing.renderY = ball.y;
        }
      }
    }
    for (const id of Array.from(this.localBalls.keys())) {
      if (!state.board.balls.find((b) => b.id === id)) this.localBalls.delete(id);
    }

    for (const removed of state.board.removedBalls) {
      if (!this.removedIds.has(removed.id)) {
        this.removedIds.add(removed.id);
        if (this.selectedBallId === removed.id) this.selectedBallId = '';
        if (this.state && this.state.phase === 'active') this.deps.playSound('impact');
      }
    }
    if (state.board.ballsMoving && !prevMoving) {
      this.deps.playSound('throw');
    }

    const isMyTurn = state.turn?.playerId === this.deps.you;
    if (!isMyTurn) {
      this.aiming = false;
    }
    if (!this.selectedBallId || !state.board.balls.some((b) => b.id === this.selectedBallId)) {
      const own = state.board.balls.find((b) => b.ownerId === this.deps.you);
      this.selectedBallId = own?.id ?? '';
    }

    this.renderHud();
    if (state.result && state.result.reason !== this.lastResultReason) {
      this.lastResultReason = state.result.reason;
      this.deps.playSound(state.result.winnerId === this.deps.you ? 'win' : state.result.isDraw ? 'ui' : 'lose');
    }
  }

  tick(nowMs: number): void {
    const dt = 1 / 60;
    if (this.state?.board.ballsMoving) {
      for (const ball of this.localBalls.values()) {
        if (!ball.moving) continue;
        ball.renderX += ball.vx * dt;
        ball.renderY += ball.vy * dt;
        const speed = Math.hypot(ball.vx, ball.vy);
        const nextSpeed = Math.max(0, speed - FRICTION * dt);
        if (nextSpeed < 6) {
          ball.vx = 0;
          ball.vy = 0;
          ball.moving = false;
        } else {
          ball.vx = (ball.vx / speed) * nextSpeed;
          ball.vy = (ball.vy / speed) * nextSpeed;
        }
        const r = this.state.board.ballRadius;
        if (ball.renderX < r) { ball.renderX = r; ball.vx = Math.abs(ball.vx) * WALL_RESTITUTION; }
        if (ball.renderX > this.state.board.width - r) { ball.renderX = this.state.board.width - r; ball.vx = -Math.abs(ball.vx) * WALL_RESTITUTION; }
        if (ball.renderY < r) { ball.renderY = r; ball.vy = Math.abs(ball.vy) * WALL_RESTITUTION; }
        if (ball.renderY > this.state.board.height - r) { ball.renderY = this.state.board.height - r; ball.vy = -Math.abs(ball.vy) * WALL_RESTITUTION; }
      }
    }
    this.renderHud(nowMs);
    this.draw();
  }

  destroy(): void {
    this.canvas.removeEventListener('pointerdown', this.onPointerDown);
    this.canvas.removeEventListener('pointermove', this.onPointerMove);
    this.canvas.removeEventListener('pointerup', this.onPointerUp);
    this.canvas.removeEventListener('pointercancel', this.onPointerUp);
    this.root.remove();
  }

  private renderHud(nowMs = performance.now()): void {
    const state = this.state;
    if (!state) return;
    const board = state.board;
    if (state.phase === 'waiting') {
      this.statusBar.textContent = 'Ожидание второго игрока…';
      this.timerPill.textContent = '—';
      return;
    }
    if (state.phase === 'finished' && state.result) {
      const r = state.result;
      const youWon = r.winnerId === this.deps.you;
      this.statusBar.textContent = r.isDraw ? 'Ничья' : youWon ? 'Победа!' : 'Поражение';
      this.timerPill.textContent = reasonText(r.reason);
      return;
    }

    const activePlayer = state.players.find((p) => p.id === state.turn?.playerId);
    const myTurn = state.turn?.playerId === this.deps.you;
    const movingText = board.ballsMoving ? 'Шары в движении…' : myTurn ? 'Ваш ход' : `Ход: ${activePlayer?.name ?? '…'}`;
    const myTimeouts = board.timeouts[this.deps.you] ?? 0;
    this.statusBar.textContent = `${movingText} · Ход ${board.turnsPlayed}/${board.maxTurns} · Таймауты: ${myTimeouts}/2`;

    if (myTurn && !board.ballsMoving && state.turn?.deadlineMs) {
      const remaining = state.turn.deadlineMs - (state.serverTimeMs + (nowMs - this.receivedAtMs));
      this.timerPill.textContent = formatDuration(remaining);
      this.timerPill.classList.toggle('timer-pill--urgent', remaining < 6000);
    } else {
      this.timerPill.textContent = board.ballsMoving ? '…' : formatDuration(state.turn?.remainingMs ?? 30_000);
      this.timerPill.classList.remove('timer-pill--urgent');
    }
  }

  private draw(): void {
    const ctx = this.ctx;
    const state = this.state;
    ctx.clearRect(0, 0, 800, 460);

    // Snowy wooden frame
    ctx.fillStyle = '#3f2818';
    ctx.fillRect(0, TABLE_OFFSET_Y - 14, 800, 428);
    ctx.fillStyle = '#6b4c33';
    ctx.fillRect(6, TABLE_OFFSET_Y - 8, 788, 416);
    ctx.fillStyle = '#f1f5f9';
    ctx.fillRect(0, TABLE_OFFSET_Y - 14, 800, 4);

    // Felt
    ctx.fillStyle = '#1d4a56';
    ctx.fillRect(0, TABLE_OFFSET_Y, 800, 400);
    const grad = ctx.createRadialGradient(400, TABLE_OFFSET_Y + 200, 40, 400, TABLE_OFFSET_Y + 200, 440);
    grad.addColorStop(0, 'rgba(56, 189, 248, 0.12)');
    grad.addColorStop(1, 'rgba(8, 20, 32, 0.35)');
    ctx.fillStyle = grad;
    ctx.fillRect(0, TABLE_OFFSET_Y, 800, 400);

    // Center mark
    ctx.strokeStyle = 'rgba(226, 232, 240, 0.18)';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.moveTo(400, TABLE_OFFSET_Y + 16);
    ctx.lineTo(400, TABLE_OFFSET_Y + 384);
    ctx.stroke();
    ctx.font = '28px serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillStyle = 'rgba(226, 232, 240, 0.16)';
    ctx.fillText('❄', 400, TABLE_OFFSET_Y + 200);

    const board = state?.board;
    const pocketR = board?.pocketRadius ?? 30;
    const corners: Array<[number, number]> = [[0, 0], [800, 0], [0, 400], [800, 400]];
    for (const [px, py] of corners) {
      ctx.fillStyle = '#0b1424';
      ctx.beginPath();
      ctx.arc(px, TABLE_OFFSET_Y + py, pocketR, 0, Math.PI * 2);
      ctx.fill();
      ctx.strokeStyle = '#d4a017';
      ctx.lineWidth = 3;
      ctx.stroke();
    }

    if (!state || !board) return;

    // Aim guide
    const selected = this.localBalls.get(this.selectedBallId);
    const canShoot = state.phase === 'active'
      && state.turn?.playerId === this.deps.you
      && !board.ballsMoving
      && selected?.ownerId === this.deps.you;

    if (selected && canShoot) {
      const sx = selected.renderX;
      const sy = TABLE_OFFSET_Y + selected.renderY;
      ctx.strokeStyle = 'rgba(255, 255, 255, 0.5)';
      ctx.lineWidth = 2;
      ctx.setLineDash([5, 5]);
      ctx.beginPath();
      ctx.arc(sx, sy, 17, 0, Math.PI * 2);
      ctx.stroke();
      ctx.setLineDash([]);

      if (this.aiming) {
        const dx = this.aimX - selected.renderX;
        const dy = this.aimY - selected.renderY;
        const dist = Math.hypot(dx, dy);
        if (dist > 4) {
          const power = Math.min(1, Math.max(0.08, dist / 220));
          const nx = dx / dist;
          const ny = dy / dist;
          const guideLen = 120 + power * 160;
          this.drawGuide(ctx, sx, sy, nx, ny, guideLen);

          // Power bar
          ctx.fillStyle = 'rgba(15, 23, 42, 0.85)';
          ctx.fillRect(250, 6, 300, 16);
          ctx.fillStyle = power > 0.8 ? '#f87171' : power > 0.45 ? '#fbbf24' : '#4ade80';
          ctx.fillRect(252, 8, 296 * power, 12);
          ctx.fillStyle = '#f8fafc';
          ctx.font = '11px system-ui';
          ctx.fillText(`Сила: ${Math.round(power * 100)}%`, 400, 14);
        }
      }
    }

    for (const ball of this.localBalls.values()) {
      const bx = ball.renderX;
      const by = TABLE_OFFSET_Y + ball.renderY;
      const r = board.ballRadius;
      const isMine = ball.ownerId === this.deps.you;

      ctx.fillStyle = 'rgba(0,0,0,0.35)';
      ctx.beginPath();
      ctx.arc(bx + 2, by + 3, r, 0, Math.PI * 2);
      ctx.fill();

      const ballGrad = ctx.createRadialGradient(bx - 4, by - 4, 1, bx, by, r);
      if (isMine) {
        ballGrad.addColorStop(0, '#fef9c3');
        ballGrad.addColorStop(0.5, '#fbbf24');
        ballGrad.addColorStop(1, '#b45309');
      } else {
        ballGrad.addColorStop(0, '#f0f9ff');
        ballGrad.addColorStop(0.5, '#7dd3fc');
        ballGrad.addColorStop(1, '#0369a1');
      }
      ctx.fillStyle = ballGrad;
      ctx.beginPath();
      ctx.arc(bx, by, r, 0, Math.PI * 2);
      ctx.fill();
      ctx.strokeStyle = 'rgba(15, 23, 42, 0.6)';
      ctx.lineWidth = 1.5;
      ctx.stroke();

      ctx.fillStyle = '#0f172a';
      ctx.font = 'bold 10px system-ui';
      ctx.fillText(ball.id.slice(-1), bx, by + 1);
    }

    if (state.phase === 'waiting') {
      this.drawOverlay('Ожидание соперника…', 'Передайте ID стола другу или нажмите «✕ Отмена ожидания» внизу.');
    } else if (state.phase === 'finished' && state.result) {
      const r = state.result;
      const won = r.winnerId === this.deps.you;
      this.drawOverlay(
        r.isDraw ? 'Ничья' : won ? 'Вы победили!' : 'Вы проиграли',
        `${reasonText(r.reason)} · ${formatRewardLabel(r, this.deps.you)}`,
      );
    }
  }

  private drawGuide(ctx: CanvasRenderingContext2D, x: number, y: number, dx: number, dy: number, length: number): void {
    ctx.strokeStyle = '#fef08a';
    ctx.lineWidth = 2;
    ctx.setLineDash([8, 6]);
    ctx.beginPath();
    ctx.moveTo(x, y);
    let cx = x;
    let cy = y;
    let vx = dx;
    let vy = dy;
    let remaining = length;
    for (let bounce = 0; bounce < 2 && remaining > 0; bounce += 1) {
      let t = remaining;
      if (vx > 0 && cx + vx * t > 788) t = (788 - cx) / vx;
      if (vx < 0 && cx + vx * t < 12) t = (12 - cx) / vx;
      if (vy > 0 && cy + vy * t > TABLE_OFFSET_Y + 388) t = (TABLE_OFFSET_Y + 388 - cy) / vy;
      if (vy < 0 && cy + vy * t < TABLE_OFFSET_Y + 12) t = (TABLE_OFFSET_Y + 12 - cy) / vy;
      const nx = cx + vx * t;
      const ny = cy + vy * t;
      ctx.lineTo(nx, ny);
      remaining -= t;
      if (Math.abs(nx - cx) > 0.5 && (nx <= 12.5 || nx >= 787.5)) vx = -vx;
      if (Math.abs(ny - cy) > 0.5 && (ny <= TABLE_OFFSET_Y + 12.5 || ny >= TABLE_OFFSET_Y + 387.5)) vy = -vy;
      cx = nx;
      cy = ny;
      if (t === remaining + t) break;
    }
    ctx.stroke();
    ctx.setLineDash([]);
  }

  private drawOverlay(title: string, subtitle: string): void {
    const ctx = this.ctx;
    ctx.fillStyle = 'rgba(11, 20, 36, 0.82)';
    ctx.fillRect(140, TABLE_OFFSET_Y + 120, 520, 160);
    ctx.strokeStyle = 'rgba(251, 191, 36, 0.6)';
    ctx.lineWidth = 2;
    ctx.strokeRect(140, TABLE_OFFSET_Y + 120, 520, 160);
    ctx.fillStyle = '#fde68a';
    ctx.font = 'bold 24px system-ui';
    ctx.textAlign = 'center';
    ctx.fillText(title, 400, TABLE_OFFSET_Y + 175);
    ctx.fillStyle = '#e2e8f0';
    ctx.font = '14px system-ui';
    ctx.fillText(subtitle, 400, TABLE_OFFSET_Y + 210);
    if (this.state?.phase === 'finished') {
      ctx.fillStyle = '#93c5fd';
      ctx.font = '13px system-ui';
      ctx.fillText('Реванш в PvP требует согласия обоих игроков и не даёт билетов', 400, TABLE_OFFSET_Y + 245);
    }
  }

  private tablePoint(e: PointerEvent): { x: number; y: number } {
    const rect = this.canvas.getBoundingClientRect();
    return {
      x: ((e.clientX - rect.left) / rect.width) * 800,
      y: ((e.clientY - rect.top) / rect.height) * 460 - TABLE_OFFSET_Y,
    };
  }

  private onPointerDown = (e: PointerEvent): void => {
    e.preventDefault();
    const state = this.state;
    if (!state || state.phase !== 'active' || state.board.ballsMoving || state.turn?.playerId !== this.deps.you) return;
    const pt = this.tablePoint(e);
    const r = state.board.ballRadius;
    const clickedOwn = state.board.balls.find((b) => b.ownerId === this.deps.you && Math.hypot(b.x - pt.x, b.y - pt.y) <= r + 12);
    if (clickedOwn) {
      this.selectedBallId = clickedOwn.id;
    }
    if (!this.selectedBallId) return;
    this.aiming = true;
    this.aimX = pt.x;
    this.aimY = pt.y;
    this.canvas.setPointerCapture(e.pointerId);
  };

  private onPointerMove = (e: PointerEvent): void => {
    if (!this.aiming) return;
    e.preventDefault();
    const pt = this.tablePoint(e);
    this.aimX = pt.x;
    this.aimY = pt.y;
  };

  private onPointerUp = (e: PointerEvent): void => {
    if (!this.aiming) return;
    e.preventDefault();
    this.aiming = false;
    const ball = this.localBalls.get(this.selectedBallId);
    if (!ball) return;
    const dx = this.aimX - ball.renderX;
    const dy = this.aimY - ball.renderY;
    const dist = Math.hypot(dx, dy);
    if (dist < 16) return;
    const power = Math.min(1, Math.max(0.1, dist / 220));
    const angleDeg = (Math.atan2(dy, dx) * 180) / Math.PI;
    this.deps.sendCommand({
      type: 'shoot',
      ballId: ball.id,
      angleDeg: Math.round(angleDeg * 100) / 100,
      power: Math.round(power * 100) / 100,
    });
  };
}

export function buildRematchFooter(onRematch: () => void, onExit: () => void): HTMLElement {
  const footer = el('div', 'modal__footer');
  footer.append(
    button('Выйти в лобби', 'btn btn--ghost', onExit),
    button('🔄 Реванш / принять (без награды)', 'btn btn--primary', onRematch),
  );
  return footer;
}
