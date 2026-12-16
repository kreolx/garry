# Вход по логину и паролю (аккаунты из PostgreSQL)

**Дата проверки документации и кода:** 2026-12-16.
**Статус:** серверная логика входа по логину и паролю, EF-миграция `AddPasswordAccounts` и административный скрипт генерации SQL **реализованы**; аккаунты создаются только вручную администратором в PostgreSQL. Форма входа по логину и паролю **удалена с экрана входа**: клиентский UI игнорирует `passwordAuthEnabled` (на экране входа остаётся только VK ID). Серверный endpoint API сохранён в коде (`PasswordAuth:Enabled=true` по умолчанию) и предназначен только для административного/API-использования.

> Регистрации нет: пользователь не может создать парольный аккаунт через API или интерфейс. Вход работает только при наличии строки в таблице `accounts` с `provider = 'password'`. Автосоздание аккаунта при входе не выполняется. Механизм предназначен для служебных аккаунтов, в первую очередь модераторов ЮKassa.

---

## 1. Как устроен вход

1. Администратор создаёт (или обновляет) строку аккаунта в PostgreSQL: `provider = 'password'`, `external_id` — нормализованный логин, `password_hash` — PBKDF2-хэш пароля.
2. Клиент отправляет `POST /api/auth/password/login` с JSON `{ "login": "...", "password": "..." }`.
3. Сервер нормализует логин так же, как административный скрипт: `trim` + приведение к нижнему регистру (`ToLowerInvariant`). Допустимая длина — от 1 до 128 символов, без пробельных и управляющих символов.
4. Сервер ищет аккаунт с `provider = 'password'` и `external_id = нормализованный логин` и проверяет пароль по `password_hash`.
5. При успехе выставляется существующая cookie сессии `hogsmeade_session` (`HttpOnly`, такое же 7-дневное скользящее окно, как у остальных провайдеров), обновляется `last_login_at_utc`, возвращается `{ "accountId": "...", "displayName": "..." }`.
6. `GET /api/auth/session` для такой сессии возвращает `provider: "password"`.
7. `PUT /api/auth/profile` позволяет сменить `displayName` (как и для других провайдеров); смена пароля выполняется только через БД администратором.

---

## 2. API

Все ответы — JSON; ошибки имеют вид `{ "error": "<код>", "message": "<текст>" }`.

### `GET /api/auth/config`

Возвращает существующие поля плюс:

```json
{
  "passwordAuthEnabled": true
}
```

`passwordAuthEnabled` управляется настройкой `PasswordAuth:Enabled` (по умолчанию `true`). При `PasswordAuth:Enabled=false` поле равно `false`, а `POST /api/auth/password/login` отвечает `404`.

### `POST /api/auth/password/login`

Запрос:

```json
{ "login": "moderator1", "password": "<пароль>" }
```

Ответ `200` (выставляет cookie `hogsmeade_session`):

```json
{ "accountId": "00000000-0000-0000-0000-000000000000", "displayName": "Модератор ЮKassa" }
```

Ошибки:

- `401` — `{ "error": "invalid_credentials", "message": "Неверный логин или пароль." }`: неизвестный логин, неверный пароль или некорректный ввод. Ответ одинаков для всех случаев, чтобы не раскрывать существование аккаунта (no account enumeration).
- `404` — провайдер выключен (`PasswordAuth:Enabled=false`).
- `429` — сработал существующий HTTP rate limiting для `/api/auth/*` (`{ "error": "rate_limited", ... }` с заголовком `Retry-After`).

### `GET /api/auth/session`

Возвращает данные текущей сессии, включая `provider: "password"` для парольных аккаунтов.

---

## 3. Схема БД

Миграция `AddPasswordAccounts` добавляет в `accounts` новую nullable-колонку:

```sql
password_hash varchar(512) NULL
```

Формат `password_hash`:

```text
pbkdf2-sha256$210000$<base64 16-байтной соли>$<base64 32-байтного хэша>
```

- PBKDF2-HMAC-SHA256, `210000` итераций, пароль в UTF-8;
- стандартный Base64 (`Convert.ToBase64String` / `Buffer.toString('base64')`);
- в C#: `Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, 210000, SHA256, 32)`.

Строка парольного аккаунта:

| Колонка | Значение |
| --- | --- |
| `id` | `uuid` (генерируется через `gen_random_uuid()`) |
| `provider` | `'password'` |
| `external_id` | нормализованный логин: `trim` + нижний регистр, 1..128 символов, без пробелов и управляющих символов |
| `display_name` | отображаемое имя, до 64 символов |
| `password_hash` | PBKDF2-хэш в формате выше |
| `created_at_utc` | время создания (UTC) |
| `last_login_at_utc` | время последнего входа (nullable) |
| `settings_json` | JSON, по умолчанию `'{}'` |
| `equipped_cosmetics_json` | JSON, по умолчанию `'{}'` |

