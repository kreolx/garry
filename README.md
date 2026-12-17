# Зимний Хогсмид

Фанатский многопользовательский 2D-прототип зимнего Хогсмида: общий процедурный мир, доступные дома и таверны, снежки, волшебные палочки, шуточные заклинания, заклинания урона и лечения, расчистка снега, магазин и три серверные мини-игры. Проект не связан официально с правообладателями вселенной Гарри Поттера. Игровая графика и звук создаются кодом; ресурсы из референсного видео, фильмов и коммерческих игр не используются.

## Стек и структура

- `client/` — TypeScript, Phaser 4, Vite, DOM-интерфейсы и touch-управление.
- `server/Hogsmeade.Server/` — модульный монолит ASP.NET Core на .NET 10: Auth, World, Realtime, Economy, Payments, MiniGames, Persistence.
- `server/Hogsmeade.Tests/` — unit и integration-тесты, включая PostgreSQL.
- `shared/proto/game.proto` — единый бинарный realtime-контракт; C# и TypeScript генерируются из него.
- `deploy/compose.yaml` — PostgreSQL 16, Redis 7.2 и опциональные контейнеры приложения.
- `deploy/edge/` — общий для нескольких проектов edge-прокси Caddy 2.10 (порты 80/443, `Caddyfile`, site-сниппеты и установка один раз на сервер); инструкция в `deploy/edge/README.md`.
- `e2e/` — Playwright с двумя независимыми браузерными контекстами и touch-эмуляцией.
- `load-tests/` — headless protocol-боты, stress и 60-минутный soak.
- `docs/` — план, ADR, протокол мини-игр, VK-интеграция, уведомления в VK и отчёты проверок.

Сервер симулирует мир с частотой 20 Гц и отправляет snapshots с частотой 10 Гц. Клиент отправляет намерения, а не позицию, баланс или результаты. Игровое кольцо состоит из четырёх чанков 64×64 тайла по 32 px: один городской, два лесных и развалины замка. Все игроки входят в городской чанк общего экземпляра без лимита вместимости; внешние дороги закольцованы. Снежный покров хранится дельтами. Деньги хранятся в целых единицах и меняются только через append-only ledger.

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

Для второго игрока откройте отдельный браузер или приватное окно и войдите другим именем. ID текущего экземпляра показан в HUD и в меню; введите его у друга в меню игры, чтобы присоединиться к тому же экземпляру. В заполненный экземпляр перейти нельзя — клиент покажет причину.

### Просмотр на телефоне

Запустите Vite с доступом из локальной сети:

```bash
npm run dev -- --host 0.0.0.0
```

Откройте `http://<IP-компьютера>:5173` на телефоне в той же сети. Файервол должен разрешить локальный доступ к порту 5173. Поддержаны обе ориентации; альбомная удобнее для мини-игр. Touch-цели не меньше 44 CSS px, учтены safe-area и системный жест уменьшения движения.

## Управление

**Компьютер**

- WASD / стрелки — движение;
- E — дверь, NPC, стол, место или вызов игрока на дуэль;
- мышь — прицел, левая кнопка — выбранное заклинание или снежок, если заклинание не выбрано;
- удержание правой кнопки мыши (ПКМ) — расчистка снежного тайла под курсором;
- B — книга заклинаний, I — инвентарь, M — меню, Esc — закрыть окно/меню.

**Телефон**

- левый стик — движение;
- правый стик — направление и бросок при отпускании;
- E — контекстное действие;
- кнопка снежка — бросок в выбранном направлении;
- удержание кнопки очистки — расчистка снега.

Отдельная кнопка `🗺️` в HUD открывает карту игрового кольца. Непосещённые чанки скрыты туманом войны; исследования сохраняются для аккаунта в браузере.

## Палочки и заклинания

