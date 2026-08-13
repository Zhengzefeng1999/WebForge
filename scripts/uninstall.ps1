# WebForge uninstaller (per-user)
# Removes shortcut, registry entries and the install dir.
# NOTE: your Vault folders (the HTML collections) are NOT touched.
$ErrorActionPreference = 'SilentlyContinue'

$InstallDir = Join-Path $env:LOCALAPPDATA 'Programs\WebForge'
$Programs   = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$LnkPath    = Join-Path $Programs 'WebForge.lnk'

# 1. Close running instance
Stop-Process -Name WebForge -Force

# 2. Remove start menu shortcut
Remove-Item -Path $LnkPath -Force

# 3. Remove registry entries
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\WebForge.exe' -Recurse -Force
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WebForge' -Recurse -Force

# 4. Remove install dir (app only; vault data lives elsewhere and is kept)
if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
}

Write-Host 'WebForge removed. Your Vault folders were not touched.'
