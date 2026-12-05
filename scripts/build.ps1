# WebForge v3.0 一键构建与发布脚本
# 依次执行：前端构建 -> 自动化测试 -> 单文件发布 -> 可选安装包
param([switch]$Package)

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
        npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed.' }
    }
    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed.' }
} finally {
    Pop-Location
}

Write-Host '[2/3] Running automated tests...' -ForegroundColor Cyan
dotnet test $TestProj -c Release -m:1 --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw 'Automated tests failed.' }

Write-Host '[3/3] Publishing self-contained single-file WebForge.exe...' -ForegroundColor Cyan
dotnet publish $AppProj -c Release -r win-x64 --self-contained true -o $PublishDir -m:1 --disable-build-servers
if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }

$Exe = Join-Path $PublishDir 'WebForge.exe'
if (-not (Test-Path -LiteralPath $Exe -PathType Leaf)) { throw 'Published WebForge.exe was not found.' }
$SizeMB = [Math]::Round((Get-Item -LiteralPath $Exe).Length / 1MB, 1)
Write-Host "Build succeeded: $Exe ($SizeMB MB)" -ForegroundColor Green

if ($Package) {
    $Version = (Get-Item -LiteralPath $Exe).VersionInfo.ProductVersion -split '\+', 2 | Select-Object -First 1
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Published WebForge.exe has an invalid release version.' }
    $ReleaseDir = Join-Path $Root 'release'
    New-Item -Path $ReleaseDir -ItemType Directory -Force | Out-Null
    $Asset = Join-Path $ReleaseDir "WebForge-v$Version.exe"
    $Zip = Join-Path $ReleaseDir "WebForge-v$Version-setup.zip"
    $TemporaryZip = "$Zip.$([Guid]::NewGuid().ToString('N')).tmp"
    $PackageFiles = [ordered]@{
        'WebForge.exe' = $Exe
        'install.ps1' = Join-Path $PSScriptRoot 'install.ps1'
        'uninstall.ps1' = Join-Path $PSScriptRoot 'uninstall.ps1'
        '安装.bat' = Join-Path $PSScriptRoot '安装.bat'
        '安装说明.txt' = Join-Path $PSScriptRoot '安装说明.txt'
        'user-guide.html' = Join-Path $Root 'docs\user-guide.html'
        'extension/background.js' = Join-Path $Root 'extension\background.js'
        'extension/manifest.json' = Join-Path $Root 'extension\manifest.json'
        'extension/popup.html' = Join-Path $Root 'extension\popup.html'
        'extension/popup.js' = Join-Path $Root 'extension\popup.js'
    }
    foreach ($Icon in Get-ChildItem -LiteralPath (Join-Path $Root 'extension\icons') -File -Filter '*.png') {
        $PackageFiles["extension/icons/$($Icon.Name)"] = $Icon.FullName
    }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    try {
        $Archive = [IO.Compression.ZipFile]::Open($TemporaryZip, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($Entry in $PackageFiles.GetEnumerator()) {
                [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $Archive, $Entry.Value, $Entry.Key, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            }
        } finally {
            $Archive.Dispose()
        }
        Move-Item -LiteralPath $TemporaryZip -Destination $Zip -Force
        Copy-Item -LiteralPath $Exe -Destination $Asset -Force
    } finally {
        if (Test-Path -LiteralPath $TemporaryZip) { Remove-Item -LiteralPath $TemporaryZip }
    }
    Write-Host "Release assets: $Asset, $Zip" -ForegroundColor Green
}
