# DodoReportDelivery

Сервис доставки регулярных отчётов из **Apache Superset 6.1**. Принимает HTTP POST (`multipart/form-data`) с CSV-вложением, конвертирует его в `.xlsx` и рассылает получателям по почте (SMTP) и в личные чаты Bitrix24 (`im.v2.File.upload`). Расписание запусков и SQL-выгрузка остаются на стороне Superset.

---

## Как устроен сервис

Стек и границы слоёв повторяют шаблон Clean Architecture + CQRS на **.NET 8**:

```mermaid
flowchart LR
    Superset["Apache Superset 6.1\nPOST /webhook"] --> Api["DodoReportDelivery.Api\nWebhookController / DeliveriesController"]
    Api --> App["DodoReportDelivery.Application\nMediatR + FluentValidation + Result<T>"]
    App --> Domain["DodoReportDelivery.Domain\nDeliveryRun / DeliveryAttempt"]
    App --> Infra["DodoReportDelivery.Infrastructure\nCsvHelper + ClosedXML + MailKit + Bitrix24 + EF Core"]
    Infra --> PG[("PostgreSQL 17\n(или InMemory в dev)")]
    Infra -->|"DELIVERY_USE_MOCKS=true"| Mocks["DodoReportDelivery.Mocks\nSMTP 451 / HTTP 200|503 + JSONL"]
    Infra -->|"DELIVERY_USE_MOCKS=false"| Ext["Реальный SMTP / Bitrix24"]
```

| Проект | Назначение |
| :--- | :--- |
| `src/backend/DodoReportDelivery.Domain` | Модели `DeliveryRun`, `DeliveryAttempt`, статусы и контракт `IDeliveryRunRepository`. Без внешних NuGet-пакетов. |
| `src/backend/DodoReportDelivery.Application` | Команда `ProcessSupersetWebhookCommand`, запросы диагностики (`GetDeliveryRunsQuery`, `GetDeliveryRunByIdQuery`), `Result<T>`, валидаторы FluentValidation. |
| `src/backend/DodoReportDelivery.Infrastructure` | `CsvToXlsxConverter` (CsvHelper + ClosedXML), `ConfigReportRoutingProvider`, `SmtpEmailDeliveryService` (MimeKit/MailKit), `BitrixDeliveryService`, EF Core (`AppDbContext`). |
| `src/backend/DodoReportDelivery.Api` | Контроллеры `WebhookController`, `DeliveriesController`, `HealthController`, `SnakeCaseParameterTransformer`, Swagger. |
| `src/backend/DodoReportDelivery.Mocks` | Отдельный проект-заглушка без внешних зависимостей: имитирует задержку 100 мс, пишет JSONL-журнал с `fsync`, воспроизводит SMTP 451 и HTTP 503. |
| `src/backend/DodoReportDelivery.Tests` | Модульные и интеграционные (`WebApplicationFactory`) тесты на xUnit и NSubstitute. |

---

## Правила маршрутизации и конвертации

### Маршрутизация

Правила заданы в `src/backend/DodoReportDelivery.Api/appsettings.json` в секции `ReportRouting:Reports`:

| Имя отчёта (`name`) | Получатели | Каналы |
| :--- | :--- | :--- |
| `Отчёт 1` | `User1` (собственник), `User2` (финансовый директор) | Email + Bitrix24 |
| `Отчёт 2` | `User10`–`User20` включительно (управляющие) | Bitrix24 |
| `Отчёт 3` | `User1` (собственник), `User3` (операционный директор) | Email + Bitrix24 |
| Любое другое имя | Не рассылается; запуск фиксируется в БД со статусом `Ignored` | — |

### Преобразование CSV → XLSX

