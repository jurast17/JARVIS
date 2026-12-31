@echo off
rem JARVIS update helper. Started by JARVIS with: Update.cmd <pid> "<staging folder>" "<app folder>".
rem It waits up to 60 s for that JARVIS to close, clears any stray cross-session JARVIS.exe locks, copies the new files over the old ones and starts JARVIS again.
rem If anything fails it opens the releases page and starts the old copy. ping is the pause: timeout needs a console.
setlocal
set /a n=0
:wait
tasklist /FI "PID eq %1" /NH 2>nul | find /I "JARVIS" >nul
if errorlevel 1 goto copy
set /a n+=1
if %n% GEQ 60 goto fail
ping -n 2 127.0.0.1 >nul
goto wait
:copy
tasklist /FI "IMAGENAME eq JARVIS.exe" /NH 2>nul | find /I "JARVIS.exe" >nul
if not errorlevel 1 (
  taskkill /F /IM JARVIS.exe >nul 2>&1
  ping -n 2 127.0.0.1 >nul
)
robocopy "%~2" "%~3" /E /IS /IT /R:5 /W:1 /NFL /NDL /NP /LOG:"%~dp0update.log" >nul
if errorlevel 8 goto fail
start "" "%~3\JARVIS.exe"
exit /b 0
:fail
start "" "https://github.com/jurast17/JARVIS/releases"
start "" "%~3\JARVIS.exe"
exit /b 1
