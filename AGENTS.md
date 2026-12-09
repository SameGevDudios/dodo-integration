# DodoReportDelivery - AI Agent Guide (AGENTS.md)

Guide for AI agents and engineers maintaining **DodoReportDelivery**: a .NET 8 service that accepts scheduled CSV reports from **Apache Superset 6.1** via webhook, converts them to XLSX, and delivers them over **SMTP** and **Bitrix24** (`im.v2.File.upload`).

---

## 1. Architecture & Directory Structure

Compact single-project Minimal API architecture (core logic kept under 600 non-empty/non-comment LOC; currently **590 LOC** across 6 files):

```text
dodo-integration/
├── .github/workflows/ci.yml              # Build and test pipeline (develop / main)
├── scripts/
│   ├── demo.ps1                          # Windows demo: nominal + partial failure scenarios
│   ├── demo.sh                           # POSIX demo script
│   └── report.csv                        # Sample UTF-8 CSV from spec
├── src/backend/
│   ├── DodoReportDelivery.Api/
│   │   ├── Program.cs                    # Env mapping, DI, Swagger (Dev), Minimal API endpoints
│   │   ├── Models.cs                     # Entities, enums, options, DTOs, mapping extensions
│   │   ├── AppDbContext.cs               # EF Core (PostgreSQL / InMemory) + IDeliveryRunRepository
│   │   ├── CsvToXlsxConverter.cs         # ClosedXML + CsvHelper CSV->XLSX conversion
│   │   ├── DeliveryServices.cs           # Routing, SMTP (MailKit/Mock), Bitrix24, ReportDeliveryService
│   │   └── AuthFilters.cs                # Constant-time endpoint filters (X-Api-Key, X-Webhook-Secret)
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

### Module Responsibilities
| Project / File | Responsibility | Dependencies |
| :--- | :--- | :--- |
| **`DodoReportDelivery.Api/Models.cs`** | `DeliveryRun`, `DeliveryAttempt`, enums, options (`ReportRoutingOptions`, `SmtpSettings`, `BitrixSettings`, `DeliveryModeSettings`), `DeliveryRunDetailDto`, `PagedResponse<T>`. | None. |
| **`DodoReportDelivery.Api/AppDbContext.cs`** | `AppDbContext` (PostgreSQL / InMemory) and `IDeliveryRunRepository` / `DeliveryRunRepository`. | EF Core. |
| **`DodoReportDelivery.Api/CsvToXlsxConverter.cs`** | `ICsvToXlsxConverter` / `CsvToXlsxConverter`. | ClosedXML, CsvHelper. |
| **`DodoReportDelivery.Api/DeliveryServices.cs`** | `ConfigReportRoutingProvider`, `SmtpEmailDeliveryService`, `BitrixDeliveryService`, `ReportDeliveryService`. | MailKit, `DodoReportDelivery.Mocks`. |
| **`DodoReportDelivery.Api/AuthFilters.cs`** | `AuthFilters.RequireSecret` (`X-Api-Key` / `ApiKey`, `X-Webhook-Secret` / `Bearer`). | ASP.NET Core. |
| **`DodoReportDelivery.Api/Program.cs`** | `.env` mapping, DI, Swagger (Development only), Minimal APIs (`/health`, `/webhook`, `/api/v1/webhooks/superset`, `/api/v1/deliveries`). | All above. |
| **`DodoReportDelivery.Mocks`** | Standalone BCL-only library (`DeliveryMockJournal`, `DeliveryMockSmtpClient`, `DeliveryMockHttpMessageHandler`, `DeliveryMockWebhookClient`). | None. |
| **`DodoReportDelivery.Tests`** | Unit and `WebApplicationFactory` integration tests. | `Api`, `Mocks`. |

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

1. Keep custom core code in `DodoReportDelivery.Api` **≤ 600 non-empty/non-comment LOC** (currently 590 LOC); avoid re-introducing multi-project boilerplate or MediatR wrappers.
2. Preserve service interfaces (`IDeliveryRunRepository`, `IEmailDeliveryService`, `IBitrixDeliveryService`, `IReportRoutingProvider`, `ICsvToXlsxConverter`) for unit testing.
3. Never abort remaining recipients or channels when one delivery attempt fails.
4. Never commit `.env`, secrets, or `*.jsonl` mock journals; never log `Bitrix24:WebhookBaseUrl`, `Delivery:ApiKey`, or `Delivery:WebhookSecret`.
5. Run `dotnet test` after every backend change.
