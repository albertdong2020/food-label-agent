# 第 7a 步：编译 .NET 程序，发布到试验网站。Python 的镜像由 GitHub Actions 做，这里不管。
param(
    [string]$SiteName = 'albertdong-food-label',
    [string]$ResourceGroup = 'rg-albertdong'
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
function Assert-Ok([string]$what) { if ($LASTEXITCODE -ne 0) { throw "没有成功：$what" } }

$vectors = Join-Path $PSScriptRoot '../eval/retrieval/cache/text-embedding-3-small.bin'
if (-not (Test-Path $vectors)) { throw "没有向量文件 $vectors，请先运行 dotnet run --project src/FoodLabel.RetrievalEval -- compare" }

$work = Join-Path ([IO.Path]::GetTempPath()) "food-label-$([Guid]::NewGuid().ToString('N'))"
$app = Join-Path $work 'app'
$zip = Join-Path $work 'app.zip'
try {
    dotnet publish (Join-Path $PSScriptRoot 'web') -c Release -o $app; Assert-Ok 'dotnet publish'

    # 不用 Compress-Archive：Windows PowerShell 5.1 会写成反斜杠，Linux 认不出文件夹。用 Windows 自带的 tar。
    Push-Location $app
    try { & "$env:SystemRoot\System32\tar.exe" -a -cf $zip (Get-ChildItem -Name); Assert-Ok '打包' }
    finally { Pop-Location }

    az webapp deploy --resource-group $ResourceGroup --name $SiteName --src-path $zip --type zip -o none
    # 第一次发布时，Azure 可能报错，但网站随后会正常启动，所以只提醒，由 check.ps1 判断。
    if ($LASTEXITCODE -ne 0) { Write-Warning "Azure 报告了错误。先照常运行 check.ps1 -Quick；不行再看日志：az webapp log tail -g $ResourceGroup -n $SiteName" }
}
finally { if (Test-Path $work) { Remove-Item $work -Recurse } }
Write-Host '等两三分钟，再运行：.\probe\check.ps1 -Quick' -ForegroundColor Green
