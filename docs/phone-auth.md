# Вход по номеру телефона (OTP), редактирование ника и модерация

**Дата проверки документации и кода:** 2026-12-16.
**Статус:** серверная и клиентская логика входа по номеру телефона (OTP через p1sms), встроенной SVG-капчи, лимитов SMS, редактирования ника и фильтра запрещённых слов **реализованы и покрыты автоматическими тестами** (fake `HttpMessageHandler` / `TestServer`), но по умолчанию **выключены** (`PhoneAuth:Enabled=false`) и **не проверены на реальном внешнем контуре p1sms** — для этого нужно добавить API-ключ p1sms и отправить реальную SMS.

> **Актуально на 2026-12-16:** UI входа по номеру телефона и SVG-капчи **удалён с экрана входа** и заменён входом через **VK ID** (кнопка «Войти через VK ID»; при необходимости рядом показываются форма логина/пароля и Dev Auth). Серверные телефонные эндпоинты и OTP-логика остаются в коде, но по умолчанию выключены (`PhoneAuth:Enabled=false`, `PHONE_AUTH_ENABLED=false`) и в клиентском UI не отображаются; флаг `phoneAuthEnabled` клиент игнорирует. Описание ниже относится к серверной части, API и тестам, сохранённым в репозитории.

> Фанатский некоммерческий прототип. В репозитории нет реальных секретов p1sms и не логируются коды, телефоны или ключи. Реальные SMS в тестах не отправлялись: HTTP-вызовы p1sms подменены fake-обработчиком.

---

## 1. Что реализовано

### 1.1. Вход по телефону (OTP)

- Отдельный провайдер аккаунта: `Provider="phone"`, `ExternalId` — нормализованный 11-значный номер телефона (например `79991234567`).
- Отправка SMS через p1sms: `POST https://admin.p1sms.ru/apiSms/create` с JSON:
  ```json
  {
    "apiKey": "<P1Sms:ApiKey>",
    "sms": [
      {
        "channel": "digit",
        "phone": "79991234567",
        "text": "<текст с кодом>"
      }
    ]
  }
  ```
  Ответ считается успешным только при `status=success` (и наличии `data`). Любой не-2xx ответ, ответ без `status=success` или без `data` трактуется как ошибка провайдера → `502 sms_unavailable`. Конкретные коды ошибок p1sms не угадываются и не разбираются.
- После успешной проверки кода сервер выдаёт существующую cookie-сессию `hogsmeade_session` (`HttpOnly`) и возвращает `{ "accountId", "displayName" }`.
- VK ID OAuth и VK Mini App уже существовали и остаются без изменений; вход по телефону — дополнительный способ.

### 1.2. Встроенная капча

- Перед каждой отправкой SMS обязательна встроенная SVG-капча (дополнительные внешние сервисы и ключи не нужны).
- `GET /api/auth/phone/captcha` создаёт одноразовое задание: возвращает `{ captchaId, image, expiresInSeconds }`. `image` — SVG-изображение, сам ответ в JSON **не раскрывается**.
- TTL капчи — `Captcha:TtlSeconds` (по умолчанию 300 с), длина кода — `Captcha:CodeLength` (5), максимум активных заданий — `Captcha:MaxChallenges` (10000), одноразовое использование (повторная проверка того же `captchaId` отклоняется).

### 1.3. Безопасность и лимиты

- Капча требуется перед каждой отправкой кода.
- Повторная отправка: cooldown `PhoneAuth:ResendCooldownSeconds` (60 с).
- Лимиты выдачи кодов: `PhoneAuth:MaxCodesPerPhone` (5 на телефон) и `PhoneAuth:MaxCodesPerIp` (10 на IP) за окно `PhoneAuth:RateWindowMinutes` (60 мин).
- Время жизни кода: `PhoneAuth:CodeTtlSeconds` (300 с = 5 мин), длина `PhoneAuth:CodeLength` (6 цифр).
- На один телефон активно только одно последнее SMS-код (повторная отправка заменяет предыдущий код).
- Проверка кода: не более `PhoneAuth:MaxVerifyAttempts` (5) попыток на код; после исчерпания — `too_many_attempts`.
- Код хранится только в виде хэша; сравнение выполняется за постоянное время (`CryptographicOperations.FixedTimeEquals`).
- Секреты (`P1Sms:ApiKey`), коды из SMS, телефоны и ответы капчи **не логируются** и не возвращаются клиенту.

