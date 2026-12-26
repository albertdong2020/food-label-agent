# 测试、做页面、编译 .NET，发布到网站。Python 的镜像由 GitHub Actions 做，这里不管。先运行 setup.ps1。
param(
    [string]$SiteName = 'albertdong-food-label',
    [string]$ResourceGroup = 'rg-albertdong',
    [string]$PackageOnly = '', # 只把发布的文件做到这个文件夹，不上传。检查用
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot
function Assert-Ok([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

$vectors = Join-Path $root 'eval/retrieval/cache/text-embedding-3-small.bin'
if (-not (Test-Path $vectors)) { throw "没有向量文件 $vectors，请先运行 dotnet run --project src/FoodLabel.RetrievalEval -- compare" }

# Release：不碰正在运行的 Debug 版
if (-not $SkipTests) { dotnet test (Join-Path $root 'FoodLabelAgent.slnx') -c Release; Assert-Ok '.NET 的测试' }
Push-Location (Join-Path $root 'src/Web')
try {
    npm ci; Assert-Ok 'npm ci'
    if (-not $SkipTests) { npm test; Assert-Ok '页面的测试' }
    npm run build; Assert-Ok '做页面'
}
finally { Pop-Location }

$work = Join-Path ([IO.Path]::GetTempPath()) "food-label-$([Guid]::NewGuid().ToString('N'))"
$app = if ($PackageOnly) { $PackageOnly } else { Join-Path $work 'app' }
$zip = Join-Path $work 'app.zip'
try {
    dotnet publish (Join-Path $root 'src/FoodLabel.McpServer') -c Release -o $app; Assert-Ok 'dotnet publish'
    foreach ($file in 'wwwroot/index.html', 'wwwroot/products/index.html', 'wwwroot/how-it-works/index.html', 'docs/sources/2026-12-24/manifest.csv', 'eval/retrieval/cache/text-embedding-3-small.bin', 'data/products/soup-08.json', 'data/ingredients.json', 'data/sample-notices.json') {
        if (-not (Test-Path (Join-Path $app $file))) { throw "发布的文件里缺少 $file" }
    }
    # 只该有上面那几样资料。答案和注入题目不能上线。
    if (Get-ChildItem (Join-Path $app 'data') | Where-Object { $_.Name -notin 'products', 'ingredients.json', 'sample-notices.json' }) { throw '发布的文件里有不该上线的资料' }
    if ($PackageOnly) { return }

    # 不用 Compress-Archive：Windows PowerShell 5.1 会写成反斜杠，Linux 认不出文件夹。用 Windows 自带的 tar。
    Push-Location $app
    try { & "$env:SystemRoot\System32\tar.exe" -a -cf $zip (Get-ChildItem -Name); Assert-Ok '打包' }
    finally { Pop-Location }

    az webapp start -g $ResourceGroup -n $SiteName; Assert-Ok '启动网站'
    az webapp deploy --resource-group $ResourceGroup --name $SiteName --src-path $zip --type zip -o none
    # Azure 可能报错，但网站随后会正常启动（docs/decisions.md 第 50 条），所以只提醒，由 check.ps1 判断。
    if ($LASTEXITCODE -ne 0) { Write-Warning "Azure 报告了错误。先照常运行 check.ps1；不行再看日志：az webapp log tail -g $ResourceGroup -n $SiteName" }
}
finally { if (Test-Path $work) { Remove-Item $work -Recurse } }
Write-Host '等四五分钟，再运行：.\infra\check.ps1' -ForegroundColor Green
