# 准备线上的登录：建登录用的应用，收下能写 Contentful 的 token。都存进本机的 user-secrets，接着运行 setup.ps1 才会传到线上。
#   .\infra\owner.ps1            第一次，或者换 token
#   .\infra\owner.ps1 -Remove    线上不再要登录和写入。之后运行 setup.ps1，再到 Contentful 作废 token
param(
    [string]$SiteName = 'albertdong-food-label',
    [string]$AppName = 'Food label agent sign-in',
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$project = Join-Path (Split-Path $PSScriptRoot) 'src/FoodLabel.McpServer'
function Assert-Ok([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

# 名称用 Online 开头：本机运行的 server 不认，所以本机不受影响。
if ($Remove) {
    foreach ($name in 'ClientId', 'ObjectId', 'ManagementToken') { dotnet user-secrets remove "Online:$name" --project $project; Assert-Ok "删除 Online:$name" }
    Write-Host '本机的已经删掉。接着运行 .\infra\setup.ps1 -Public，线上的才会去掉。最后到 Contentful 作废这个 token。' -ForegroundColor Green
    return
}

$account = az ad signed-in-user show --query id -o tsv; Assert-Ok '读取你的账号（先运行 az login）'
$redirect = "https://$SiteName.azurewebsites.net/signin-oidc"
$client = az ad app list --filter "displayName eq '$AppName'" --query '[0].appId' -o tsv; Assert-Ok '查找登录用的应用'
if ($client) {
    az ad app update --id $client --sign-in-audience AzureADMyOrg --web-redirect-uris $redirect --enable-id-token-issuance true; Assert-Ok '更新登录用的应用'
}
else {
    # 只有这个租户里的账号能登录。没有密码，也不要任何权限。
    $client = az ad app create --display-name $AppName --sign-in-audience AzureADMyOrg --web-redirect-uris $redirect --enable-id-token-issuance true --query appId -o tsv; Assert-Ok '建立登录用的应用'
    az ad sp create --id $client -o none; Assert-Ok '在租户里启用这个应用'
}
Write-Host "登录用的应用：$AppName（$client）"

# 输入时不显示，也不放在命令行上。
$secure = Read-Host '粘贴新的 Contentful Management token，然后按回车' -AsSecureString
$token = [Net.NetworkCredential]::new('', $secure).Password.Trim()
if ($token.Length -lt 20 -or $token -match '\s') { throw '这不像一个 token，什么都没有保存' }

$secrets = @{}
foreach ($line in dotnet user-secrets list --project $project) { if ($line -match '^(Contentful:(?:SpaceId|ManagementToken)) = (.+)$') { $secrets[$Matches[1]] = $Matches[2] } }
if ($token -eq $secrets['Contentful:ManagementToken']) { throw '这是本机正在用的 token。请为线上另外建一个，出问题时才能单独作废' }
# 只读一次，确认能用、而且是同一个 space
try { Invoke-RestMethod "https://api.contentful.com/spaces/$($secrets['Contentful:SpaceId'])/environments/master/entries?limit=1" -Headers @{ Authorization = "Bearer $token" } | Out-Null }
catch { throw "Contentful 不接受这个 token，什么都没有保存：$($_.Exception.Message)" }

@{ 'Online:ClientId' = $client; 'Online:ObjectId' = $account; 'Online:ManagementToken' = $token } | ConvertTo-Json | dotnet user-secrets set --project $project | Out-Null; Assert-Ok '保存到 user-secrets'
Write-Host '保存好了。接着运行：.\infra\setup.ps1 -Public -Preview' -ForegroundColor Green
