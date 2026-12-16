# Интеграция VK ID и голосов ВК

**Дата проверки документации и кода:** 2026-12-14.
**Статус:** серверные и клиентские адаптеры VK ID (OAuth 2.1 + PKCE) и голосов ВК (VK Mini App) **реализованы и покрыты автоматическими тестами**. VK ID **включён в конфигурации** (`VkId:Enabled=true`, `VK_ID_ENABLED=true`), но остаётся неактивным, пока не заполнены `ClientId`, `ServiceToken` и корректный `RedirectUri` (`IsConfigured`); голоса ВК по умолчанию по-прежнему выключены. Основным самостоятельным способом входа теперь является Яндекс ID: при `yandexIdEnabled=true` клиент показывает кнопку «Войти через Яндекс ID», а кнопка «Войти через VK ID» остаётся запасным вариантом при выключенном Яндекс ID; VK OAuth-код при этом сохранён. Реальный внешний контур VK **не проверен** — для этого нужны зарегистрированные приложения, секреты, модерация и боевой smoke-тест.

> Фанатский некоммерческий прототип (`docs/plan.md`). В репозитории нет реальных секретов VK; все HTTP-вызовы VK в тестах выполняются через fake `HttpMessageHandler` или локальный `TestServer`, реальные платежи не вызывались.

---

## 1. Краткие выводы

1. **VK ID для входа на сайте (запасной способ).** Реализован официальный поток **OAuth 2.1 Authorization Code + PKCE (`S256`)** через `https://id.vk.ru/authorize`, `POST https://id.vk.ru/oauth2/auth` и `POST https://id.vk.ru/oauth2/user_info` без OIDC Discovery (`/.well-known/openid-configuration` на `id.vk.ru` и `id.vk.com` возвращает HTTP 404). `state`, `nonce`, `code_verifier` хранятся в зашифрованной Data Protection cookie `hogsmeade_vk_correlation` (`HttpOnly`, `SameSite=Lax`, `Secure` в production, TTL 5 минут, одноразовое использование). После входа выдаётся существующая `hogsmeade_session` (`HttpOnly`), а внешний `user_id` привязывается к стабильному `Account` (`Provider="vkid"`, `ExternalId=<vk_user_id>`). Токены VK не сохраняются в БД, логах, клиенте или `localStorage`. В UI VK ID предпочтителен только когда Яндекс ID выключен (`yandexIdEnabled=false`); при `yandexIdEnabled=true` основная кнопка — «Войти через Яндекс ID», а VK OAuth-код остаётся в проекте.
2. **Голоса ВК — только VK Mini App.** Покупка галлеонов за голоса доступна только в сессии, прошедшей проверку подписи launch-параметров VK Mini App (`HMAC-SHA256` + base64url, `vk_app_id`, `vk_ts`). В обычном standalone-браузере кнопка покупки за голоса не показывается, а сервер отклоняет создание `vk_votes`-заказа без Mini App-сессии (`503 ProviderNotConfigured`). Поддержка списания голосов вне контейнера VK Mini App официальной документацией не подтверждена.
3. **Протокол платежей VK Votes.** Сервер проверяет подпись `sig` (PHP URL-декодирование → сортировка параметров без `sig` → склейка `key=value` без разделителей → Защищённый ключ → MD5), `app_id`, `receiver_id == user_id`, владельца заказа, целочисленную цену в голосах (`item_price == VotesAmount`) и режим (`_test` / боевой). Обрабатываются `get_item[_test]`, `order_status_change[_test]` со `status=chargeable` и `status=refunded` в точном JSON-конверте VK (`{"response": ...}` / `{"error": ...}`). Целочисленный уникальный `app_order_id` выделяется через PostgreSQL sequence `vk_votes_app_order_id_seq`.
4. **Exactly-once и разделение валют.** Цена в голосах (`PaymentOrder.VotesAmount`, `long?`) хранится отдельно от рублёвой справочной цены (`AmountMinorUnits` в копейках, `Currency="RUB"`). Начисление и возврат выполняются в транзакциях `EfPaymentStore` / `InMemoryPaymentStore` с блокировкой кошелька и заказа, уникальностью `ProviderPaymentId` (`vk_votes:test:<order_id>` / `vk_votes:live:<order_id>`) и ledger-ключами `payment:<orderId>` / `payment_refund:<orderId>`.
5. **Mock не проверяет боевой контур VK.** `MockPaymentProvider` работает только в `Development` при `MockPayments:Enabled=true` и подтверждает заказ через авторизованный `/mock-callback`. Он проверяет ledger/идемпотентность, но не подписи VK, формат уведомлений, VK Bridge или модерацию.

---

## 2. Что реализовано в коде

### 2.1. Аутентификация (`server/Hogsmeade.Server/Modules/Auth/`)

