@echo off
cd /d "%~dp0"
set "PATH=%~dp0bin;%PATH%"
where py >nul 2>&1
if errorlevel 1 (
  python arena_server.py
) else (
  py -3 arena_server.py
)
pause