### 1.4. Редактирование ника и модерация

- `PUT /api/auth/profile` (только для аутентифицированных) обновляет `displayName` у аккаунта для **всех** провайдеров (VK ID, VK Mini App, dev, phone), перевыпускает cookie сессии и возвращает обновлённый `{ accountId, displayName }`.
- Серверная нормализация ника: обрезка пробелов по краям, схлопывание внутренних пробелов, удаление управляющих символов и символов нулевой ширины, максимум 64 символа.
- Фильтр запрещённых слов: нормализует регистр, `ё → е`, латиницу/кириллицу с визуально совпадающими глифами (homoglyphs), leetspeak-цифры (`0→o`, `1→i`, `3→e` и т.п.), разделители/пробелы/zero-width-символы, а также транслитерации.

---

## 2. API

Все ответы — JSON. Ошибки имеют вид `{ "error": "<код>", "message": "<текст>" }` (для части ошибок добавляются поля, см. ниже).

### `GET /api/auth/config` (публичный)

Дополнительно к существующим полям возвращает:

```json
{
  "vkIdEnabled": false,
  "vkMiniAppEnabled": false,
  "devAuthEnabled": true,
  "phoneAuthEnabled": false,
  "captchaRequired": false
}
```

`captchaRequired` равен `phoneAuthEnabled`: `true` только когда вход по телефону включён и настроен (`PhoneAuth:Enabled=true` и задан `P1Sms:ApiKey`). Если `PhoneAuth:Enabled=false` или `P1Sms:ApiKey` пуст, `phoneAuthEnabled=false`, `captchaRequired=false`, а все телефонные эндпоинты отвечают `404`.

### `GET /api/auth/phone/captcha`

Ответ `200`:

```json
{
  "captchaId": "9f1c...",
  "image": "data:image/svg+xml;base64,...",
  "expiresInSeconds": 300
}
```

### `POST /api/auth/phone/send-code`

Запрос:

```json
{ "phone": "+7 999 123-45-67", "captchaId": "9f1c...", "captchaAnswer": "AB12C" }
```

Ответ `200` — код отправлен.

Ошибки:
- `400` `invalid_phone` — некорректный номер;
- `400` `invalid_captcha` — неверная/просроченная/повторно использованная капча;
- `429` `sms_rate_limited` — сработал cooldown или лимит по телефону/IP;
- `502` `sms_unavailable` — ошибка провайдера p1sms (не-2xx, `status != success`, нет `data`, сетевой сбой).

### `POST /api/auth/phone/verify`

Запрос:

```json
{ "phone": "+7 999 123-45-67", "code": "123456" }
```

Ответ `200`: выставляет cookie `hogsmeade_session` и возвращает:

```json
{ "accountId": "00000000-0000-0000-0000-000000000000", "displayName": "Игрок" }
```

Ошибки:
- `400` `invalid_phone` — некорректный номер;
- `400` `invalid_code` — неверный код (в ответе есть `attemptsRemaining`);
- `400` `code_expired` — код истёк или отсутствует активный код;
- `429` `too_many_attempts` — исчерпаны попытки проверки кода (ответ содержит заголовок `Retry-After` и поле `retryAfterSeconds`).

### `PUT /api/auth/profile` (требует сессии)

Эндпоинт подчиняется существующей проверке Origin для изменяющих состояние запросов (ожидается same-origin); без активной сессии возвращается `401`.

Запрос:

```json
{ "displayName": "Новый ник" }
```

Ответ `200` (cookie сессии перевыпускается):

```json
{ "accountId": "00000000-0000-0000-0000-000000000000", "displayName": "Новый ник" }
```

Ошибки:
- `400` `invalid_nickname` — пустой/слишком длинный/некорректный ник после нормализации;
- `400` `forbidden_nickname` — ник содержит запрещённое слово.

