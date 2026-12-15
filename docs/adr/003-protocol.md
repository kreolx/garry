# ADR 003: Бинарный realtime-протокол

**Статус:** принято.

Единый `shared/proto/game.proto` генерирует C# и TypeScript. Envelope содержит protocolVersion, messageType, sequence/requestId, serverTick и bytes payload. Сервер проверяет версию, максимальный размер, тип, rate limit и session fencing.

Сервер симулирует 20 Hz и рассылает 10 Hz только в AOI. Клиент отправляет направления и команды до 30 Hz. Локальное prediction подтверждается lastProcessedInputSeq; удалённые состояния интерполируются с задержкой 120 ms. Полный snapshot выдаётся при join/resync, последующие сообщения содержат изменения и removals. Heartbeat, reconnect и resync являются частью протокола.

TLS обеспечивается reverse proxy в production. Локальный HTTP/WS разрешён только для разработки; session token не передаётся в URL.