- При первом входе выдаются учебная рябиновая палочка и два заклинания: «Свет» и «Снеговик».
- Книга содержит 71 заклинание с иконками и описаниями: 52 шуточных (включая два стартовых), 12 заклинаний урона и 7 заклинаний лечения.
- Все 15 профессоров пяти биомов находятся в городском чанке: десять исходных учителей обучают остальным 50 шуточным заклинаниям (по пять у каждого), а пять новых — 12 заклинаниям урона и 7 заклинаниям лечения. Обучение проходит рядом с подходящим профессором за 14–64 галлеона в зависимости от заклинания.
- В книге (клавиша B) есть фильтры «Шуточные заклинания» (по умолчанию), «Заклинания урона» и «Заклинания лечения».
- В магазине доступны ещё четыре палочки. Скорость сокращает перезарядку, сила усиливает эффект и дальность толчка, длительность продлевает его. Автоматически активна самая дорогая купленная палочка.
- Выбор заклинания и применение работают с мышью и touch-управлением. Владение и выученные заклинания хранятся в серверном инвентаре; обучение и списание галлеонов атомарны и идемпотентны.
- Шуточные эффекты и снежки не наносят урон. «Толчок» перемещает другого персонажа с серверной проверкой коллизий, «Снеговик» строится на свободной уличной клетке, «Свет» следует за владельцем.
- У каждого игрока есть здоровье (максимум 100); HUD показывает чип `❤ current/max` с testid `hud-health`. Заклинания урона уменьшают здоровье ближайшего другого игрока в пределах 96 px от точки применения, а лечащие восстанавливают его ближайшему другому игроку в том же радиусе или самому заклинателю, если рядом никого нет. Здоровье ограничено диапазоном `0..max`; смерти, возрождения и потери предметов нет.

## Дуэли

- Подойдите к другому стоящему игроку в том же экземпляре и интерьере на расстояние примерно 80 px: появится подсказка «Вызвать на дуэль: <имя>». Нажмите `E` на компьютере или кнопку контекстного действия на телефоне. Приглашение действует 30 секунд; приглашённый может принять его или отказаться без штрафов, а вызвавший получит уведомление об отказе.
- В начале дуэли здоровье обоих участников восстанавливается до максимума. Во время дуэли заклинания урона действуют только между дуэлянтами и не опускают здоровье ниже 1; когда у одного участника остаётся 1 HP, побеждает другой. Снежки остаются безобидными.
- Победитель получает 5 галлеонов на кошелёк (идемпотентно, через append-only ledger), +25 к мировому рейтингу дуэлянтов и одну победу; проигравшему добавляется одно поражение без изменения рейтинга. Начальный рейтинг — 1000. После дуэли здоровье обоих участников восстанавливается до 100.
- В меню игры (⚙️ / `M`) кнопка «🏆 Мировой рейтинг дуэлянтов» (`menu-leaderboard`) открывает рейтинг: топ-20 и собственное место. Рейтинги и статистика дуэлей хранятся в PostgreSQL в таблице `duel_ratings` (миграция `AddDuelRatings`) и сохраняются после перезапуска сервера. В режиме `Persistence:Provider=InMemory` / `Persistence:UseInMemory=true` они находятся в памяти процесса и сбрасываются при его перезапуске. Отключение участника отменяет дуэль без наград и изменений рейтинга, восстанавливает здоровье и отменяет ожидающие вызовы с его участием.

## Мини-игры и экономика

- **Гобстоуны:** пошаговая игра 1×1 с серверной физикой, таймером, reconnect и бесплатным реваншем.
- **Взрывающиеся письмена:** память на парах карт против NPC или второго игрока; скрытые карты не отправляются клиенту.
- **Задача волшебных шахмат:** четыре детерминированные тактические задачи с серверной проверкой ходов.

Взносы и фиксированные награды показаны до входа. Ставок, призового фонда, лутбоксов и обмена наград на деньги нет. Галлеоны покупаются в боевом режиме за голоса ВК внутри VK Mini App, а при прямом открытии игры вне VK — банковской картой через ЮKassa; галлеоны не выводятся. Призовые билеты выдаются за игры и расчистку, обмениваются только на косметику. Повторные покупки, взносы, награды и платёжные callback идемпотентны.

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

## VK ID, Яндекс ID и голоса ВК

Основной самостоятельный способ входа — Яндекс ID: при `yandexIdEnabled=true` на экране входа показывается кнопка «Войти через Яндекс ID» (`/api/auth/yandex/login?returnTo=/`), а никнейм берётся из логина Яндекса (`login`, запасной вариант — `display_name`, затем «Пользователь Яндекс {id}») и санитизируется до 64 символов. Вход настраивается секцией `YandexId` (`YANDEX_ID_ENABLED`, `YANDEX_ID_CLIENT_ID`, `YANDEX_ID_CLIENT_SECRET`, `YANDEX_ID_REDIRECT_URI`); callback-адрес для production — `https://garry.white-games.ru/api/auth/yandex/callback` и должен точно совпадать с Redirect URI в приложении Яндекс OAuth, локальный пример — в `.env.example`. Если Яндекс ID выключен, кнопка «Войти через VK ID» остаётся запасным вариантом; формы входа по логину/паролю и по телефону скрыты, а Dev Auth доступен только в Development.