Уникальность пары `(provider, external_id)` используется для `ON CONFLICT` при обновлении существующего аккаунта.

---

## 4. Добавление и обновление пользователей

### 4.1. Применить миграцию

Локально / напрямую через EF Core:

```bash
dotnet ef database update --project server/Hogsmeade.Server/Hogsmeade.Server.csproj
```

Для Docker Compose:

```bash
bash deploy/migrate.sh
```

### 4.2. Сгенерировать SQL скриптом

```bash
node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" "strong-password"
```

Пароль можно не передавать аргументом (чтобы он не попал в историю shell), а прочитать из stdin через `-` или без третьего аргумента:

```bash
node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" - < password.txt
# или
node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" < password.txt
```

Из stdin удаляется только один завершающий перевод строки (`\n` или `\r\n`). Логин нормализуется так же, как на сервере (`trim` + `toLowerCase`), одиночные кавычки в SQL-литералах удваиваются. Скрипт печатает в stdout одну SQL-инструкцию:

```sql
INSERT INTO accounts (id, provider, external_id, display_name, created_at_utc, password_hash)
VALUES (gen_random_uuid(), 'password', '<логин>', '<display_name>', now(), '<hash>')
ON CONFLICT (provider, external_id) DO UPDATE
SET display_name = EXCLUDED.display_name, password_hash = EXCLUDED.password_hash;
```

Пароль и хэш не выводятся в stderr. При отсутствии аргументов или ошибке валидации скрипт печатает сообщение/usage в stderr и завершается с кодом `1`.

### 4.3. Выполнить SQL в PostgreSQL

Локально через `psql` (параметры подключения — из локальной конфигурации; переменные `POSTGRES_USER`, `POSTGRES_PASSWORD` и `POSTGRES_DB` из `.env` должны быть экспортированы в текущий shell, например: `set -a; . ./.env; set +a`):

```bash
node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" - < password.txt > moderator1.sql
psql "postgresql://$POSTGRES_USER:$POSTGRES_PASSWORD@localhost:5432/$POSTGRES_DB" -f moderator1.sql
rm moderator1.sql
```

Через Docker Compose (проект `postgres` из `deploy/compose.yaml`): переменные `POSTGRES_USER` и `POSTGRES_DB` подставляются внутри контейнера из его окружения, поэтому экспортировать `.env` в shell не нужно:

```bash
docker compose --env-file .env -f deploy/compose.yaml exec -T postgres \
  sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < moderator1.sql
```

Проще всего передать SQL в `psql` по конвейеру, не сохраняя файл:

```bash
node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" - < password.txt \
  | docker compose --env-file .env -f deploy/compose.yaml exec -T postgres \
      sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"'
```

`--env-file .env` подставляет значения при запуске Compose (в интерполяцию compose-файла), но не экспортирует переменные из `.env` в вызывающий shell. Поэтому форма с `sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"'` предпочтительна: `psql` берёт `POSTGRES_USER` и `POSTGRES_DB` из окружения самого контейнера `postgres`. Если же выполнять `psql -U "$POSTGRES_USER" -d "$POSTGRES_DB"` напрямую в shell хоста, сначала экспортируйте `.env` (`set -a; . ./.env; set +a`) или подставьте значения из `.env` вручную — иначе переменные раскроются в пустые строки, `psql` возьмёт имя роли по OS-пользователю (например, `root`) и завершится ошибкой `role "root" does not exist`.

### 4.4. Ручной INSERT (пример)

Если нужно вставить строку вручную (например, из миграционной выгрузки), используйте тот же формат; хэш должен быть сгенерирован скриптом или совместимым кодом:

```sql
INSERT INTO accounts (id, provider, external_id, display_name, created_at_utc, password_hash)
VALUES (
  gen_random_uuid(),
  'password',
  'moderator1',
  'Модератор ЮKassa',
  now(),
  'pbkdf2-sha256$210000$<base64-соль>$<base64-хэш>'
)
ON CONFLICT (provider, external_id) DO UPDATE
SET display_name = EXCLUDED.display_name, password_hash = EXCLUDED.password_hash;
```

### 4.5. Изменение логина, имени и пароля

