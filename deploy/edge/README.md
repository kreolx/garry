# Общий edge-прокси (Caddy)

На одном сервере может размещаться несколько независимых проектов. За входящий HTTP/HTTPS-трафик отвечает **один общий Caddy 2.10** (Compose-проект `edge`), установленный в `EDGE_DIR` (по умолчанию `/opt/edge`):

- слушает хост-порты `80` (`HTTP_PORT`) и `443` (`HTTPS_PORT`) и автоматически получает/продлевает TLS-сертификаты Let's Encrypt;
- создаёт общую Docker-сеть `EDGE_NETWORK` (по умолчанию `edge`), к которой подключаются клиентские контейнеры проектов;
- загружает основной `Caddyfile` и все сниппеты сайтов `/etc/caddy/sites/*.caddy` (каталог `EDGE_DIR/sites` на хосте). Пустой каталог `sites` — валидная конфигурация;
- хранит сертификаты и состояние в именованных volume `edge_caddy-data` и `edge_caddy-config`.

Проектные стеки **не** поднимают собственный Caddy и **не** публикуют порты `80/443` на хост (в production через `deploy/compose.tls.yaml` не публикуются и остальные порты `postgres`, `redis`, `server`, `client`).

## Разовая установка на сервер

Требования: Docker Engine + Compose plugin, пользователь в группе `docker` (например `deploy`), свободные порты 80/443.

```bash
# Если /opt/edge ещё не создан и не принадлежит deploy — выполните один раз от root:
sudo mkdir -p /opt/edge && sudo chown deploy:deploy /opt/edge

sudo -u deploy env ACME_EMAIL=admin@example.com EDGE_DIR=/opt/edge bash deploy/edge/setup-edge.sh
```

Переменные окружения `setup-edge.sh`:

| Переменная | По умолчанию | Назначение |
| --- | --- | --- |
| `EDGE_DIR` | `/opt/edge` | Каталог установки edge (`compose.yaml`, `Caddyfile`, `.env`, `sites/`) |
| `EDGE_NETWORK` | `edge` | Имя общей внешней Docker-сети |
| `HTTP_PORT` | `80` | Публичный HTTP-порт |
| `HTTPS_PORT` | `443` | Публичный HTTPS-порт |
| `ACME_EMAIL` | — | Email для ACME (обязателен только при первом запуске, пока нет `EDGE_DIR/.env`) |

Скрипт идемпотентен: `compose.yaml` и `Caddyfile` копируются заново при каждом запуске, а существующий `EDGE_DIR/.env` (права `600`) сохраняется без изменений.

При первичной настройке сервера `deploy/setup-server.sh` вызывает `setup-edge.sh` автоматически от имени `DEPLOY_USER`.

## Деплой Хогсмида

`deploy/deploy.sh` автоматизирует подключение проекта к общему edge:

1. рендерит сниппет `EDGE_DIR/sites/${COMPOSE_PROJECT_NAME}.caddy` атомарно (через временный файл + `mv`);
2. выполняет `docker compose --project-name edge --env-file "$EDGE_DIR/.env" -f "$EDGE_DIR/compose.yaml" up -d` и `caddy reload` (флаг `--project-name edge` изолирует edge от экспортированного `COMPOSE_PROJECT_NAME` приложения);
3. собирает и запускает проектный стек с `deploy/compose.yaml` + `deploy/compose.tls.yaml` (профиль `app`), применяет миграции и проверяет `/health/ready`.

В проектном `.env` задаются `COMPOSE_PROJECT_NAME` (по умолчанию `hogsmeade`), `EDGE_DIR`, `EDGE_NETWORK`, `PUBLIC_DOMAIN` и опционально `APEX_DOMAIN`.

## Как добавить другой проект на этот же сервер (без изменения файлов Хогсмида)

Файлы Хогсмида трогать не нужно — достаточно соблюсти изоляцию имён и сети:

1. **Уникальный `COMPOSE_PROJECT_NAME`** (например `othergame`). Compose автоматически префиксует имена контейнеров и volume, а сеть по умолчанию будет `othergame_default`.
2. **Подключение клиента к общей сети `edge` с уникальным алиасом `<project>-client`** в `compose.tls.yaml` (или аналогичном production-оверлее другого проекта):

   ```yaml
   services:
     client:
       ports: !reset [] # не публикуем 80/443 и другие порты на хост
       networks:
         default: {}
         edge:
           aliases:
             - ${COMPOSE_PROJECT_NAME:-othergame}-client

   networks:
     edge:
       name: ${EDGE_NETWORK:-edge}
       external: true
   ```

3. **Собственный сниппет сайта** `/opt/edge/sites/othergame.caddy`:

   ```caddyfile
   othergame.example.com {
   	encode zstd gzip
   	reverse_proxy othergame-client:80
   }
   ```

4. **Перезагрузка общего Caddy** после записи сниппета:

   ```bash
   docker compose --project-name edge --env-file /opt/edge/.env -f /opt/edge/compose.yaml up -d
   docker compose --project-name edge --env-file /opt/edge/.env -f /opt/edge/compose.yaml \
     exec -T caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
   ```

### Правила сосуществования проектов

- **Только один проект на сервере** должен задавать `APEX_DOMAIN` (блок редиректа с apex-домена на `PUBLIC_DOMAIN`), иначе Caddy отклонит конфигурацию из-за дублирования адреса сайта.
- Ни один проект **не публикует хост-порты 80/443** — ими владеет только общий edge.
- Каждый проект проксирует трафик на **свой уникальный алиас** `<COMPOSE_PROJECT_NAME>-client` в сети `edge`.
- Миграции и одноразовые контейнеры проекта запускаются в его собственной сети `<COMPOSE_PROJECT_NAME>_default` (см. `deploy/migrate.sh`).
