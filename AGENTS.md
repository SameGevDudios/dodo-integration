# DodoReportDelivery - AI Agent Guide (AGENTS.md)

Guide for AI agents and engineers maintaining **DodoReportDelivery**: a .NET 8 service that accepts scheduled CSV reports from **Apache Superset 6.1** via webhook, converts them to XLSX, and delivers them over **SMTP** and **Bitrix24** (`im.v2.File.upload`).

---

## 1. Architecture & Directory Structure

Modeled on Clean Architecture + CQRS:

```text
dodo-integration/
├── .github/workflows/ci.yml              # Build and test pipeline (develop / main)
├── scripts/
│   ├── demo.ps1                          # Windows demo: nominal + partial failure scenarios
│   ├── demo.sh                           # POSIX demo script
│   └── report.csv                        # Sample UTF-8 CSV from spec
├── src/backend/
│   ├── DodoReportDelivery.Domain/        # Entities (DeliveryRun, DeliveryAttempt), Enums, IDeliveryRunRepository
│   ├── DodoReportDelivery.Application/   # MediatR CQRS, FluentValidation, Result<T>, DTOs, Interfaces, Options
│   ├── DodoReportDelivery.Infrastructure/# EF Core (PostgreSQL / InMemory), ClosedXML + CsvHelper, MailKit, Bitrix24 HttpClient
│   ├── DodoReportDelivery.Api/           # Thin controllers, SnakeCaseParameterTransformer, Swagger, ApiKeyAuthFilter
│   ├── DodoReportDelivery.Mocks/         # Zero-dependency C# port of delivery stubs (SMTP 451 / HTTP 200 & 503 + JSONL)
│   ├── DodoReportDelivery.Tests/         # xUnit + NSubstitute + WebApplicationFactory integration tests
│   └── DodoReportDelivery.slnx
├── .aiexclude
├── .airules
├── .dockerignore
├── .env.example
├── .gitignore
├── docker-compose.yml
├── Dockerfile
└── README.md
```

### Layer Rules
| Layer | Responsibility | Dependencies |
| :--- | :--- | :--- |
| **Domain** | `DeliveryRun`, `DeliveryAttempt`, `DeliveryChannel`, `DeliveryRunStatus`, `DeliveryAttemptStatus`, `IDeliveryRunRepository`. | None. |
| **Application** | `ProcessSupersetWebhookCommand`, `GetDeliveryRunsQuery`, `GetDeliveryRunByIdQuery`, `Result<T>`, `FluentValidation`, interfaces & options. | **Domain** only. |
| **Infrastructure** | `AppDbContext` (PostgreSQL / InMemory), `CsvToXlsxConverter` (ClosedXML + CsvHelper), `ConfigReportRoutingProvider`, `SmtpEmailDeliveryService` (MailKit / Mock), `BitrixDeliveryService` (HttpClient / Mock). | **Application**, **Mocks**. |
| **Api** | `WebhookController` (`POST /webhook`, `POST /api/v1/webhooks/superset`), `DeliveriesController`, `HealthController`, `Program.cs`. | **Application**, **Infrastructure**. |
| **Mocks** | Standalone BCL-only library (`DeliveryMockJournal`, `DeliveryMockSmtpClient`, `DeliveryMockHttpMessageHandler`, `DeliveryMockWebhookClient`). | None. |
| **Tests** | Unit and `WebApplicationFactory` integration tests. | **Application**, **Infrastructure**, **Api**, **Mocks**. |

---

## 2. Domain Rules & Contracts

### 2.1. Report Routing (`ReportRouting:Reports` in `appsettings.json`)
| Superset `name` | Recipients | Channels |
| :--- | :--- | :--- |
| `Отчёт 1` | `User1` (собственник), `User2` (финансовый директор) | Email + Bitrix24 |
| `Отчёт 2` | `User10`–`User20` inclusive (управляющие) | Bitrix24 only |
| `Отчёт 3` | `User1` (собственник), `User3` (операционный директор) | Email + Bitrix24 |
| Unknown name | None — saved as `Ignored`, no external sends performed | — |

