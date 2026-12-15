# Нагрузочное тестирование «Зимнего Хогсмида»

Пакет `load-tests/` (`@hogsmeade/load-tests`) — headless-генератор протокольной нагрузки на **Node.js 22 + TypeScript** поверх существующего `@protobuf-ts/runtime` и схемы `shared/proto/game.proto`. Он эмулирует реальных игроков через **бинарный WebSocket (RFC 6455)** и **HttpOnly-cookie `hogsmeade_session`**, без браузеров и без токенов в URL.

Код клиента, сервера и `shared/proto` генератор не изменяет. Генерация TS-контрактов выполняется локально в `load-tests/src/generated/game.ts`.

## 1. Быстрый старт и команды

Требования: Node.js `>=22.12.0`, установленные корневые зависимости (`npm ci`), запущенные PostgreSQL и Redis (`docker compose -f deploy/compose.yaml up -d postgres redis`), применённые миграции EF Core.

```bash
# Сборка генератора и генерация proto-контрактов в load-tests/src/generated
npm run load:build

# Unit-тесты планировщика чанков (outdoor 3x3 / interior owning chunk / alias 0,0) на node:test
npm run load:test

# 1. Короткий self-test: 8 ботов (2 района × 4), 30 с + проверки лимита 50/51 игрока
npm run load:self-test -- --server http://localhost:8080

# 2. Short: 40 ботов (4 района × 10), 45 с (ramp 15 с) + capacity-проверки
npm run load:short -- --server http://localhost:8080

# 3. Stress: 1000 ботов (20 районов × 50 игроков), 90 с (ramp 30 с + 60 с steady-state)
npm run load:stress -- --server http://localhost:8080

# 4. Soak: 1000 ботов, 3600 с (60 минут), checkpoints каждые 60 с
npm run load:soak -- --server http://localhost:8080

# 5. Только проверки вместимости: 50 игроков, 51-й (INSTANCE_FULL), friend join, новый инстанс
npm run load:capacity -- --server http://localhost:8080
```

Если генератор и сервер работают на **одной машине**, см. раздел 2 про лимиты на один IP.

### Запуск сервера и генератора в двух терминалах (рекомендуемый для 1000 ботов)

Терминал 1 — штатный сервер с single-IP профилем для нагрузочного стенда (код сервера не меняется, задаются только переменные окружения):

```bash
npm run load:server
# Слушает http://localhost:8080, ASPNETCORE_ENVIRONMENT=Development
# Другой порт: node load-tests/scripts/run-server.mjs --port 18080
# InMemory-провайдер БД (без PostgreSQL): node load-tests/scripts/run-server.mjs --in-memory
```

Терминал 2 — прогон с фиксацией профиля сервера в отчёте:

```bash
# Self-test (8 ботов, ~32 с)
npm run load:self-test -- --server http://localhost:8080 \
  --server-launch-mode single-ip-load-profile \
  --server-config Realtime__IpConnectionsPerMinute=100000 \
  --server-config Realtime__IpMessagesPerSecond=2000000 \
  --run-id selftest

# Stress 1000 ботов, 90 с
npm run load:stress -- --server http://localhost:8080 \
  --server-launch-mode single-ip-load-profile \
  --server-config Realtime__IpConnectionsPerMinute=100000 \
  --server-config Realtime__IpMessagesPerSecond=2000000 \
  --run-id stress-1000

# Soak 60 минут в фоне (отчёты и checkpoints пишутся в load-tests/reports/)
npm run load:soak -- --server http://localhost:8080 \
  --server-launch-mode single-ip-load-profile \
  --server-config Realtime__IpConnectionsPerMinute=100000 \
  --server-config Realtime__IpMessagesPerSecond=2000000 \
  --run-id soak-60m
```

Отчёты сохраняются в `load-tests/reports/<run-id>.json`, `<run-id>.md`, а также дублируются в `latest.json` / `latest.md`. Для soak дополнительно пишется потоковый `<run-id>.checkpoints.jsonl`.

Коды возврата CLI: `0` — все применимые SLO выполнены; `1` — сбор данных прошёл, но хотя бы одна цель SLO не достигнута (для исследовательских прогонов есть `--no-fail-on-slo`); `2` — фатальная ошибка конфигурации/запуска.

