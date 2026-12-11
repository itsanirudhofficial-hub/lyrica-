@echo off
setlocal
set ROOT=%~dp0
if not exist "%ROOT%bin\Lyrica.exe" (
    call "%ROOT%build.bat"
    if errorlevel 1 exit /b 1
)
start "" "%ROOT%bin\Lyrica.exe" --open