- **Логин** хранится в `external_id` в нормализованном виде (`trim` + нижний регистр): `Moderator1 ` и `moderator1` — один и тот же логин. Смена логина — обновление `external_id` в БД администратором.
- **Отображаемое имя** можно изменить в БД (`UPDATE accounts SET display_name = '...' WHERE provider = 'password' AND external_id = 'moderator1';`) или через профиль (`PUT /api/auth/profile`) под сессией этого аккаунта. Ограничение — до 64 символов.
- **Смена пароля** — повторный запуск `scripts/add-password-user.mjs` с тем же логином: `ON CONFLICT (provider, external_id) DO UPDATE` перезапишет `password_hash` и `display_name`. Также можно выполнить `UPDATE accounts SET password_hash = '<новый хэш>' WHERE provider = 'password' AND external_id = 'moderator1';`. Существующие сессии при этом не отзываются автоматически — при необходимости смените секрет подписи сессии или истеките сессии другим способом.
- **Удаление аккаунта** — `DELETE FROM accounts WHERE provider = 'password' AND external_id = 'moderator1';` (учитывайте связанные данные, если они есть).

---

## 5. Безопасность

- Пароли не хранятся в открытом виде: только PBKDF2-HMAC-SHA256, `210000` итераций, случайная 16-байтная соль на каждый пароль, 32-байтный хэш. Сравнение хэша на сервере выполняется безопасно (fixed-time).
- Ошибка входа всегда возвращает общий `401 invalid_credentials` с сообщением «Неверный логин или пароль.» — неизвестный логин, неверный пароль и некорректный ввод неразличимы снаружи.
- `POST /api/auth/password/login` подчиняется существующему HTTP rate limiting для `/api/auth/*` (по IP+account / IP, см. `README.md` и `docs/verification.md`).
- Регистрация отсутствует, автосоздание аккаунтов при входе отсутствует.
- Скрипт `scripts/add-password-user.mjs` предназначен только для ручного административного использования. Не коммитьте пароли, `password.txt`, SQL-файлы с хэшами и `.env` в репозиторий; предпочитайте передачу пароля через stdin и очищайте историю shell, если пароль всё же вводился аргументом (например, в bash `history -d` / `unset HISTFILE` или отключённая запись истории).
- Ограничьте доступ к БД и к запуску скрипта администраторами; в production используйте отдельные учётные записи и секрет-хранилище для строки подключения.
- Если `PasswordAuth:Enabled=false`, парольный вход полностью отключён (`404`), даже при наличии строк в БД.
- В Docker Compose ключи ASP.NET Core Data Protection хранятся в Redis (`DataProtection__UseRedis=true`, volume `redis-data`), поэтому парольные сессии (`hogsmeade_session`, 7-дневное скользящее окно) переживают redeploy сервиса.

---

## 6. Конфигурация

| Настройка ASP.NET Core | Переменная окружения | По умолчанию | Назначение |
| --- | --- | --- | --- |
| `PasswordAuth:Enabled` | `PasswordAuth__Enabled` | `true` | Включает `POST /api/auth/password/login` и `passwordAuthEnabled` в `/api/auth/config` |

Чтобы отключить парольный вход, задайте `PasswordAuth__Enabled=false` (или `PasswordAuth:Enabled=false` в конфигурации) и перезапустите сервер.

---

## 7. Проверка

```bash
# Серверные и интеграционные тесты (включая PostgreSQL)
dotnet test Hogsmeade.slnx --configuration Release

# Клиент: типы, Vitest и production-сборка
npm run check --workspace client

# Актуальность миграций
dotnet ef migrations has-pending-model-changes \
  --project server/Hogsmeade.Server/Hogsmeade.Server.csproj
```

Локальный smoke-тест API после применения миграции и добавления пользователя:

```bash
# 1. Конфигурация: passwordAuthEnabled=true
curl -i http://localhost:8080/api/auth/config

# 2. Вход: 200, cookie hogsmeade_session в Set-Cookie, тело { accountId, displayName }
curl -i -c cookies.txt \
  -H "Content-Type: application/json" \
  -d '{"login":"moderator1","password":"<пароль>"}' \
  http://localhost:8080/api/auth/password/login

# 3. Сессия: provider = "password"
curl -i -b cookies.txt http://localhost:8080/api/auth/session

# 4. Неверный пароль / несуществующий логин: 401 invalid_credentials
curl -i -H "Content-Type: application/json" \
  -d '{"login":"moderator1","password":"wrong"}' \
  http://localhost:8080/api/auth/password/login
```

Проверка генератора SQL без БД:

```bash
node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" "test-password"
# или через stdin
printf 'test-password\n' | node scripts/add-password-user.mjs moderator1 "Модератор ЮKassa" -
```
