# Мини-игры: серверные правила и JSON-протокол

Документ описывает доменный модуль `Hogsmeade.Server.Modules.MiniGames`, контракты для интеграции с Realtime/Economy и компактные JSON DTO, передаваемые в opaque-полях `MiniGameCommand.command_json`, `MiniGameState.state_json` и `MiniGameEnd.result_json` (`shared/proto/game.proto`).

## 1. Границы и архитектура

- Вся логика правил находится на сервере в чистом C# без зависимостей от ASP.NET Core, WebSocket, EF Core и кошелька.
- `MiniGameManager` (`IMiniGameManager`) хранит матчи в памяти (`ConcurrentDictionary<matchId, MiniGameMatch>`) и сериализует команды через per-match `lock (match.Gate)`.
- Время и тики абстрагированы через `IMiniGameClock` (`UtcNow`, `ServerTick`). В production регистрируется `SystemMiniGameClock` (20 Hz, как `ProtocolConstants.SimulationTickRateHz`). В тестах используется ручной clock.
- ГПСЧ детерминирован (`DeterministicRng`, SplitMix64 + Fisher–Yates). Seed матча сохраняется и позволяет воспроизвести колоду/задачу/порядок хода.
- Перед обработкой любой команды, `Tick`, `GetPersonalizedState`, `Disconnect` и `Reconnect` матч догоняет симуляцию до `clock.UtcNow` (`EnsureAdvanced`). Поэтому истёкший таймер всегда срабатывает раньше команды, отправленной после дедлайна.
- Состояние полностью хранится в оперативной памяти и восстанавливается при reconnect по `playerId`; DTO состояния уже сериализуемы и могут быть сохранены в snapshot/БД позже.

### Регистрация в DI

```csharp
builder.Services.AddMiniGamesModule(builder.Configuration); // или без аргументов
```

Регистрирует `MiniGamesOptions` (секция `MiniGames`), `IMiniGameClock -> SystemMiniGameClock`, `IMiniGameManager -> MiniGameManager` и маркер `IMiniGamesModule`.

## 2. Конфигурация (`MiniGamesOptions`)

| Параметр | По умолчанию | Описание |
|---|---|---|
| `Enabled` | `true` | Глобальный флаг входа в мини-игры |
| `Gobstones:Enabled` / `EntryFeeGalleons` | `true` / `5` | Вход в Gobstones |
| `ExplodingSnap:Enabled` / `EntryFeeGalleons` | `true` / `3` | Вход в Exploding Snap |
| `WizardChess:Enabled` / `EntryFeeGalleons` | `true` / `2` | Вход в Wizard Chess |
| `Rewards:WinnerTickets` | `3` | Билеты победителю PvP (Gobstones / Snap) |
| `Rewards:ParticipantTickets` | `1` | Билеты участнику PvP (проигравшему или каждому при ничьей) |
| `Rewards:ChessWinTickets` | `2` | Билеты за решённую задачу Wizard Chess |
| `Rewards:ChessParticipationTickets` | `0` | Билеты за нерешённую задачу Wizard Chess |
| `RematchOfferTimeoutSeconds` | `30` | Время ожидания согласия второго игрока на PvP-реванш |

Правила (`GobstonesRules`, `ExplodingSnapRules`, `WizardChessRules`):

- **Gobstones:** стол `800×400`, радиус шара `12`, радиус угловой лунки `30`, скорость броска `60..600` px/s, реституция шаров `0.92`, стен `0.78`, трение `140` px/s², порог покоя `6` px/s, физика `60` Hz, `1` очко за удалённый шар, лимит `30` ходов, таймаут хода `30` с, максимум `2` таймаута до поражения, grace disconnect `30` с.
- **Exploding Snap:** колода `12` (6 пар) или `16` (8 пар), `+1` очко за обычную пару, штраф `-2` очка за взрывную пару, таймаут хода `10` с, общий лимит `90` с, показ mismatch `1.0` с, задержка хода NPC `0.5` с, grace disconnect в PvP `30` с.
- **Wizard Chess:** лимит времени по умолчанию `60` с (у задач `45..90` с), максимум `3` неверные попытки, abandon после `300` с непрерывного disconnect.

