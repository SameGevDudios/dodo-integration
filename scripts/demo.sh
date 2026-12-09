#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(dirname "$SCRIPT_DIR")"
API_PROJECT="$ROOT_DIR/src/backend/DodoReportDelivery.Api/DodoReportDelivery.Api.csproj"
CSV_PATH="$SCRIPT_DIR/report.csv"
LOG_FILE="/tmp/dodo-demo-mock.jsonl"
rm -f "$LOG_FILE"

wait_for_health() {
  for _ in $(seq 1 30); do
    if curl -fsS http://localhost:8000/health >/dev/null 2>&1; then
      return 0
    fi
    sleep 0.5
  done
  echo "Service failed to start" >&2
  return 1
}

run_scenario() {
  local fail_channel="$1"
  local report_name="$2"

  DB_PROVIDER=InMemory \
  DELIVERY_USE_MOCKS=true \
  DELIVERY_MOCK_LOG="$LOG_FILE" \
  DELIVERY_MOCK_FAIL="$fail_channel" \
  ASPNETCORE_URLS=http://localhost:8000 \
  dotnet run --project "$API_PROJECT" --no-launch-profile >/tmp/dodo-demo.log 2>&1 &
  local pid=$!
  trap 'kill "$pid" 2>/dev/null || true' RETURN

  wait_for_health

  curl -i -s http://localhost:8000/webhook \
    --form-string "name=$report_name" \
    --form-string 'header={"notification_format":"CSV"}' \
    --form "files=@$CSV_PATH;type=text/csv"
  echo ""

  if [ -n "$fail_channel" ]; then
    echo "--- Diagnostics: GET /api/v1/deliveries ---"
    curl -s "http://localhost:8000/api/v1/deliveries"
    echo ""
  fi

  kill "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
  trap - RETURN
}

echo "=== Scenario 1: Nominal delivery (Отчёт 1) ==="
run_scenario "" "Отчёт 1"

echo "=== Scenario 2: Partial failure (DELIVERY_MOCK_FAIL=email, Отчёт 3) ==="
run_scenario "email" "Отчёт 3"

echo "=== Mock JSONL journal ($LOG_FILE) ==="
cat "$LOG_FILE"
