SETU INSTALLERS (WiX v3, wrapping the .NET 8 self-contained publish)
====================================================================

PREREQUISITES (build PC only)
  - .NET 8 SDK       (dotnet on PATH)
  - WiX Toolset v3   (candle.exe, light.exe on PATH)

BUILD
  > cd installer
  > build.bat
  Produces Setu-Console.msi and Setu-Agent.msi in this folder.
  build.bat first runs `dotnet publish` for both apps into
  installer\publish\Console and installer\publish\Agent, then compiles
  the two MSIs from those folders.

WHAT GETS INSTALLED
  Setu-Console.msi  -> C:\Program Files\Setu\Console\SetuConsole.exe
      + setu.json, setu.ico
      + Start-menu and Desktop shortcuts ("Setu Console")
      + inbound Windows Firewall rule for TCP 50600
  Setu-Agent.msi    -> C:\Program Files\Setu\Agent\SetuAgent.exe
      + setu.json, setu.ico
      + setu-vscode.vsix (added to VS Code only when a user asks)
      + Windows service "Setu Update" (SetuUpdate.exe, LocalSystem)
      + HKLM ...\Run value "SetuAgent" (hidden autostart at every logon)
      + Start-menu shortcut ("Setu"), opens the Setu window

NOTES
  - The apps are self-contained: the lab PCs do NOT need any .NET
    runtime installed.
  - setu.json is refreshed on upgrade. It contains no secret.
  - The agent MSI closes a running agent and starts the new one.
  - To ship an update: build.bat 1.7.2 (any higher number), install the
    new Setu-Console.msi, then use Updates in the console. The version is
    set only in build.bat.
  - Setu-Console.msi contains Setu-Agent.msi, so it is large.
  - -sice:ICE61 is passed to light to allow same-version major upgrades.
  - If candle reports ICE/arch issues, confirm -arch x64 (set in
    build.bat) and that WixFirewallExtension is installed with WiX v3.