## 2. Важно: лимиты сервера на один IP

В `server/Hogsmeade.Server/Modules/Realtime/RealtimeOptions.cs` по умолчанию заданы:

- `IpConnectionsPerMinute = 60` — не более 60 WebSocket-подключений в минуту с одного IP (при превышении upgrade отклоняется с **HTTP 429 `Connection rate limit exceeded.`**);
- `IpMessagesPerSecond = 600` — суммарный token bucket на IP (при превышении сервер присылает фатальный `ERROR_CODE_RATE_LIMITED` и закрывает соединение);
- `ConnectionMessagesPerSecond = 90` (burst 180), `AccountMessagesPerSecond = 120`, `InputRateLimitHz = 30` (burst 6).

При 1000 ботах с `127.0.0.1` штатные значения `60/мин` и `600/с` физически не пропускают нагрузку одного стенда. Это подтверждено живым прогоном: после 60 подключений за минуту сервер возвращал HTTP 429.

`load-tests/scripts/run-server.mjs` запускает **неизменённый** `Hogsmeade.Server` с переменными окружения:

- `ASPNETCORE_ENVIRONMENT=Development` (включает `DevAuth`, `DevEconomy:GrantEnabled`, `MockPayments` из `appsettings.Development.json`);
- `Realtime__IpConnectionsPerMinute=100000` и `Realtime__IpMessagesPerSecond=2000000` — снимают только агрегированный лимит одного IP, сохраняя per-connection (90/с), per-account (120/с) и input (30 Гц) лимиты;
- `HOGSMEADE_LOAD_SERVER_PROFILE=single-ip-load-profile` — при отсутствии явного `RateLimiting__Enabled` ослабляет добавленный HTTP rate limiter для `/api/auth/*`, `/api/economy/*` и `/api/payments/*` (в обычном режиме действуют лимиты `RateLimiting__AuthPermitLimit=30`, `RateLimiting__ApiPermitLimit=300`, `RateLimiting__PaymentCallbackPermitLimit=120` за 60 с по IP+account с потолком по IP). Для обычного `dotnet run` на одно-IP стенде задайте `RateLimiting__Enabled=false` или повышенные значения `RateLimiting__*`;
- `Logging__LogLevel__Microsoft.EntityFrameworkCore=Warning` — отключает логирование каждого SQL-запроса в stdout (без этого 1000 ботов генерируют >16 МБ SQL-логов за 85 с и создают backpressure на pipe);
- при остановке (`Ctrl+C` / `SIGTERM`) на Windows завершает всё дерево процессов `dotnet run`, не оставляя осиротевший `Hogsmeade.Server.exe`.

Для распределённого стенда (несколько генераторов с разных IP) используйте обычный `dotnet run --project server/Hogsmeade.Server` и указывайте `--server http://<host>:8080`.

## 3. Что делают боты

Каждый бот — самостоятельная конечная автоматная модель игрока (`load-tests/src/bot.ts`):