---

## 3. Модерация ников: что учтено и ограничения

Реализованный фильтр — **базовая кодовая линия защиты** на стороне сервера:

- нормализация: trim, схлопывание пробелов, удаление управляющих и zero-width символов, лимит 64 символа;
- приведение регистра, замена `ё → е`;
- схлопывание латиницы/кириллицы с одинаковыми глифами (`a/а`, `e/е`, `o/о`, `p/р`, `c/с`, `x/х` и т.д.);
- замена leetspeak-цифр и удаление разделителей/пробелов/спецсимволов перед проверкой;
- проверка по основам (стемам) и транслитерациям запрещённых слов.

**Ограничения:**
- проверка по подстрокам/основам может давать ложные срабатывания на невинных словах;
- редкие транслитерации, контекстные оскорбления и мат, отсутствующий в списке, могут пройти;
- список слов зашит в коде как baseline и не настраивается через конфиг.

Для production с публичным трафиком рекомендуется более сильная модерация: внешний moderation API, настраиваемый список слов (конфиг/БД) и/или ручная модерация жалоб.

---

## 4. Как включить

1. Скопируйте `.env.example` в `.env` (`.env` в `.gitignore`) и задайте:
   ```dotenv
   PHONE_AUTH_ENABLED=true
   P1SMS_API_KEY=<ключ из личного кабинета p1sms>
   P1SMS_CHANNEL=digit
   # при необходимости переопределите лимиты:
   # PhoneAuth__CodeTtlSeconds=300
   # PhoneAuth__ResendCooldownSeconds=60
   # PhoneAuth__MaxVerifyAttempts=5
   # PhoneAuth__MaxCodesPerPhone=5
   # PhoneAuth__MaxCodesPerIp=10
   # PhoneAuth__RateWindowMinutes=60
   ```
   Ключ p1sms храните только в локальном `.env` или user-secrets; **не коммитьте** реальное значение.
2. Docker Compose (`deploy/compose.yaml`) передаёт в контейнер `server`: `PhoneAuth__Enabled`, `P1Sms__ApiKey`, `P1Sms__Channel`, `P1Sms__BaseUrl` из переменных `PHONE_AUTH_ENABLED`, `P1SMS_API_KEY`, `P1SMS_CHANNEL`, `P1SMS_BASE_URL`.
3. При прямом запуске `dotnet` используйте имена с двойным подчёркиванием: `PhoneAuth__Enabled`, `P1Sms__ApiKey`, `P1Sms__Channel`, `P1Sms__BaseUrl`.
4. Перезапустите сервер.
5. Если `PHONE_AUTH_ENABLED=false` или `P1SMS_API_KEY` пуст: `/api/auth/config` вернёт `phoneAuthEnabled=false` и `captchaRequired=false`, а телефонные эндпоинты — `404`.

---

## 5. Проверка

Команды для последующей проверки:

```bash
dotnet test Hogsmeade.slnx --configuration Release
npm run check --workspace client
docker compose --env-file .env.example -f deploy/compose.yaml config --quiet
```

---

## 6. Что не проверено (живой smoke-тест)

Реальный внешний контур p1sms **не проверялся**: требуется добавить настоящий `P1SMS_API_KEY`, включить `PHONE_AUTH_ENABLED=true`, отправить реальную SMS на тестовый номер и убедиться, что:

1. `GET /api/auth/phone/captcha` отдаёт SVG и капча принимается;
2. `POST /api/auth/phone/send-code` возвращает `200`, SMS приходит, а при неверном/просроченном ключе или сбое p1sms — `502 sms_unavailable`;
3. `POST /api/auth/phone/verify` с правильным кодом выдаёт `hogsmeade_session` и аккаунт `Provider="phone"`, повторный вход в тот же номер даёт тот же `accountId`;
4. срабатывают cooldown и лимиты (`429 sms_rate_limited`), после 5 неверных попыток — `too_many_attempts`;
5. `PUT /api/auth/profile` меняет ник для всех провайдеров и отклоняет запрещённые ники.
