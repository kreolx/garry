# Зимний Хогсмид

Фанатский многопользовательский 2D-прототип зимнего Хогсмида: общий процедурный мир, доступные дома и таверны, снежки, волшебные палочки и шуточные заклинания, расчистка снега, магазин и три серверные мини-игры. Проект не связан официально с правообладателями вселенной Гарри Поттера. Игровая графика и звук создаются кодом; ресурсы из референсного видео, фильмов и коммерческих игр не используются.

## Стек и структура

- `client/` — TypeScript, Phaser 4, Vite, DOM-интерфейсы и touch-управление.
- `server/Hogsmeade.Server/` — модульный монолит ASP.NET Core на .NET 10: Auth, World, Realtime, Economy, Payments, MiniGames, Persistence.
- `server/Hogsmeade.Tests/` — unit и integration-тесты, включая PostgreSQL.
- `shared/proto/game.proto` — единый бинарный realtime-контракт; C# и TypeScript генерируются из него.
- `deploy/compose.yaml` — PostgreSQL 16, Redis 7.2 и опциональные контейнеры приложения.
- `e2e/` — Playwright с двумя независимыми браузерными контекстами и touch-эмуляцией.
- `load-tests/` — headless protocol-боты, stress и 60-минутный soak.
- `docs/` — план, ADR, протокол мини-игр, VK-интеграция и отчёты проверок.

Сервер симулирует мир с частотой 20 Гц и отправляет snapshots с частотой 10 Гц. Клиент отправляет намерения, а не позицию, баланс или результаты. Чанки 64×64 тайла по 32 px детерминированно создаются сервером; районы 4×4 чанка имеют экземпляры до 50 игроков. Позиции сохраняются контрольными точками, снежный покров — дельтами. Деньги хранятся в целых единицах и меняются только через append-only ledger.

## Требования

- Node.js 22.12+ и npm 10+;
- .NET SDK 10.0.204 (`global.json`);
- Docker Desktop / Docker Engine с Compose v2;
- для браузерных тестов — Chromium, устанавливаемый Playwright.

## Локальный запуск

1. Подготовьте конфигурацию и зависимости:

   ```bash
   cp .env.example .env
   npm ci
   dotnet tool restore
   dotnet restore Hogsmeade.slnx
   ```

2. Запустите PostgreSQL/Redis и примените все миграции:

   ```bash
   docker compose --env-file .env -f deploy/compose.yaml up -d postgres redis
   dotnet ef database update --project server/Hogsmeade.Server/Hogsmeade.Server.csproj
   ```

3. Запустите API и realtime-сервер:

   ```bash
   dotnet run --project server/Hogsmeade.Server
   ```

4. В другом терминале запустите клиент:

   ```bash
   npm run dev
   ```

Откройте `http://localhost:5173`. В Development доступны Dev Auth, DEV MOCK и тестовое начисление галлеонов. API слушает `http://localhost:8080`; проверки: `/health/live`, `/health/ready`, `/metrics`.

Для второго игрока откройте отдельный браузер или приватное окно и войдите другим именем. ID текущего экземпляра показан в HUD и в меню; вставьте его у друга в поле экземпляра перед входом. В заполненный экземпляр перейти нельзя — клиент покажет причину.

### Просмотр на телефоне

Запустите Vite с доступом из локальной сети:

```bash
npm run dev -- --host 0.0.0.0
```

Откройте `http://<IP-компьютера>:5173` на телефоне в той же сети. Файервол должен разрешить локальный доступ к порту 5173. Поддержаны обе ориентации; альбомная удобнее для мини-игр. Touch-цели не меньше 44 CSS px, учтены safe-area и системный жест уменьшения движения.

## Управление

**Компьютер**

- WASD / стрелки — движение;
- E — дверь, NPC, стол или место;
- мышь — прицел, левая кнопка — выбранное заклинание или снежок, если заклинание не выбрано;
- удержание правой кнопки мыши (ПКМ) — расчистка снежного тайла под курсором;
- B — книга заклинаний, I — инвентарь, M — меню, Esc — закрыть окно/меню.

**Телефон**

- левый стик — движение;
- правый стик — направление и бросок при отпускании;
- E — контекстное действие;
- кнопка снежка — бросок в выбранном направлении;
- удержание кнопки очистки — расчистка снега.

## Палочки и заклинания

