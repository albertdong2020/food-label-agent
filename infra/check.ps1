# 检查线上的网站。标准见 docs/07-demo-and-deploy-design.md 第 9 节和 docs/decisions.md 第 69 条。
#   .\infra\check.ps1            不花 token，约 1 分钟
#   .\infra\check.ps1 -Load      两次运行同时进行，再看 10 分钟内存，约 15 分钟、2 万 token
#   .\infra\check.ps1 -Limits    编造的 IP 地址绕不过限次。做完后，这台电脑 10 分钟内不能开始新的会话
#   .\infra\check.ps1 -Stop      手动触发一次自动停站，看完再启动
param(
    [switch]$Load,
    [switch]$Limits,
    [switch]$Stop,
    [int]$Minutes = 10,
    [string]$SiteName = 'albertdong-food-label',
    [string]$ResourceGroup = 'rg-albertdong',
    [string]$PlanName = 'albertdong-plan',
    [string]$Site = "https://$SiteName.azurewebsites.net",
    [string]$FirstSite = 'https://albertdong.azurewebsites.net/api/health'
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Net.Http
$client = [Net.Http.HttpClient]::new([Net.Http.HttpClientHandler]@{ UseCookies = $false; AllowAutoRedirect = $false })
$client.Timeout = [TimeSpan]::FromSeconds(120)
$MaxPlanPercent = 90 # 设计稿第 4 条，运行前定好
$script:failed = 0

function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

# 连不上时状态码是 0。
function Send([string]$method, [string]$url, $headers = @{}, $body = $null) {
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method), $url)
    foreach ($name in $headers.Keys) { [void]$request.Headers.TryAddWithoutValidation($name, [string]$headers[$name]) }
    if ($body) { $request.Content = [Net.Http.StringContent]::new(($body | ConvertTo-Json -Depth 5 -Compress), [Text.Encoding]::UTF8, 'application/json') }
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $json = $null
        if ("$($response.Content.Headers.ContentType)" -match 'json') { $json = $text | ConvertFrom-Json }
        return @{ Status = [int]$response.StatusCode; Text = $text; Json = $json; Headers = $response.Headers }
    }
    catch { return @{ Status = 0; Text = $_.Exception.Message; Json = $null; Headers = $null } }
}

function Add-Result([string]$name, [bool]$passed, [string]$detail) {
    if ($passed) { Write-Host "通过    $name　$detail" -ForegroundColor Green }
    else { $script:failed++; Write-Host "不通过  $name　$detail" -ForegroundColor Red }
}

# 像浏览器一样开始一个会话，返回以后每个请求要带的请求头。
function New-Visitor($more = @{}) {
    $answer = Send POST "$Site/api/visitor" (@{ Origin = $Site } + $more)
    if ($answer.Status -ne 200) { return @{ Status = $answer.Status } }
    $cookie = @($answer.Headers.GetValues('Set-Cookie'))[0].Split(';')[0]
    return @{ Status = 200; Headers = @{ Origin = $Site; Cookie = $cookie; 'X-Csrf-Token' = $answer.Json.csrfToken } }
}

function Get-Health {
    $health = Send GET "$Site/api/health"
    if ($health.Status -eq 403) { throw '网站拒绝了这台电脑。公网 IP 可能变了，请再运行 .\infra\setup.ps1' }
    return $health
}

$health = Get-Health
if ($health.Status -ne 200) { throw "网站返回 $($health.Status)，还没有启动好。过几分钟再试，或者看日志：az webapp log tail -g $ResourceGroup -n $SiteName" }

