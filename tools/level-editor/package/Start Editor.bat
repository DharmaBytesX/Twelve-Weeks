@echo off
cd /d "%~dp0"
if not exist "python\python.exe" (
  echo Extract the whole zip first, then run Start Editor.bat from the extracted folder.
  pause
  exit /b 1
)
"python\python.exe" "tools\start.py" %*
if errorlevel 1 pause
