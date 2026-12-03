@echo off
setlocal
cd /d "%~dp0"
set "TASK_PYTHON=%LOCALAPPDATA%\Programs\Python\Python311\python.exe"
if not exist "%TASK_PYTHON%" (
  echo Python 3.11 was not found. Install Python, then run this script again.
  pause
  exit /b 1
)
"%TASK_PYTHON%" "%~dp0Speech\setup_speech.py"
if errorlevel 1 (
  echo Speech setup did not complete. Please check the error above.
  pause
  exit /b 1
)
pause