1. **Auth & Economy HTTP:** `POST /api/auth/dev-login` (с уникальным тегом прогона в `displayName`, т.к. сервер хранит dev-аккаунты персистентно по `externalId = displayName.ToUpperInvariant()`) → сохранение HttpOnly-cookie → `GET /api/auth/session` → `GET /api/economy/wallet` (стартовый баланс и сверка `playerId`) → `POST /api/economy/dev/grant` (+500 галлеонов с `Idempotency-Key`, проверка точной дельты) → повтор `/dev/grant` с тем же ключом (проверка отсутствия повторного начисления). Выборка ботов дополнительно проходит mock-платёж (`GET /api/payments/packages` → `POST /api/payments/orders` → `POST /api/payments/orders/{id}/mock-callback`) и повторяет callback для проверки отсутствия двойного начисления.
2. **Realtime handshake:** бинарный WebSocket `/ws` с заголовком `Cookie` → `ClientHello(v1, sessionToken="")` → `Welcome` → `JoinWorld(districtId)` → `InstanceAssigned` + полный `Snapshot` + `WalletBalance` + `ShopCatalog`.
3. **Движение и AOI:** `InputCommand` с настраиваемой частотой (по умолчанию 15 Гц, жёсткий предел `<=30 Гц`), ходьба по дорожной сетке и защищённым коридорам к дверям, реконсиляция позиции по неподтверждённым `input_seq` (как `LocalPredictor` клиента), `SnapshotAck` на полных снапшотах и каждые ~0.5 с на дельтах.
4. **Чанки** (`load-tests/src/chunk-planner.ts`, тесты `chunk-planner.test.ts`):
   - **На улице:** `ChunkRequest` для 3×3 чанков вокруг уличной серверной позиции (`serverX/serverY`), пропуская уже загруженные и in-flight чанки.
   - **Внутри здания (`interiorId != ""`):** координаты интерьера локальны, поэтому 3×3 вокруг них не запрашивается. Owning building chunk определяется по `interior.returnPoint` и проверке `buildingId`/`interiorId` в дескрипторе чанка (как серверный `ResolveInteriorOwnerChunk`) либо по `int_<tileX>_<tileY>`. Если owning chunk уже загружен — запрос не нужен; если нет — отправляется ровно один `ChunkRequest` owning chunk на визит; если владелец ещё неизвестен (например, reconnect до дескриптора) — один раз используется alias `ChunkRequest(0,0)`.
   - **После выхода:** состояние визита сбрасывается, 3×3 возобновляется по уличной серверной позиции.
   - Топология (двери, интерьеры, NPC, стулья, коллайдеры, снежные тайлы) кэшируется на район, а пространственный хэш коллайдеров (256 px) снижает CPU генератора.
5. **Боевые действия и снег:** `ThrowSnowball` по видимым игрокам AOI или в направлении взгляда с учётом cooldown 500 мс и лимита 64 снежка на инстанс; `ClearSnow(active=true)` с удержанием 0.75 с (серверное время 0.5 с) и `active=false`.
6. **Здания и взаимодействия:** маршрут по дорогам к `approachTile` → ожидание подтверждения серверной позиции в радиусе 48 px → `EnterDoor` → внутри `InteractionRequest` (`TALK`, `BUY_DRINK`, `SIT`, `STAND_UP`) → подход к выходу → `ExitInterior`.
7. **Экономика:** `PurchaseRequest` по каталогу магазина, HTTP `POST /api/economy/consume`, сериализация экономических операций на бота и сверка баланса по версиям кошелька с учётом дельт в полёте.
8. **Мини-игры** (`load-tests/src/minigames.ts`):
   - **Wizard Chess:** вход, чтение `board.puzzleId`, отправка легальных ходов решения (`d1d8`, `d1h5`→`h5f7`, `e2e4`→`f1c4`→`d1h5`, `d1d8`→`e1e8`) либо поиска легального шахматного хода по `pieces`; проверка `puzzle_solved` и награды +2 билета.
   - **Exploding Snap vs NPC (`table_id="npc"`):** переворот карт по одному с `command_seq = lastSeq + 1`, память открытых карт и добор известных пар.
   - **Gobstones (PvP):** координатор пейринга связывает двух ботов (`table_id = matchId` ожидающего матча), боты бьют своим шаром по шарам соперника в свой ход при остановившейся физике.
9. **Heartbeat и reconnect:** ответ `Pong` на серверный `Ping`, клиентский `Ping` каждые 5 с, выборка ботов (`--reconnect-rate`, по умолчанию 2%) делает аварийный обрыв TCP и переподключается по той же cookie с проверкой `world_reattached_total` и дедупликации повторно доставленного `MiniGameEnd`.
10. **Проверки вместимости** (`load-tests/src/capacity.ts`, район с уникальным ID на запуск):
    - заполнение 49/50 игроков через matchmaking в один инстанс;
    - 50-й игрок с `preferred_instance_id` занимает последний слот (friend join available);
    - 51-й игрок с `preferred_instance_id` получает `ERROR_CODE_INSTANCE_FULL`;
    - 51-й игрок без `preferred_instance_id` автоматически создаёт новый инстанс `<district>:i1`;
    - вход друга в несуществующий инстанс возвращает `ERROR_CODE_INSTANCE_NOT_FOUND`.

## 4. Диагностика: почему успех не бывает «фейковым»

