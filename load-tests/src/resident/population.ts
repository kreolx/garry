/**
 * Pure, deterministic population dynamics for the resident bot host.
 *
 * The server returns the exact human player count through the protected
 * internal presence API (POST /internal/bot-host/presence). Desired bots is
 * therefore computed directly as max(0, maxBots - humanPlayers), with no
 * local subtraction of joined bots or ghost/pending departures.
 *
 * Pending departure records are kept only for diagnostics/lifecycle. They are
 * bounded by a grace TTL, cleared by a same-player-ID reattach, and never
 * influence humanPlayers or desiredBots.
 */

export interface HumanPlayersCounts {
  humanPlayers: number;
  activePlayers?: number;
  syntheticPlayers?: number;
}

export type HumanPlayersProvider = (
  botPlayerIds: readonly string[],
) =>
  | number
  | HumanPlayersCounts
  | null
  | undefined
  | Promise<number | HumanPlayersCounts | null | undefined>;

export type PopulationInitialPolicy = 'pause' | 'assume-no-humans';

export interface PopulationControllerOptions {
  /** Maximum resident bots when no humans are online. Defaults to 50. */
  maxBots?: number;
  /** How long a disposed bot is retained in diagnostic pending tracking. */
  pendingGraceMs?: number;
  /** Upper bound for pending departure records. */
  maxPendingDepartures?: number;
  /** Behavior before the first successful humanPlayers observation. */
  initialPolicy?: PopulationInitialPolicy;
}

export interface PopulationObservation {
  humanPlayers: number;
  now: number;
  activePlayers?: number;
  syntheticPlayers?: number;
}

export interface PopulationSnapshot {
  maxBots: number;
  hasEstimate: boolean;
  lastHumanPlayers: number | null;
  lastSuccessAt: number | null;
  failures: number;
  pendingDepartures: number;
  humanPlayers: number;
  desiredBots: number;
  /** Clearly labeled presence response diagnostics, when available. */
  presenceActivePlayers: number | null;
  presenceSyntheticPlayers: number | null;
  /** True while dynamic population is waiting for its first valid human count. */
  initialPaused: boolean;
}

export const DEFAULT_MAX_BOTS = 50;
export const DEFAULT_PENDING_GRACE_MS = 35_000;
export const DEFAULT_MAX_PENDING_DEPARTURES = 512;

interface PendingDeparture {
  playerId: string;
  disposedAt: number;
}

function validateCount(value: unknown, label: string): number {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) {
    throw new Error(`${label} must be a finite number >= 0 (got ${String(value)})`);
  }
  return Math.round(value);
}

export class PopulationController {
  readonly maxBots: number;
  readonly pendingGraceMs: number;
  readonly maxPendingDepartures: number;
  readonly initialPolicy: PopulationInitialPolicy;

  private readonly pending = new Map<string, PendingDeparture>();
  private lastHumanPlayers: number | null = null;
  private lastSuccessAt: number | null = null;
  private failures = 0;
  private hasEstimate = false;
  private humanPlayers = 0;
  private desiredBots: number;
  private presenceActivePlayers: number | null = null;
  private presenceSyntheticPlayers: number | null = null;

  constructor(options: PopulationControllerOptions = {}) {
    const maxBots = options.maxBots ?? DEFAULT_MAX_BOTS;
    if (!Number.isInteger(maxBots) || maxBots <= 0) {
      throw new Error('maxBots must be a positive integer');
    }
    this.maxBots = maxBots;
    this.pendingGraceMs = options.pendingGraceMs ?? DEFAULT_PENDING_GRACE_MS;
    if (!Number.isFinite(this.pendingGraceMs) || this.pendingGraceMs < 0) {
      throw new Error('pendingGraceMs must be a finite number >= 0');
    }
    this.maxPendingDepartures = options.maxPendingDepartures ?? DEFAULT_MAX_PENDING_DEPARTURES;
    if (!Number.isInteger(this.maxPendingDepartures) || this.maxPendingDepartures <= 0) {
      throw new Error('maxPendingDepartures must be a positive integer');
    }
    this.initialPolicy = options.initialPolicy ?? 'pause';
    this.desiredBots = this.initialPolicy === 'pause' ? 0 : maxBots;
  }