- При первом входе выдаются учебная рябиновая палочка и два заклинания: «Свет» и «Снеговик».
- Книга содержит 52 заклинания с иконками и описаниями. Остальные 50 изучаются за галлеоны у десяти учителей в пяти биомах, по пять у каждого.
- В магазине доступны ещё четыре палочки. Скорость сокращает перезарядку, сила усиливает эффект и дальность толчка, длительность продлевает его. Автоматически активна самая дорогая купленная палочка.
- Выбор заклинания и применение работают с мышью и touch-управлением. Владение и выученные заклинания хранятся в серверном инвентаре; обучение и списание галлеонов атомарны и идемпотентны.
- Все эффекты без урона. «Толчок» перемещает другого персонажа с серверной проверкой коллизий, «Снеговик» строится на свободной уличной клетке, «Свет» следует за владельцем.

## Мини-игры и экономика

- **Гобстоуны:** пошаговая игра 1×1 с серверной физикой, таймером, reconnect и бесплатным реваншем.
- **Взрывающиеся письмена:** память на парах карт против NPC или второго игрока; скрытые карты не отправляются клиенту.
- **Задача волшебных шахмат:** четыре детерминированные тактические задачи с серверной проверкой ходов.

Взносы и фиксированные награды показаны до входа. Ставок, призового фонда, лутбоксов и обмена наград на деньги нет. Галлеоны покупаются в боевом режиме за голоса ВК внутри VK Mini App и не выводятся. Призовые билеты выдаются за игры и расчистку, обмениваются только на косметику. Повторные покупки, взносы, награды и платёжные callback идемпотентны.

## Проверки

```bash
# Клиент: типы, Vitest и production-сборка
npm run check --workspace client

# Сервер: unit/integration, включая изолированные временные PostgreSQL БД
dotnet test Hogsmeade.slnx --configuration Release

# Проверка актуальности миграций
dotnet ef migrations has-pending-model-changes \
  --project server/Hogsmeade.Server/Hogsmeade.Server.csproj

# Два реальных Chromium-клиента + PostgreSQL/Redis + Kestrel/Vite
npx playwright install chromium
npm run test:e2e

# Генератор нагрузки
npm run load:typecheck
npm run load:build
```

Для нагрузки с одного IP используется отдельный стендовый профиль, повышающий агрегированные Realtime IP-лимиты. Дополнительно введён HTTP rate limiting для `/api/auth/*`, `/api/economy/*` и `/api/payments/*` (скользящее окно по IP+account, отдельный лимит по IP для `/api/payments/callback/*`); при маркере `HOGSMEADE_LOAD_SERVER_PROFILE=single-ip-load-profile` (его выставляет `npm run load:server`) HTTP-лимиты автоматически ослабляются, если `RateLimiting__Enabled` явно не задан:

```bash
# Терминал 1
npm run load:server

# Терминал 2
npm run load:self-test -- --server http://localhost:8080
npm run load:stress -- --server http://localhost:8080
npm run load:soak -- --server http://localhost:8080 --run-id soak-60m
```

Команды и значения всех метрик описаны в `docs/load-testing.md`. Отчёты сохраняются в `load-tests/reports/`, браузерные screenshots — в `e2e/artifacts/screenshots/`. Фактические итоги и ограничения: `docs/verification.md`.

## Docker

```bash
docker compose --env-file .env -f deploy/compose.yaml --profile app up -d --build
```

Клиент: `http://localhost:5173`, API: `http://localhost:8080`. Миграции применяются отдельно командой `dotnet ef database update`. Локальный HTTP/WS и базовый `deploy/compose.yaml` предназначены **только для разработки**.

> **Важно:** `.env.example` содержит учебный пароль `hogsmeade_dev_password` и включает `DEV_AUTH_ENABLED=true` / `MOCK_PAYMENTS_ENABLED=true`. **Никогда не используйте `.env.example` или эти значения в production.**

## VK ID и голоса ВК

Реализованы OAuth 2.1 + PKCE для VK ID, проверка launch-подписи Mini App (обязательные `vk_user_id`, `vk_app_id`, `vk_ts`, `sign`), серверные `order_status_change`/`get_item`, проверка `sig`, exactly-once начисление и обработка возврата. Обычный standalone-браузер не предлагает покупку за голоса: этот сценарий работает через VK Mini App.

Без зарегистрированного приложения, секретов и модерации VK-функции выключены, а Mock не подтверждает боевой платёжный контур. Переменные `VK_*` задаются только в локальном `.env` или секрет-хранилище. Точная настройка и живой чек-лист: `docs/vk-integration.md`.

## Production-замечания