Реализованы OAuth 2.1 + PKCE для VK ID, проверка launch-подписи Mini App (обязательные `vk_user_id`, `vk_app_id`, `vk_ts`, `sign`), серверные `order_status_change`/`get_item`, проверка `sig`, exactly-once начисление и обработка возврата. VK ID сохраняет OAuth-код и остаётся запасным способом входа, когда Яндекс ID недоступен; обычный standalone-браузер не предлагает покупку за голоса: этот сценарий работает через VK Mini App.

VK ID включён в конфигурации (`VK_ID_ENABLED=true`), но остаётся неактивным, пока не заданы `VK_ID_CLIENT_ID`, `VK_ID_SERVICE_TOKEN` и корректный `VK_ID_REDIRECT_URI`; без приложения, секретов и модерации остальные VK-функции и голоса выключены, а Mock не подтверждает боевой платёжный контур. Переменные `VK_*` и `YANDEX_ID_*` задаются только в локальном `.env` или секрет-хранилище. Точная настройка и живой чек-лист: `docs/vk-integration.md`.

## Уведомления в ВК

Админу могут приходить служебные сообщения о запуске сервера, успешных оплатах и возвратах в личные сообщения ВК. Сервер отправляет их через `messages.send` от имени сообщества; по умолчанию уведомления выключены (`VkNotify:Enabled=false`). Для включения задайте в локальном `.env`:

```dotenv
VK_NOTIFY_ENABLED=true
VK_NOTIFY_ACCESS_TOKEN=<ключ доступа сообщества с правом «Сообщения сообщества»>
VK_NOTIFY_PEER_ID=<ваш числовой VK user id>
VK_NOTIFY_ON_STARTUP=true
```

Чтобы получать личные сообщения, сначала напишите сообществу со своего аккаунта VK или разрешите ему сообщения. Для уведомлений в беседу используйте `VK_NOTIFY_PEER_ID=2000000000 + chat_id` (подставьте итоговое число без пробелов и знака `+`).

Эквивалентные настройки ASP.NET Core: `VkNotify__Enabled`, `VkNotify__AccessToken`, `VkNotify__PeerId`, `VkNotify__GroupId`, `VkNotify__ApiVersion`, `VkNotify__BaseUrl`, `VkNotify__NotifyOnStartup`. Ключ доступа храните только в локальном `.env`, user-secrets или секрет-хранилище, не коммитьте его. Полная настройка, ограничения и описание ошибок: `docs/vk-notifications.md`.

## ЮKassa (оплата вне VK)

Оплата галлеонов банковской картой через ЮKassa доступна только при прямом открытии игры (не внутри VK Mini App). Сервер создаёт платёж через API ЮKassa, а начисляет галлеоны ровно один раз только после проверки webhook-уведомления через API ЮKassa. По умолчанию интеграция выключена (`YooKassa:Enabled=false`).

Для включения задайте переменные в локальном `.env` или секрет-хранилище (не в `.env.example` и не в клиенте):

```dotenv
YOOKASSA_ENABLED=true
YOOKASSA_SHOP_ID=<shopId магазина>
YOOKASSA_SECRET_KEY=<секретный ключ>
YOOKASSA_RETURN_URL=https://<host>/
YOOKASSA_BASE_URL=https://api.yookassa.ru/v3
```

Эквивалентные настройки ASP.NET Core: `YooKassa__Enabled`, `YooKassa__ShopId`, `YooKassa__SecretKey`, `YooKassa__ReturnUrl`, `YooKassa__BaseUrl`. В кабинете ЮKassa укажите HTTP-уведомления на `https://<host>/api/payments/callback/yookassa` для событий `payment.succeeded`, `payment.canceled`, `refund.succeeded`. Настройка, API и непроверенные шаги: `docs/yookassa.md`.

## Вход по логину и паролю (аккаунты из БД)