- **`ForwardedHeadersSetup.cs` / `Program.cs`**:
  - `UseHogsmeadeForwardedHeaders()` вызывается **первым** в конвейере (до `UseWebSockets`, `UseAuthentication` и `UseRateLimiter`) и обрабатывает `X-Forwarded-For`, `X-Forwarded-Proto`, `X-Forwarded-Host`.
  - Доверие — только `loopback` и явно заданным `ForwardedHeaders:KnownProxies` / `ForwardedHeaders:KnownIPNetworks` (`ForwardedHeaders:KnownNetworks` в конфигурации, `ForwardLimit=2` для цепочки Caddy → Nginx → Kestrel). Списки никогда не очищаются, поэтому прямой клиент Kestrel не может подменить IP или схему.
  - После forwarded-заголовков проверка `Origin` на `/ws` сравнивает `Origin` с восстановленным `https://<домен>`, а `RealtimeRateLimiters` и HTTP-лимиты видят реальный IP клиента, а не адрес прокси.
- **`HttpRateLimitingSetup.cs`**:
  - Встроенный `System.Threading.RateLimiting` (`PartitionedRateLimiter.CreateChained` из per-IP потолка и per-IP+account скользящего окна; неактивные партиции автоматически вытесняются встроенным менеджером партиций, без самописных неограниченных словарей).
  - Категории (`RateLimiting__*`): `AuthPermitLimit` (`30`), `ApiPermitLimit` (`300`), отдельный `PaymentCallbackPermitLimit` (`120`, только по IP) за `WindowSeconds` (`60`), потолок IP = `limit * IpCeilingMultiplier` (`4`).
  - При превышении — `429` с `Retry-After` и JSON `{ "error": "rate_limited", "message": ... }`.
  - Для одно-IP нагрузочного стенда (`HOGSMEADE_LOAD_SERVER_PROFILE=single-ip-load-profile`) лимиты ослабляются, если `RateLimiting:Enabled` явно не задан; также доступен `RateLimiting__Enabled=false`.
- **`AuthModule.cs`**:
  - Cookie `hogsmeade_session`: `HttpOnly`, 7 дней sliding, `Secure=Always` в production (`SameAsRequest` в Development). По умолчанию `SameSite=Lax`; при `VkMiniApp:Enabled=true` в production — `SameSite=None; Secure` (иначе браузер не отправляет cookie внутри cross-site iframe ВК).
  - Защита WebSocket `/ws` от CSWSH при `SameSite=None`: в `CookieAuthenticationEvents.OnValidatePrincipal` проверяется заголовок `Origin` (same-origin, `localhost` в Development, домены ВК и `VkMiniApp:AllowedOrigins`). Чужой `Origin` → `401`.
  - Endpoints:
    - `GET /api/auth/config` (публичный) → `{ vkIdEnabled, yandexIdEnabled, vkMiniAppEnabled, devAuthEnabled }` — без секретов. `yandexIdEnabled=true` означает, что основным способом входа выбран Яндекс ID (endpoints `/api/auth/yandex/login` и `/api/auth/yandex/callback`), а VK ID остаётся запасным.
    - `GET /api/auth/vk/login?returnTo=...` — генерация PKCE/`state`/`nonce`, выдача correlation-cookie, `302` на `https://id.vk.ru/authorize`.
    - `GET /api/auth/vk/callback` — проверка cookie/`state`/`nonce`/TTL, поддержка query-параметров и `payload` (`type="code_v2"`), отклонение дублей параметров, серверный обмен кода, получение профиля, привязка аккаунта, выдача `hogsmeade_session`, `302` на проверенный относительный `returnTo` (защита от open redirect).
    - `POST /api/auth/vk-mini-app/session` `{ launchParams }` — проверка `sign` параметров запуска VK Mini App, `vk_app_id` и **обязательного** `vk_ts` (по умолчанию возраст до 24 ч, перекос часов ≤ 5 мин, проверка диапазона Unix-времени), выдача `hogsmeade_session` с claims `provider="vk_mini_app"`, `vk_user_id`, `vk_app_id`.
    - `GET /api/auth/session`, `POST /api/auth/logout`.
    - `POST /api/auth/dev-login` (только Development + `DevAuth:Enabled=true`): нормализует имя (`SanitizeDevDisplayName`, схлопывание пробелов, ≤ 64 символов) и восстанавливает **тот же** dev-аккаунт через `IAccountStore` (`Provider="dev"`, `ExternalId=<NAME_UPPER_INVARIANT>`), чтобы прогресс не терялся после logout; разные имена дают разные аккаунты.
  - CSRF-защита `POST /api/auth/logout`: при `SameSite=None` в Mini App cross-site запросы (`Sec-Fetch-Site: cross-site` или чужой `Origin`) отклоняются с `403`, обычный same-origin logout работает.
- **`VkIdOptions.cs`** (`VkId__*`):
  - `Enabled` (включён в конфигурации: `appsettings.json` → `VkId:Enabled=true`, `.env` → `VK_ID_ENABLED=true`), `ClientId`, `ServiceToken`, `RedirectUri`, `Authority` (только `https://id.vk.ru`), `Scope` (`vkid.personal_info`), `CorrelationTtlSeconds` (300, ограничено 60..900).
  - Без полной конфигурации и валидного HTTPS `RedirectUri` (в Development допускается `http://localhost`) провайдер считается выключенным (`404` на login/callback, `vkIdEnabled=false` в `/config`).
