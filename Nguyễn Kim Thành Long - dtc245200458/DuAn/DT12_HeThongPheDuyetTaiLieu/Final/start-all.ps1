$ErrorActionPreference = "Stop"
$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path

Write-Host "=========================================================" -ForegroundColor Cyan
Write-Host "  DT12 - Khoi dong He thong Phe duyet Tai lieu Phan tan" -ForegroundColor Cyan
Write-Host "=========================================================" -ForegroundColor Cyan

# 1. Kiem tra Docker & RabbitMQ
$dockerCmd = Get-Command docker -ErrorAction SilentlyContinue
if ($null -ne $dockerCmd) {
    try {
        docker info *> $null
        if ($LASTEXITCODE -eq 0) {
            Write-Host "[1/3] Khoi dong RabbitMQ qua Docker Compose..." -ForegroundColor Yellow
            Push-Location $RootDir
            docker compose up -d
            Pop-Location

            Write-Host "      Dang doi RabbitMQ healthy..." -ForegroundColor DarkGray
            for ($i = 0; $i -lt 20; $i++) {
                $status = docker inspect -f "{{.State.Health.Status}}" dt12-rabbitmq 2>$null
                if ($status -eq "healthy") {
                    Write-Host "      RabbitMQ da san sang (healthy)!" -ForegroundColor Green
                    break
                }
                Start-Sleep -Seconds 2
            }
        } else {
            Write-Host "[CANH BAO] Docker chua chay. He thong van chay o che do Outbox Pending." -ForegroundColor Yellow
        }
    } catch {
        Write-Host "[CANH BAO] Khong the ket noi Docker daemon. He thong van chay voi Outbox Pending." -ForegroundColor Yellow
    }
} else {
    Write-Host "[CANH BAO] Khong tim thay Docker. He thong van chay binh thuong voi Outbox Pending." -ForegroundColor Yellow
}

# 2. Mo Notification.Service (5002)
Write-Host "[2/3] Dang mo Notification.Service (http://localhost:5002)..." -ForegroundColor Yellow
$notifPath = Join-Path $RootDir "Notification.Service"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$notifPath'; dotnet run --launch-profile http"

Start-Sleep -Seconds 2

# 3. Mo Document.Api (5001)
Write-Host "[3/3] Dang mo Document.Api (http://localhost:5001)..." -ForegroundColor Yellow
$apiPath = Join-Path $RootDir "Document.Api"
Start-Process powershell -ArgumentList "-NoExit", "-Command", "cd '$apiPath'; dotnet run --launch-profile http"

Write-Host ""
Write-Host "=========================================================" -ForegroundColor Green
Write-Host "  CAC DICH VU DANG KHOI DONG:" -ForegroundColor Green
Write-Host "  - Web Dashboard SPA   : http://localhost:5001" -ForegroundColor White
Write-Host "  - API Docs (Scalar)   : http://localhost:5001/scalar/v1" -ForegroundColor White
Write-Host "  - Health Check API    : http://localhost:5001/health" -ForegroundColor White
Write-Host "  - Notification Svc    : http://localhost:5002/health" -ForegroundColor White
Write-Host "  - RabbitMQ Management : http://localhost:15672 (guest/guest)" -ForegroundColor White
Write-Host "=========================================================" -ForegroundColor Green
Write-Host "De chay kiem thu E2E 10 buoc: cd Final/Document.Client ; dotnet run" -ForegroundColor Cyan
