# Resident bot supervisor

Persistent adaptive bot host built around `HeadlessBot`. It maintains a target
number of connected+joined residents (default 50), recreates failed/stuck bots
with jittered exponential backoff, reviews strategies periodically, and records
online learning stats durably.

## Components

- `adaptive-store.ts` — `AdaptiveStrategyStore`: per stable bot identity
  statistics (`attempts`, `successes`, `failures`, `totalReward`, `meanReward`,
  `lastReward`, `lastUpdated`), UCB1 selection with exploration of untried
  strategies, rewards clamped to a finite `[0, 1]` range, and atomic
  temp-file+rename JSON persistence with serialized writes and corrupt/missing
  file recovery. Also records per-spell keys `duel.spell.<spellId>` from
  `onBehaviorOutcome` metadata and provides `createDuelSpellSelector(store)`
  compatible with `HeadlessBotOptions.selectDuelSpell`.
- `strategy-registry.ts` — extensible `StrategyDefinition {id, description,
  configure(config)}` registry with default `explore`, `social`, `duel`,
  `minigame`, `chores` profiles. Every profile is applied to a per-bot cloned
  `LoadConfig`; shared config is never mutated. All profiles enforce
  `enableDuels=true` and force `enableOutgoingDuels=false`, including custom
  profiles and after profile switches: residents answer incoming duels, but only
  players initiate them. Economy/payment mocks, reconnect and handoff are
  disabled by default.
- `supervisor.ts` — `ResidentSupervisor`: staggered ramp, stable identity per
  slot, health/stuck detection, replacement with backoff+jitter, disposal of
  replaced bots, periodic strategy review, active-duel-safe profile switching,
  readable metrics logs, SIGINT/SIGTERM graceful shutdown and learning flush.
  `--strategy <id>` / `pinnedStrategy` pins profile selection for diagnostics;
  adaptive learning and outcome persistence remain active.
- `auth.ts` — explicit `dev` auth (uses HeadlessBot's existing dev-login path)
  or production-default `password` auth via `POST /api/auth/password/login`,
  `hogsmeade_session` cookie extraction and returned `accountId`. Credentials
  are secrets: never logged and never written into learning files or reports.
- `bot-factory.ts` — default `HeadlessBot` factory (injectable in tests).
- `presence.ts` — internal bot-host presence client for
  `POST /internal/bot-host/presence` using `BOT_HOST_CONTROL_KEY` (Bearer,
  never logged), sends bounded current known bot player IDs and validates
  `activePlayers = humanPlayers + syntheticPlayers`.
- `../resident-cli.ts` — CLI (`npm run resident`).

## Dynamic population

By default the supervisor maintains `desiredBots = max(0, maxBots - humanPlayers)`
from the direct `humanPlayers` field returned by the protected internal presence
API; it never estimates humans from public `/metrics` or from joined/pending bots.
`BOT_HOST_CONTROL_KEY` must match server `BotHost:ControlKey` and the endpoint must
be enabled on the server. Initial presence failures pause launches, later transient
failures keep the last good human count, scale-down is debounced and removals keep
the visibility/interaction/duel priority. Pending departures are diagnostics only
and never block scale-up. For an explicitly fixed population use
`--static-population` (or omit `humanPlayersProvider` when embedding the supervisor
in tests/fixed hosts).

## Duel policy

Only players initiate duels. Resident bots never challenge each other or
humans; their duel profiles differ in non-duel activity and how quickly they
accept incoming player challenges. `enableDuels=true` makes every resident
respond to players and fight, while `enableOutgoingDuels=false` is forced for
all profiles, custom profiles and after every profile switch. Adaptive learning
still records duel outcomes (and per-spell `duel.spell.<spellId>` stats) from
accepted player challenges.

## Credentials

```json
[
  { "login": "resident1", "password": "***", "displayName": "Resident One" },
  { "login": "resident2", "password": "***" }
]
```

A wrapped `{ "credentials": [ ... ] }` object is also accepted. `login` and
`password` are required non-empty strings; `displayName` is optional (<= 64
chars, no control characters). If `displayName` is missing, a deterministic
`Bot_###` slot name is used. Password mode requires at least one distinct
credential per target bot and fails validation clearly if fewer entries than
`--bots` are supplied: sharing one account across concurrent bots causes the
server to replace sessions continuously. Extra credentials beyond the bot
count are ignored. Failed password auth never falls back to dev auth.

## Adaptive learning identity

Learning keys are stable, non-secret display names (for example `Bot_001` or
the credential displayName, with deterministic suffixing if display names
collide). Spell strategies extend the same store under
`duel.spell.<spellId>`; no store/supervisor changes are needed for additional
strategies or spell IDs.

## Adding strategies

```ts
registry.register({
  id: 'mob_combat',
  description: 'Future mob combat profile',
  configure(config) {
    // adjust per-bot config flags/timers
  },
});
```

`mob_combat` packet handling lands in the separate mob branch; this directory
intentionally defines no fake mob behavior today. A future definition can be
registered into `StrategyRegistry` without changing `AdaptiveStrategyStore` or
`ResidentSupervisor`.

## CLI

```text
npm --prefix load-tests run resident -- --server http://localhost:8080 \
  --bots 50 --district d_0_0 --input-hz 10 --ramp 60 \
  --auth password --credentials ./credentials.json \
  --learning-file ./load-tests/reports/resident-learning.json
```

`--learning-file` is the canonical option (Compose passes
`/var/lib/bot-host/learning.json` through it); `--learning` remains a
backwards-compatible alias. Dynamic population requires `BOT_HOST_CONTROL_KEY`
in the process environment; `--static-population` opts out explicitly.

`--strategy duel` pins all bots to the combat-ready/training `duel` profile
(fast accepts for incoming player challenges, minimal distractions). It never
initiates challenges, so it remains useful for a deterministic readiness and
incoming-response smoke where a player initiates the duel (for example
`--bots 2 --strategy duel --run-seconds 120`). Without `--strategy`, selection
is adaptive. `--run-seconds` is intended only for smoke tests; default is
infinite until SIGINT/SIGTERM.

## Tests

```text
npm --prefix load-tests run test:resident
```
