# 第 7a 步：检查 docs/07-demo-and-deploy-design.md 第 9 节第 1 至 4 条。
#   .\probe\check.ps1 -Baseline   建网站之前运行：只有 albertdong 时的内存，和 gpt-large 的配额
#   .\probe\check.ps1 -Quick      只检查第 1 至 3 条，约 1 分钟
#   .\probe\check.ps1             全部检查，约 35 分钟。中途不要关窗口，也不要让电脑睡眠
# 结果另外存在 probe/result.json。
param(
    [switch]$Baseline,
    [switch]$Quick,
    [int]$Minutes = 30,
    [string]$SiteName = 'albertdong-food-label',
    [string]$ResourceGroup = 'rg-albertdong',
    [string]$PlanName = 'albertdong-plan',
    [string]$OpenAiName = 'fdy-airesume',
    [string]$FirstSite = 'https://albertdong.azurewebsites.net/api/health'
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Net.Http
$client = [Net.Http.HttpClient]::new()
$client.Timeout = [TimeSpan]::FromSeconds(120)
$site = "https://$SiteName.azurewebsites.net"

# 运行前定好的标准，见设计稿第 4 条
$MaxPlanPercent = 90
$MaxProgramsMb = 400

function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

# 返回状态码和内容；连不上时状态码是 0。
function Get-Page([string]$url) {
    try {
        $response = $client.GetAsync($url).GetAwaiter().GetResult()
        return @{ Status = [int]$response.StatusCode; Text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() }
    }
    catch { return @{ Status = 0; Text = $_.Exception.Message } }
}

function Get-PlanMemory([DateTime]$from) {
    $plan = az appservice plan show -g $ResourceGroup -n $PlanName --query id -o tsv; Assert-Az '查找 App Service 计划'
    $start = $from.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    $end = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
    $json = az monitor metrics list --resource $plan --metric MemoryPercentage --interval PT1M --aggregation Average Maximum `
        --start-time $start --end-time $end -o json; Assert-Az '读取内存'
    $points = @((($json | Out-String | ConvertFrom-Json).value[0].timeseries[0].data) | Where-Object { $null -ne $_.maximum })
    if ($points.Count -eq 0) { throw 'Azure 还没有这段时间的内存数据，过几分钟再试' }
    return @{
        Points  = $points.Count
        Average = [Math]::Round(($points | Measure-Object -Property average -Average).Average, 1)
        Maximum = [Math]::Round(($points | Measure-Object -Property maximum -Maximum).Maximum, 1)
    }
}

function Test-Port([int]$port) {
    $tcp = [Net.Sockets.TcpClient]::new()
    try { return ($tcp.ConnectAsync("$SiteName.azurewebsites.net", $port).Wait(5000) -and $tcp.Connected) }
    catch { return $false }
    finally { $tcp.Dispose() }
}

$results = [Collections.Generic.List[object]]::new()
function Add-Result([string]$name, [bool]$passed, [string]$detail) {
    $results.Add([pscustomobject]@{ name = $name; passed = $passed; detail = $detail })
    if ($passed) { Write-Host "通过    $name　$detail" -ForegroundColor Green }
    else { Write-Host "不通过  $name　$detail" -ForegroundColor Red }
}

if ($Baseline) {
    $m = Get-PlanMemory ([DateTime]::UtcNow.AddMinutes(-60))
    Write-Host "最近 60 分钟，只有 albertdong：平均 $($m.Average)%，最高 $($m.Maximum)%（只作参考，不是标准）"
    $group = az resource list --name $OpenAiName --resource-type Microsoft.CognitiveServices/accounts --query '[0].resourceGroup' -o tsv; Assert-Az '查找 Azure OpenAI'
    Write-Host "`n模型的配额（capacity 的单位通常是每分钟 1,000 token）："
    az cognitiveservices account deployment list -g $group -n $OpenAiName --query '[].{name:name, model:properties.model.name, capacity:sku.capacity}' -o table; Assert-Az '读取配额'
    return
}

# ---- 第 1 至 3 条 ----
$page = Get-Page "$site/probe"
if ($page.Status -eq 403) { throw '网站拒绝了这台电脑。公网 IP 可能变了，请再运行 .\probe\setup.ps1' }
if ($page.Status -ne 200) { throw "网站返回 $($page.Status)，还没有启动好。过两分钟再试，或者看日志：az webapp log tail -g $ResourceGroup -n $SiteName" }
$probe = $page.Text | ConvertFrom-Json
if ($probe.agent.error) { throw ".NET 连不到 Python 容器：$($probe.agent.error)。如果刚部署，过两分钟再试；还是不行就看日志：az webapp log tail -g $ResourceGroup -n $SiteName" }

Write-Host "参考：.NET 用托管身份调用 embed-small：$($probe.webIdentity)"
Write-Host "参考：Python 通过 MCP 连到 .NET：$($probe.agent.mcp)"
Add-Result '1  Python 用托管身份调用 gpt-large' ($probe.agent.model -eq 'ok') $probe.agent.model

$mcp = Get-Page "$site/mcp"
Add-Result '2a 从外面访问 /mcp 返回 404' ($mcp.Status -eq 404) "返回 $($mcp.Status)"
$open = @(8000, 5190 | Where-Object { Test-Port $_ })
Add-Result '2b 从外面连不到 8000 和 5190 端口' ($open.Count -eq 0) $(if ($open) { "能连到：$open" } else { '都连不到' })

# 按值找标记，再按名称找 .NET 的设置，两种都要是 0。
$byName = @($probe.agent.environmentNames | Where-Object { $_ -match 'Probe__|AzureOpenAI__|AGENT_OPENAI_ENDPOINT' })
$leaked = @(@($probe.agent.leakedNames) + $byName | Where-Object { $_ } | Select-Object -Unique)
Add-Result '3  Python 看不到给 .NET 的设置' ($probe.markerIsSet -and $leaked.Count -eq 0) $(if (-not $probe.markerIsSet) { '.NET 自己也没有标记，这次检查无效' } else { "看到 $($leaked.Count) 项 $leaked" })

$h = $probe.agent.home
Write-Host "记录（不设标准）：Python 能写 /home：$($h.canWrite)；能写网站的程序文件：$($h.canWriteWebsiteFiles)；.NET 默认把登录密钥存进 /home：$($probe.defaultLoginKeysInHome)"

# ---- 第 4 条 ----
$memory = $null
if (-not $Quick) {
    $from = [DateTime]::UtcNow
    $starts = @{ web = @{}; agent = @{} }
    $failures = 0; $firstSiteFailures = 0; $programsMb = 0
    for ($i = 1; $i -le $Minutes; $i++) {
        $page = Get-Page "$site/status"
        $status = if ($page.Status -eq 200) { $page.Text | ConvertFrom-Json } else { $null }
        if ($status -and -not $status.agent.error) {
            $starts.web["$($status.web.startedAt)"] = 1
            $starts.agent["$($status.agent.startedAt)"] = 1
            $programsMb = [Math]::Max($programsMb, $status.web.memoryMb + $status.agent.memoryMb)
        }
        else { $failures++ }
        if ((Get-Page $FirstSite).Status -ne 200) { $firstSiteFailures++ }
        Write-Progress -Activity '第 4 条：内存' -Status "$i / $Minutes 分钟，两个程序最多用了 $programsMb MB" -PercentComplete (100 * $i / $Minutes)
        Start-Sleep -Seconds 60
    }
    Write-Progress -Activity '第 4 条：内存' -Completed
    Write-Host '等 3 分钟，让 Azure 的内存数据到齐……'
    Start-Sleep -Seconds 180
    $memory = Get-PlanMemory $from

    $noRestart = $starts.web.Count -eq 1 -and $starts.agent.Count -eq 1 -and $failures -eq 0
    Add-Result '4a 两个程序都没有重启' $noRestart "启动过 .NET $($starts.web.Count) 次、Python $($starts.agent.Count) 次，没有响应 $failures 次"
    Add-Result '4b albertdong 每次都正常响应' ($firstSiteFailures -eq 0) "检查 $Minutes 次，失败 $firstSiteFailures 次"
    Add-Result "4c 整个计划的内存最高 ≤ $MaxPlanPercent%" ($memory.Maximum -le $MaxPlanPercent) "最高 $($memory.Maximum)%，平均 $($memory.Average)%，$($memory.Points) 个数据点"
    Add-Result "4d 两个程序合计 ≤ $MaxProgramsMb MB" ($programsMb -gt 0 -and $programsMb -le $MaxProgramsMb) "最多 $programsMb MB"
}

@{ time = [DateTime]::UtcNow.ToString('u'); results = $results; memory = $memory; probe = $probe } | ConvertTo-Json -Depth 8 |
    Set-Content (Join-Path $PSScriptRoot 'result.json') -Encoding UTF8
$failed = @($results | Where-Object { -not $_.passed }).Count
if ($failed -eq 0) { Write-Host "`n$($results.Count) 项全部通过" -ForegroundColor Green } else { Write-Host "`n$failed 项不通过" -ForegroundColor Red }
if ($Quick) { Write-Host '第 4 条还没有检查：运行 .\probe\check.ps1' }
