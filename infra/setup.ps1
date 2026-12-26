# 建网站，或者更新它的设置。可以重复运行。先运行 az login，再推送代码，等 GitHub Actions 的 "Agent image" 成功。
#   .\infra\setup.ps1 -Preview   只看会改什么
#   .\infra\setup.ps1            只有这台电脑的公网 IP 能打开。IP 变了，再运行一次
#   .\infra\setup.ps1 -Public    所有人都能打开
# 改了 agent 文件夹里的代码以后，也要再运行一次，线上才会换成新的镜像。
param(
    [string]$SiteName = 'albertdong-food-label',
    [string]$ResourceGroup = 'rg-albertdong',
    [string]$PlanName = 'albertdong-plan',
    [string]$OpenAiName = 'fdy-airesume',
    [string]$ImageName = 'albertdong2020/food-label-agent',
    [switch]$Public,
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot
function Assert-Ok([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

$subscription = az account show --query name -o tsv; Assert-Ok '读取订阅（先运行 az login）'
$email = az account show --query user.name -o tsv; Assert-Ok '读取收预算邮件的地址'
if ("$email" -notmatch '@') { throw "Azure 登录里没有邮箱地址：$email" }
$openAiGroup = az resource list --name $OpenAiName --resource-type Microsoft.CognitiveServices/accounts --query '[0].resourceGroup' -o tsv; Assert-Ok '查找 Azure OpenAI'
if (-not $openAiGroup) { throw "订阅 $subscription 里没有 $OpenAiName，请先换到个人订阅" }
$location = az appservice plan show -g $ResourceGroup -n $PlanName --query location -o tsv; Assert-Ok '查找 App Service 计划'

# 镜像的标签是 agent 文件夹在 git 里的编号，和 .github/workflows/agent-image.yml 相同。
if (git -C $root status --porcelain -- agent) { throw 'agent 文件夹有没提交的改动，线上会用不到它们。请先提交并推送' }
$tag = git -C $root rev-parse HEAD:agent; Assert-Ok '读取 agent 的编号'
# Azure 会匿名下载镜像，所以先在这里匿名试一次。
try {
    $token = (Invoke-RestMethod "https://ghcr.io/token?scope=repository:${ImageName}:pull").token
    $accept = 'application/vnd.oci.image.index.v1+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json'
    Invoke-RestMethod "https://ghcr.io/v2/$ImageName/manifests/$tag" -Headers @{ Authorization = "Bearer $token"; Accept = $accept } | Out-Null
}
catch { throw "不能匿名下载镜像 ghcr.io/${ImageName}:$tag。请确认已经推送、GitHub Actions 已经成功，而且这个 package 已经改成 Public" }

$ip = ''
if (-not $Public) {
    $ip = (Invoke-RestMethod 'https://api.ipify.org?format=json').ip
    if ($ip -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "没有查到公网 IPv4：$ip" }
}

# Contentful 的编号和只读的 token，和本机开发用的相同。Online 开头的由 owner.ps1 存下，没有就不能登录，也不能写入。
$secrets = @{}
foreach ($line in dotnet user-secrets list --project (Join-Path $root 'src/FoodLabel.McpServer')) {
    if ($line -match '^(Contentful:(?:SpaceId|DeliveryToken)|Online:(?:ClientId|ObjectId|ManagementToken)) = (.+)$') { $secrets[$Matches[1]] = $Matches[2] }
}
if (-not $secrets['Contentful:SpaceId'] -or -not $secrets['Contentful:DeliveryToken']) { throw '本机的 user-secrets 里没有 Contentful:SpaceId 和 Contentful:DeliveryToken' }

Write-Host "订阅：$subscription"
Write-Host "网站：https://$SiteName.azurewebsites.net，$(if ($Public) { '所有人都能打开' } else { "只有 $ip 能打开" })"
$online = @($secrets.Keys | Where-Object { $_ -like 'Online:*' }).Count
if ($online -notin 0, 3) { throw '登录的设置不完整，请重新运行 .\infra\owner.ps1' }
Write-Host "登录和写入 Contentful：$(if ($online) { '有，只限你的账号' } else { '没有（要的话先运行 owner.ps1）' })"
Write-Host "预算邮件寄到：$email"

# 放在临时文件里，不放在命令行上：命令行别的程序看得到。
$file = Join-Path ([IO.Path]::GetTempPath()) "food-label-$([Guid]::NewGuid().ToString('N')).json"
$values = @{
    location = $location; resourceGroupName = $ResourceGroup; planName = $PlanName; siteName = $SiteName; image = "ghcr.io/${ImageName}:$tag"; allowedIp = $ip
    contentfulSpaceId = $secrets['Contentful:SpaceId']; contentfulDeliveryToken = $(if ($Preview) { 'hidden-in-preview' } else { $secrets['Contentful:DeliveryToken'] })
    ownerClientId = "$($secrets['Online:ClientId'])"; ownerObjectId = "$($secrets['Online:ObjectId'])"
    contentfulManagementToken = $(if ($Preview -and $online) { 'hidden-in-preview' } else { "$($secrets['Online:ManagementToken'])" })
    openAiName = $OpenAiName; openAiResourceGroupName = $openAiGroup; email = $email
}
$parameters = @{}
foreach ($key in $values.Keys) { $parameters[$key] = @{ value = $values[$key] } }
try {
    @{ '$schema' = 'https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#'; contentVersion = '1.0.0.0'; parameters = $parameters } |
        ConvertTo-Json -Depth 5 | Set-Content $file -Encoding ascii
    $arguments = @('--name', $SiteName, '--location', $location, '--template-file', "$PSScriptRoot/main.bicep", '--parameters', "@$file")
    if ($Preview) {
        az deployment sub what-if @arguments; Assert-Ok '预览'
        return
    }
    az deployment sub create @arguments -o none; Assert-Ok '部署'
}
finally { if (Test-Path $file) { Remove-Item $file } }
Write-Host '设置好了。第一次、或者改了 .NET 或页面，接着运行：.\infra\publish.ps1' -ForegroundColor Green
