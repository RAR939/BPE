# Контракты движка процессов

[OpenAPI 3.1](openapi.yaml) описывает маршруты и JSON-схемы. Запущенное API отдаёт этот файл по `GET /openapi.yaml`.

## Доступ и маршруты

Для каждого запроса к `/api` укажите ровно один `X-User-Id` со значением `student`, `secretary` или `supervisor`. Это идентификация учебного стенда. Успешные ответы используют `application/json`, camelCase, UTC ISO 8601 и регистр строковых статусов из таблицы.

| Метод и путь | Успех | Доступ |
| --- | --- | --- |
| `GET /health` | 200, `{"status":"ok"}` | Любой |
| `GET /api/definitions` | 200, DefinitionSummary[] | Все демопользователи |
| `GET /api/definitions/{key}/versions/{version}` | 200, Definition | Все демопользователи |
| `POST /api/definitions/{key}/versions` | 201, Definition | supervisor |
| `POST /api/instances` | 201, Instance | student |
| `GET /api/instances/{id}` | 200, Instance | Автор, supervisor, назначенный исполнитель |
| `GET /api/instances/{id}/history` | 200, HistoryItem[] | Автор, supervisor, назначенный исполнитель |
| `GET /api/tasks?assigneeId={user}` | 200, Task[] | assigneeId должен совпадать с X-User-Id |
| `POST /api/tasks/{id}/complete` | 200, Instance | Исполнитель задачи |
| `POST /api/instances/{id}/pause` | 200, Instance | Автор или supervisor |
| `POST /api/instances/{id}/resume` | 200, Instance | Автор или supervisor |
| `POST /api/instances/{id}/cancel` | 200, Instance | Автор или supervisor |

Определения сортируются по `key`, задачи по `id`, история по `sequence`. Списки возвращаются без обёртки. Пустой список имеет вид `[]`.

## Запросы и ответы

| Тип | Поля |
| --- | --- |
| PublishRequest | commandId, bpmnXml, nodeSettings, transitionSettings |
| StartRequest | commandId, definitionKey, version, input |
| CompleteTaskRequest | commandId, result |
| InstanceCommandRequest | commandId |
| DefinitionSummary | key, name, latestVersion |
| Definition | key, version, name, bpmnXml, nodeSettings, transitionSettings, publishedAt |
| Instance | id, definitionKey, version, status, activeNodeIds, revision, outcome, input, results, createdBy |
| Task | id, instanceId, nodeId, assigneeId, status, result |
| HistoryItem | sequence, kind, at, actorId, status, nodeId, fromNodeId, toNodeId, taskId |

`commandId` — UUID. При запуске передайте явную положительную версию. Для `department-approval` входные поля `title` и `description` — строки. Пустой `title` передаётся во внешний сервис. Результат проверки пользователя содержит булево `approved`.

Статусы экземпляра — `Running`, `Paused`, `Completed`, `Cancelled`, `Failed`. Статусы задачи — `Open`, `Completed`, `Cancelled`. `activeNodeIds` перечисляет уникальные ID активных токенов в ordinal-порядке, включая ожидающее объединение, и пуст в конечном состоянии. `outcome` содержит ID конечного узла либо null. `result` задачи — объект либо null. Неприменимые ссылки истории имеют значение null. История нумеруется с 1. Автоматический результат записывается от имени `system`.

## Публикация BPMN

Ключ берётся из URL, имя из атрибута `process.name` с запасным значением из ключа. XML сохраняется целиком, включая расстановку элементов диаграммы. Обе карты настроек обязательны и допускают `{}`. Ключами карт служат ID элементов. `nodeSettings` задаёт `assigneeId` и `actionKey`, а `transitionSettings` задаёт `condition`. Демо находится в `demo/definitions`.

Поддерживаются один процесс с одним стартом, конечные события, пользовательские и сервисные задачи, последовательные переходы, исключающие шлюзы с обязательным BPMN default и парные параллельные шлюзы. Циклы, вложенные параллельные блоки и неподдерживаемые XML-элементы отклоняются. DTD запрещены. Условия — скалярное сравнение `eq` по пути `input.*` или `results.<nodeId>.*`, либо непустая группа `all` из таких сравнений. При нескольких совпадениях ядро выбирает наименьший ordinal ID перехода.

## Ошибки

Ответы используют `application/problem+json` с полями `type` (about:blank), `title`, `status`, `detail`, `code`. При 422 добавляется `errors[]` с полями `code`, `message`, `elementId` (строка либо null).

| Статус | Код | Причина |
| --- | --- | --- |
| 400 | bad_request | Некорректный JSON или поле запроса |
| 401 | unauthorized | Отсутствующий или неизвестный пользователь |
| 403 | forbidden | Недостаточно прав |
| 404 | not_found | Ресурс отсутствует |
| 409 | invalid_state | Переход недопустим |
| 409 | command_conflict | UUID уже связан с другим запросом пользователя |
| 422 | invalid_definition | Недопустимый BPMN или настройки графа |
| 503 | store_unavailable | Хранилище недоступно или исчерпаны попытки CAS |

## Идемпотентность и фоновые вызовы

Ключ квитанции состоит из пользователя и UUID команды. Отпечаток SHA-256 учитывает HTTP-метод, путь без query и JSON с рекурсивно отсортированными ключами. Повтор возвращает исходные статус и тело. Квитанция сохраняется атомарно вместе с записью успешной команды. При конфликте CAS переход вычисляется заново по свежему снимку, до трёх попыток записи.

Внешняя проверка получает POST `/validate-request` с `jobId`, `instanceId`, `nodeId`, `input` и отвечает 200 с булевым `valid`. Публикатор отправляет POST `/process-events` с `eventId`, `instanceId`, `definitionKey`, `version`, `historyItem` и ожидает 204. Заголовок `Idempotency-Key` равен ID задания или события. ID события имеет формат `{instanceId}:{sequence}`.

Тайм-аут HTTP-вызова составляет 5 секунд. Сетевой сбой, 429 или 5xx при проверке повторяется через 1 и 2 секунды, всего до трёх вызовов. Терминальный сбой проверки передаётся ядру. Доставка события после трёх неудач получает статус `Failed` без изменения статуса процесса. Выдача задания использует lease на 30 секунд. Результат проверки и её закрытие фиксируются одним CAS после проверки актуального lease. Пауза удерживает результат до возобновления, а отмена исключает применение позднего ответа.

Адреса сервисов задаются через `Integrations__ValidationBaseUrl` и `Integrations__EventsBaseUrl`. На стенде `BPE__DemoFailValidation=true` включает заголовок `X-Demo-Fail: true` для проверки.

## Подключение хранилища

API получает `IProcessStore` из DI. С поставкой `Local/StorageRegistration.cs` подключается `AddProcessStorage`, использующий `Store__Mode` и `Store__SqlitePath`. В исходной ветке порт представлен условно компилируемым контрактом для API-тестов. При появлении `Ports/IProcessStore.cs` эта копия отключается. Без регистрации хранилища `/health` и OpenAPI доступны, а операции с состоянием возвращают `store_unavailable`.

API-тесты запускаются отдельно через `dotnet test tests/ProcessEngine.Api.Tests/ProcessEngine.Api.Tests.csproj`.