- **`VkIdCorrelationStore.cs` / `Base64UrlCodec.cs`**:
  - JSON `{ State, Nonce, CodeVerifier, RedirectUri, ReturnTo, IssuedAtUtc }` шифруется и подписывается через ASP.NET Core Data Protection (`CreateProtector("Hogsmeade.Auth.VkId.Correlation.v1")`).
  - Cookie `hogsmeade_vk_correlation`: `Path=/api/auth/vk`, `HttpOnly`, `SameSite=Lax`, `Secure` в production, короткий `MaxAge`/`Expires`.
  - При callback cookie удаляется, а `state` заносится в одноразовый in-memory кэш использованных состояний (защита от повторного воспроизведения даже при предъявлении старой копии cookie).
  - Параметр `nonce` хранится внутри защищённой записи корреляции, но **не отправляется** в `/authorize`, поскольку VK ID не документирует `nonce` (неизвестный параметр может вызвать `invalid_request`).
- **`VkIdOAuthClient.cs`**:
  - Типизированный `HttpClient` (таймаут 15 с), строго form-urlencoded POST на `/oauth2/auth`, `/oauth2/user_info`, `/oauth2/logout`.
  - Проверка `state` в ответе токена (если передан) и совпадения `user_id` в ответах `/oauth2/auth` и `/oauth2/user_info`.
  - Access/refresh/id токены не логируются и не персистятся — используются только в памяти для получения `user_id` и имени.
- **`IAccountStore.cs`** (`EfAccountStore` / `InMemoryAccountStore`):
  - Стабильный маппинг `(Provider, ExternalId)` → `Account.Id (Guid)` через существующую таблицу `accounts` и уникальный индекс `ix_accounts_provider_external_id`.
  - Устойчив к конкурентному первому входу (повторное чтение при unique violation).
  - VK ID Web (`"vkid"`) и VK Mini App (`"vk_mini_app"`) используют разные значения `Provider`: официальная документация не гарантирует явно тождество пространств идентификаторов `user_id` и `vk_user_id`, поэтому автоматическое слияние аккаунтов не выполняется.
- **`VkLaunchParamsVerifier.cs` / `VkMiniAppOptions.cs`** (`VkMiniApp__*`):
  - Проверка `sign` по официальному алгоритму: параметры `vk_*` (без `sign`), сортировка по ключу, `key=urlencode(value)` через `&` (RFC 3986: пробел `%20`, запятая `%2C`), `HMAC-SHA256` с Защищённым ключом, base64url без `=`, constant-time сравнение.
  - Отклонение дублей параметров, чужого `vk_app_id`, неположительных `vk_user_id`/`vk_app_id`, **отсутствующего `vk_ts`** (даже если подпись верна), выходящего за диапазон `DateTimeOffset`, просроченного или слишком далёкого в будущем `vk_ts`.

### 2.2. Платежи (`server/Hogsmeade.Server/Modules/Payments/`)

- **`VkVotesOptions`** (`VkVotes__*`): `Enabled` (по умолчанию `false`), `AppId`, `Secret`, `ItemPhotoUrl` (необязательный HTTPS URL изображения для окна покупки).
- **`VkVotesFormParser.cs`**:
  - Чтение сырого тела до 64 КиБ, строгий разбор `application/x-www-form-urlencoded`.
  - PHP URL-декодирование на уровне байтов (`+` → `0x20`, `%XX` → байт, строгий UTF-8 без замены ошибок на U+FFFD), отклонение дублей ключей и некорректных `%`-последовательностей.
  - Подпись `sig`: все параметры, кроме `sig`, сортируются по ключу (`StringComparer.Ordinal`, аналог PHP `ksort` для ASCII-ключей), склеиваются как `key=value` без разделителей, в конец дописывается `Secret`, считается MD5 hex; сравнение через `CryptographicOperations.FixedTimeEquals`.
- **`VkVotesCallbackVerifier.cs`**:
  - Проверяет подпись (`10`), `app_id` (`11`), `notification_type`, положительные `order_id`/`user_id`/`receiver_id` и `receiver_id == user_id` (`11`), `item` ≤ 64 символов.
  - Находит заказ по `(provider="vk_votes", external_item_id=item)` (`20` если нет), сверяет `user_id` с владельцем (`22`).
  - Привязывает `ProviderPaymentId = vk_votes:test:<order_id>` или `vk_votes:live:<order_id>` и режим `IsTestMode` по первому уведомлению; повторная смена режима, `order_id` или проданного `item_id` отклоняется (`11`).
  - Для `get_item[_test]` возвращает `item_id`, `title`, `price` (в голосах), опционально `photo_url`. `ProviderItemId` на `get_item` не фиксируется (VK генерирует его при продаже).
  - Для `order_status_change[_test]` проверяет `item_price == order.VotesAmount` (`11`) и формирует `VerifiedPaymentCallback` для `chargeable` или `refunded`.
