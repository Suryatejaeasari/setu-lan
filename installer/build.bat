@echo off
REM ============================================================
REM  Setu build: publishes the .NET apps, then builds both MSIs.
REM  Needs: .NET 10 SDK or newer, and WiX Toolset v3. See docs\BUILD.md.
REM  Run from this folder:  build.bat           (version below)
REM                    or:  build.bat 1.7.4     (another version)
REM  Every update needs a higher version number than the last one.
REM ============================================================
setlocal
cd /d "%~dp0"
set VER=1.7.3
if not "%~1"=="" set VER=%~1

REM --- are the tools there? The WiX installer sets the variable WIX but not PATH.
if defined WIX set "PATH=%WIX%bin;%PATH%"
where dotnet >nul 2>nul
if errorlevel 1 goto nodotnet
dotnet --list-sdks | findstr /R /B /C:"[1-9][0-9]\." >nul
if errorlevel 1 goto olddotnet
where candle >nul 2>nul
if errorlevel 1 goto nowix
echo Console address for the lab PCs:
findstr /C:"console" ..\src\Setu.Agent\setu.json
echo If that is not the address of this PC, press Ctrl+C and change setu.json (docs\BUILD.md, step 3).
echo.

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

:nodotnet
echo dotnet was not found. Install the .NET 10 SDK or newer, then open a new window. See docs\BUILD.md.
exit /b 1

:olddotnet
echo Your .NET SDK is too old. Setu needs version 10 or newer:
echo   winget install Microsoft.DotNet.SDK.10
echo Then open a new window. An older SDK can stay installed.
exit /b 1

:nowix
echo WiX v3 was not found. Install WiX Toolset v3.14, then open a new window. See docs\BUILD.md.
exit /b 1

:extra
echo The update service was published with extra files. Please open an issue with this message.
dir /b publish\Update
:err
echo.
echo *** BUILD FAILED - see the error above ***
exit /b 1