### 2.2. Superset 6.1 Webhook Contract
- Endpoints: `POST /webhook` and `POST /api/v1/webhooks/superset` (`multipart/form-data`).
- Expected form fields: `name` (required), `files` (single CSV file required), `header` (optional JSON string), `text`, `description`, `url` (optional, not used for routing).
- HTTP responses:
  - `200 OK`: All targets delivered (`Succeeded`), unknown report (`Ignored`), or all targets already delivered earlier (`DuplicateSkipped`).
  - `207 Multi-Status`: Partial failure (`PartialFailure` — at least one target accepted/skipped and at least one failed). Chosen over `5xx` so Superset does not endlessly retry and duplicate already-delivered Bitrix24 messages.
  - `502 Bad Gateway`: Total failure (`Failed` — zero targets accepted/skipped, at least one failed), allowing Superset's `429`/`5xx` retry policy to re-attempt.
  - `400 Bad Request`: Missing `name`, missing/multiple/empty `files`, or malformed CSV.
- Idempotency & Restart Safety: `PayloadHash = SHA256("{reportName}\n" + csvBytes)`. On retry after a partial failure or service restart, `IDeliveryRunRepository.GetAcceptedKeysByPayloadHashAsync` skips `(RecipientId, Channel)` pairs already marked `Accepted` and records them as `SkippedDuplicate`.

### 2.3. CSV -> XLSX Conversion (`CsvToXlsxConverter`)
- UTF-8 with or without BOM (`detectEncodingFromByteOrderMarks: true`), comma-delimited, header row on row 1 (bold + frozen).
- Empty/whitespace fields -> blank Excel cell.
- Numbers without redundant leading zeros (`InvariantCulture`, no leading `+`) -> numeric cell (e.g., `12500.50` -> decimal; `00123` -> text).
- `true`/`false` -> boolean cell; ISO dates (`yyyy-MM-dd`, ISO-8601 UTC) -> DateTime cell.
- Formula prefixes (`=`, `+`, `@`, non-numeric `-`) stored strictly as text (no formula evaluation).

### 2.4. Outbound Integrations
- **Bitrix24 (`im.v2.File.upload`)**: `POST {WebhookBaseUrl}/im.v2.File.upload` with `dialogId`, `fields.name`, `fields.content` (raw Base64 without `data:` prefix), `fields.message`. Never log `WebhookBaseUrl` or secret tokens.
- **SMTP**: `MimeKit` constructs the MIME email with `.xlsx` attachment (`application/vnd.openxmlformats-officedocument.spreadsheetml.sheet`). When `Delivery:UseMocks=true`, `DeliveryMockSmtpClient` simulates 100 ms delay and writes to `DELIVERY_MOCK_LOG`.

### 2.5. Delivery Mocks (`DodoReportDelivery.Mocks`)
- Controlled via environment variables:
  - `DELIVERY_MOCK_LOG`: JSONL path (default `delivery-mock.jsonl` in working directory; parent directory must exist).
  - `DELIVERY_MOCK_FAIL`: `"email"` (SMTP 451) or `"webhook"` (HTTP 503 with `error` + `error_description`).

---

## 3. Key Commands

```bash
# Build & test all projects
dotnet restore src/backend/DodoReportDelivery.slnx
dotnet build src/backend/DodoReportDelivery.slnx --configuration Release
dotnet test src/backend/DodoReportDelivery.Tests/DodoReportDelivery.Tests.csproj

# Run API locally without Docker (InMemory DB + Mocks)
DB_PROVIDER=InMemory DELIVERY_USE_MOCKS=true dotnet run --project src/backend/DodoReportDelivery.Api

# Run full stack with PostgreSQL
docker compose up -d --build
```

---

## 4. Guardrails for AI Agents

1. Preserve Clean Architecture dependency boundaries (`Domain` has zero NuGet packages).
2. Keep custom application code lean (target 250–400 LOC, stay under ~600 LOC excluding tests, mocks, config, and startup wiring).
3. Never abort remaining recipients or channels when one delivery attempt fails.
4. Never commit `.env`, secrets, or `*.jsonl` mock journals; never log `Bitrix24:WebhookBaseUrl`.
5. Run `dotnet test` after every backend change.
