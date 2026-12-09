# Подключение хранилища BPE

Участник 3 регистрирует хранилище до вызова builder.Build():

    using ProcessEngine.Infrastructure;
    builder.Services.AddProcessStorage(builder.Configuration);

Порт и модели находятся в ProcessEngine.Application.Ports. Для стенда участник 6
задаёт Store__Mode=Sqlite и Store__SqlitePath=/data/bpe.db и монтирует постоянный
volume в /data. По умолчанию используется файл data/bpe.db относительно рабочего
каталога API. Тестовый проект инфраструктуры запускается отдельно:

    dotnet test tests/ProcessEngine.Infrastructure.Tests/ProcessEngine.Infrastructure.Tests.csproj

## Запись команды и работа очереди

- Приложение вычисляет Fingerprint и передаёт готовый HTTP-ответ в CommandReceipt.
  Хранилище присваивает номер опубликованной версии и добавляет его в BodyJson.
  Для создания снимка приложение формирует ответ с ревизией 0, для сохранения —
  с expectedRevision + 1.
- Duplicate возвращает исходный receipt. Conflict с receipt означает другой
  fingerprint для того же глобального ключа, Conflict без receipt — конфликт
  записи. Неуспешная запись ключ не резервирует.
- После получения результата ServiceTask обработчик читает свежий снимок, проверяет
  LeaseId и статус Leased, вычисляет переход и сохраняет состояние, историю, работу
  и её закрытие одним SaveAsync по этой ревизии. На конфликте нужно повторить чтение
  и проверку lease. SettleAsync подходит для повтора и завершения событий.
- ClaimAsync увеличивает Attempts и ревизию. SettleAsync проверяет LeaseId в
  актуальном снимке: изменения других заданий не аннулируют захваченный lease.
  После повторного захвата старый LeaseId отклоняется.

## Метаграф

mg_architect_v1.pdf описывает HTTP/OpenAPI и .NET SDK, но не задаёт маршруты
хранилища, адрес стенда и операцию CAS или транзакцию для BPE. Реальный вызов
платформы пока не проверен. Store__Mode=Metagraph явно отклоняется при
регистрации, пока нет проверенного контракта. Для интеграции нужны API/SDK и
стенд для проверки конкурирующих записей, атомарности снимка и receipt,
глобальной уникальности ключа и повторного захвата lease.
