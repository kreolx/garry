# Оплата галлеонов через ЮKassa (вне VK)

**Дата проверки документации и кода:** 2026-12-16.
**Статус:** серверная и клиентская логика оплаты через ЮKassa **реализованы и покрыты автоматическими тестами** (fake `HttpMessageHandler` / `TestServer`), но по умолчанию **выключены** (`YooKassa:Enabled=false`) и **не проверены на реальном внешнем контуре ЮKassa** — для этого нужны тестовый магазин, `ShopId`/`SecretKey` и живой smoke-тест.

> Фанатский некоммерческий прототип. В репозитории нет реальных секретов ЮKassa; секреты не хранятся на клиенте и не пишутся в логи. Реальные платежи и реальные webhook-уведомления в тестах не вызывались.

---

## 1. Краткие выводы

1. **Оплата картой только при прямом открытии игры.** ЮKassa доступна в standalone-браузере (вне VK Mini App). Для сессии с claim `provider="vk_mini_app"` сервер отклоняет создание заказа с HTTP `403`. Клиент показывает кнопку оплаты через ЮKassa только вне запуска VK Mini App; внутри VK Mini App предлагаются только голоса ВК.
2. **Поток оплаты:** клиент создаёт заказ `POST /api/payments/orders` с `provider="yookassa"` → сервер создаёт платёж в ЮKassa `POST https://api.yookassa.ru/v3/payments` (Basic auth `ShopId:SecretKey`, `Idempotence-Key`, сумма в `RUB`, `capture: true`, `confirmation.type="redirect"` с `return_url`, `metadata.order_id`) → возвращает `confirmationUrl` → клиент перенаправляет браузер на страницу ЮKassa. После оплаты ЮKassa возвращает пользователя на `ReturnUrl`, настроенный на сервере.
3. **Начисление только после проверки сервером.** ЮKassa присылает webhook `POST /api/payments/callback/yookassa`; сервер **не доверяет телу уведомления** и проверяет платёж запросом `GET https://api.yookassa.ru/v3/payments/{id}` (статус, `paid`, сумма, валюта, `metadata.order_id`). Галлеоны начисляются ровно один раз через ledger.
4. **Обрабатываемые события:** `payment.succeeded`, `payment.canceled`, `refund.succeeded` (поддерживаются только полные возвраты). Повторные уведомления идемпотентны.
5. **Идемпотентность создания заказа.** Клиент передаёт `Idempotency-Key`; повторный запрос с тем же ключом возвращает тот же заказ и сохранённый `confirmationUrl`.

---

## 2. API

Все ответы — JSON; ошибки имеют вид `{ "error": "<код>", "message": "<текст>" }`.

### `GET /api/payments/capabilities`

```json
{
  "vkVotesEnabled": false,
  "vkVotesRequiresMiniApp": true,
  "yookassaEnabled": false,
  "yookassaRequiresStandalone": true
}
```

`yookassaEnabled=true` только при полной валидной конфигурации (`YooKassa:Enabled=true`, заданы `ShopId`, `SecretKey`, HTTPS `ReturnUrl`). `yookassaRequiresStandalone=true` означает, что оплата доступна только при прямом открытии игры.

### `POST /api/payments/orders`

Тело: `{ "packageId": "galleons_100", "idempotencyKey": "...", "provider": "yookassa" }`, заголовок `Idempotency-Key`.

Ответ `200`: объект заказа, при создании или повторе содержит `confirmationUrl` — абсолютную ссылку на страницу оплаты ЮKassa.

Возможные ошибки:

- `403` — сессия VK Mini App (claim `provider="vk_mini_app"`), оплата через ЮKassa внутри VK запрещена;
- `503` — провайдер выключен или не настроен;
- `400` / `409` — валидация пакета или конфликт ключа идемпотентности;
- `401` — сессия истекла.

### `GET /api/payments/orders/{orderId}`

Возвращает текущий статус заказа (`pending`, `completed`, `failed`, `cancelled`, `refunded`). Клиент использует его для панели «Текущий заказ» и кнопки «Обновить статус» (без polling).

### `POST /api/payments/callback/yookassa`

Webhook ЮKassa. Сервер проверяет уведомление через API ЮKassa и применяет результат к заказу/кошельку идемпотентно.

---

## 3. Клиент