Регистрации нет: парольные аккаунты (в первую очередь для модераторов ЮKassa) вручную добавляются в PostgreSQL с `provider='password'` и PBKDF2-хэшем пароля. SQL для вставки или обновления такого аккаунта генерирует `node scripts/add-password-user.mjs`, а применяется он через `psql`/`docker compose exec`. В командах Docker Compose читайте `POSTGRES_USER`/`POSTGRES_DB` внутри контейнера `postgres` (например, `sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"'`): `--env-file` не экспортирует `.env` в shell хоста. Контракт API, схема БД, миграция `AddPasswordAccounts` и заметки по безопасности — в `docs/password-auth.md`.

## Production-замечания

Используйте `ASPNETCORE_ENVIRONMENT=Production`, HTTPS/WSS reverse proxy с валидным сертификатом, надёжное секрет-хранилище и отдельные PostgreSQL/Redis. Ключи ASP.NET Core Data Protection должны быть общими и переживать пересоздание контейнеров: `deploy/compose.yaml` задаёт `DataProtection__UseRedis=true` и хранит ключи в персистентном volume Redis `redis-data` (AOF), поэтому cookie `hogsmeade_session` сохраняются после redeploy сервера. Вне Compose включите `DataProtection__UseRedis=true` с общим Redis либо задайте `DataProtection__KeysPath` на постоянный каталог (например, смонтированный volume); в обоих случаях ключи разделяются между репликами (имя приложения — `Hogsmeade`, ключ в Redis по умолчанию `hogsmeade:dataprotection:keys`). Без этих настроек используется локальное хранилище ключей по умолчанию — это подходит только для локальной разработки и тестов. Настройте также распределённый кэш одноразовых OAuth state для нескольких реплик. При нескольких игровых узлах включите Redis World Catalog и sticky routing на владельца экземпляра. Не публикуйте `/metrics` без защиты.

### Доверенные прокси (`X-Forwarded-*`)

`UseForwardedHeaders` выполняется первым в конвейере (до WebSocket, аутентификации и rate limiting) и обрабатывает `X-Forwarded-For`, `X-Forwarded-Proto` и `X-Forwarded-Host` **только от доверенных прокси** (`loopback` плюс `ForwardedHeaders:KnownProxies` / `ForwardedHeaders:KnownNetworks`, `ForwardLimit=2` для цепочки Caddy → Nginx → Kestrel). Nginx (`client/nginx.conf`) передаёт `X-Forwarded-For`, `X-Forwarded-Proto` (сохраняя `https` от Caddy) и `X-Forwarded-Host` на `/api/` и `/ws`. Благодаря этому Origin проверки WSS/CSRF видят `https://<домен>`, а лимиты по IP — реальный IP клиента, а не адрес прокси. **Не очищайте списки `KnownProxies`/`KnownIPNetworks` и не публикуйте Kestrel напрямую в интернет**, иначе возможна подмена `X-Forwarded-*`.

### HTTP rate limiting и CSRF

- `RateLimiting__Enabled` (`true` по умолчанию), `RateLimiting__WindowSeconds` (`60`), `RateLimiting__AuthPermitLimit` (`30`), `RateLimiting__ApiPermitLimit` (`300`), `RateLimiting__PaymentCallbackPermitLimit` (`120`), `RateLimiting__IpCeilingMultiplier` (`4`). При превышении возвращается `429` с JSON `{ "error": "rate_limited", "message": ... }` и заголовком `Retry-After`. Используются встроенные `PartitionedRateLimiter` с автоматической очисткой неактивных партиций.
- Для нагрузочного стенда с одного IP задайте `RateLimiting__Enabled=false` (либо используйте `npm run load:server`, который выставляет маркер `single-ip-load-profile`).
- `POST /api/auth/logout` отклоняет cross-site запросы (`403`) по заголовкам `Sec-Fetch-Site` / `Origin`, что защищает от logout CSRF при `SameSite=None` в VK Mini App.

### HTTPS/WSS-профиль и общий edge-прокси (`compose.tls.yaml`, `deploy/edge/`)