- **Протокольные ошибки:** каждый `Error` конверт считается по `ErrorCode` и флагу `fatal`, с привязкой к `requestId` исходной команды.
- **Отказы команд:** `ActionResult(success=false)`, `PurchaseResult(success=false)` и таймауты ответов (10 с) разделяются на неожиданные ошибки и ожидаемые игровые отказы (`businessRejections`: занятый стул, уже расчищенный снег, лимит 64 снежков на инстанс).
- **HTTP-ошибки:** все не-2xx ответы `/api/auth/*`, `/api/economy/*`, `/api/payments/*` и WS upgrade фиксируются по статусам (401/403/404/429/5xx).
- **Целостность баланса:** бот применяет дельты операций при отправке и сверяет settled-баланс с серверным кошельком только по монотонно возрастающей `WalletBalance.version` (устаревшие push из `SendJoinPayloadAsync` игнорируются). Награды мини-игр, выдаваемые асинхронно через `_ioQueue`, отслеживаются до подтверждения в кошельке и в финальном HTTP-аудите.
- **HTTP-аудит в конце прогона:** для выборки ботов запрашиваются `GET /api/economy/wallet` и `GET /api/economy/ledger?limit=200`; проверяются сумма `galleonsDelta`/`ticketsDelta`, дубликаты `ledgerEntry.id` и неподтверждённые награды мини-игр.
- **Watchdog симуляции:** если счётчик `hogsmeade_simulation_tick_duration_milliseconds_count` не растёт на двух scrape подряд при активных игроках, прогон помечается `SIMULATION_STALLED` (обнаруживает deadlock симуляции, при котором `/health/live` продолжает отвечать 200 OK).
- **Здоровье самого генератора:** измеряются event-loop lag, CPU и RSS/heap генератора, чтобы отличать перегрузку стенда от деградации сервера.

## 5. Метрики, ресурсы и целевые SLO

Отчёт JSON + Markdown содержит:

- **Окружение:** ОС, CPU (модель, число логических ядер), объём RAM, версия Node.js, PID и число процессов сервера, конфигурация `appsettings*.json` и применённые env-переопределения.
- **Соединения и инстансы:** wall duration, ramp/steady-state время, число подключённых и вошедших в мир, пиковые значения, список инстансов и распределение игроков.
- **Задержки:** p50 / p95 / p99 / max / mean по каждой команде отдельно для **steady-state** (после ramp) и **all-run** (включая ramp и холодный старт). `ws.input_ack` измеряет путь `InputCommand → Snapshot.lastProcessedInputSeq` и включает каденс 20 Гц тика + 10 Гц снапшотов, поэтому в SLO по командам не входит (но показывается в таблицах).
- **Снапшоты:** full/delta, клиентские разрывы тиков (`gapEvents`, `missedTicksObserved`), out-of-order, дубликаты.
- **Трафик:** исходящие и входящие байты WS (payload и кадры), HTTP, чанки; средние байты на подключённого игрока в секунду за весь прогон и за steady-state.
- **Ресурсы сервера:**
  - Windows — persistent PowerShell (`Get-Process` по PID, найденному через `Get-NetTCPConnection -LocalPort <port>` или `--server-pid`): Working Set, Private Memory, CPU % от всей машины и одного ядра, потоки, хэндлы;
  - Linux — `/proc/<pid>/stat`, `/proc/<pid>/status`;
  - Docker — `docker stats --no-stream` (`--docker-container <name>`).
- **Prometheus `/metrics`:** scrape на старте, в начале steady-state, в конце steady-state и в конце прогона. Считаются дельты гистограммы `hogsmeade_simulation_tick_duration_milliseconds` (p50/p95/p99), `hogsmeade_simulation_missed_ticks_total`, счётчики сообщений/ошибок/покупок/мини-игр, а также `dotnet_thread_pool_*`, `dotnet_gc_pause_time_seconds_total`, `dotnet_monitor_lock_contentions_total`.

### Проверяемые цели (PASS/FAIL строго по измерениям)