- **`VkVotesNotificationHandler.cs`** и маршрут `POST /api/payments/callback/vk_votes`:
  - Возвращает строгий конверт VK:
    - `get_item` → `{"response": {"item_id", "title", "photo_url"?, "price"}}`;
    - `chargeable` → `IPaymentService.ProcessVerifiedCallbackAsync("vk_votes", ...)` → `{"response": {"order_id", "app_order_id"}}`;
    - `refunded` → `IPaymentService.ProcessRefundAsync("vk_votes", ...)` → `{"response": {"order_id", "app_order_id"}}`;
    - ошибка → `{"error": {"error_code", "error_msg", "critical"}}` (`10` подпись, `11` параметры/сумма/режим, `20` нет товара, `22` чужой пользователь, `2` + `critical:false` временный сбой, `100` ошибка приложения).
  - При выключенном провайдере возвращает HTTP `503`.
  - Временные сбои хранилища (`DbException` / `TimeoutException`, включая `NpgsqlException`) перехватываются и возвращают HTTP `200` с контрактной для VK retryable-ошибкой `{"error": {"error_code": 2, "error_msg": ..., "critical": false}}` вместо голого HTTP 500, чтобы VK повторил уведомление без отмены платежа.
- **`VkVotesOrderClient.cs` / `VkVotesPaymentProvider.cs`**:
  - `IVkVotesCallbackVerifier` и `IVkVotesOrderClient` зарегистрированы в DI (`AddSingleton` для `IEnumerable<IPaymentProvider>` — исправлена исходная регистрация через `TryAddSingleton`, которая пропускала второй `IPaymentProvider`).
  - Создание `vk_votes`-заказа требует `provider="vk_mini_app"`, совпадения `vk_app_id` и наличия `vk_user_id` в серверной cookie-сессии. Клиент не может подменить `user_id` через тело запроса.
  - Генерируется случайный 128-битный токен `ExternalItemId` (32 hex-символа, ≤ 64), заказ сохраняется в `Pending` без `ProviderPaymentId` (`AwaitsPlatformPaymentId=true`), пока платформа ВК не пришлёт уведомление.
  - `GET /api/payments/capabilities` → `{ vkVotesEnabled, vkVotesRequiresMiniApp: true }`.

### 2.3. Схема БД и миграция

Миграция `server/Hogsmeade.Server/Persistence/Migrations/20261214122220_AddVkIdAndVkVotesPayments.cs`:

- Sequence `vk_votes_app_order_id_seq` (`bigint`, `START WITH 1 INCREMENT BY 1`) для уникального целочисленного `app_order_id`.
- Новые nullable-колонки `payment_orders` (у существующих и mock-заказов остаются `NULL`):
  - `votes_amount bigint` (`NULL` или `> 0`) — цена в голосах, отдельно от `amount_minor_units` (копейки RUB);
  - `app_order_id bigint` (`NULL` или `> 0`) — целочисленный ID заказа в приложении для VK;
  - `external_item_id varchar(64)` — токен `item` для `VKWebAppShowOrderBox`;
  - `external_user_id varchar(128)` — привязанный `vk_user_id`;
  - `provider_item_id varchar(128)` — `item_id`, сгенерированный ВК при продаже;
  - `is_test_mode boolean` — режим первого платёжного уведомления;
  - `refunded_at_utc timestamptz`.
- Уникальные фильтрованные индексы `ix_payment_orders_app_order_id` и `ix_payment_orders_provider_external_item_id`.
- Статус заказа `PaymentOrderStatus.Refunded` (`"Refunded"`).

**Каталог (`ServerPaymentCatalog`)**: рублёвые цены сохранены, добавлены цены в голосах (внутренние цены проекта, не поля VK API):

| `packageId` | Галлеоны | RUB (`AmountMinorUnits`) | Голоса (`VotesAmount`) |
| --- | --- | --- | --- |
| `galleons_100` | 100 | 9 900 (99 ₽) | 14 |
| `galleons_300` | 300 | 24 900 (249 ₽) | 35 |
| `galleons_700` | 700 | 49 900 (499 ₽) | 71 |
| `galleons_1500` | 1500 | 89 900 (899 ₽) | 128 |

**Возвраты (`refunded`)**:
- Транзакция блокирует кошелёк и заказ (`FOR UPDATE`), проверяет провайдера, `PlayerId`, `ExternalUserId`, `VotesAmount`, `IsTestMode` и точный `ProviderPaymentId`.
- Для оплаченного заказа списывается `min(wallet.Galleons, order.GalleonsAmount)` (ограничение снизу нулём, чтобы не нарушать `ck_wallets_galleons_non_negative`, если часть галлеонов уже потрачена), создаётся ledger-запись `payment_refund` с фактической отрицательной дельтой, заказ переводится в `Refunded`.
- Повторный `refunded` возвращает тот же успешный ответ с `app_order_id` без повторного списания. Возврат неоплаченного `Pending`-заказа переводит его в `Cancelled` без изменения кошелька.

### 2.4. Клиент (`client/src/`)

