@echo off
title Backstage Pass uninstaller
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0files\uninstall.ps1" %*
echo.
pause