TLS-развёртывание разделено на общий edge-прокси и проект приложения. Общий edge (Caddy 2.10, Compose-проект `edge`) устанавливается один раз на сервер в `EDGE_DIR` (по умолчанию `/opt/edge`) скриптом `deploy/edge/setup-edge.sh`, владеет портами `80/443` и монтирует `/opt/edge/Caddyfile` и `/opt/edge/sites/*.caddy`. Edge создаёт внешнюю Docker-сеть `EDGE_NETWORK` (по умолчанию `edge`). `deploy/setup-server.sh` устанавливает общий edge автоматически после клонирования репозитория (переменные `COMPOSE_PROJECT_NAME`, `EDGE_DIR`, `EDGE_NETWORK`); при ручной установке на сервере из каталога репозитория под пользователем с доступом к Docker (например `deploy`) нужен `ACME_EMAIL`; переменные окружения передаются через `env` после `sudo -u`, иначе они теряются при `env_reset`:

```bash
sudo mkdir -p /opt/edge && sudo chown deploy:deploy /opt/edge
sudo -u deploy env ACME_EMAIL=admin@example.com EDGE_DIR=/opt/edge bash deploy/edge/setup-edge.sh
```

`deploy/compose.tls.yaml` по умолчанию включает `Production` и отключает `DevAuth`, `MockPayments` и `DevEconomy:GrantEnabled` (эти значения можно переопределить через `.env` для тестового/staging-сервера переменными `ASPNETCORE_ENVIRONMENT`, `DEV_AUTH_ENABLED`, `MOCK_PAYMENTS_ENABLED`, `DEV_ECONOMY_GRANT_ENABLED`), убирает публикацию портов `postgres`, `redis`, `server` и `client` на хост (`!reset []`) и требует непустой `POSTGRES_PASSWORD` через переменную окружения (`${POSTGRES_PASSWORD:?...}`); сервер дополнительно отказывается стартовать в Production с паролем `hogsmeade_dev_password`. Проектного контейнера `caddy` в `compose.tls.yaml` больше нет: TLS завершается на общем edge, а клиент на TLS-профиле подключается к внешней сети `edge` с уникальным алиасом `<COMPOSE_PROJECT_NAME>-client`. `deploy/deploy.sh` генерирует site-сниппет `/opt/edge/sites/<COMPOSE_PROJECT_NAME>.caddy` и перезагружает Caddy. Внимание: не публикуйте `Development`/`DevAuth` в открытый доступ без дополнительной защиты.

Укажите публичный DNS в `PUBLIC_DOMAIN`, стойкий `POSTGRES_PASSWORD` и production-секреты в локальном `.env` (не копируйте `.env.example`), задайте уникальный `COMPOSE_PROJECT_NAME` (по умолчанию `hogsmeade`; он определяет имена контейнеров, сеть `<name>_default`, volume и файл `/opt/edge/sites/<name>.caddy`), затем:

```bash
docker compose --env-file .env \
  -f deploy/compose.yaml -f deploy/compose.tls.yaml \
  --profile app config --quiet

docker compose --env-file .env \
  -f deploy/compose.yaml -f deploy/compose.tls.yaml \
  --profile app up -d --build
```

Общий Caddy слушает 80/443 и автоматически получает TLS-сертификат; наружу не публикуются порты приложений, PostgreSQL и Redis. DNS домена должен указывать на сервер, а CA — иметь доступ к нему для выдачи сертификата. Проверяйте конфигурацию Compose (`config --quiet`) и общий `deploy/edge/Caddyfile` (`caddy validate`) локально до выкладки; получение реального сертификата и живой VK-контур требуют публичного домена и зарегистрированного приложения VK. `deploy/migrate.sh` использует сеть `<COMPOSE_PROJECT_NAME>_default`. При деплое через GitHub Actions каталог проекта на сервере задаётся необязательным секретом `DEPLOY_APP_DIR` (по умолчанию `/opt/hogsmeade`).

`APEX_DOMAIN` (например `white-games.ru`) создаёт блок редиректа на `PUBLIC_DOMAIN` только если переменная задана и отличается от `PUBLIC_DOMAIN`; задавать `APEX_DOMAIN` должен только один проект на сервере.

Чтобы разместить на том же сервере другой проект, не нужно менять конфигурацию или файлы Хогсмида: задайте новому проекту уникальный `COMPOSE_PROJECT_NAME`, подключите его контейнер к внешней сети `edge` со своим уникальным алиасом, сгенерируйте отдельный `/opt/edge/sites/<project>.caddy` и перезагрузите Caddy. Подробности — в `deploy/edge/README.md`.

Архитектурные решения: `docs/adr/001-world-generation.md`, `002-instances.md`, `003-protocol.md`, `004-economy.md`.
