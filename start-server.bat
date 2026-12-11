@echo off
setlocal
title Lensing Server
cd /d "%~dp0"
set "DIR=%~1"
if "%DIR%"=="" set "DIR=%USERPROFILE%\Downloads"
if not exist "%DIR%" set "DIR=%~dp0downloads"
lensing.exe serve --port 8765 --dir "%DIR%"