- **`net/http.ts`**: типы `AuthConfigDto`, `PaymentCapabilitiesDto`, `votesAmount`, `appOrderId`, `externalItemId`, `isTestMode`, статус `refunded`, методы `getAuthConfig`, `loginVkMiniApp`, `getPaymentCapabilities`.
- **`net/vkMiniApp.ts`**: определение launch-параметров `vk_user_id`/`vk_app_id`/`sign` и ленивый `import('@vkontakte/vk-bridge')` (официальный пакет `@vkontakte/vk-bridge@3.1.0`, вызов `bridge.send('VKWebAppShowOrderBox', { type: 'item', item })`).
- **`ui/authScreen.ts` + `ui/styles.css`**:
  - Экран входа рендерит основной самостоятельный способ входа — кнопку «Войти через Яндекс ID» (`auth-yandex-login`), которая показывается при `yandexIdEnabled=true` из `/api/auth/config` и ведёт на `/api/auth/yandex/login?returnTo=/`; перед переходом сохраняется только `preferredInstanceId`.
  - Если Яндекс ID выключен (`yandexIdEnabled=false`), показывается запасная кнопка «Войти через VK ID» при `vkIdEnabled=true`; VK OAuth-код сохранён без изменений.
  - Блок входа по номеру телефона с капчей и форма входа по логину и паролю больше не рендерятся; флаги `phoneAuthEnabled` и `passwordAuthEnabled` из `/api/auth/config` клиентским UI игнорируются.
  - При открытии внутри VK Mini App (`vkMiniAppEnabled=true` и наличии `sign`) выполняется автоматический вход через `/api/auth/vk-mini-app/session`.
  - Dev Auth-форма показывается только при `devAuthEnabled=true` (Dev Auth остаётся только для разработки).
  - При активной сессии кнопка «Продолжить как …» входит в игру напрямую, без повторного `dev-login`.
  - Токены VK в `localStorage`/`sessionStorage` не записываются.
- **`ui/vkVotesModal.ts`, `ui/hud.ts`, `main.ts`**:
  - Кнопка «💳 Голоса ВК» появляется только в Mini App-сессии при `vkVotesEnabled=true`.
  - В standalone-браузере покупка за голоса не предлагается; кнопка «💳 DEV MOCK» показывается только при `devAuthEnabled=true` (Development).
  - Клиент создаёт заказ → вызывает `VKWebAppShowOrderBox` → **независимо от клиентского результата Bridge** опрашивает `GET /api/payments/orders/{orderId}` (раз в 1.5 с до 60 с) и обновляет кошелёк только после серверного статуса `completed`.

---

## 3. Результаты проверки (2026-12-14)

Все проверки выполнены локально без реальных секретов и без обращений к боевым API VK:

1. **Полный серверный тест-сьют** (`dotnet test Hogsmeade.slnx -c Release --nologo`):
   - **341 пройдено, 0 не пройдено, 0 пропущено** (включая 33 новых VK/security-теста и существующие тесты Economy/Payments/Realtime/World/MiniGames).
   - Конфигурация `Release` использована потому, что параллельный soak-процесс на `:8080` удерживает `bin/Debug/net10.0/Hogsmeade.Server.exe` (сам soak не останавливался, живая БД `hogsmeade` не изменялась).
2. **Новые тесты (33)**:
   - `server/Hogsmeade.Tests/Auth/VkIdOAuthTests.cs` (7) — параметры `/authorize`, обмен кода с PKCE + `service_token`, `user_info`, несовпадение `state`, отсутствие утечки токенов в ошибках, RFC 7636 Appendix B, полный login/callback flow с fake `HttpMessageHandler`, стабильность `Account.Id`, защита от replay и open redirect, формат `payload`, выключенное состояние по умолчанию.
   - `server/Hogsmeade.Tests/Auth/VkMiniAppAuthTests.cs` (6) — официальные параметры с `vk_ts` и независимо вычисленный `sign`, отклонение подписанных параметров без `vk_ts`, подмена `vk_user_id`/`vk_app_id`/секрета, просроченный/будущий/вне-диапазона `vk_ts`, кодирование запятых/пробелов, выдача Mini App-сессии, `SameSite=None`, отклонение чужого `Origin` на `/ws`.
   - `server/Hogsmeade.Tests/Auth/SecurityAndRateLimitingTests.cs` (6) — стабильность DevAuth-аккаунта и сохранение прогресса после logout, CSRF-защита logout, реальный `Program`-пайплайн через `WebApplicationFactory` + `IStartupFilter`: восстановление `https://<домен>` и `Origin` для WSS за доверенной цепочкой, отклонение подмены `X-Forwarded-*` с недоверенного сокета, остановка на недоверенном hops в XFF, лимиты IP на `/ws`, HTTP-лимиты (IP, IP+account, отдельный callback-лимит), профиль одно-IP нагрузки.
   - `server/Hogsmeade.Tests/Payments/VkVotesTests.cs` (13) — независимо вычисленные MD5-фикстуры (кириллица, `+`, `!'()*~`), строгий URL-декодер, `503` без конфигурации, запрет standalone-браузера, `get_item` → `chargeable` → replay (начисление ровно один раз), неверная подпись (`10`), чужой `user_id` (`22`), неверная сумма (`11`), namespace `test`/`live` при одинаковом `order_id`, идемпотентный `refunded` с ограничением нулём, отклонение `VotesAmount` на mock-заказе, возврат `error_code=2, critical=false` при `PostgresException`/`TimeoutException`.
   - `server/Hogsmeade.Tests/Payments/VkVotesPostgresTests.cs` (1) — реальный PostgreSQL 16 на временной БД: конкурентный маппинг аккаунта, sequence `app_order_id`, 12 параллельных `chargeable` (1 начисление) и 12 параллельных `refunded` (1 списание).
