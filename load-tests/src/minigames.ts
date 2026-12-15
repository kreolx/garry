import { MiniGameKind } from './generated/game.js';

export interface MiniGamePlayerDto {
  id: string;
  name: string;
  kind: 'human' | 'npc';
  connected: boolean;
  score: number;
}

export interface MiniGameTurnDto {
  playerId: string;
  number: number;
  deadlineMs: number;
  remainingMs: number;
}

export interface MiniGameStateDto {
  v: number;
  game: 'gobstones' | 'explodingSnap' | 'wizardChess';
  matchId: string;
  phase: 'waiting' | 'active' | 'finished';
  you: string;
  lastSeq: number;
  serverTimeMs: number;
  players: MiniGamePlayerDto[];
  turn?: MiniGameTurnDto | null;
  board: Record<string, unknown>;
  result?: MiniGameResultDto | null;
}

export interface MiniGameResultDto {
  reason: string;
  winnerId?: string | null;
  isDraw: boolean;
  scores: Record<string, number>;
  durationMs: number;
  completedAtMs: number;
  isRematch: boolean;
  rewardIdempotencyKey: string;
  rewards: Array<{ playerId: string; tickets: number; kind: string }>;
}

export interface ChessPieceDto {
  id: string;
  type: 'king' | 'queen' | 'rook' | 'bishop' | 'knight' | 'pawn';
  color: 'white' | 'black';
  square: string;
}

export interface SnapCardDto {
  id: string;
  index: number;
  state: 'hidden' | 'revealed' | 'matched';
  face?: string;
}

export interface GobstonesBallDto {
  id: string;
  ownerId: string;
  x: number;
  y: number;
  vx: number;
  vy: number;
  moving: boolean;
}

const PUZZLE_SOLUTIONS: Record<string, string[]> = {
  'back-rank-mate': ['d1d8'],
  'scholars-mate-finish': ['d1h5', 'h5f7'],
  'fools-mate-trap': ['e2e4', 'f1c4', 'd1h5'],
  'knight-deflection': ['d1d8', 'e1e8'],
};

export function parseMiniGameState(json: string): MiniGameStateDto | null {
  try {
    const parsed = JSON.parse(json) as MiniGameStateDto;
    if (!parsed || typeof parsed.matchId !== 'string' || typeof parsed.phase !== 'string') {
      return null;
    }
    return parsed;
  } catch {
    return null;
  }
}

export function parseMiniGameResult(json: string): MiniGameResultDto | null {
  try {
    const parsed = JSON.parse(json) as MiniGameResultDto;
    if (!parsed || typeof parsed.reason !== 'string') return null;
    return parsed;
  } catch {
    return null;
  }
}

export function nextWizardChessMove(board: Record<string, unknown>): string | null {
  const puzzleId = String(board.puzzleId ?? '');
  const movesUsed = Number(board.movesUsed ?? 0);
  const history = Array.isArray(board.history) ? board.history as Array<{ uci?: string }> : [];
  const playerMoves = history.filter((h) => h.uci && isKnownPlayerMove(puzzleId, h.uci));
  const step = Math.max(movesUsed, playerMoves.length);
  const solution = PUZZLE_SOLUTIONS[puzzleId];
  if (solution && step < solution.length) {
    return solution[step];
  }
  return findAnyLegalChessMove(board);
}

function isKnownPlayerMove(puzzleId: string, uci: string): boolean {
  const solution = PUZZLE_SOLUTIONS[puzzleId];
  return solution ? solution.includes(uci) : true;
}

function squareToXY(square: string): { x: number; y: number } | null {
  if (square.length !== 2) return null;
  const x = square.charCodeAt(0) - 97;
  const y = square.charCodeAt(1) - 49;
  if (x < 0 || x > 7 || y < 0 || y > 7) return null;
  return { x, y };
}

function xyToSquare(x: number, y: number): string {
  return `${String.fromCharCode(97 + x)}${y + 1}`;
}

