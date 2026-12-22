@echo off
if "%~1"=="" (
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0shell.ps1"
    exit /b 0
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0shell.ps1" %*
