@echo off
REM ============================================================
REM  Setu build: publishes the .NET apps, then builds both MSIs.
REM  Needs: .NET 8 SDK (dotnet) and WiX v3 (candle/light) on PATH.
REM  Run from this folder:  build.bat           (version below)
REM                    or:  build.bat 1.7.2     (another version)
REM  Every update needs a higher version number than the last one.
REM ============================================================
setlocal
cd /d "%~dp0"
set VER=1.7.1
if not "%~1"=="" set VER=%~1
set OPT=-c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:Version=%VER%
echo Building Setu %VER%
if exist publish rmdir /s /q publish
if exist Setu-Agent.msi del Setu-Agent.msi
if exist Setu-Console.msi del Setu-Console.msi

echo.
echo === [1/5] Publishing Setu Console ===
dotnet publish ..\src\Setu.Console\Setu.Console.csproj %OPT% -p:IncludeNativeLibrariesForSelfExtract=true -o publish\Console
if errorlevel 1 goto err

echo.
echo === [2/5] Publishing Setu Agent ===
dotnet publish ..\src\Setu.Agent\Setu.Agent.csproj %OPT% -p:IncludeNativeLibrariesForSelfExtract=true -o publish\Agent
if errorlevel 1 goto err

echo.
echo === [3/5] Publishing the update service ===
REM No self-extract here: a service must not unpack files into a temp folder.
dotnet publish ..\src\Setu.Update\Setu.Update.csproj %OPT% -o publish\Update
if errorlevel 1 goto err
if exist publish\Update\*.dll goto extra

echo.
echo Is this the PC that runs Setu Console, signed in as the user who runs it?
echo   Y = agents trust only this console, and it can send them updates (recommended)
echo   N = each agent trusts the first console that approves it, no automatic updates
choice /C YN /N /M "Y or N: "
if errorlevel 2 goto nopin
start "" /wait publish\Console\SetuConsole.exe --pin-agents "%~dp0publish\Agent\setu.json"
if errorlevel 1 goto err
findstr /C:"consolePin" publish\Agent\setu.json >nul
if errorlevel 1 goto err
echo Console identity added to the agent.
:nopin

echo.
echo === [4/5] Building Setu-Agent.msi ===
candle -nologo -arch x64 -dVersion=%VER%.0 Setu-Agent.wxs
if errorlevel 1 goto err
light -nologo -sice:ICE61 -out Setu-Agent.msi Setu-Agent.wixobj
if errorlevel 1 goto err

echo.
echo === [5/5] Building Setu-Console.msi (it carries Setu-Agent.msi) ===
candle -nologo -arch x64 -dVersion=%VER%.0 -ext WixFirewallExtension Setu-Console.wxs
if errorlevel 1 goto err
light -nologo -ext WixFirewallExtension -sice:ICE61 -out Setu-Console.msi Setu-Console.wixobj
if errorlevel 1 goto err

echo.
echo === DONE: Setu %VER% ===
echo   Setu-Console.msi   install it on your PC. It sends the update to the lab PCs.
echo   Setu-Agent.msi     only for PCs that do not have Setu 1.6 or newer yet.
goto :eof

:extra
echo The update service was published with extra files. Please open an issue with this message.
dir /b publish\Update
:err
echo.
echo *** BUILD FAILED - see the error above ***
exit /b 1
