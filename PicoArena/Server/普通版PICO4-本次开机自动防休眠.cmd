@echo off
cd /d "%~dp0"
where py >nul 2>&1
if errorlevel 1 (
  python pico_awake.py arm
) else (
  py -3 pico_awake.py arm
)
pause