export function findAnyLegalChessMove(board: Record<string, unknown>): string | null {
  const pieces = Array.isArray(board.pieces) ? board.pieces as ChessPieceDto[] : [];
  const color = board.playerColor === 'black' ? 'black' : 'white';
  const own = pieces.filter((p) => p.color === color);
  const allMoves: string[] = [];

  for (const piece of own) {
    const from = squareToXY(piece.square);
    if (!from) continue;
    for (let tx = 0; tx < 8; tx += 1) {
      for (let ty = 0; ty < 8; ty += 1) {
        if (tx === from.x && ty === from.y) continue;
        const target = pieces.find((p) => p.square === xyToSquare(tx, ty));
        if (target?.color === color || target?.type === 'king') continue;
        if (!isPseudoLegal(piece, from.x, from.y, tx, ty, pieces)) continue;
        if (leavesKingInCheck(piece, from.x, from.y, tx, ty, pieces, color)) continue;
        const promo = piece.type === 'pawn' && (ty === 0 || ty === 7) ? 'q' : '';
        allMoves.push(`${piece.square}${xyToSquare(tx, ty)}${promo}`);
      }
    }
  }

  if (allMoves.length === 0) return null;
  return allMoves[0];
}

function isPseudoLegal(
  piece: ChessPieceDto,
  fx: number,
  fy: number,
  tx: number,
  ty: number,
  pieces: ChessPieceDto[],
): boolean {
  const dx = tx - fx;
  const dy = ty - fy;
  const adx = Math.abs(dx);
  const ady = Math.abs(dy);
  const target = pieces.find((p) => p.square === xyToSquare(tx, ty));
  const forward = piece.color === 'white' ? 1 : -1;

  switch (piece.type) {
    case 'king':
      return adx <= 1 && ady <= 1;
    case 'knight':
      return (adx === 1 && ady === 2) || (adx === 2 && ady === 1);
    case 'pawn':
      if (dx === 0 && dy === forward && !target) return true;
      if (dx === 0 && dy === 2 * forward && !target && (piece.color === 'white' ? fy === 1 : fy === 6)) {
        return !pieces.some((p) => p.square === xyToSquare(fx, fy + forward));
      }
      return adx === 1 && dy === forward && !!target;
    case 'bishop':
      return adx === ady && !pathBlocked(fx, fy, tx, ty, pieces);
    case 'rook':
      return (dx === 0 || dy === 0) && !pathBlocked(fx, fy, tx, ty, pieces);
    case 'queen':
      return (adx === ady || dx === 0 || dy === 0) && !pathBlocked(fx, fy, tx, ty, pieces);
    default:
      return false;
  }
}

function pathBlocked(fx: number, fy: number, tx: number, ty: number, pieces: ChessPieceDto[]): boolean {
  const sx = Math.sign(tx - fx);
  const sy = Math.sign(ty - fy);
  let x = fx + sx;
  let y = fy + sy;
  while (x !== tx || y !== ty) {
    if (pieces.some((p) => p.square === xyToSquare(x, y))) return true;
    x += sx;
    y += sy;
  }
  return false;
}

function leavesKingInCheck(
  piece: ChessPieceDto,
  fx: number,
  fy: number,
  tx: number,
  ty: number,
  pieces: ChessPieceDto[],
  color: 'white' | 'black',
): boolean {
  const movedSquare = xyToSquare(fx, fy);
  const targetSquare = xyToSquare(tx, ty);
  const simulated = pieces
    .filter((p) => p.square !== movedSquare && p.square !== targetSquare)
    .concat([{ ...piece, square: targetSquare }]);
  const king = simulated.find((p) => p.color === color && p.type === 'king');
  if (!king) return false;
  const kp = squareToXY(king.square);
  if (!kp) return true;
  const enemy = color === 'white' ? 'black' : 'white';
  for (const p of simulated) {
    if (p.color !== enemy) continue;
    const ep = squareToXY(p.square);
    if (!ep) continue;
    if (isPseudoLegal(p, ep.x, ep.y, kp.x, kp.y, simulated)) {
      return true;
    }
  }
  return false;
}

export class SnapMemory {
  private readonly knownFaces = new Map<string, string>();

  observe(board: Record<string, unknown>): void {
    const cards = Array.isArray(board.cards) ? board.cards as SnapCardDto[] : [];
    for (const card of cards) {
      if (card.face && (card.state === 'revealed' || card.state === 'matched')) {
        this.knownFaces.set(card.id, card.face);
      }
    }
  }

