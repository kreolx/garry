# Отчёт о проверках «Зимнего Хогсмида»

Дата стенда: 2026-12-14. Все результаты ниже получены реальными запусками; внешние непроверенные контуры перечислены отдельно.

## Функциональные проверки

- `dotnet test Hogsmeade.slnx --configuration Release` — **341/341 PASS**. Покрыты детерминизм и инварианты чанков, отрицательные/далёкие координаты, доступность дверей, экземпляры 50/51 и friend join, handoff/fencing, reconnect, скорость и дальность действий, снежки и снежные дельты, ledger/конкуренция/idempotency, PostgreSQL, три мини-игры, отмена лобби, согласие на реванш, VK PKCE/подписи/callback, forwarded headers, HTTP/WebSocket rate limiting и deadlock-регрессии.
- `npm run check --workspace client` — **51/51 Vitest PASS**, TypeScript и production Vite build успешны.
- `npm run test:e2e` — **10/10 Playwright specs PASS** на реальных Kestrel + PostgreSQL + Redis, двух независимых Chromium context и живом binary WebSocket. Это 14 пользовательских сценариев: исходные 10 приёмочных и 4 регрессии аудита.
- Browser console/page errors в успешном финальном E2E — 0. Скриншоты: `e2e/artifacts/screenshots/`, отчёт: `e2e/artifacts/report/index.html`, финальный лог: `e2e/artifacts/final-run.log`. Dev-аккаунты каждого запуска получают уникальные имена, поэтому persisted-прогресс предыдущих прогонов не влияет на assertions.

Браузером подтверждены взаимное движение, граница чанка, общий вход в таверну, покупка пива и однократное списание, Chess/Snap/Gobstones, обмен снежками, видимая второму игроку расчистка, reconnect без дубликатов, mobile portrait/landscape и touch-управление. Дополнительно проверены cooldown ЛКМ, ротация ключа после терминальной ошибки, отсутствие ложной покупки вне радиуса бармена и отмена PvP-ожидания.

## Нагрузка

Стенд: Windows 10.0.26300, Intel Core i9-12900K (24 логических потока), 31.81 GiB RAM, Node.js 22.20.0, .NET 10.0.204, один игровой процесс, PostgreSQL 16 и Redis 7.2 в Docker Desktop. Лимит 50 игроков, 20 районов × 50, input 15 Hz на бота. Single-IP профиль меняет только агрегированные IP-лимиты стенда; per-account/per-connection проверки остаются включёнными.

### Часовой soak финальной версии

Полный отчёт: `load-tests/reports/final-soak-60m.md` (+ JSON и checkpoints). Этот прогон выполнен после всех исправлений аудита на передаваемой версии сервера.

- Длительность **3607.48 с**, 1000/1000 подключений, 1000 peak active.
- Tick steady-state: **p50 2.59 мс, p95 4.92 мс, p99 8.63 мс**; missed ticks **0**.
- Фатальные ошибки/decode/HTTP 5xx/неожиданные разрывы/таймауты — **0**.
- Wallet mismatch, duplicate payments/rewards, ledger mismatch — **0**; capacity 5/5 PASS.
- Память и очереди классифицированы как bounded/stable: Server Working Set peak 368.73 MiB, last 343.54 MiB; Private Memory last 277.18 MiB. Для private memory отмечен `gradual_growth_watch` (наклон 34 MiB/h, R²=0.56), но порога подозрения на неограниченный рост нет; pending requests стабильны.
- CPU сервера mean 7.81% машины; WS outbound 421.9 B/s на игрока, inbound 5.01 KiB/s.
- Формальный общий статус отчёта — FAIL только по дополнительному SLO сквозной задержки: worst p95 40.35 мс, p99 54.43 мс при целях генератора <25/<50 мс. Основные серверные цели ТЗ по тикам, пропускам, памяти, трафику и целостности выполнены. Event-loop lag генератора p95 0.59 мс; распределённый стенд для независимого измерения сквозной задержки не запускался.

### Контрольный stress после аудита

Полный отчёт: `load-tests/reports/stress-chunk-fix.md` (+ JSON). Прогон 90 с, 1000/1000 игроков:

- tick steady-state **p95 4.88 мс, p99 17.63 мс**, missed ticks **0**;
- 842/842 chunk descriptors, **0** ошибок и таймаутов chunk; 987 входов в интерьеры;
- 0 фатальных ошибок, HTTP 5xx и неожиданных разрывов; wallet/ledger/payment/reward mismatch **0**;
- capacity/friend join 5/5 PASS; исходящий трафик 405.6 B/s на игрока;
- общий отчёт формально FAIL только по дополнительному SLO сквозной задержки одного Node-генератора: p95 45.02 мс, p99 62.00 мс; серверные цели ТЗ выполнены.

`npm run load:test` — **7/7 PASS**, `npm run load:typecheck` и `npm run load:build` — успешно.

## Инфраструктурные проверки

- EF Core `has-pending-model-changes` — изменений модели нет; миграции применялись к чистым временным PostgreSQL БД и к локальной dev-БД.
- Базовый и TLS Compose `config` — успешно; TLS-профиль требует нестандартный пароль, принудительно Production, выключает Dev Auth/Mock/Dev Grant и закрывает порты приложений/PostgreSQL/Redis.
- Caddy `validate` и nginx `-t` — успешно. Middleware-тесты подтверждают WSS Origin за доверенной цепочкой Caddy → nginx → Kestrel и невозможность spoof forwarded IP снаружи.
- Финальные Docker server/client images собраны успешно, включая production Vite build внутри client image. Для BuildKit в этой Windows-сети client build использует `network: host` и npm `maxsockets=2`; runtime-сеть не изменена.

