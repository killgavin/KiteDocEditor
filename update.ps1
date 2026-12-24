# update.ps1：KiteDocEditor 一鍵更新
# 流程：git pull → 停排程 → 重新發佈單一 exe → 啟動排程
# 用法：在原始碼資料夾執行 .\update.ps1（在其他目錄執行也可以，會自動切回腳本所在資料夾）
# 注意：settings.local.json 以原始碼資料夾這份為準，發佈時會覆蓋 app 資料夾的副本。

$ErrorActionPreference = "Stop"
$sourceDir = $PSScriptRoot
$appDir = Join-Path (Split-Path $sourceDir -Parent) "KiteDocEditor-app"
$taskName = "KiteDocEditor"

Set-Location $sourceDir

Write-Host "1/4 git pull ..." -ForegroundColor Cyan
git pull
if ($LASTEXITCODE -ne 0) { throw "git pull 失敗，請先處理後再執行更新。" }

Write-Host "2/4 停止排程 $taskName ..." -ForegroundColor Cyan
if (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $taskName
    # 等 exe 程序真的結束，避免發佈時檔案被鎖住
    $waited = 0
    while ((Get-Process KiteDocEditor -ErrorAction SilentlyContinue) -and $waited -lt 15) {
        Start-Sleep -Seconds 1
        $waited++
    }
} else {
    Write-Host "找不到排程 $taskName，略過停止步驟。" -ForegroundColor Yellow
}

Write-Host "3/4 發佈到 $appDir ..." -ForegroundColor Cyan
# OutputType=WinExe：發佈版 exe 不顯示終端機視窗（排程啟動完全隱藏）。
# 代價是手動雙擊 exe 也看不到啟動訊息；要看 log 請用 dotnet run。
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:OutputType=WinExe -o $appDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失敗，服務尚未重新啟動，請修正後再執行。" }

Write-Host "4/4 啟動排程 $taskName ..." -ForegroundColor Cyan
Start-ScheduledTask -TaskName $taskName
Start-Sleep -Seconds 3
$state = (Get-ScheduledTask -TaskName $taskName).State
Write-Host "完成，排程狀態：$state" -ForegroundColor Green
Write-Host "瀏覽器請 Ctrl+F5 重新整理，確保載入新版畫面。"