| Цель | Порог по умолчанию |
|---|---|
| Интерактивные WS-команды (steady-state), p95 | `< 25 ms` |
| Интерактивные WS-команды (steady-state), p99 | `< 50 ms` |
| Серверный тик симуляции (steady-state), p95 / p99 | `< 25 ms` / `< 50 ms` |
| Исходящий трафик WS на игрока | `<= 25 KiB/s` (и `<= 25000 B/s`) |
| Фатальные протокольные ошибки / decode / HTTP 5xx | `0` |
| Расхождения баланса / дубли платежей и наград / drift ledger | `0` |
| Живость цикла симуляции (watchdog) | тики растут на каждом scrape |
| Проверки 51-го игрока и friend join | все 5 проверок PASS |
| Soak: память и очереди | без неограниченного линейного роста |

## 6. Soak-режим (60+ минут) и анализ трендов

`--mode soak` по умолчанию запускает 1000 ботов на `3600` с (ramp 60 с). Запуск короче 3600 с блокируется валидацией, кроме явного `--allow-short-soak` (только для отладки конвейера).

Каждые `--checkpoint-interval` секунд (по умолчанию 60 с) записывается checkpoint: подключённые игроки, Working Set / Private Memory сервера, CPU сервера, RSS/heap генератора, pending-запросы/вводы, event-loop lag, missed ticks сервера, tick p95, ошибки и байты/игрока·с.

`load-tests/src/soak.ts` строит линейную регрессию (метод наименьших квадратов) по checkpoint'ам после 2-минутного прогрева и вычисляет наклон (MiB/час или запросов/мин) и коэффициент детерминации R²:

- `unbounded_growth_suspected` — рост `> 5 MiB/ч` для памяти сервера (`> 20 MiB/ч` для heap генератора) при `R² >= 0.6` и росте `> 10%` за окно, либо неограниченный рост очереди pending-запросов;
- `gradual_growth_watch` — умеренный устойчивый рост;
- `stable_or_bounded` — плато/ограниченные колебания;
- `insufficient_data` — меньше 5 post-warmup checkpoint'ов.

Для 60-минутного фонового запуска основным агентом:

```bash
npm run load:server
npm run load:soak -- --server http://localhost:8080 \
  --server-launch-mode single-ip-load-profile \
  --run-id soak-60m > load-tests/reports/soak-60m.console.log 2>&1
```

## 7. Основные CLI-параметры

| Параметр | По умолчанию | Описание |
|---|---|---|
| `--mode` | `short` | `self-test`, `short`, `stress`, `soak`, `capacity`, `custom` |
| `--server` | `http://localhost:8080` | Базовый HTTP URL сервера (WS выводится как `/ws`) |
| `--districts` / `--players-per-district` | пресет (stress/soak: `20` / `50`) | Топология районов (`d_0_0` … сетка 5 колонок) и игроков |
| `--duration` / `--ramp` | stress: `90` / `30`, soak: `3600` / `60` | Общее измеряемое время и окно ramp-up (внутри duration) |
| `--input-hz` | `15` | Частота `InputCommand` на бота (`1..30`) |
| `--seed` | `20261214` | Seed детерминированного PRNG поведения ботов |
| `--server-pid` / `--docker-container` | авто | Явный PID сервера или имя Docker-контейнера для снятия CPU/RAM |
| `--metrics-interval` | `5` | Период scrape `/metrics` и сэмпла процесса (с) |
| `--checkpoint-interval` | `60` | Период checkpoint в soak (с) |
| `--reconnect-rate` / `--mock-payment-rate` / `--handoff-rate` | `0.02` / `0.02` / `0.01` | Доли ботов для reconnect, mock-платежей и переходов между районами |
| `--no-doors`, `--no-snowballs`, `--no-clear-snow`, `--no-economy`, `--no-minigames`, `--no-capacity-check` | выкл. | Отключение отдельных подсистем |

## 8. Исторические результаты до оптимизации

Стенд: Windows (Europe/Moscow), Intel Core i9-12900K (24 логических потока), 32 ГБ RAM, Node.js `v22.20.0`, .NET SDK `10.0.204`, PostgreSQL 16 и Redis 7.2 в Docker Desktop. Сервер запускался штатным `dotnet run` через `load-tests/scripts/run-server.mjs` (single-IP профиль, без изменения кода сервера).