if ($Limits) {
    # 每次都编一个不同的地址。App Service 会把真正的地址加在最后，所以第 11 次一定要被拒绝。
    $answers = 1..12 | ForEach-Object { (New-Visitor @{ 'X-Forwarded-For' = "203.0.113.$_" }).Status }
    Add-Result '10 编造的 IP 地址绕不过限次' ($answers -contains 429) "$($answers -join ' ')"
    Write-Host '还要用手机的移动网络打开网站，点一次示例的 "Read the notice"：能用，才说明不是所有访客共用一个次数（公开以后才能试）。'
}
elseif ($Stop) {
    $id = az webapp show -g $ResourceGroup -n $SiteName --query id -o tsv; Assert-Az '查找网站'
    $workflow = $id -replace 'Microsoft.Web/sites/.*$', "Microsoft.Logic/workflows/$SiteName-budget-stop"
    # 网址里带密钥，不印出来
    $url = az rest --method post --url "https://management.azure.com$workflow/triggers/manual/listCallbackUrl?api-version=2019-05-01" --query value -o tsv; Assert-Az '读取停站程序的网址'
    Add-Result '18a 停站程序收到了' ((Send POST $url @{} @{ test = $true }).Status -in 200, 202) ''
    $state = ''
    for ($i = 0; $i -lt 24 -and $state -ne 'Stopped'; $i++) {
        Start-Sleep -Seconds 5
        $state = az webapp show -g $ResourceGroup -n $SiteName --query state -o tsv; Assert-Az '读取网站的状态'
    }
    Add-Result '18b 这个网站停下了' ($state -eq 'Stopped') $state
    $first = Send GET $FirstSite
    Add-Result '18c albertdong 不受影响' ($first.Status -eq 200) "返回 $($first.Status)"
    az webapp start -g $ResourceGroup -n $SiteName; Assert-Az '重新启动网站'
    Write-Host '已经重新启动，几分钟后可以打开。'
}
elseif ($Load) {
    $from = [DateTime]::UtcNow
    $body = @{ product = 'soup-08'; changes = @{ sodiumMilligrams = 380; unroundedSodiumMilligrams = 382 }; confirmed = $true }
    $runs = foreach ($i in 1..2) {
        $visitor = New-Visitor
        if ($visitor.Status -ne 200) { throw "不能开始会话：$($visitor.Status)" }
        $start = Send POST "$Site/api/runs" $visitor.Headers $body
        if ($start.Status -ne 202) { throw "不能开始运行：$($start.Text)" }
        @{ Visitor = $visitor; Id = $start.Json.id }
    }
    foreach ($run in $runs) {
        do { Start-Sleep -Seconds 2; $now = (Send GET "$Site/api/runs/$($run.Id)" $run.Visitor.Headers).Json } while ($now.status -eq 'Running')
        $found = if ($now.report) { @($now.report.issues).Count } else { 0 }
        $tokens = ($now.steps | Measure-Object -Property tokens -Sum).Sum
        Add-Result '4  两次运行同时进行' ($now.status -eq 'Waiting' -and $found -eq 5) "$($now.status)，找到 $found 处，$tokens token $($now.problem)"
    }
    $bad = 0; $firstBad = 0
    for ($i = 1; $i -le $Minutes; $i++) {
        $now = Send GET "$Site/api/health"
        if ($now.Status -ne 200 -or $now.Json.startedAt -ne $health.Json.startedAt -or $now.Json.agentStartedAt -ne $health.Json.agentStartedAt) { $bad++ }
        if ((Send GET $FirstSite).Status -ne 200) { $firstBad++ }
        Write-Progress -Activity '第 4 条：内存' -Status "$i / $Minutes 分钟" -PercentComplete (100 * $i / $Minutes)
        Start-Sleep -Seconds 60
    }
    Write-Progress -Activity '第 4 条：内存' -Completed
    Add-Result '4a 两个程序都没有重启' ($bad -eq 0) "检查 $Minutes 次，不正常 $bad 次"
    Add-Result '4b albertdong 每次都正常响应' ($firstBad -eq 0) "检查 $Minutes 次，失败 $firstBad 次"
    Write-Host '等 3 分钟，让 Azure 的内存数据到齐……'
    Start-Sleep -Seconds 180
    $plan = az appservice plan show -g $ResourceGroup -n $PlanName --query id -o tsv; Assert-Az '查找 App Service 计划'
    $json = az monitor metrics list --resource $plan --metric MemoryPercentage --interval PT1M --aggregation Average Maximum `
        --start-time $from.ToString('yyyy-MM-ddTHH:mm:ssZ') --end-time ([DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')) -o json; Assert-Az '读取内存'
    $points = @((($json | Out-String | ConvertFrom-Json).value[0].timeseries[0].data) | Where-Object { $null -ne $_.maximum })
    if ($points.Count -eq 0) { throw 'Azure 还没有这段时间的内存数据' }
    $maximum = [Math]::Round(($points | Measure-Object -Property maximum -Maximum).Maximum, 1)
    $average = [Math]::Round(($points | Measure-Object -Property average -Average).Average, 1)
    Add-Result "4c 整个计划的内存最高 ≤ $MaxPlanPercent%" ($maximum -le $MaxPlanPercent) "最高 $maximum%，平均 $average%，$($points.Count) 个数据点"
}
else {
    Add-Result '1  两个程序都启动了' ([bool]$health.Json.agentStartedAt) ".NET $($health.Json.startedAt)，Python $($health.Json.agentStartedAt)"
    $page = Send GET "$Site/"
    Add-Result '页面能打开，安全设置在' ($page.Status -eq 200 -and $page.Headers.Contains('Content-Security-Policy')) "返回 $($page.Status)"
    Add-Result '隐私说明能打开' ((Send GET "$Site/privacy/").Status -eq 200) ''
    Add-Result '"How it works" 能打开' ((Send GET "$Site/how-it-works/").Status -eq 200) ''
    Add-Result '产品页能打开' ((Send GET "$Site/products/soup-08/").Status -eq 200 -and (Send GET "$Site/api/products/soup-08").Status -eq 200) ''
    $catalog = (Send GET "$Site/api/catalog").Json
    Add-Result '产品来自 Contentful' ($catalog -and -not $catalog.isBackup) "$(@($catalog.products).Count) 个产品$(if ($catalog.isBackup) { '，是随程序带上的那份' })"
    $mcp = Send GET "$Site/mcp"
    Add-Result '2a 从外面访问 /mcp 返回 404' ($mcp.Status -eq 404) "返回 $($mcp.Status)"
    foreach ($path in '/approvals', '/company-rules') { $old = Send GET "$Site$path"; Add-Result "9  旧的批准接口 $path 没有开放" ($old.Status -eq 404) "返回 $($old.Status)" }
    $foreign = Send POST "$Site/api/visitor" @{ Origin = 'https://example.com' }
    Add-Result '7  别的网站发来的请求被拒绝' ($foreign.Status -eq 403) "返回 $($foreign.Status)"
    $open = @(8000, 5190 | Where-Object {
            $tcp = [Net.Sockets.TcpClient]::new()
            try { $tcp.ConnectAsync(([Uri]$Site).Host, $_).Wait(5000) -and $tcp.Connected } catch { $false } finally { $tcp.Dispose() }
        })
    Add-Result '2b 从外面连不到 8000 和 5190 端口' ($open.Count -eq 0) "$open"

    $id = az webapp show -g $ResourceGroup -n $SiteName --query id -o tsv; Assert-Az '查找网站'
    $agent = az rest --method get --url "https://management.azure.com$id/sitecontainers/agent?api-version=2024-11-01" --query properties -o json; Assert-Az '读取 Python 容器的设置'
    $agent = $agent | Out-String | ConvertFrom-Json
    $given = @($agent.environmentVariables | ForEach-Object { $_.name })
    Add-Result '3  没有把给 .NET 的设置传给 Python' ($agent.inheritAppSettingsAndConnectionStrings -eq $false -and "$given" -eq 'AZURE_OPENAI_ENDPOINT') "只给了：$given"
    # 只看名称，不读值。能写的 token 不能给 Python，上面第 3 条查过了。
    $names = az webapp config appsettings list -g $ResourceGroup -n $SiteName --query '[].name' -o tsv; Assert-Az '读取设置的名称'
    Add-Result '没有旧的批准密钥' (-not ($names -match 'Approval')) ''
    $signIn = Send GET "$Site/owner/sign-in"
    if ($names -match 'ManagementToken') {
        $settings = @($names -match '^Owner__(TenantId|ClientId|ObjectId)$').Count
        $target = "$($signIn.Headers.Location)"
        Add-Result '9  登录会去 Microsoft，再回到这个网站' ($settings -eq 3 -and $signIn.Status -eq 302 -and $target -like 'https://login.microsoftonline.com/*' -and $target -like "*redirect_uri=$([Uri]::EscapeDataString("$Site/signin-oidc"))*") "返回 $($signIn.Status)"
        # 编一个登录的 cookie，和 App Service 登录用的请求头
        $fake = @{ Origin = $Site; Cookie = "__Host-owner=$('0' * 32).$('A' * 64)"; 'X-Csrf-Token' = 'A' * 64; 'X-MS-CLIENT-PRINCIPAL-ID' = 'albert' }
        $answer = Send POST "$Site/api/proposals/$([Guid]::NewGuid())/approve" $fake
        Add-Result '9  伪造的登录被拒绝' ($answer.Status -eq 401) "返回 $($answer.Status)"
        $answer = Send POST "$Site/signin-oidc" @{ Origin = 'https://login.microsoftonline.com' } @{ id_token = 'x' }
        Add-Result '9  没有经过 Microsoft 的登录没有用' (-not ("$($answer.Headers)" -match '__Host-owner=\w')) "返回 $($answer.Status)"
    }
    else { Add-Result '线上不能登录，也没有能写 Contentful 的 token' ($signIn.Status -eq 404) "返回 $($signIn.Status)" }
}
if ($script:failed) { Write-Host "`n$($script:failed) 项不通过" -ForegroundColor Red } else { Write-Host "`n全部通过" -ForegroundColor Green }
