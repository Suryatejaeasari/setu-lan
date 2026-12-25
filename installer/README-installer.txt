SETU INSTALLERS (WiX v3, wrapping the .NET 10 self-contained publish)
====================================================================

PREREQUISITES (build PC only)
  - .NET 10 SDK or newer
  - WiX Toolset v3   (build.bat finds it by itself)

BUILD
  > cd installer
  > build.bat
  Makes Setu-Console.msi (share this one) and Setu-Agent.msi (a part of
  it, refuses to install by itself). See docs\BUILD.md.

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
  - setu.json holds only the port. The console a lab PC trusts is in
    HKLM\Software\Setu, written by the installer the console saves, and
    kept by later installers that do not name one.
  - The agent MSI closes a running agent and starts the new one.
  - To ship an update: build.bat 1.8.1 (any higher number), install the
    new Setu-Console.msi, then use Updates in the console. The version is
    set only in build.bat.
  - Setu-Console.msi contains Setu-Agent.msi, so it is large.
  - -sice:ICE61 is passed to light to allow same-version major upgrades.
  - If candle reports ICE/arch issues, confirm -arch x64 (set in
    build.bat) and that WixFirewallExtension is installed with WiX v3.
