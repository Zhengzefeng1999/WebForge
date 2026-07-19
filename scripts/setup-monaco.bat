@echo off
REM ═══════════════════════════════════════
REM WebForge — Monaco Editor 下载脚本
REM ═══════════════════════════════════════
REM 从 GitHub 下载 Monaco Editor 并解压到正确位置

set MONACO_VERSION=0.52.2
set DOWNLOAD_URL=https://github.com/microsoft/monaco-editor/releases/download/v%MONACO_VERSION%/monaco-editor-%MONACO_VERSION%.tgz
set TARGET_DIR=src\WebForge.App\Resources\monaco-editor
set TEMP_FILE=%TEMP%\monaco-editor.tgz

echo [WebForge] 下载 Monaco Editor v%MONACO_VERSION%...

if not exist "%TARGET_DIR%" mkdir "%TARGET_DIR%"

REM 方法 1: 使用 curl 下载
curl -L --insecure -o "%TEMP_FILE%" "%DOWNLOAD_URL%"
if %ERRORLEVEL% neq 0 (
    echo [错误] 下载失败！请手动下载并解压到 %TARGET_DIR%
    echo 下载地址: %DOWNLOAD_URL%
    pause
    exit /b 1
)

REM 解压 (需要 tar 命令，Windows 10 1803+ 自带)
tar -xzf "%TEMP_FILE%" -C "%TARGET_DIR%" --strip-components=1
if %ERRORLEVEL% neq 0 (
    echo [错误] 解压失败！请手动解压 %TEMP_FILE% 到 %TARGET_DIR%
    pause
    exit /b 1
)

del "%TEMP_FILE%"
echo [WebForge] Monaco Editor 安装完成！
echo 路径: %TARGET_DIR%
pause