### Self-test (`load-tests/reports/selftest.md`) — **PASS**

- 8 ботов (2 района × 4), 30 с: подключено 8/8, инстансов 2, missed ticks = 0, клиентских разрывов снапшотов = 0.
- Steady-state интерактивные команды: **p95 = 8.67 мс, p99 = 24.79 мс**.
- Серверный тик (steady-state): **p95 = 4.75 мс, p99 = 4.95 мс**.
- Исходящий трафик: **303.2 Б/с на игрока**; входящий: 20 473.5 Б/с (включая начальную загрузку чанков и state мини-игр).
- Ошибки команд: 0 (кроме 1 ожидаемого игрового отказа Gobstones), расхождения баланса/ledger/дубли: 0, capacity-проверки: **5/5 PASS**.

### Short (`load-tests/reports/short.md`) — **PASS**

- 40 ботов (4 района × 10), 45 с: подключено 40/40, инстансов 4, missed ticks = 0.
- Steady-state интерактивные команды: **p95 = 15.26 мс, p99 = 15.26 мс**.
- Серверный тик (steady-state): **p95 = 9.13 мс, p99 = 9.90 мс**.
- Исходящий трафик: **380.2 Б/с на игрока**; ошибки команд: 0, расхождения баланса/ledger: 0, capacity-проверки: **5/5 PASS**.

### Stress 1000 (`load-tests/reports/stress-1000.md`) — **FAIL по целевым SLO задержки/тика (реальная деградация сервера)**

- 1000 ботов (20 районов × 50), 90 с (ramp 30 с + steady-state 60 с): подключено и вошло в мир **1000/1000**, пик 1000, **20 инстансов**, неожиданных разрывов 0, HTTP 5xx = 0.
- **Серверный тик (steady-state): p95 = 241.96 мс, p99 = 248.39 мс** (цель <25/<50 мс — FAIL); **missed ticks сервера = 1004**.
- **Интерактивные команды (steady-state): p95 = 111.27 мс, p99 = 142.46 мс** (FAIL). In-memory команды мини-игр: p95 ≈ 74–97 мс; `ws.purchase` p95 ≈ 89.5 мс; `ws.ping_pong` p95 ≈ 80 мс; `ws.input_ack` p50 = 295 мс, p95 = 550 мс.
- **Чанки на ramp:** 430 таймаутов `ws.chunk` (>10 с) при одновременном входе 1000 ботов (все дескрипторы чанков района укладываются в 11.7–15.0 КБ < `MaxEnvelopeBytes=16384`, т.е. причина не в лимите размера, а в перегрузке сервера).
- **Трафик:** исходящий **378.5 Б/с на игрока** (PASS), входящий **18 508.6 Б/с на игрока**.
- **Целостность:** ошибки команд 0 (кроме ожидаемых игровых отказов), расхождения баланса = 0, дубли платежей/наград = 0, расхождения HTTP ledger = 0, capacity-проверки **5/5 PASS**.
- **Генератор:** CPU ~2.6% машины, event-loop lag p95 ≈ 1.5–18 мс, heap ~150 МБ.

## 9. Проблемы, исправленные после исторического прогона

1. **Критично: AB-BA deadlock симуляции при 1000 ботах (воспроизведён 2 раза).**
   - `SimulationBackgroundService.StepSnowballs` (`server/Hogsmeade.Server/Modules/Realtime/SimulationBackgroundService.cs:400-431`) удерживает `lock (instance.Gate)` и внутри при попадании снежка берёт `lock (owner.Gate)`.
   - Обратный порядок в `RealtimeCommandProcessor`: `HandleThrowSnowball` (`RealtimeCommandProcessor.cs:890-947`), `HandleEnterDoorAsync` (`:566-610`) и `HandleSit` (`:779-798`) удерживают `lock (player.Gate)` и вызывают методы, берущие `lock (instance.Gate)`.
   - При совпадении броска владельца снежка и попадания по нему поток симуляции и поток WebSocket-команды взаимно блокируются навсегда. Счётчик `hogsmeade_simulation_tick_duration_milliseconds_count` замирает (наблюдалось 1996 и 3528), `hogsmeade_players_active` перестаёт обновляться, `StepSnowballs` перестаёт удалять истёкшие снежки (все последующие броски получают `Snowball limit reached`), а `/health/live` продолжает возвращать 200 OK. Watchdog генератора фиксирует это как `SIMULATION_STALLED`.
