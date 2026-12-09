@echo off
setlocal
title TurboGet Server
cd /d "%~dp0"
set "DIR=%~1"
if "%DIR%"=="" set "DIR=%USERPROFILE%\Downloads"
if not exist "%DIR%" set "DIR=%~dp0downloads"
turboget.exe serve --port 8765 --dir "%DIR%"
