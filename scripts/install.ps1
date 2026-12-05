# WebForge installer (per-user, no admin required)
# Registers the app into Windows so it shows in Start menu, Win+R, and Settings > Apps.
# Re-run after each release to update (idempotent).
$ErrorActionPreference = 'Stop'

$ScriptDir   = Split-Path -Parent $MyInvocation.MyCommand.Path
# exe 来源：优先同目录（安装包 zip 解压后布局），其次仓库 publish/ 目录（开发机直装）
$ExeSource   = Join-Path $ScriptDir 'WebForge.exe'
if (-not (Test-Path $ExeSource)) {
    $ExeSource = Join-Path $ScriptDir '..\publish\WebForge.exe'
}
$InstallDir  = Join-Path $env:LOCALAPPDATA 'Programs\WebForge'
$ExeTarget   = Join-Path $InstallDir 'WebForge.exe'

if (-not (Test-Path $ExeSource)) {
    Write-Error "publish\WebForge.exe not found. Run 'dotnet publish src/WebForge.App -c Release -r win-x64 --self-contained true -o publish' first."
}
$Version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Resolve-Path -LiteralPath $ExeSource).Path).ProductVersion -split '\+', 2 |
    Select-Object -First 1
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid WebForge executable version.' }

# 1. Copy exe to per-user install dir (stable location, survives dev folder moves)
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path $ExeSource -Destination $ExeTarget -Force
Write-Host "Installed: $ExeTarget"

# 2. Start menu shortcut (search "WebForge", pin to taskbar works)
$Programs = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$LnkPath  = Join-Path $Programs 'WebForge.lnk'
$Shell = New-Object -ComObject WScript.Shell
$Lnk = $Shell.CreateShortcut($LnkPath)
$Lnk.TargetPath       = $ExeTarget
$Lnk.WorkingDirectory = $InstallDir
$Lnk.IconLocation     = "$ExeTarget,0"
$Lnk.Description      = 'WebForge - HTML bookmark manager'
$Lnk.Save()
Write-Host "Start menu shortcut: $LnkPath"

# 3. App Paths registry -> Win+R "webforge" launches the app
$AppPaths = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\WebForge.exe'
New-Item -Path $AppPaths -Force | Out-Null
Set-ItemProperty -Path $AppPaths -Name '(Default)' -Value $ExeTarget
Set-ItemProperty -Path $AppPaths -Name 'Path' -Value $InstallDir
Write-Host 'App Paths registered (Win+R: webforge)'

# 4. Copy uninstaller into install dir
Copy-Item -Path (Join-Path $ScriptDir 'uninstall.ps1') -Destination (Join-Path $InstallDir 'uninstall.ps1') -Force

# 5. Uninstall registry entry -> appears in Settings > Apps > Installed apps
$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WebForge'
New-Item -Path $UninstallKey -Force | Out-Null
Set-ItemProperty -Path $UninstallKey -Name 'DisplayName'      -Value 'WebForge'
Set-ItemProperty -Path $UninstallKey -Name 'DisplayVersion'   -Value $Version
Set-ItemProperty -Path $UninstallKey -Name 'Publisher'        -Value 'Zhengzefeng'
Set-ItemProperty -Path $UninstallKey -Name 'InstallLocation'  -Value $InstallDir
Set-ItemProperty -Path $UninstallKey -Name 'DisplayIcon'      -Value $ExeTarget
$UninstallScript = Join-Path $InstallDir 'uninstall.ps1'
Set-ItemProperty -Path $UninstallKey -Name 'UninstallString'  -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$UninstallScript`""

Write-Host ''
Write-Host 'Done. Press Win, search WebForge, or Win+R -> webforge.'
Write-Host 'Uninstall via Settings > Apps > Installed apps > WebForge.'
