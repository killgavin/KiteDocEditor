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
} else {
    Write-Host "找不到排程 $taskName，略過停止步驟。" -ForegroundColor Yellow
}
# Stop-ScheduledTask 只停排程的 PowerShell 包裝，子程序 exe 可能還活著鎖住檔案。
# 直接結束 app 資料夾那支 exe（只殺這個路徑，不誤殺其他同名程序），等它真的消失才發佈。
$appExe = Join-Path $appDir "KiteDocEditor.exe"
$running = Get-Process KiteDocEditor -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $appExe }
if ($running) {
    Write-Host "服務 exe 還在執行，先結束它 ..." -ForegroundColor Yellow
    $running | Stop-Process -Force
}
$waited = 0
while ((Get-Process KiteDocEditor -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $appExe }) -and $waited -lt 15) {
    Start-Sleep -Seconds 1
    $waited++
}
if (Get-Process KiteDocEditor -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -eq $appExe }) {
    throw "服務 exe 無法結束（$appExe），請手動關閉後再執行更新。"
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