3. **Миграции EF Core** (на временных БД, живая БД не менялась):
   - `dotnet ef database update` на чистой временной БД PostgreSQL 16 `hogsmeade_vk_migration_test` — обе миграции (`InitialCreate`, `AddVkIdAndVkVotesPayments`) применены успешно.
   - `dotnet ef migrations has-pending-model-changes --project server/Hogsmeade.Server/Hogsmeade.Server.csproj --configuration Release` → `No changes have been made to the model since the last migration.`
4. **Клиент** (`npm run check --workspace client`, до текущего аудита без изменений клиентского TS):
   - `tsc --noEmit` — успешно;
   - Vitest — **28 пройдено, 0 не пройдено**;
   - `vite build` — успешно (`@vkontakte/vk-bridge` вынесен в отдельный lazy-chunk ~17 КБ).
5. **Docker Compose, Caddy и Nginx**:
   - `docker compose --env-file .env.example -f deploy/compose.yaml config --quiet` — успешно.
   - `deploy/compose.tls.yaml` (с `--profile app`, без отдельного профиля `tls`) без `POSTGRES_PASSWORD` (пустой env-файл) — отклоняется (`required variable POSTGRES_PASSWORD is missing a value`); со стойким тестовым паролем — `Production`, `DevAuth/Mock/DevGrant=false`, `ports: []` у `postgres`, `redis`, `server`, `client`; клиент на TLS-профиле подключён к внешней сети `edge` с алиасом `<COMPOSE_PROJECT_NAME>-client`.
   - Проверка конфигурации общего edge: `caddy validate` для `deploy/edge/Caddyfile` вместе со сгенерированным site-сниппетом `/opt/edge/sites/<COMPOSE_PROJECT_NAME>.caddy` (например, `hogsmeade.caddy`) должна возвращать `Valid configuration`. Проектного `deploy/Caddyfile` больше нет — TLS завершается на общем edge-прокси, устанавливаемом `deploy/edge/setup-edge.sh`.
   - `docker run --rm -v .../client/nginx.conf:/etc/nginx/conf.d/default.conf:ro nginx:1.27-alpine nginx -t` → `syntax is ok` / `test is successful`.

---

## 4. Что НЕ проверено и оставшиеся шаги

**Реальный внешний контур VK не проверен.** Без зарегистрированного приложения, подтверждённого бизнес-профиля, модерации и тестовых/боевых платежей нельзя считать интеграцию принятой в production. Остались только организационные шаги, выдача учётных данных и живой smoke-тест:

### Шаг 1. Регистрация и учётные данные VK ID (для входа на сайте)

1. Войти в кабинет VK ID через **VK Бизнес ID**, создать/подтвердить профиль бизнеса (иначе приложение блокируется через 60 дней).
2. Создать приложение платформы **Web**:
   - указать боевой **«Базовый домен»** и **«Доверенный redirect URL»**, которые должны **точно** совпадать с сайтом (регистрозависимо, без якорей/фрагментов), например: базовый домен `garry.white-games.ru`, доверенный redirect URL `https://garry.white-games.ru/api/auth/vk/callback`;
   - выбрать уровень конфиденциальности **«Конфиденциальное»** и внести публичный IP-адрес (или CIDR) бэкенда в «Ключи доступа → IP-адрес сервера»;
   - оставить базовый доступ `vkid.personal_info`.
   - **Важно:** при несовпадении домена или redirect URL страница авторизации VK ID возвращает ошибку `invalid_request: redirect_uri is missing or invalid`. Это ошибка настройки VK ID Web-приложения, а **не** следствие модерации VK Mini App: модерация Mini App влияет на публикацию и платежи Mini App, тогда как VK ID Web-вход требует корректно настроенного VK ID Web-приложения и подтверждённого профиля **VK Бизнес ID** (неверифицированное или заблокированное приложение может отключить вход).
   - **Правило localhost в VK ID** (по официальной документации): для локальной разработки допустимы только `http://localhost` (порт 80) или `https://localhost` (порт 443); другие порты (например, `5173`) настройками VK ID-приложения не поддерживаются.
3. Задать переменные окружения (в `.env` для Compose или user-secrets/secret-store). `VK_ID_ENABLED=true` уже включён в конфигурации проекта, но без непустых `VK_ID_CLIENT_ID` и `VK_ID_SERVICE_TOKEN` провайдер остаётся неактивным (`IsConfigured=false`):
   ```dotenv
   VK_ID_ENABLED=true
   VK_ID_CLIENT_ID=<ID приложения>
   VK_ID_SERVICE_TOKEN=<Сервисный ключ доступа>
   # локальная разработка: по документации VK ID допустимы только http://localhost (80) или https://localhost (443);
   # порт 5173 в настройках доверенного redirect URL VK ID не поддерживается
   VK_ID_REDIRECT_URI=http://localhost/api/auth/vk/callback
   # production (обязательно HTTPS, значение должно совпадать с «Доверенный redirect URL» в кабинете VK ID):
   # VK_ID_REDIRECT_URI=https://<host>/api/auth/vk/callback
   ```