## 3. C# API (`IMiniGameManager`)

```csharp
MiniGameJoinResult Join(string playerId, MiniGameKind gameKind, MiniGameJoinRequest? request = null);
MiniGameCommandResult Command(string playerId, string matchId, ulong commandSeq, string commandJson);
void Tick();
MiniGameStateSnapshot? GetPersonalizedState(string playerId, string matchId);
MiniGameStateSnapshot? GetActiveMatch(string playerId);
MiniGameStateSnapshot? Disconnect(string playerId, string? matchId = null);
MiniGameStateSnapshot? CancelWaiting(string playerId, string? matchId = null);
MiniGameStateSnapshot? Reconnect(string playerId, string? matchId = null);
MiniGameJoinResult Rematch(string playerId, string matchId);
IReadOnlyList<MiniGameCompletion> DrainCompletions();
MiniGameCompletion? GetMatchResult(string matchId);
```

### Join и matchmaking

`MiniGameJoinRequest`:

| Поле | Назначение |
|---|---|
| `TableId` | Ключ стола/лобби или `matchId` приглашения. Пустой — matchmaking среди ожидающих матчей того же вида; иначе поиск ожидающего матча с тем же `TableId`/`MatchId`, иначе создаётся новый матч |
| `IdempotencyKey` | Ключ идемпотентности входа (`MiniGameJoin.idempotency_key`). Повтор возвращает тот же матч |
| `DisplayName` | Отображаемое имя игрока (по умолчанию `playerId`) |
| `VsNpc` | Только Exploding Snap: `true` — одиночная игра против NPC (старт сразу) |
| `DeckSize` | Только Exploding Snap: `12` или `16` (по умолчанию из конфигурации) |
| `PuzzleId` | Только Wizard Chess: конкретная задача (`back-rank-mate`, `scholars-mate-finish`, `fools-mate-trap`, `knight-deflection`). Если не задана — выбирается детерминированно по `(seed, playerId)` |
| `Seed` | Необязательный явный seed (для тестов/воспроизведения); иначе криптослучайный |
| `EntrySpendKey` / `EntryFeeGalleons` | Заполняются Realtime после успешного `SpendAsync`, чтобы при отмене ожидающего лобби сформировать идемпотентный возврат |

- Игрок может участвовать только в одном незавершённом матче. Повторный `Join` того же вида возвращает текущий матч с `Entry.Waived = true` и `EntryFeeGalleons = 0`.
- **Отмена ожидающего лобби (`WaitingForPlayers`):**
  - команда `{"type":"leave"}` в `MiniGameCommand` отменяет лобби (`phase = "cancelled"`, причина `cancelled`);
  - `Join` **другого** вида игры автоматически отменяет ожидающее лобби и пропускает игрока к оплате/входу в новую игру;
  - `Disconnect` (или `CancelWaiting`) отменяет ожидающее лобби, удаляет его из активных/последних матчей игрока, поэтому `Reconnect` **не воскрешает** его (возвращает `null`);
  - отмена лобби до начала матча формирует `MiniGameCompletion.EntryRefunds` для идемпотентного возврата взноса.
- В **активном** матче `{"type":"leave"}` — это явная сдача: матч завершается (`phase = "finished"`, причина `forfeit`). В PvP победа присуждается сопернику (`winnerId` = id соперника), в соло-режиме — поражение игрока (`winnerId = null`, `isDraw = false`). Взнос активного матча **не** возвращается (`EntryRefunds = null`), награды начисляются обычным путём (победителю PvP — `WinnerTickets`, проигравшему/участнику — `ParticipantTickets`, за нерешённую задачу Wizard Chess — `ChessParticipationTickets`). Правила disconnect grace/forfeit по таймаутам не меняются.
- У одного игрока всегда уникальный `matchId` (`mg-<guid>`), поэтому `tableId` можно переиспользовать для последующих партий за тем же столом.
- После завершения матча `GetActiveMatch(playerId)` возвращает `null`, но `GetPersonalizedState(playerId, matchId)` и `Reconnect(playerId)` возвращают финальное состояние с `result` (для `Finished`, но не для `Cancelled`).