  /**
   * Apply a successful direct humanPlayers observation. Invalid values throw
   * so callers can treat them as failures without mutating state.
   */
  observe(input: PopulationObservation): PopulationSnapshot {
    const humanPlayers = validateCount(input.humanPlayers, 'humanPlayers');
    let activePlayers: number | null = null;
    let syntheticPlayers: number | null = null;
    if (input.activePlayers !== undefined || input.syntheticPlayers !== undefined) {
      if (input.activePlayers === undefined || input.syntheticPlayers === undefined) {
        throw new Error('activePlayers and syntheticPlayers must be provided together');
      }
      activePlayers = validateCount(input.activePlayers, 'activePlayers');
      syntheticPlayers = validateCount(input.syntheticPlayers, 'syntheticPlayers');
      if (activePlayers !== humanPlayers + syntheticPlayers) {
        throw new Error(
          `inconsistent presence counts: activePlayers=${activePlayers} ` +
          `!== humanPlayers=${humanPlayers} + syntheticPlayers=${syntheticPlayers}`,
        );
      }
    }

    this.purgeExpired(input.now);
    this.lastHumanPlayers = humanPlayers;
    this.lastSuccessAt = input.now;
    this.failures = 0;
    this.hasEstimate = true;
    this.presenceActivePlayers = activePlayers;
    this.presenceSyntheticPlayers = syntheticPlayers;
    return this.recomputeInternal();
  }

  /**
   * Refresh derived state (pending TTL cleanup). Human count and desired bots
   * depend only on the last successful presence observation.
   */
  recompute(now?: number): PopulationSnapshot {
    if (now !== undefined) this.purgeExpired(now);
    return this.snapshot();
  }

  recordFailure(now: number): PopulationSnapshot {
    void now;
    this.failures += 1;
    return this.snapshot();
  }

  /**
   * Diagnostic/lifecycle-only pending departure tracking. Never affects
   * humanPlayers, desiredBots, or scale-up launches.
   */
  noteDeparture(playerId: string, now: number): PopulationSnapshot {
    if (typeof playerId !== 'string' || playerId.length === 0) return this.snapshot();
    this.purgeExpired(now);
    if (!this.pending.has(playerId)) {
      this.pending.set(playerId, { playerId, disposedAt: now });
      while (this.pending.size > this.maxPendingDepartures) {
        const oldest = this.oldestPending();
        if (!oldest) break;
        this.pending.delete(oldest.playerId);
      }
    }
    return this.snapshot();
  }

  removePending(playerId: string, now: number): PopulationSnapshot {
    if (typeof playerId !== 'string' || playerId.length === 0) return this.snapshot();
    this.purgeExpired(now);
    this.pending.delete(playerId);
    return this.snapshot();
  }

  /** Number of currently tracked pending departures (after expiry cleanup). */
  pendingCount(now?: number): number {
    if (now !== undefined) this.purgeExpired(now);
    return this.pending.size;
  }

  hasPending(playerId: string): boolean {
    return this.pending.has(playerId);
  }

  snapshot(): PopulationSnapshot {
    const initialPaused = !this.hasEstimate && this.initialPolicy === 'pause';
    return {
      maxBots: this.maxBots,
      hasEstimate: this.hasEstimate,
      lastHumanPlayers: this.lastHumanPlayers,
      lastSuccessAt: this.lastSuccessAt,
      failures: this.failures,
      pendingDepartures: this.pending.size,
      humanPlayers: this.humanPlayers,
      desiredBots: this.desiredBots,
      presenceActivePlayers: this.presenceActivePlayers,
      presenceSyntheticPlayers: this.presenceSyntheticPlayers,
      initialPaused,
    };
  }

  private recomputeInternal(): PopulationSnapshot {
    const humans = this.hasEstimate ? (this.lastHumanPlayers ?? 0) : 0;
    this.humanPlayers = humans;
    this.desiredBots = Math.max(0, this.maxBots - humans);
    return this.snapshot();
  }

  private purgeExpired(now: number): void {
    for (const [playerId, record] of this.pending) {
      if (now - record.disposedAt >= this.pendingGraceMs) {
        this.pending.delete(playerId);
      }
    }
  }

  private oldestPending(): PendingDeparture | undefined {
    let oldest: PendingDeparture | undefined;
    for (const record of this.pending.values()) {
      if (!oldest || record.disposedAt < oldest.disposedAt) oldest = record;
    }
    return oldest;
  }
}

