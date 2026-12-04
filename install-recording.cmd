@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-recording.ps1" %*
if errorlevel 1 (
  echo Recording component setup failed. See the message above.
  pause
  exit /b 1
)
echo Done. You can close this window and open FlyPin.
pause
