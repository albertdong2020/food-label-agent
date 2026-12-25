# 人工审核修改建议。先启动 server：dotnet run --project src/FoodLabel.McpServer
#   .\scripts\review.ps1              逐条看等待批准的建议
#   .\scripts\review.ps1 -Undo <id>   撤销一条已批准的建议
param([string]$Undo)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$url = 'http://localhost:5190/approvals'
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

if ($Undo) { Send-Decision $Undo 'undo'; return }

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