4. Для нескольких реплик или пересоздания контейнеров настроить общее хранилище ключей **ASP.NET Core Data Protection**: в Docker Compose (`deploy/compose.yaml`) ключи хранятся в Redis (`DataProtection__UseRedis=true`, персистентный volume `redis-data` с AOF), опционально — на файловой системе через `DataProtection:KeysPath`. Это сохраняет как `hogsmeade_session`, так и короткоживущие correlation-cookie VK (`hogsmeade_vk_correlation`) после redeploy контейнеров и делает их общими для нескольких реплик. Также нужны sticky sessions / распределённый кэш для кэша использованных `state`.

### Шаг 2. Регистрация VK Mini App и голосов ВК

1. Создать мини-приложение на `dev.vk.com`, указать HTTPS-URL клиента.
2. В разделе **«Настройки» → «Платежи»**:
   - указать **URL для платёжных уведомлений ВКонтакте**: `https://<host>/api/payments/callback/vk_votes`;
   - выбрать **Версию API `5.132` или новее** (для `version` и `refunded`);
   - добавить администраторов в **Тестировщики платежей**.
3. Зарегистрироваться в **кабинете выплат** (ИП, самозанятый или юрлицо), заполнить карточку приложения и пройти **модерацию** (до модерации доступны только тестовые платежи).
4. Задать переменные окружения:
   ```dotenv
   VK_MINI_APP_ENABLED=true
   VK_MINI_APP_APP_ID=<ID Mini App>
   VK_MINI_APP_SECRET=<Защищённый ключ Mini App>
   VK_VOTES_ENABLED=true
   VK_VOTES_APP_ID=<ID Mini App>
   VK_VOTES_SECRET=<Защищённый ключ Mini App>
   VK_VOTES_ITEM_PHOTO_URL=https://<host>/img/galleons.png
   ```
5. Применить миграции БД: `dotnet ef database update --project server/Hogsmeade.Server/Hogsmeade.Server.csproj`.
6. Для TLS-развёртывания использовать `deploy/compose.yaml` + `deploy/compose.tls.yaml` с `--profile app` (без `--profile tls`) после установки общего edge (`deploy/edge/setup-edge.sh`, TLS завершается на общем Caddy) со стойким `POSTGRES_PASSWORD` и уникальным `COMPOSE_PROJECT_NAME` (сервер в Production отказывается стартовать с `hogsmeade_dev_password`), проверить, что `ForwardedHeaders__KnownNetworks__*` соответствуют Docker-сети прокси (по умолчанию `172.16.0.0/12`, `192.168.0.0/16`, `ForwardLimit=2`; общий edge и проект связывает внешняя сеть `edge`), а при необходимости скорректировать `RateLimiting__*`. Не использовать `.env.example` в production.

### Шаг 3. Живой smoke-тест

1. **VK ID:** открыть сайт по HTTPS → «Войти через VK ID» → подтвердить возврат на `/`, активную `hogsmeade_session` и стабильный `accountId` при повторном входе; проверить отказ при чужом `state` и повторном callback.
2. **VK Mini App (тестовый режим):** открыть мини-приложение из аккаунта тестировщика → подтвердить автоматический вход → купить `galleons_100` за 14 голосов → проверить в логах/БД `get_item_test` и `order_status_change_test`, ответ `{"response": {"order_id", "app_order_id"}}`, зачисление 100 галлеонов и статус `vk_votes:test:<order_id>`.
3. **Возврат:** инициировать возврат через поддержку ВК → проверить `status=refunded`, списание галлеонов, статус `Refunded` и идемпотентность повторного уведомления.
4. **Боевой режим:** после модерации проверить покупку с обычного аккаунта (`order_status_change` без `_test`, `vk_votes:live:<order_id>`) и сверить поступление голосов на счёт мини-приложения.

---

## 5. Официальные источники (дата обращения: 2026-12-14)

Все технические поля взяты только из официальных источников VK (`id.vk.com`, `dev.vk.com`; рабочий домен API `id.vk.ru` указан в официальной документации `id.vk.com`).

### VK ID

