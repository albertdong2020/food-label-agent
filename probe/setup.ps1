# 第 7a 步：建试验网站，或者更新它。可以重复运行。先运行 az login。
#   .\probe\setup.ps1 -Preview   只看会改什么
#   .\probe\setup.ps1            真的建。你的公网 IP 变了，再运行一次就行
param(
    [string]$SiteName = 'albertdong-food-label',
    [string]$ResourceGroup = 'rg-albertdong',
    [string]$PlanName = 'albertdong-plan',
    [string]$OpenAiName = 'fdy-airesume',
    [string]$ImageName = 'albertdong2020/food-label-probe',
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

$subscription = az account show --query name -o tsv; Assert-Az '读取订阅（先运行 az login）'
$openAiGroup = az resource list --name $OpenAiName --resource-type Microsoft.CognitiveServices/accounts --query '[0].resourceGroup' -o tsv; Assert-Az '查找 Azure OpenAI'
if (-not $openAiGroup) { throw "订阅 $subscription 里没有 $OpenAiName，请先换到个人订阅" }

# Azure 会匿名下载镜像，所以先在这里匿名试一次。
try {
    $token = (Invoke-RestMethod "https://ghcr.io/token?scope=repository:${ImageName}:pull").token
    $accept = 'application/vnd.oci.image.index.v1+json, application/vnd.oci.image.manifest.v1+json, application/vnd.docker.distribution.manifest.v2+json'
    Invoke-RestMethod "https://ghcr.io/v2/$ImageName/manifests/latest" -Headers @{ Authorization = "Bearer $token"; Accept = $accept } | Out-Null
}
catch { throw "不能匿名下载镜像 ghcr.io/$ImageName。请确认 GitHub Actions 已经成功，而且这个 package 已经改成 Public" }

$ip = (Invoke-RestMethod 'https://api.ipify.org?format=json').ip
if ($ip -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw "没有查到公网 IPv4：$ip" }

Write-Host "订阅：$subscription"
Write-Host "网站：https://$SiteName.azurewebsites.net，只有 $ip 能打开"

$arguments = @('--resource-group', $ResourceGroup, '--name', "$SiteName-probe", '--template-file', "$PSScriptRoot/site.bicep", '--parameters',
    "planName=$PlanName", "siteName=$SiteName", "image=ghcr.io/${ImageName}:latest", "allowedIp=$ip",
    "openAiName=$OpenAiName", "openAiResourceGroupName=$openAiGroup")
if ($Preview) {
    az deployment group what-if @arguments; Assert-Az '预览'
    return
}
az deployment group create @arguments -o none; Assert-Az '部署'
Write-Host '资源建好了。下一步：.\probe\publish.ps1' -ForegroundColor Green