## Подтверждённые ограничения

1. **Многопроцессный handoff не проверен end-to-end.** Переходы с transfer token/fencing работают внутри одного игрового процесса; Redis catalogue/presence и ownership locks реализованы, но перенос активной сессии между разными узлами требует отдельной распределённой проверки и sticky routing. Нагрузка 1000 измерена на одном процессе.
2. **Реальный VK-контур не проверен.** Нужны зарегистрированные VK ID и Mini App, секреты, модерация, тестовый и боевой платежи. Mock и unit-тесты подписей не заменяют live smoke. Чек-лист: `docs/vk-integration.md`.
3. **Публичный TLS-сертификат не получался.** Проверены конфигурация Caddy/nginx и forwarded WSS middleware; для ACME нужен публичный DNS.
4. **Матчи мини-игр хранятся в памяти процесса.** Краткий reconnect поддержан; восстановление активного матча после перезапуска процесса не заявляется.
5. **Надетая косметика сразу отображается локально и сохраняется на сервере.** Мгновенная realtime-рассылка смены внешности другим игрокам не реализована.
6. **Генератор принимает знаковые int-координаты чанков.** Realtime использует float px и практический безопасный диапазон координат; экстремальные int-координаты проверены в генераторе, но не являются поддерживаемой игровой зоной для float-позиций.
7. **GitHub Actions не запускался на удалённом runner**, поскольку проект локальный и не имеет remote. Шаги CI выполнены локально.

## Что не добавлялось по границам MVP

Урон, смерть, боевые заклинания, ставки, лутбоксы, передача/вывод валюты, торговля между игроками, гильдии, квестовая кампания, голосовой чат, крафт и пользовательские моды отсутствуют. Полноценный шахматный движок не требовался; реализованы четыре проверенные тактические задачи.


## Матрица соответствия ТЗ

| Раздел | Статус и доказательство |
|---|---|
| 1. Концепция | Реализованы общий мир, передвижение, входы, NPC/предметы, покупки, сидение, три игры, снежки без урона, расчистка, экземпляры и переход к другу. |
| 2. Визуальный ориентир | Видео изучено по извлечённым кадрам; top-down камера, пропорции, зимняя палитра, тёплые фонари и плотный декор учтены. Используется оригинальный процедурный атлас, ресурсы видео не извлекались. |
| 3. Стек | TypeScript/Phaser/Vite, C#/.NET 10, Protobuf, PostgreSQL, Redis, Compose, миграции, OTel/Prometheus и модульный монолит подтверждены сборками и тестами. |
| 4. Процедурный мир | 64×64×32 px, районы 4×4, seed/version, signed coordinates, серверные descriptors, дороги/коллизии/интерьеры и persistence только дельт. Сотни чанков проверены unit-тестами. |
| 5. Экземпляры | 50/51, overflow, friend join, isolation, sleep и одноузловой handoff подтверждены. Многопроцессный handoff вынесен в ограничения. |
| 6. Клиент-сервер | 20/10 Hz, input ≤30 Hz, AOI, full/delta, interpolation 120 ms, prediction/reconciliation, heartbeat/resync/reconnect и все требуемые message types реализованы и нагружены ботами. |
| 7. Управление | Desktop и mobile controls, safe-area, 44 px targets, portrait/landscape, DPR cap, atlas/culling/pools/quality/reduced motion подтверждены Vitest и Playwright. |
| 8. Дома и бары | Все генерируемые двери связаны с валидными интерьерами; бармен, стойка, места, сливочное пиво, инвентарь/consume и косметический эффект проверены E2E. |
| 9. Мини-игры | Gobstones, Exploding Snap и Wizard Chess имеют законченные серверные правила, таймеры/reconnect/результаты; отмена лобби, взаимное согласие реванша и нулевые награды реванша покрыты тестами. |
| 10. Экономика/VK | `long`, ledger, idempotency, concurrency, fixed rewards, ticket cosmetics, Mock, VK ID PKCE и Mini App votes callbacks реализованы. Live VK — внешнее ограничение. |
| 11. Снег | Server cooldown/collision/lifetime/cap/hit counters и hold/range/eligibility/restore/persistence/anti-farm подтверждены unit/integration/E2E и нагрузкой. |
| 12. Auth/security | VK ID + flag Dev Auth, sessions, checkpoints, inventory/ledger/orders/settings/cosmetics; packet/rate limits, speed/range checks, sanitized input, origin/forwarded protection и HttpOnly cookies проверены. |
| 13. Этапы | Все этапы выполнены последовательно с отдельными сборками, ревью субагентов и повторными проверками после найденных проблем. |
| 14. Приёмка | Unit/integration/E2E и 1000-bot stress/soak выполнены. Точные числа и формальный FAIL дополнительного latency SLO генератора опубликованы без подмены результатов. |
| 15. Артефакты | Исходники, запуск, `.env.example`, Compose/Caddy, миграции, proto, тесты, load generator, README, ADR, VK guide и этот отчёт находятся в монорепозитории. |
| 16. Ограничения MVP | Запрещённые боевые, азартные, социальные и крафтовые системы не добавлялись; приоритетные функции проверены запуском. |
