$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
$ApiProject = Join-Path $Root "src\backend\DodoReportDelivery.Api\DodoReportDelivery.Api.csproj"
$CsvPath = Join-Path $PSScriptRoot "report.csv"
$LogFile = Join-Path $env:TEMP "dodo-demo-mock.jsonl"
if (Test-Path $LogFile) { Remove-Item $LogFile -Force }

function Start-DemoServer([string]$FailChannel) {
    $env:DB_PROVIDER = "InMemory"
    $env:DELIVERY_USE_MOCKS = "true"
    $env:DELIVERY_MOCK_LOG = $LogFile
    $env:DELIVERY_MOCK_FAIL = $FailChannel
    $env:ASPNETCORE_URLS = "http://localhost:8000"

    $proc = Start-Process -FilePath "dotnet" -ArgumentList @("run", "--project", $ApiProject, "--no-launch-profile") -PassThru -WindowStyle Hidden
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 500
        try {
            $health = Invoke-RestMethod -Uri "http://localhost:8000/health" -TimeoutSec 2
            if ($health.status -eq "healthy") { return $proc }
        } catch {}
    }
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    throw "Service failed to start on http://localhost:8000"
}

Write-Host "=== Scenario 1: Nominal delivery (Отчёт 1) ===" -ForegroundColor Cyan
$proc = Start-DemoServer ""
try {
    $resp1 = curl.exe -s -w "`nHTTP_CODE:%{http_code}" http://localhost:8000/webhook `
        --form-string "name=Отчёт 1" `
        --form-string 'header={"notification_format":"CSV"}' `
        --form "files=@$CsvPath;type=text/csv"
    Write-Host $resp1
} finally {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
}

Write-Host "`n=== Scenario 2: Partial failure (DELIVERY_MOCK_FAIL=email, Отчёт 3) ===" -ForegroundColor Yellow
$proc = Start-DemoServer "email"
try {
    $resp2 = curl.exe -s -w "`nHTTP_CODE:%{http_code}" http://localhost:8000/webhook `
        --form-string "name=Отчёт 3" `
        --form-string 'header={"notification_format":"CSV"}' `
        --form "files=@$CsvPath;type=text/csv"
    Write-Host $resp2

    Write-Host "`n=== Diagnostics: GET /api/v1/deliveries ===" -ForegroundColor Green
    curl.exe -s "http://localhost:8000/api/v1/deliveries"
    Write-Host ""
} finally {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
}

Write-Host "`n=== Mock JSONL journal ($LogFile) ===" -ForegroundColor Magenta
Get-Content $LogFile