Используйте `ASPNETCORE_ENVIRONMENT=Production`, HTTPS/WSS reverse proxy с валидным сертификатом, надёжное секрет-хранилище и отдельные PostgreSQL/Redis. Настройте общие ключи ASP.NET Core Data Protection и распределённый кэш одноразовых OAuth state для нескольких реплик. При нескольких игровых узлах включите Redis World Catalog и sticky routing на владельца экземпляра. Не публикуйте `/metrics` без защиты.

### Доверенные прокси (`X-Forwarded-*`)

`UseForwardedHeaders` выполняется первым в конвейере (до WebSocket, аутентификации и rate limiting) и обрабатывает `X-Forwarded-For`, `X-Forwarded-Proto` и `X-Forwarded-Host` **только от доверенных прокси** (`loopback` плюс `ForwardedHeaders:KnownProxies` / `ForwardedHeaders:KnownNetworks`, `ForwardLimit=2` для цепочки Caddy → Nginx → Kestrel). Nginx (`client/nginx.conf`) передаёт `X-Forwarded-For`, `X-Forwarded-Proto` (сохраняя `https` от Caddy) и `X-Forwarded-Host` на `/api/` и `/ws`. Благодаря этому Origin проверки WSS/CSRF видят `https://<домен>`, а лимиты по IP — реальный IP клиента, а не адрес прокси. **Не очищайте списки `KnownProxies`/`KnownIPNetworks` и не публикуйте Kestrel напрямую в интернет**, иначе возможна подмена `X-Forwarded-*`.

### HTTP rate limiting и CSRF

- `RateLimiting__Enabled` (`true` по умолчанию), `RateLimiting__WindowSeconds` (`60`), `RateLimiting__AuthPermitLimit` (`30`), `RateLimiting__ApiPermitLimit` (`300`), `RateLimiting__PaymentCallbackPermitLimit` (`120`), `RateLimiting__IpCeilingMultiplier` (`4`). При превышении возвращается `429` с JSON `{ "error": "rate_limited", "message": ... }` и заголовком `Retry-After`. Используются встроенные `PartitionedRateLimiter` с автоматической очисткой неактивных партиций.
- Для нагрузочного стенда с одного IP задайте `RateLimiting__Enabled=false` (либо используйте `npm run load:server`, который выставляет маркер `single-ip-load-profile`).
- `POST /api/auth/logout` отклоняет cross-site запросы (`403`) по заголовкам `Sec-Fetch-Site` / `Origin`, что защищает от logout CSRF при `SameSite=None` в VK Mini App.

### HTTPS/WSS-профиль Caddy (`compose.tls.yaml`)

`deploy/compose.tls.yaml` по умолчанию включает `Production` и отключает `DevAuth`, `MockPayments` и `DevEconomy:GrantEnabled` (эти значения можно переопределить через `.env` для тестового/staging-сервера переменными `ASPNETCORE_ENVIRONMENT`, `DEV_AUTH_ENABLED`, `MOCK_PAYMENTS_ENABLED`, `DEV_ECONOMY_GRANT_ENABLED`), убирает публикацию портов `postgres`, `redis`, `server` и `client` на хост (`!reset []`) и требует непустой `POSTGRES_PASSWORD` через переменную окружения (`${POSTGRES_PASSWORD:?...}`); сервер дополнительно отказывается стартовать в Production с паролем `hogsmeade_dev_password`. Внимание: не публикуйте `Development`/`DevAuth` в открытый доступ без дополнительной защиты.

Укажите публичный DNS в `PUBLIC_DOMAIN`, стойкий `POSTGRES_PASSWORD` и production-секреты в локальном `.env` (не копируйте `.env.example`), затем:

```bash
docker compose --env-file .env \
  -f deploy/compose.yaml -f deploy/compose.tls.yaml \
  --profile app --profile tls config --quiet

docker compose --env-file .env \
  -f deploy/compose.yaml -f deploy/compose.tls.yaml \
  --profile app --profile tls up -d --build
```

Caddy слушает 80/443 и автоматически получает TLS-сертификат; наружу не публикуются порты приложений, PostgreSQL и Redis. DNS домена должен указывать на сервер, а CA — иметь доступ к нему для выдачи сертификата. Конфигурация Compose и `Caddyfile` проверены локально; получение реального сертификата и живой VK-контур требуют публичного домена и зарегистрированного приложения VK.

Архитектурные решения: `docs/adr/001-world-generation.md`, `002-instances.md`, `003-protocol.md`, `004-economy.md`.