### Контроль `command_seq`

- У каждого игрока в каждом матче хранится `lastCommandSeq` (начально `0`). Текущее значение возвращается в `state_json.lastSeq`.
- Команда принимается к проверке только если `commandSeq > lastCommandSeq`. Иначе — отказ `DuplicateOrOutOfOrderSeq` без изменения состояния игры.
- При `commandSeq > lastCommandSeq` high-water mark обновляется сразу; невалидный JSON или нелегальное действие не откатывают seq (клиент всегда инкрементирует `command_seq` на каждую новую команду).
- Команды NPC не используют `command_seq`.

### Коды отказов (`MiniGameErrorCode`)

`FeatureDisabled`, `InvalidGameKind`, `InvalidRequest`, `AlreadyInMatch`, `MatchNotFound`, `MatchFull`, `NotParticipant`, `MatchNotActive`, `MatchAlreadyFinished`, `RematchNotAvailable`, `DuplicateOrOutOfOrderSeq`, `InvalidJson`, `UnknownCommand`, `OutOfTurn`, `InvalidAction`.

Рекомендуемый маппинг в `ErrorCode` proto: `InvalidJson`/`InvalidAction`/`UnknownCommand`/`InvalidRequest` → `InvalidPayload`; `DuplicateOrOutOfOrderSeq`/`OutOfTurn`/`MatchNotActive`/`MatchAlreadyFinished`/`AlreadyInMatch` → `Conflict`; `NotParticipant` → `PermissionDenied`; `MatchNotFound` → `NotFound`; `FeatureDisabled` → `PermissionDenied`.

## 4. Интеграция с экономикой и однократная награда

Движок **не списывает галлеоны и не начисляет билеты**.

1. **Вход:** `Join` возвращает `MiniGameEntryTerms(GameKind, EntryFeeGalleons, IsRematch, Waived, IdempotencyKey)`. Realtime списывает взнос через `IEconomyService.SpendAsync` с ключом `spendKey = "mg-entry:{kind}:{clientKey}"` (если длина > 128 — SHA-256 hex от `clientKey`). Для rematch (`Waived = true`, `EntryFeeGalleons = 0`) списание не выполняется.
2. **Устойчивость к рестарту (без in-memory источников истины):**
   - Источник истины — персистентный ledger. Для точечной проверки по ключу операции добавлен метод `IEconomyService.GetLedgerEntryByKeyAsync(playerId, idempotencyKey)` / `IEconomyStore.GetLedgerEntryByKeyAsync` (O(1) по `LedgerByKey` в InMemory и по уникальному индексу `(player_id, idempotency_key)` в PostgreSQL, без ограничения последними 200 записями).
   - Ключ компенсации: `refundKey = $"refund:{spendKey}"`, операция `GrantAsync(amount, 0, "minigame_entry_refund", refundKey)`.
   - **До `SpendAsync`** и **повторно после `SpendAsync` с `IsReplay = true`** Realtime проверяет `GetLedgerEntryByKeyAsync(accountId, refundKey)`. Если возврат уже существует — матч **не создаётся**, возвращается `ErrorCode.IdempotencyConflict` («ключ уже завершил прошлую попытку, используйте новый»).
   - Если `SpendAsync` был закоммичен, но возврата нет (падение процесса между списанием и созданием матча/возвратом) — повторный `Join` разрешается **без второго списания** (`SpendAsync` возвращает replay).
   - Если `miniGameManager.Join` завершился ошибкой — выполняется идемпотентная компенсация `GrantAsync(..., refundKey)`. Повторная компенсация безопасна: уникальность `(playerId, refundKey)` гарантирует не более одного возврата.
   - Внутри процесса входы одного аккаунта дополнительно сериализуются per-account `SemaphoreSlim`.