2. **Деградация однопоточного цикла симуляции при 20 инстансах × 50 игроков.** Даже без deadlock тик занимает p95 ≈ 242 мс (вместо 50 мс при 20 Гц), накапливая >1000 пропущенных тиков за 90 с. Основные источники нагрузки: AOI-снапшоты 10 Гц с сериализацией до 50 игроков на каждого из 1000 зрителей (~1.0 ГБ protobuf за 90 с), персонализированные `MiniGameState` 10 Гц для каждого активного матча (~137 МБ JSON+protobuf), проверка попаданий снежков по всем игрокам и коллизии по 3×3 чанкам.
3. **Блокировка `RunReceiveLoopAsync` на время DB-операций.** На одном соединении `ProcessAsync` вызывается последовательно (`await` в цикле чтения). Пока выполняется `PurchaseRequest` / `MiniGameJoin` / `ChunkRequest` (ожидание Npgsql/EF Core), кадры `Ping` и `InputCommand` за ним в TCP-потоке не обрабатываются, что увеличивает RTT даже для in-memory heartbeat.
4. **Повторная доставка `MiniGameEnd` при reconnect до commit награды.** `SendJoinPayloadAsync` (`RealtimeCommandProcessor.cs:511-527`) читает финальный результат матча из памяти `MiniGameManager` и отправляет `MiniGameEnd` с текущим кошельком из БД, хотя фактическое начисление билетов выполняется позже в `_ioQueue` (`SimulationBackgroundService.DrainMiniGameCompletions`). Итоговый баланс в БД корректен (аудит ledger сходится), но клиент должен быть готов к тому, что `MiniGameEnd.wallet` при reconnect ещё не включает награду.


## 10. Актуальные результаты после оптимизации

Перечисленные выше AB-BA deadlock, однопоточная симуляция, блокировка receive-цикла и ранняя выдача `MiniGameEnd` исправлены. Добавлены параллельная симуляция независимых экземпляров, запрет вложенных Realtime locks и watchdog, bounded очереди команд, dirty-only состояния мини-игр, пространственные индексы коллизий и кэширование сериализованных чанков.

### Stress 1000 (`load-tests/reports/stress-1000.md`)

90-секундный прогон, 20 районов × 50, один серверный процесс:

- 1000/1000 игроков; серверный tick steady-state **p95 = 4.87 мс, p99 = 18.80 мс**, missed ticks в steady-state = 0;
- 0 таймаутов команд, 0 HTTP 5xx, 0 фатальных разрывов, 0 расхождений wallet/ledger и повторных начислений;
- исходящий трафик 401.8 Б/с на игрока, входящий 17.4 КБ/с; CPU сервера в среднем 10.37% машины;
- capacity/friend join 5/5 PASS;
- сквозные задержки одного Node-генератора не прошли дополнительное SLO (p95 = 747 мс). Независимый C#-зонд во время того же прогона измерил Ping p95 = 6.73 мс, Chunk p95 = 6.99 мс, Purchase p95 = 13.56 мс. Это ограничение измерителя, а не заявленный p95 всех клиентов.

### Soak 60 минут (`load-tests/reports/soak-20x50-20261214-130516.md`)

Фактическая длительность **3607.43 с**, 20 районов × 50, 1000/1000 игроков:

- серверный tick steady-state **p50 = 2.57 мс, p95 = 4.88 мс, p99 = 8.22 мс**; missed ticks = 0;
- 0 фатальных ошибок, decode errors, HTTP 5xx и неожиданных разрывов; 0 таймаутов;
- wallet mismatch = 0, повторные платежи/награды = 0, ledger mismatch = 0;
- память и очереди стабильны по 58 post-warmup checkpoints: Working Set 332.9 МиБ в конце, Private Memory 271.35 МиБ; неограниченного роста не обнаружено;
- средний CPU сервера 7.56% машины, пик Working Set 416.14 МиБ; исходящий трафик 425.4 Б/с на игрока, входящий 4.55 КБ/с;
- capacity/friend join 5/5 PASS;
- общий отчёт генератора формально FAIL по сквозным интерактивным задержкам p95 = 220.37 мс, p99 = 280.36 мс. Сам генератор — один Node.js event loop, его event-loop lag p95 = 70.59 мс. Серверные SLO из ТЗ (tick, пропуски, память, трафик и денежная целостность) выполнены, но распределённый стенд для независимого измерениясквозной задержки 1000 клиентов остаётся отдельной проверкой.