Реализовано в `CsvToXlsxConverter`:
1. Читает UTF-8 как с BOM, так и без BOM; разделитель — запятая, поддерживаются кавычки RFC 4180 (`"Точка, север"`).
2. Первая строка фиксируется как заголовок (жирный шрифт, закреплённая верхняя строка).
3. Пустые ячейки остаются пустыми (`Blank`).
4. Числа в `InvariantCulture` без ведущих нулей (например, `12500.50`, `-42.5`) записываются как числа, а коды вроде `00123` остаются текстом.
5. `true`/`false` и ISO-даты (`yyyy-MM-dd`, ISO-8601 UTC) пишутся соответствующими типами Excel.
6. Значения с формульными префиксами (`=`, `+`, `@`, нечисловой `-`) записываются строго как текст без вычисления формул.
7. Имя выходного файла берётся из имени CSV с заменой расширения на `.xlsx` (по умолчанию `report.xlsx`).

---

## Поведение HTTP, повторы и перезапуск

При сбое одного адресата или одного канала рассылка продолжается для всех остальных пар `(получатель, канал)`, включая второй канал для того же человека.

Что означают коды ответа на `POST /webhook` (и `POST /api/v1/webhooks/superset`):

| HTTP-код | Статус запуска | Когда возвращается | Зачем так |
| :--- | :--- | :--- | :--- |
| `200 OK` | `Succeeded` / `Ignored` / `DuplicateSkipped` | Все отправки приняты, отчёт неизвестен либо все отправки уже были приняты ранее | Superset считает вебхук доставленным |
| `207 Multi-Status` | `PartialFailure` | Часть отправок прошла, часть упала | Superset повторяет запрос на `429` и `5xx`. Отдавая `207`, мы не провоцируем бесконечные дубли в Bitrix24 у тех, кто файл уже получил |
| `502 Bad Gateway` | `Failed` | Упали **все** отправки | Сигнал Superset повторить вебхук позже |
| `400 Bad Request` | — | Не передан `name`, нет `files`, больше одного файла или битый CSV | Повторять такой запрос бессмысленно |

**Повторный запрос и перезапуск сервиса.** Для каждого запроса считается `PayloadHash = SHA-256(name + "\n" + csvBytes)`. История запусков и попыток сохраняется в PostgreSQL (`delivery_runs`, `delivery_attempts`). Если сервис перезапустили или Superset/инженер повторно отправил тот же файл после сбоя почты, обработчик проверяет уже принятые пары `(RecipientId, Channel)` по `PayloadHash`, пропускает их (`SkippedDuplicate`) и досылает только недостающие каналы.

---

## Быстрый старт и локальная проверка

### Вариант 1: без Docker (InMemory БД + C#-моки)

Нужен только .NET 8 SDK.

```bash
# Сборка и тесты
dotnet restore src/backend/DodoReportDelivery.slnx
dotnet test src/backend/DodoReportDelivery.Tests/DodoReportDelivery.Tests.csproj
```

Запуск API локально на порту `8000`:

```powershell
$env:DB_PROVIDER="InMemory"
$env:DELIVERY_USE_MOCKS="true"
$env:DELIVERY_MOCK_LOG="$env:TEMP\delivery-mock.jsonl"
dotnet run --project src/backend/DodoReportDelivery.Api
```

Swagger UI откроется по адресу `http://localhost:8000/swagger`, healthcheck — `http://localhost:8000/health`.

### Вариант 2: Docker Compose (API + PostgreSQL 17)

```bash
cp .env.example .env
docker compose up -d --build
```

Опционально для просмотра таблиц БД можно поднять pgAdmin (`http://localhost:5050`):

```bash
docker compose --profile tools up -d
```

В продакшн-режиме переведите `DELIVERY_USE_MOCKS=false` в `.env`, заполните `SMTP_*` и `BITRIX24_WEBHOOK_URL` (секретный URL никогда не пишется в логи и не возвращается в API).

---

## Демонстрация и разбор «отчёт не пришёл»

Готовые сценарии лежат в [demo.ps1](scripts/demo.ps1) и [demo.sh](scripts/demo.sh) вместе с тестовым файлом [report.csv](scripts/report.csv):

```powershell
# Windows: прогонит штатную отправку (Отчёт 1) и частичный отказ SMTP (Отчёт 3)
./scripts/demo.ps1
```

Ручная проверка через `curl`:

```bash
# 1. Штатная отправка (ожидается HTTP 200)
curl -i http://localhost:8000/webhook \
  --form-string 'name=Отчёт 1' \
  --form-string 'header={"notification_format":"CSV"}' \
  --form 'files=@scripts/report.csv;type=text/csv'

# 2. Частичный отказ: перезапустите сервис с DELIVERY_MOCK_FAIL=email
# Ожидается HTTP 207: Bitrix24 примет оба файла, SMTP вернёт 451
curl -i http://localhost:8000/webhook \
  --form-string 'name=Отчёт 3' \
  --form-string 'header={"notification_format":"CSV"}' \
  --form 'files=@scripts/report.csv;type=text/csv'
```

### Как дежурный инженер находит причину

1. **Проверить журнал запусков:**
   - `GET /api/v1/deliveries?status=PartialFailure` (или фильтр `&report_name=Отчёт%203`).
   - Взять `id` проблемного запуска и открыть `GET /api/v1/deliveries/{id}`.
2. **Посмотреть точечную причину по каждой попытке:** в массиве `attempts` видно, кому и куда (`destination`) ушёл файл (`Accepted`), а где канал упал (`Failed`, `errorCode: "451"`, `errorMessage: "Simulated SMTP failure"`).
3. **Проверить логи сервиса и мок-журнал:** сервис пишет предупреждение на каждую неуспешную попытку с `RunId`, `Recipient`, `Channel` и `ErrorCode`, не выводя секретный токен Bitrix24. В режиме заглушек каждая попытка дополнительно фиксируется в `DELIVERY_MOCK_LOG`.
4. **Безопасно повторить доставку после починки:** достаточно повторно отправить тот же CSV на `/webhook` — Bitrix24-адресаты получат статус `SkippedDuplicate` (дублей в чате не будет), а письма уйдут только тем, у кого они не дошли.

*(Для защиты диагностических эндпоинтов на стенде задайте `DIAGNOSTICS_REQUIRE_API_KEY=true` и `DIAGNOSTICS_API_KEY=...`, передавая заголовок `X-Api-Key`.)*

---

## Ограничения, эксплуатации и планы доработки

### Принятые ограничения
- **Маршрутизация в `appsettings.json`:** для добавления отчёта или смены email/dialogId сейчас нужно обновить конфиг и перезапустить контейнер (либо перенести `IReportRoutingProvider` на таблицу в PostgreSQL).
- **Синхронная обработка в рамках HTTP-запроса:** при росте числа получателей до сотен человек или медленном SMTP запрос упрётся в таймаут вебхука Superset (`5xx`/timeout).
- **Нет фонового ретрай-воркера:** при `207 Multi-Status` досылка упавших каналов требует повторного вызова `/webhook` (или вынесения попыток в фоновую очередь).
- **Хранение вложений:** исходный CSV и сгенерированный XLSX не сохраняются в БД/S3 — при повторной доставке нужно либо прислать CSV заново, либо добавить S3/дисковое хранилище.

### Что стоит сделать в первую очередь при росте нагрузки
1. Перенести правила маршрутизации и справочник сотрудников в PostgreSQL (с кэшированием или синхронизацией из профилей Bitrix24).
2. Вынести отправку попыток в фоновую очередь (Hangfire / MassTransit / `Channel<T>` + `BackgroundService` с `Polly` exponential backoff).
3. Добавить метрики (Prometheus / OpenTelemetry) и алерт в дежурный чат при появлении статусов `PartialFailure` / `Failed` или `Ignored`.
4. Настроить EF Core Migrations вместо `EnsureCreatedAsync()` для предсказуемых обновлений схемы на продакшне.

### Открытые вопросы к технической команде и заказчику
- Нужен ли отдельный алерт администратору, если Superset прислал неизвестное имя отчёта (`Ignored`) или пустой CSV?
- Считаем ли `SHA-256(name + csv)` за разные дни разными запусками, если сам CSV совпал побайтово (например, в выходной день выручка по всем точкам одинаково нулевая)? Сейчас при побайтовом совпадении сработает дедупликация — возможно, в ключ стоит подмешивать дату из `header` или окно TTL (например, 1 час).
- Какой максимальный размер CSV-вложений ожидается из Superset и нужен ли общий канал/чат Bitrix24 вместо личных диалогов при росте команды?
