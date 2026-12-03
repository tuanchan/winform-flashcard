@echo off
setlocal
title FlashCards - Run
pushd "%~dp0"
if errorlevel 1 exit /b 1

where dotnet >nul 2>&1
if errorlevel 1 (
    echo .NET SDK was not found. Install the .NET 8 SDK, then run this file again.
    popd
    pause
    exit /b 1
)

if exist "%~dp0Tools\EdgeTts\python.exe" (
    "%~dp0Tools\EdgeTts\python.exe" -c "import importlib.metadata, sys; sys.exit(0 if importlib.metadata.version('edge-tts') == '7.4.2' else 1)" >nul 2>&1
    if errorlevel 1 (
        echo Updating bundled Edge TTS...
        "%~dp0Tools\EdgeTts\python.exe" -m pip install --upgrade --disable-pip-version-check edge-tts==7.4.2
        if errorlevel 1 (
            echo Edge TTS update failed. Check your connection and try again.
            popd
            pause
            exit /b 1
        )
    )
)

echo Building and starting FlashCards...
dotnet run --project "%~dp0TocflQuiz.csproj" --configuration Debug
set "TASK_EXIT_CODE=%ERRORLEVEL%"

if not "%TASK_EXIT_CODE%"=="0" (
    echo.
    echo FlashCards could not build or exited with code %TASK_EXIT_CODE%.
    echo Check the messages above.
    pause
)

popd
exit /b %TASK_EXIT_CODE%