3. **Возврат при отмене ожидающего лобби:** если лобби отменено до перехода в `Active` (`leave`, вход в другую игру, `Disconnect`), `MiniGameCompletion.EntryRefunds` содержит `(PlayerId, SpendKey, AmountGalleons)`. Возврат выполняется идемпотентно через `GrantAsync(..., $"refund:{SpendKey}")` и в обработчике команды, и в `SimulationBackgroundService.SettleMiniGameCompletionAsync` (страховка на случай disconnect/тика). Активные матчи взнос не возвращают, в том числе при явной сдаче через `{"type":"leave"}` (завершение `forfeit`).
4. **Завершение:** при переходе матча в терминальное состояние (`Finished` или `Cancelled`) один раз создаётся `MiniGameCompletion`:
   - `MatchId`, `GameKind`, `Reason`, `WinnerPlayerId`, `IsDraw`, `Scores`, `IsRematch`, `CompletedAtUtc`, `DurationMs`;
   - `RewardIdempotencyKey` = `$"minigame:{MatchId}:reward"` — уникален для каждого матча;
   - `Rewards`: список `MiniGameRewardGrant(PlayerId, Tickets, RewardKind)` только для людей (NPC никогда не получает наград);
   - `EntryRefunds`: возвраты взносов за нестартовавшее лобби (иначе `null`);
   - `ResultJson`: готовый JSON для `MiniGameEnd.result_json`.
5. **Доставка наград:** Realtime-цикл забирает события через `DrainCompletions()` (каждое событие выдаётся ровно один раз) и начисляет билеты по `RewardIdempotencyKey`. При reconnect уже исправленная логика `DeliveredMiniGameEnds` + `IsMiniGameSettled` не даёт дублировать `MiniGameEnd` и награду.
6. **Фиксированные награды (только первичные платные матчи):** в PvP победитель получает `WinnerTickets` (3), второй игрок — `ParticipantTickets` (1), при ничьей оба получают по `ParticipantTickets`. В Wizard Chess за победу — `ChessWinTickets` (2), при поражении/таймауте — `ChessParticipationTickets` (0). **Реванши (`IsRematch == true`) и отменённые лобби (`Cancelled`) всегда имеют `Rewards = []`.** При сдаче в активном матче (`forfeit`) награды идут тем же путём: в PvP победителю — `WinnerTickets`, сдавшему — `ParticipantTickets`; в соло — `ParticipantTickets` (Snap) или `ChessParticipationTickets` (Wizard Chess).

## 5. Общий формат JSON

- Кодировка UTF-8, `camelCase`, без отступов; поля со значением `null` опускаются (`result`, `face` у закрытых карт и т.д.).
- Все временные метки (`serverTimeMs`, `deadlineMs`, `endsAtMs`, `completedAtMs`) — Unix epoch в миллисекундах (`long`). `remainingMs` — целое число миллисекунд, рассчитанное на `serverTimeMs`. Клиент рендерит обратный отсчёт локально от `serverTimeMs` и периодически синхронизируется снимком.
- Числа физики округляются до 3 знаков после запятой.

### Конверт состояния (`MiniGameState.state_json`)

```json
{
  "v": 1,
  "game": "gobstones",
  "matchId": "mg-...",
  "phase": "active",
  "you": "player-uuid",
  "lastSeq": 2,
  "serverTimeMs": 1765713600000,
  "players": [
    { "id": "player-uuid", "name": "Alice", "kind": "human", "connected": true, "score": 1 },
    { "id": "npc:snap", "name": "Exploding Snap NPC", "kind": "npc", "connected": true, "score": 0 }
  ],
  "turn": { "playerId": "player-uuid", "number": 3, "deadlineMs": 1765713630000, "remainingMs": 28500 },
  "board": {},
  "isRematch": false,
  "rewardsEnabled": true
}
```

- `phase`: `"waiting"` | `"active"` | `"finished"` | `"cancelled"`.
- `kind`: `"human"` | `"npc"`.
- `board`: игровой блок конкретной мини-игры (см. ниже).
- `isRematch` / `rewardsEnabled`: для реванша всегда `isRematch: true` и `rewardsEnabled: false` — UI должен заранее показывать, что билеты за реванш не начисляются.
- `rematchOfferExpiresAtMs` (необязательное): дедлайн ожидания согласия второго игрока на PvP-реванш.
- `result`: отсутствует до завершения/отмены; после перехода в терминальное состояние совпадает с `MiniGameEnd.result_json`.

