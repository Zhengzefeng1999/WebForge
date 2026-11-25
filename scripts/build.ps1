# WebForge v3.0 一键构建与发布脚本
# 依次执行：前端构建 -> 自动化测试 -> 单文件 Release 发布
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$FrontendDir = Join-Path $Root 'src\WebForge.Frontend'
$AppProj = Join-Path $Root 'src\WebForge.App\WebForge.App.csproj'
$TestProj = Join-Path $Root 'tests\WebForge.Tests\WebForge.Tests.csproj'
$PublishDir = Join-Path $Root 'publish'

Write-Host '[1/3] Building React + Monaco + xterm frontend...' -ForegroundColor Cyan
Push-Location $FrontendDir
try {
    if (-not (Test-Path (Join-Path $FrontendDir 'node_modules'))) {
        npm install --no-audit --no-fund
    }
    npm run build
} finally {
    Pop-Location
}

Write-Host '[2/3] Running automated tests...' -ForegroundColor Cyan
dotnet test $TestProj -c Release

Write-Host '[3/3] Publishing self-contained single-file WebForge.exe...' -ForegroundColor Cyan
dotnet publish $AppProj -c Release -r win-x64 --self-contained true -o $PublishDir

$Exe = Join-Path $PublishDir 'WebForge.exe'
if (Test-Path $Exe) {
    $SizeMB = [Math]::Round((Get-Item $Exe).Length / 1MB, 1)
    Write-Host "Build succeeded: $Exe ($SizeMB MB)" -ForegroundColor Green
}