  chooseFlip(board: Record<string, unknown>): string | null {
    const cards = Array.isArray(board.cards) ? board.cards as SnapCardDto[] : [];
    const flippedIds = Array.isArray(board.flippedIds) ? board.flippedIds as string[] : [];
    if (flippedIds.length >= 2) return null;

    if (flippedIds.length === 0) {
      const byFace = new Map<string, string[]>();
      for (const card of cards) {
        if (card.state !== 'hidden') continue;
        const face = this.knownFaces.get(card.id);
        if (!face) continue;
        const list = byFace.get(face) ?? [];
        list.push(card.id);
        byFace.set(face, list);
      }
      for (const ids of byFace.values()) {
        if (ids.length >= 2) return ids[0];
      }
      const hidden = cards.filter((c) => c.state === 'hidden').sort((a, b) => a.index - b.index);
      return hidden[0]?.id ?? null;
    }

    const firstId = flippedIds[0];
    const firstFace = cards.find((c) => c.id === firstId)?.face ?? this.knownFaces.get(firstId);
    if (firstFace) {
      const matching = cards.find((c) =>
        c.id !== firstId && c.state === 'hidden' && this.knownFaces.get(c.id) === firstFace);
      if (matching) return matching.id;
    }
    const hidden = cards.filter((c) => c.state === 'hidden' && c.id !== firstId).sort((a, b) => a.index - b.index);
    return hidden[0]?.id ?? null;
  }
}

export function chooseGobstonesShot(
  board: Record<string, unknown>,
  playerId: string,
): { type: 'shoot'; ballId: string; angleDeg: number; power: number } | null {
  const balls = Array.isArray(board.balls) ? board.balls as GobstonesBallDto[] : [];
  if (board.ballsMoving === true) return null;
  const own = balls.filter((b) => b.ownerId === playerId);
  if (own.length === 0) return null;
  const opponents = balls.filter((b) => b.ownerId !== playerId);
  const ball = own[0];
  let tx = 400;
  let ty = 200;
  if (opponents.length > 0) {
    let best = opponents[0];
    let bestD = Number.POSITIVE_INFINITY;
    for (const opp of opponents) {
      const d = (opp.x - ball.x) ** 2 + (opp.y - ball.y) ** 2;
      if (d < bestD) {
        bestD = d;
        best = opp;
      }
    }
    tx = best.x;
    ty = best.y;
  }
  const angleDeg = (Math.atan2(ty - ball.y, tx - ball.x) * 180) / Math.PI;
  return { type: 'shoot', ballId: ball.id, angleDeg: Number(angleDeg.toFixed(2)), power: 0.65 };
}

export function miniGameKindName(kind: MiniGameKind): string {
  switch (kind) {
    case MiniGameKind.GOBSTONES: return 'gobstones';
    case MiniGameKind.WIZARD_CHESS: return 'wizardChess';
    case MiniGameKind.EXPLODING_SNAP: return 'explodingSnap';
    default: return 'unspecified';
  }
}

export class MiniGamePairingCoordinator {
  private waitingGobstones: Array<{ botIndex: number; matchId: string }> = [];
  private readonly claimedMatches = new Set<string>();

  registerWaitingGobstones(botIndex: number, matchId: string): void {
    if (this.claimedMatches.has(matchId)) return;
    if (this.waitingGobstones.some((w) => w.matchId === matchId)) return;
    this.waitingGobstones.push({ botIndex, matchId });
  }

  claimGobstones(oppositeBotIndex: number): string | null {
    while (this.waitingGobstones.length > 0) {
      const candidate = this.waitingGobstones.shift()!;
      if (candidate.botIndex === oppositeBotIndex) continue;
      if (this.claimedMatches.has(candidate.matchId)) continue;
      this.claimedMatches.add(candidate.matchId);
      return candidate.matchId;
    }
    return null;
  }

  releaseGobstones(matchId: string, botIndex: number): void {
    if (!this.claimedMatches.delete(matchId)) return;
    this.waitingGobstones.push({ botIndex, matchId });
  }
}
