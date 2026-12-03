@echo off
cd /d "%~dp0"
"python\python.exe" "tools\pack_work.py" %*
if errorlevel 1 pause