### Результат (`MiniGameEnd.result_json` и `state.result`)

```json
{
  "reason": "opponent_cleared",
  "winnerId": "player-uuid",
  "isDraw": false,
  "scores": { "player-uuid": 3, "other-uuid": 0 },
  "durationMs": 45200,
  "completedAtMs": 1765713645200,
  "isRematch": false,
  "rewardIdempotencyKey": "minigame:mg-...:reward",
  "rewards": [
    { "playerId": "player-uuid", "tickets": 3, "kind": "winner" },
    { "playerId": "other-uuid", "tickets": 1, "kind": "participant" }
  ]
}
```

## 6. Gobstones (`game = "gobstones"`)

### Правила

- 1v1. У каждого игрока 3 шара (`p1-b1..p1-b3` слева на `x=160`, `p2-b1..p2-b3` справа на `x=640`, `y = 100, 200, 300`). Начинающего выбирает `seed % 2`.
- В свой ход игрок бьёт **любым своим оставшимся шаром**. Повторный бросок и бросок соперником отклоняются, пока все шары не остановятся (`ballsMoving == false`).
- Физика: fixed-step `60` Hz, столкновения шар-шар по импульсу с реституцией, отскок от бортов, линейное трение до полной остановки. Четыре угла стола — лунки; шар, попавший в лунку или пересёкший внешнюю границу стола, удаляется.
- **Очки:** за каждый удалённый шар `+1` очко получает **соперник владельца удалённого шара** (владелец оставшихся шаров). Если игрок сам загнал свой шар — очко получает соперник.
- **Смена хода:** только когда все шары остановились.
- **Таймаут хода (30 с):** 1-й таймаут игрока — ход пропускается, очки не меняются, ход переходит сопернику; 2-й таймаут того же игрока — поражение (`turn_timeout_forfeit`). Пока шары движутся, таймаут хода не действует.
- **Окончание:**
  - Все шары одного игрока удалены — побеждает **соперник** этого игрока (`opponent_cleared`).
  - Одновременное удаление всех шаров обоих игроков — ничья (`mutual_clear`).
  - После `30` сыгранных ходов побеждает игрок с большим числом очков; при равном счёте — ничья (`turn_limit`).
- **Disconnect:** grace `30` с на reconnect.
  - Если grace одного игрока истёк, пока соперник на связи, — истёкший игрок проигрывает (`disconnect_forfeit`, победа соперника).
  - Если отключились оба игрока — матч ждёт, пока истекут grace обоих, и завершается ничьёй (`both_disconnected`).
  - Если один из игроков вернулся, пока grace другого уже истёк, — истёкший игрок проигрывает в пользу вернувшегося.
  - Во время grace одного отключившегося игрока таймеры хода продолжают идти; если отключены оба игрока, матч ставится на паузу (таймер хода и физика шаров замирают) до возвращения одного из них или до истечения grace обоих.
- **UI:** в активном матче статусная строка показывает текущий ход `X/maxTurns` (`state.turn.number`, запасной вариант — `board.turnsPlayed + 1`), а на экране результатов (и в статусной строке) отображается итоговый счёт `Счёт: <ваш счёт> : <счёт соперника>`.

### Команды

```json
{ "type": "shoot", "ballId": "p1-b2", "angleDeg": 15.0, "power": 0.8 }
{ "type": "shoot", "ballId": "p1-b2", "vx": 320.0, "vy": -120.0 }
```

- `angleDeg`: конечное число (нормализуется по модулю 360; `0` — вправо, `90` — вниз по экрану).
- `power`: `(0, 1]`, скорость = `MinShotSpeed + power * (MaxShotSpeed - MinShotSpeed)`.
- `vx`, `vy`: конечные числа; скорость `< 60` отклоняется, `> 600` пропорционально ограничивается до `600`.

### `board`

