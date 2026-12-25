# 人工审核修改建议。先启动 server：dotnet run --project src/FoodLabel.McpServer
#   .\scripts\review.ps1              逐条看等待批准的建议
#   .\scripts\review.ps1 -Undo <id>   撤销一条已批准的建议
#   .\scripts\review.ps1 -Rules       列出公司规定
#   .\scripts\review.ps1 -AddRule '法语文案用 vous' -Language French     直接加一条规定（English、French 或 Both）
#   .\scripts\review.ps1 -DisableRule <id>   停用一条规定
param([string]$Undo, [switch]$Rules, [string]$AddRule, [ValidateSet('English', 'French', 'Both')][string]$Language, [string]$DisableRule)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$url = 'http://localhost:5190/approvals'
$rulesUrl = 'http://localhost:5190/company-rules'
$project = Join-Path $PSScriptRoot '../src/FoodLabel.McpServer'

$line = dotnet user-secrets list --project $project | Where-Object { $_ -like 'Approval:Key = *' }
if (-not $line) { throw '还没有设置 Approval:Key' }
$headers = @{ 'X-Approval-Key' = $line.Substring('Approval:Key = '.Length) }

function Send-Decision([string]$id, [string]$action, [string]$reason) {
    # 一定要写明是 JSON：没有内容时，Windows PowerShell 5.1 会自动标成表单格式，server 会返回 415
    # 转成 UTF-8 的字节，5.1 才不会把中文变成问号
    $body = [Text.Encoding]::UTF8.GetBytes((@{ reason = $reason } | ConvertTo-Json))
    try {
        $p = Invoke-RestMethod "$url/$id/$action" -Method Post -Headers $headers -Body $body -ContentType 'application/json'
        Write-Host "完成：$($p.status)" -ForegroundColor Green
        if ($p.changedFields) { Write-Host "实际改动的字段：$($p.changedFields -join '、')" }
    }
    catch {
        if (-not $_.ErrorDetails.Message) { throw }
        Write-Host "没有完成：$(($_.ErrorDetails.Message | ConvertFrom-Json).problem)" -ForegroundColor Red
    }
}

function Send-Rule([string]$path, [hashtable]$content = @{}) {
    $body = [Text.Encoding]::UTF8.GetBytes(($content | ConvertTo-Json))
    try {
        $r = Invoke-RestMethod "$rulesUrl$path" -Method Post -Headers $headers -Body $body -ContentType 'application/json'
        Write-Host "完成：$($r.status)　$($r.text)" -ForegroundColor Green
    }
    catch {
        if (-not $_.ErrorDetails.Message) { throw }
        Write-Host "没有完成：$(($_.ErrorDetails.Message | ConvertFrom-Json).problem)" -ForegroundColor Red
    }
}

if ($Undo) { Send-Decision $Undo 'undo'; return }
if ($AddRule) {
    if (-not $Language) { throw '请用 -Language 写明 English、French 或 Both' }
    Send-Rule '' @{ language = $Language; text = $AddRule }
    return
}
if ($DisableRule) { Send-Rule "/$DisableRule/disable"; return }
if ($Rules) {
    foreach ($r in (Invoke-RestMethod $rulesUrl -Headers $headers)) { Write-Host "$($r.id)  $($r.status)  $($r.language)  $($r.text)" }
    return
}

$all = Invoke-RestMethod $url -Headers $headers
$pending = @($all | Where-Object { $_.status -eq 'Pending' })
Write-Host "等待批准：$($pending.Count) 条"

foreach ($p in $pending) {
    Write-Host "`n=== $($p.id)" -ForegroundColor Cyan
    Write-Host "$($p.entryId) / $($p.field) / $($p.locale)"
    Write-Host "`n原文：" -ForegroundColor Yellow; Write-Host $p.oldValue
    Write-Host "`n改成：" -ForegroundColor Yellow; Write-Host $p.newValue
    Write-Host "`n理由（agent 写的）：" -ForegroundColor Yellow; Write-Host $p.reason
    Write-Host "`n依据（官方原文）：" -ForegroundColor Yellow
    foreach ($c in $p.citations) { Write-Host "[$($c.reference)] $($c.quote)`n  $($c.version)`n  $($c.url)" }

    switch (Read-Host "`ny = 批准并存为草稿，n = 拒绝，直接按 Enter = 先不处理") {
        'y' { Send-Decision $p.id 'approve' }
        'n' { Send-Decision $p.id 'reject' (Read-Host '原因（agent 会照着重写；可以不填）') }
    }
}

# agent 从拒绝原因里看出来的长期规定。确认以后，以后的草稿都会照着写。
$waiting = @((Invoke-RestMethod $rulesUrl -Headers $headers) | Where-Object { $_.status -eq 'Pending' })
Write-Host "`n等待确认的公司规定：$($waiting.Count) 条"
foreach ($r in $waiting) {
    Write-Host "`n=== $($r.id)" -ForegroundColor Cyan
    Write-Host "用在（$($r.language)）：$($r.text)"
    Write-Host "你当时写的原因：$($r.note)" -ForegroundColor Yellow
    switch (Read-Host "`ny = 记住，以后都照这样写，n = 不记，直接按 Enter = 先不处理") {
        'y' { Send-Rule "/$($r.id)/approve" }
        'n' { Send-Rule "/$($r.id)/reject" }
    }
}
