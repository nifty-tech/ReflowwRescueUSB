@echo off
REM Builds ReflowwPcAgent.exe (single self-contained GUI app, ~45 MB, asks for admin when run).
REM Needs the .NET 8 SDK:  winget install Microsoft.DotNet.SDK.8
set AVALONIA_TELEMETRY_OPTOUT=1
cd /d "%~dp0ReflowwPcAgent"
dotnet publish -c Release -r win-x64 -o "%~dp0dist" || goto :fail
if exist "%~dp0tools" xcopy /E /I /Y "%~dp0tools" "%~dp0dist\tools" >nul
echo.
echo  Built: %~dp0dist\ReflowwPcAgent.exe
echo  Copy the dist folder to the tech USB, and upload the exe to Refloww at
echo  public/downloads/ReflowwPcAgent.exe so the "Download agent" link works.
pause
exit /b 0
:fail
echo.
echo  Build failed. Is the .NET 8 SDK installed?  winget install Microsoft.DotNet.SDK.8
pause
exit /b 1