```json
{
  "width": 800,
  "height": 400,
  "ballRadius": 12,
  "pocketRadius": 30,
  "minShotSpeed": 60,
  "maxShotSpeed": 600,
  "maxTurns": 30,
  "turnsPlayed": 2,
  "ballsMoving": false,
  "balls": [
    { "id": "p1-b1", "ownerId": "p1", "x": 160, "y": 100, "vx": 0, "vy": 0, "moving": false }
  ],
  "removedBalls": [
    { "id": "p2-b3", "ownerId": "p2", "creditedPlayerId": "p1", "turnNumber": 2 }
  ],
  "timeouts": { "p1": 0, "p2": 0 }
}
```

Причины завершения: `opponent_cleared`, `mutual_clear`, `turn_limit`, `turn_timeout_forfeit`, `disconnect_forfeit`, `both_disconnected`, `cancelled` (отмена ожидающего лобби/оффера), `rematch_expired`, `forfeit` (явная сдача в активном матче).

## 7. Exploding Snap (`game = "explodingSnap"`)

### Правила

- Колода `12` (6 пар) или `16` (8 пар). Одна пара — взрывная (`face = "exploding"`), остальные — обычные (`phoenix`, `dragon`, `unicorn`, `cauldron`, `wand`, `snitch`, `broomstick`). Перетасовка — Fisher–Yates по серверному `seed`.
- Режимы: **PvP** (2 игрока, matchmaking, первый ход по `seed % 2`) и **Solo vs NPC** (`vsNpc: true`, 1 человек + `npc:snap`, человек ходит первым).
- За ход игрок переворачивает ровно 2 разные закрытые карты:
  - **Обычная пара:** `+1` очко, обе карты переходят в `matched`, игрок получает **дополнительный ход** (новые 10 с).
  - **Взрывная пара:** штраф `-2` очка (счёт может стать отрицательным), обе карты переходят в `matched`, дополнительного хода нет — ход переходит сопернику.
  - **Mismatch:** обе карты остаются видимыми `1.0` с (`resolveAtMs`), ввод заблокирован; затем переворачиваются обратно и ход переходит сопернику.
- **Таймер хода (10 с):** если игрок не завершил два переворота за 10 с, открытая первая карта закрывается и ход переходит сопернику.
- **Общий таймер (90 с):** по истечении `90` с матч завершается (`time_limit`), побеждает больший счёт; при равенстве — ничья. При совпадении всех пар матч завершается сразу (`all_pairs_matched`).
- **Скрытая информация:** `face` присутствует только у карт в состоянии `revealed` (открыты в текущем ходу) и `matched`. У `hidden` карт поле `face` отсутствует в JSON для обоих игроков. Память NPC в JSON не сериализуется.
- **NPC:** ходит только через `Tick` с задержкой `0.5` с между переворотами. Помнит только публично открытые карты (свои и соперника). Если знает две карты одного лица — берёт их; иначе открывает неизученную карту с наименьшим индексом, и если её пара уже известна по памяти — вторым переворотом берёт известную пару. Все ходы NPC легальны и детерминированы.
- **Disconnect:**
  - **Solo vs NPC:** матч продолжается без паузы (10-секундные таймеры человека передают ход NPC, NPC играет через `Tick`, общий лимит 90 с сохраняется). Игрок может вернуться в любой момент до конца матча; после окончания `Reconnect` вернёт финальный результат.
  - **PvP:** grace `30` с на reconnect.
    - Если grace одного игрока истёк, пока соперник на связи (или соперник вернулся, пока grace первого уже истёк), — истёкший игрок проигрывает (`disconnect_forfeit`, победа соперника; проверяется раньше общего лимита `90` с).
    - Пока отключены оба игрока, матч на паузе (общий таймер и таймер хода не проверяются даже до истечения grace); когда истекают grace обоих — ничья (`both_disconnected`).

### Команды

```json
{ "type": "flip", "cardId": "c4" }
{ "type": "flip", "index": 4 }
```

### `board`

```json
{
  "deckSize": 12,
  "pairsTotal": 6,
  "pairsMatched": 2,
  "vsNpc": false,
  "endsAtMs": 1765713690000,
  "overallRemainingMs": 84100,
  "cards": [
    { "id": "c0", "index": 0, "state": "hidden" },
    { "id": "c1", "index": 1, "state": "revealed", "face": "phoenix" },
    { "id": "c2", "index": 2, "state": "matched", "face": "dragon", "matchedBy": "p1" }
  ],
  "flippedIds": ["c1"]
}
```

