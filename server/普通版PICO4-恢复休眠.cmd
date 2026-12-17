@echo off
cd /d "%~dp0"
where py >nul 2>&1
if errorlevel 1 (
  python pico_awake.py stop
) else (
  py -3 pico_awake.py stop
)
pause