1. [Реализация OAuth 2.1 в VK ID](https://id.vk.com/about/business/go/docs/ru/vkid/latest/vk-id/connection/realization) — OAuth 2.1, обязательность PKCE и `state`, `Access/Refresh/ID token`. Доступна.
2. [Этап 1. Создание и настройка приложения](https://id.vk.com/about/business/go/docs/ru/vkid/latest/vk-id/connection/create-application) — VK Бизнес ID, верификация профиля (60 дней), платформа Web, базовый домен и доверенный redirect URL, ограничения портов localhost, тип «Конфиденциальное», IP-адрес сервера, `service_token`, доступы `vkid.personal_info`. Доступна.
3. [Справочник методов API VK ID](https://id.vk.com/about/business/go/docs/ru/vkid/latest/vk-id/connection/api-description) — параметры `GET https://id.vk.ru/authorize`, `POST /oauth2/auth` (`authorization_code`, `refresh_token`), `/oauth2/user_info`, `/oauth2/public_info`, `/oauth2/logout`; TTL кода 10 минут, access token 1 час; лимиты 120 000/сутки (confidential); form-urlencoded без preflight. Доступна.
4. [Как работает авторизация VK ID на Web](https://id.vk.com/about/business/go/docs/ru/vkid/latest/vk-id/connection/start-integration/how-auth-works/auth-flow-web) — варианты Web-интеграции, генерация PKCE, `code`, `state`, `device_id`. Доступна.
5. [Авторизация без SDK для Web](https://id.vk.com/about/business/go/docs/ru/vkid/latest/vk-id/connection/start-integration/auth-without-sdk/auth-without-sdk-web) — формат `payload` (`type="code_v2"`), требования к странице redirect (без сторонних ресурсов, проверка `return_to`). Доступна.
6. [Миграция на домен vk.ru](https://id.vk.com/about/business/go/docs/ru/vkid/latest/vk-id/connection/migration/migration-to-vkru) — переход с 30.09.2025 на `id.vk.ru`, `oauth.vk.ru`, `api.vk.ru`. Доступна.
7. `https://id.vk.ru/.well-known/openid-configuration` и `https://id.vk.com/.well-known/openid-configuration` — **HTTP 404** на 2026-12-14 (OIDC Discovery не используется).

### Голоса ВК и VK Mini Apps

8. [Мини-приложения | Монетизация | Продажа товаров](https://dev.vk.com/mini-apps/monetization/payments) — продажа виртуальных ценностей только за голоса/ОКи, платформы, модерация и кабинет выплат, тестовый режим до проверки, запрет переноса ценностей между приложениями. Доступна.
9. [Мини-приложения | Монетизация | Обзор](https://dev.vk.com/mini-apps/monetization/overview) — несовместимость оплаты голосами и деньгами в одном мини-приложении. Доступна.
10. [Одобренные способы оплаты](https://dev.vk.com/ru/authorized-payments) — провайдеры с лицензией ЦБ РФ для товаров за деньги. Доступна по адресу с `/ru/`.
11. [Платежи виртуальной валютой | Обзор](https://dev.vk.com/ru/api/payments/overview) — разовые списания и подписки. Доступна по адресу с `/ru/`.
12. [Продажа виртуальных ценностей ВКонтакте](https://dev.vk.com/ru/api/payments/virtual-goods/vk) — настройка callback URL, версии API и тестировщиков, `VKWebAppShowOrderBox`, порядок `get_item` → `order_status_change`, различия клиентских событий на Web и Android/Mobile Web, возвраты. Доступна по адресу с `/ru/`.
13. [Обработка платёжных уведомлений ВКонтакте](https://dev.vk.com/ru/api/payments/notifications/vk) — POST form-urlencoded UTF-8, PHP URL-кодирование, алгоритм `sig` (MD5), код ошибки `10`, конверт `{"error": ...}`, таймауты 60 с / 30 мин, поля ответа `get_item`. Доступна по адресу с `/ru/`.
14. [Changing order status (`order_status_change`) — EN](https://dev.vk.com/en/api/payments/notifications/order-status-change) и [русская версия](https://dev.vk.com/ru/api/payments/notifications/order-status-change) — точные поля уведомления и **схема ответа**: `order_id` (integer, обязательный) и `app_order_id` (**integer, уникальный для каждого заказа в приложении, используется для отмены**). Английская версия содержит таблицу полей ответа, отсутствующую в выгрузке русской. Доступна.
15. [VKWebAppShowOrderBox](https://dev.vk.com/ru/bridge/VKWebAppShowOrderBox) — параметры `type="item"`, `item` (≤ 64 символов), таблица совместимости (ВКонтакте: Android, Mobile Web, Web), события результата. Доступна по адресу с `/ru/`.
16. [Тестирование платежей](https://dev.vk.com/ru/api/payments/testing) — суффикс `_test`, тестировщики из администраторов, отсутствие списания и проверки баланса, **совпадение `order_id` тестового и рабочего режимов**. Доступна по адресу с `/ru/`.
17. [Параметры запуска мини-приложения](https://dev.vk.com/ru/mini-apps/development/launch-params) — `vk_user_id`, `vk_app_id`, `vk_platform`, `vk_ts`, `sign`. Доступна по адресу с `/ru/`.
18. [Подпись параметров запуска](https://dev.vk.com/ru/development/launch/launch-params-sign) — **рабочий официальный URL** с алгоритмом `HMAC-SHA256` + base64url и примерами PHP/Java/Python/Node.js. (Адрес `/mini-apps/development/launch-params-sign` возвращал SPA-заглушку «Часть функций недоступна».) Примечание: в PHP/Python-примере URL содержит `sign=exTIBPYTrAKDTHLLm2AwJkmcVcvFCzQUNyoa6wAjvW6k`, а независимый расчёт по алгоритму (и Node.js-пример на той же странице) даёт `htQFduJpLxz7ribXRZpDFUH-XEUhC9rBPTJkjUFEkRA` — наш верификатор проверен на независимо вычисленном значении. Также `sig` в примерах платёжных запросов VK являются иллюстративными строками и не равны MD5 с ключом `abcdEFGHji12345` из PHP-примера; тесты используют независимо вычисленные MD5-фикстуры.