Причины завершения: `all_pairs_matched`, `time_limit`, `disconnect_forfeit`, `both_disconnected`, `cancelled` (отмена ожидающего лобби/оффера), `rematch_expired`, `forfeit` (явная сдача в активном матче).

## 8. Wizard Chess (`game = "wizardChess"`)

### Правила

- Одиночные тактические задачи (1 игрок, старт сразу при `Join`). Выбор задачи детерминирован по `(seed, playerId)` или явно по `puzzleId`.
- Каталог (`WizardChessPuzzles.All`):

| `puzzleId` | Ходов игрока | Лимит | Решение (ходы игрока) |
|---|---|---|---|
| `back-rank-mate` | 1 | 45 с | `d1d8#` |
| `scholars-mate-finish` | 2 | 60 с | `d1h5`, ответ `g8f6` / `b8c6`, `h5f7#` |
| `fools-mate-trap` | 3 | 90 с | `e2e4`, ответ `f7f6`, `f1c4`, ответ `g7g5`, `d1h5#` |
| `knight-deflection` | 2 | 60 с | `d1d8+`, ответ `c6d8`, `e1e8#` |

- После каждого правильного хода игрока сервер применяет scripted-ответ соперника (если решение ещё не закончено). Правильная последовательность завершается матом (`puzzle_solved`) и наградой `ChessWinTickets` (2).
- **Валидация хода:**
  - владение фигурой (можно двигать только фигуры `playerColor`);
  - destination не должен содержать свою фигуру или короля соперника;
  - геометрия `king`, `queen`, `rook`, `bishop`, `knight`, `pawn` (ход пешки на 1/2 клетки, взятие по диагонали, промоушен в `q/r/b/n`, по умолчанию `q`);
  - блокировка пути для `queen`, `rook`, `bishop` и двойного хода пешки (`knight` перепрыгивает);
  - запрет оставлять своего короля под шахом (симуляция хода + проверка атак фигур соперника);
  - ход должен входить в дерево допустимых решений задачи.
- **Неверный ход** (нелегальный по шахматам или легальный, но не из решения) **не меняет доску и не продвигает `movesUsed`**. Легальный, но не решающий ход увеличивает `wrongAttempts`; после `3` таких попыток задача проваливается (`wrong_move_limit`).
- **Таймер:** при истечении лимита — `puzzle_timeout`. **Disconnect:** таймер задачи ставится на паузу (`paused: true`, `remainingMs` сохраняется), при `Reconnect` отсчёт продолжается с оставшегося времени. Если игрок не вернулся за `300` с — `disconnect_abandoned`.
- **Rematch:** создаёт новую задачу, выбранную детерминированно по новому `seed` и `playerId`, без новой оплаты.

### Команды

```json
{ "type": "move", "from": "d1", "to": "h5" }
{ "type": "move", "from": "e7", "to": "e8", "promotion": "q" }
{ "type": "move", "uci": "d1h5" }
```

### `board`

```json
{
  "puzzleId": "scholars-mate-finish",
  "title": "Scholar's Mate Finish",
  "description": "White has developed the bishop to c4...",
  "playerColor": "white",
  "orientation": "white",
  "maxMoves": 2,
  "movesUsed": 1,
  "wrongAttempts": 0,
  "maxWrongAttempts": 3,
  "deadlineMs": 1765713660000,
  "remainingMs": 41200,
  "paused": false,
  "pieces": [
    { "id": "wQ", "type": "queen", "color": "white", "square": "h5" },
    { "id": "bK", "type": "king", "color": "black", "square": "e8" }
  ],
  "history": [
    { "from": "d1", "to": "h5", "color": "white", "uci": "d1h5" },
    { "from": "g8", "to": "f6", "color": "black", "uci": "g8f6" }
  ],
  "inCheck": false,
  "status": "awaiting_move"
}
```