- **`client/src/net/http.ts`**: `PaymentCapabilitiesDto` дополнен полями `yookassaEnabled`, `yookassaRequiresStandalone`; нормализация через `Boolean(...)`.
- **`client/src/ui/yooKassaModal.ts`**: окно «💳 Оплата через ЮKassa» с балансом, каталогом пакетов, обязательным согласием с правилами и публичной офертой (`data-testid="yookassa-rules-accepted"`), кнопкой покупки (`data-testid="yookassa-buy-<packageId>"`), статусом текущего заказа и пояснением о серверном подтверждении. До установки согласия кнопки покупки заблокированы; ссылка ведёт на `/rules`.
- **`client/src/main.ts`**: кнопка `💳 Купить галлеоны` (`hud-yookassa`) показывается только вне VK Mini App при `yookassaEnabled=true`. Если ЮKassa выключена, а Dev Auth включён, остаётся кнопка `💳 DEV MOCK` (`hud-devmock`). Внутри VK Mini App ЮKassa не показывается.
- При создании заказа клиент сохраняет `orderId` в `localStorage` под ключом `hogsmeade.pendingYooKassaOrder` и переходит по `confirmationUrl`. После возврата в игру окно запрашивает статус сохранённого заказа: при `completed` ключ удаляется, проигрывается звук покупки, обновляется кошелёк и показывается уведомление; при `cancelled`/`failed`/`refunded` ключ удаляется и показывается информационное уведомление; `404` также очищает ключ. Ошибки `403`/`400` объясняют ограничение «только при прямом открытии», `503` — что ЮKassa отключена/не настроена, `401` — что сессия истекла.

---

## 4. Конфигурация

Переменные окружения (в `.env` для Compose или в секрет-хранилище; в ASP.NET Core — секция `YooKassa`):

| Настройка ASP.NET Core | Переменная Compose | Назначение |
| --- | --- | --- |
| `YooKassa__Enabled` | `YOOKASSA_ENABLED` | Включает провайдер (по умолчанию `false`) |
| `YooKassa__ShopId` | `YOOKASSA_SHOP_ID` | `shopId` магазина ЮKassa |
| `YooKassa__SecretKey` | `YOOKASSA_SECRET_KEY` | Секретный ключ магазина ЮKassa |
| `YooKassa__ReturnUrl` | `YOOKASSA_RETURN_URL` | HTTPS-URL возврата в игру, например `https://<host>/` |
| `YooKassa__BaseUrl` | `YOOKASSA_BASE_URL` | Базовый URL API ЮKassa (по умолчанию `https://api.yookassa.ru/v3`) |

---

## 5. Настройка в кабинете ЮKassa

1. Подключить приём платежей и получить `shopId` и секретный ключ (для проверки — тестовый магазин и тестовые ключи).
2. В разделе **HTTP-уведомления** указать URL: `https://<host>/api/payments/callback/yookassa`.
3. Включить события: `payment.succeeded`, `payment.canceled`, `refund.succeeded`.
4. Указать HTTPS `ReturnUrl` (например `https://<host>/`) в настройках платежа/конфигурации сервера.
5. Задать переменные `YOOKASSA_*` (или `YooKassa__*`) в локальном `.env`/секрет-хранилище и применить миграции БД, если они добавлены серверным модулем.
6. Проверить `GET /api/payments/capabilities` → `yookassaEnabled=true`, затем выполнить smoke-тест.

---

## 6. Безопасность

- `SecretKey` и другие секреты хранятся только в `.env` или секрет-хранилище сервера, не попадают в репозиторий, клиент, ответы API и логи.
- Клиент не формирует и не подтверждает платёж самостоятельно: он лишь получает `confirmationUrl` и показывает статус заказа.
- Webhook не считается доверенным по телу запроса: сервер перепроверяет платёж через `GET /v3/payments/{id}` (статус, `paid`, сумма, валюта, `metadata.order_id`) и только затем начисляет галлеоны.
- Начисление и возврат выполняются ровно один раз через ledger; повторные уведомления и повторное создание заказа с тем же `Idempotency-Key` идемпотентны.
- Создание заказа заблокировано для VK Mini App-сессий (`403`).

---

## 7. Что НЕ проверено

- Реальный платёж в тестовом или боевом магазине ЮKassa (списание с карты и возврат) не выполнялся.
- Реальное webhook-уведомление от ЮKassa не принималось; проверка выполнялась на fake-запросах в тестах.
- Настройка HTTP-уведомлений и ключей в кабинете ЮKassa требует доступа к магазину и не автоматизирована.