export type PruneReason = 'invisible' | 'inactive_human' | 'least_recent';

export interface PruneCandidate {
  /** Stable key used for seeded tie-breaking (for example displayName). */
  key: string;
  index: number;
  visibleHumanIds?: readonly string[];
  lastHumanInteractionAt?: number | null;
  isDueling?: boolean;
  followingPlayerId?: string | null;
}

export interface PruneOptions {
  now: number;
  /** A bot with no interaction within this window is "inactive" (~60s). */
  recentInteractionMs?: number;
  /** Seed for deterministic pseudo-random tie-breaking. */
  seed?: number;
}

export interface PruneDecision<TCandidate extends PruneCandidate = PruneCandidate> {
  candidate: TCandidate;
  reason: PruneReason;
  visibleHumans: number;
  duelFallback: boolean;
}

export const DEFAULT_RECENT_INTERACTION_MS = 60_000;

function seededTieValue(seed: number, key: string): number {
  let hash = (seed ^ 0x811c9dc5) >>> 0;
  for (let i = 0; i < key.length; i += 1) {
    hash ^= key.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193) >>> 0;
  }
  return hash >>> 0;
}

function interactionTime(candidate: PruneCandidate): number {
  const last = candidate.lastHumanInteractionAt;
  if (last === null || last === undefined || !Number.isFinite(last)) {
    return Number.NEGATIVE_INFINITY;
  }
  return last;
}

/**
 * Select `count` joined bots to scale down. Ordering:
 *  1. Bots with zero locally-visible humans before bots that see a human.
 *  2. Bots with no recent human interaction before recently interacting bots.
 *  3. Non-dueling bots before active duel bots (while alternatives exist in
 *     the same visibility/activity tier; an invisible duelist still outranks
 *     a visible non-duelist).
 *  4. Least-recent interaction first.
 *  5. Deterministic seeded tie-break, then index/key.
 */
export function selectBotsToRemove<TCandidate extends PruneCandidate>(
  candidates: readonly TCandidate[],
  count: number,
  options: PruneOptions,
): PruneDecision<TCandidate>[] {
  if (!Number.isFinite(count) || count <= 0 || candidates.length === 0) return [];
  const wanted = Math.min(candidates.length, Math.floor(count));
  const recentInteractionMs = options.recentInteractionMs ?? DEFAULT_RECENT_INTERACTION_MS;
  const seed = options.seed ?? 0;

  const decorated = candidates.map((candidate) => {
    const visibleHumans = Array.isArray(candidate.visibleHumanIds)
      ? candidate.visibleHumanIds.length
      : 0;
    const last = interactionTime(candidate);
    const noRecent = last === Number.NEGATIVE_INFINITY || options.now - last >= recentInteractionMs;
    return {
      candidate,
      visibleHumans,
      last,
      noRecent,
      duelRank: candidate.isDueling ? 1 : 0,
      visibilityRank: visibleHumans > 0 ? 1 : 0,
      tie: seededTieValue(seed, candidate.key),
    };
  });

  decorated.sort((a, b) => {
    if (a.visibilityRank !== b.visibilityRank) return a.visibilityRank - b.visibilityRank;
    if (a.noRecent !== b.noRecent) return a.noRecent ? -1 : 1;
    if (a.duelRank !== b.duelRank) return a.duelRank - b.duelRank;
    if (a.last !== b.last) return a.last < b.last ? -1 : 1;
    if (a.tie !== b.tie) return a.tie < b.tie ? -1 : 1;
    if (a.candidate.index !== b.candidate.index) return a.candidate.index - b.candidate.index;
    return a.candidate.key < b.candidate.key ? -1 : a.candidate.key > b.candidate.key ? 1 : 0;
  });

  const nonDuelCount = decorated.filter((entry) => entry.duelRank === 0).length;
  return decorated.slice(0, wanted).map((entry) => {
    let reason: PruneReason;
    if (entry.visibilityRank === 0) reason = 'invisible';
    else if (entry.noRecent) reason = 'inactive_human';
    else reason = 'least_recent';
    return {
      candidate: entry.candidate,
      reason,
      visibleHumans: entry.visibleHumans,
      duelFallback: entry.duelRank === 1 && wanted > nonDuelCount,
    };
  });
}