- Координаты клеток: `a1` (левый нижний угол при белых) .. `h8`.
- `type`: `"king"` | `"queen"` | `"rook"` | `"bishop"` | `"knight"` | `"pawn"`.
- `color`: `"white"` | `"black"`.
- `status`: `"waiting"` | `"awaiting_move"` | `"paused"` | причина завершения (`puzzle_solved`, `puzzle_timeout`, `wrong_move_limit`, `disconnect_abandoned`).
- `inCheck`: находится ли под шахом король стороны, которой сейчас отвечать/ходить (после правильного хода игрока — `true`, если задача решена матом).

Причины завершения: `puzzle_solved`, `puzzle_timeout`, `wrong_move_limit`, `disconnect_abandoned`, `forfeit` (явная сдача игрока).

## 9. Отмена ожидающего лобби и Rematch

### Отмена ожидающего лобби (без изменений proto)

- `MiniGameCommand` с `{"type":"leave","command_seq":N}` отменяет лобби в состоянии `WaitingForPlayers` (Gobstones / Snap PvP) или ожидающий PvP-оффер реванша.
- Вход в другую мини-игру через `MiniGameJoin` также отменяет текущее ожидающее лобби.
- `Disconnect` во время ожидания сразу отменяет лобби; `Reconnect` после этого не восстанавливает его.
- Клиент получает `MiniGameState` с `phase: "cancelled"` и `MiniGameEnd` с `reason: "cancelled"`, `rewards: []`. Взнос за нестартовавшее лобби возвращается на кошелёк (`minigame_entry_refund`).

### Сдача в активном матче (forfeit, без изменений proto)

- `MiniGameCommand` с `{"type":"leave","command_seq":N}` в активном матче завершает его с `phase: "finished"`, `reason: "forfeit"`.
- **PvP:** победа присуждается оставшемуся человеку-участнику (`winnerId` = id соперника сдавшегося, `isDraw: false`); награды — существующим путём (`winner` / `participant`), взнос не возвращается.
- **Solo (Snap vs NPC, Wizard Chess):** поражение игрока (`winnerId: null`, `isDraw: false`); NPC наград не получает, взнос не возвращается.
- Повторный `leave` или любая другая команда после завершения отклоняются `MatchAlreadyFinished`.
- Клиент отправляет `leave`, дожидается подтверждённого терминального состояния (`finished`/`cancelled`) и только затем переключается в лобби; при неподтверждённой команде показывает предупреждение и остаётся в матче.

### Rematch (без повторной оплаты и без фарма билетов)

- Инициировать реванш может только участник **завершённого** (`Finished`, не `Cancelled`) матча:
  - `MiniGameJoin` с `table_id = finishedMatchId`, или
  - `MiniGameCommand` с `{"type":"rematch"}` по `finishedMatchId`.
- **PvP (Gobstones, Snap PvP) — требуется согласие обоих:**
  1. Первый вызов создаёт оффер в состоянии `phase: "waiting"` (`isRematch: true`, `rewardsEnabled: false`, `rematchOfferExpiresAtMs = now + 30s`). Соперник **не** переводится в этот матч автоматически, взнос не списывается.
  2. Повторный вызов тем же игроком идемпотентно возвращает тот же оффер.
  3. Второй участник того же завершённого матча вызывает `MiniGameJoin(table_id = finishedMatchId)` (или `{"type":"rematch"}`) — оффер переходит в `active`, оба получают персонализированное состояние через broadcast. Сторонний игрок принять оффер не может (не участвует в matchmaking).
  4. До accept оффер можно отменить через `{"type":"leave"}`, `Disconnect` или вход в другую игру; по истечении 30 с оффер автоматически отменяется (`reason: "rematch_expired"`). После отмены/истечения можно создать новый оффер по тому же завершённому матчу.
- **Solo (Wizard Chess, Snap vs NPC):** реванш стартует сразу (`phase: "active"`), для шахмат выбирается новая задача по `(newSeed, playerId)`.
- **Оплата и награды:** новый взнос не создаётся (`EntryFeeGalleons = 0`, `Waived = true`). Повторные билеты за реванш **не начисляются**: `result.rewards` всегда пуст (`[]`), что исключает бесконечный фарм.