Полные JSON содержат конфигурацию, все команды p50/p95/p99, ошибки, трафик и поминутные checkpoints. Исторические FAIL-результаты выше сохранены для прозрачности и не описывают текущий код.

### Финальный аудит `ws.chunk` из interior (`short-chunk-fix.md`, `stress-chunk-fix.md`)

После введения на сервере правила «из interior разрешён только owning building chunk или alias `(0,0)`» в генераторе устранена отправка 3×3 по локальным координатам интерьера (`chunk-planner.ts`), добавлены unit-тесты (`npm run load:test`, 7/7 PASS) и изоляция dev-аккаунтов по тегу прогона с проверкой дельты и replay гранта.

- **Short 40 ботов (`load-tests/reports/short-chunk-fix.md`) — PASS (все SLO):** 40/40, 4 инстанса; `ws.chunk` 68 ответов, **0 ошибок, 0 таймаутов** (p95 = 15.8 мс); интерактивные команды steady-state **p95 = 14.45 мс, p99 = 14.45 мс**; серверный тик **p95 = 4.75 мс, p99 = 4.95 мс**, missed ticks = 0; исходящий трафик 388.6 Б/с; balanceMismatch = 0, ledger drift = 0, capacity 5/5 PASS.
- **Stress 1000 ботов, 90 с (`load-tests/reports/stress-chunk-fix.md`):** 1000/1000, 31 инстанс (с учётом handoff); **987 входов в здания (`interior_visits_total = 987`), 0 запросов чанков из interior (`interior_chunk_requests_total = 0`, везде использован уже загруженный owning chunk), 842 уличных `ChunkRequest` → 842 `ChunkDescriptor`, `ws.chunk` errors = 0, timeouts = 0** (p50 = 10.3 мс, p95 = 32.0 мс, p99 = 46.7 мс) — против 1032 `PERMISSION_DENIED` до исправления. Серверный тик steady-state **p95 = 4.88 мс, p99 = 17.63 мс**, missed ticks = 0; 0 HTTP 5xx, 0 фатальных ошибок, 0 неожиданных разрывов; balanceMismatch = 0, 1000/1000 replay гранта без двойного начисления, ledgerMismatch = 0, capacity 5/5 PASS; генератор event-loop lag p95 = 0 мс, CPU ~2.7%. Общий вердикт генератора — FAIL только по сквозному SLO одного Node-процесса (интерактивные команды p95 = 45.02 мс, p99 = 62.00 мс; серверные SLO выполнены).


## 11. Контрольный soak финальной версии (`final-soak-60m`)

После всех correctness/security-исправлений и исправления chunk-планировщика ботов выполнен повторный 60-минутный прогон. Полные данные: `load-tests/reports/final-soak-60m.md` и `.json`.

- Длительность 3607.48 с, 1000/1000 ботов; tick steady-state **p50 2.59 мс, p95 4.92 мс, p99 8.63 мс**, missed ticks = 0.
- 0 фатальных ошибок, decode errors, HTTP 5xx, неожиданных разрывов и таймаутов; 0 wallet/ledger/payment/reward расхождений.
- Память/очереди PASS (`bounded/stable`); private memory имеет `gradual_growth_watch` (R²=0.56, порог неограниченного роста не достигнут). WS peak 368.73 MiB, last 343.54 MiB.
- CPU сервера mean 7.81%; outbound 421.9 Б/с, inbound 5009.5 Б/с на игрока; capacity 5/5 PASS.
- Общий статус генератора FAIL по дополнительному интерактивному latency SLO: worst p95 = 40.35 мс, p99 = 54.43 мс. Цели ТЗ для серверного тика выполнены; это не скрывается в отчёте.
