# Build your own installers

Setu has no ready-made installers to download. You build two `.msi` files yourself, on the PC
that will run the console. It takes a few commands.

**Why?** The build writes the public identity of *your* console into the installer for the lab
PCs. That is how they recognise your console and refuse every other one. An installer built by
somebody else would trust *their* console.

## 1. Install the tools

You need these only on the PC that builds. The lab PCs need nothing.

Open **PowerShell** and run:

```powershell
winget install Microsoft.DotNet.SDK.10
winget install --id WiXToolset.WiXToolset -e
```

| Tool | What it does | Without winget |
|---|---|---|
| .NET 10 SDK (a newer SDK also works) | builds the apps | [dotnet.microsoft.com](https://dotnet.microsoft.com/download) |
| WiX Toolset **v3.14** (not v4 or later) | makes the `.msi` files | [wixtoolset.org/docs/wix3](https://wixtoolset.org/docs/wix3/) |

If WiX asks for .NET Framework 3.5, turn it on in **Windows Features**. Then close the window
and open a new one, so Windows finds the new tools.

## 2. Get the code

```powershell
git clone https://github.com/Suryatejaeasari/setu-lan.git
cd setu-lan
```

Or choose **Code > Download ZIP** on GitHub and extract it.

## 3. Set the address of your console

Find the IPv4 address of this PC with `ipconfig`. Put it in `src\Setu.Agent\setu.json` and
`src\Setu.Console\setu.json`:

```json
{
  "port": 50600,
  "console": "192.168.0.10"
}
```

A fixed address is best. If it changes later, the lab PCs also search for the console on the
same network.

## 4. Build

Sign in as the Windows user who will run the console. Then:

```powershell
cd installer
.\build.bat
```

The first build downloads some packages, so it needs the internet. After the apps are built it asks:

> Is this the PC that runs Setu Console, signed in as the user who runs it?

Answer **Y**. With **N**, each lab PC trusts the first console that approves it, and updates
from the console are switched off.

You get two files in the `installer` folder:

| File | Install it on |
|---|---|
| `Setu-Console.msi` | your PC, the one with the console |
| `Setu-Agent.msi` | every lab PC |

## 5. Install

1. Install `Setu-Console.msi` on your PC and open **Setu Console**.
2. Install `Setu-Agent.msi` on **one** lab PC first. The installers are not code-signed, so
   Windows may show a warning about an unknown publisher.
3. In the console, click **New PCs waiting**. Compare the ID with the one at the bottom of the
   Setu window on that PC, then approve it.
4. When that PC works, install the rest.
5. For VS Code: right-click the Setu icon near the clock, choose **Add Setu to VS Code**, and
   open VS Code again.

## 6. Update later

```powershell
.\build.bat 1.7.4
```

Use a higher number every time. Close the console, install the new `Setu-Console.msi`, then
click **Updates** in the console. Try one PC before **Update all**.

## If something goes wrong

| What you see | What to do |
|---|---|
| `dotnet was not found` or `WiX v3 was not found` | Install the tool from step 1 and open a new window |
| `Your .NET SDK is too old` or `NETSDK1045` | Install the .NET 10 SDK and open a new window. An older one can stay installed |
| The build cannot delete or write a file | Close Setu Console and any window showing the `installer` folder, then build again |
| Setup says a newer version is already installed | Build with a higher number |
| A lab PC never appears in the console | Check the address in `setu.json`, that both PCs are on the same network, and that no other firewall blocks TCP port 50600 on the console PC |
| The console says the installer was not built for it | Build again on the console PC, signed in as its user, and answer Y |

Logs are in `%LOCALAPPDATA%\Setu`. Update logs on a lab PC are in `C:\Program Files\Setu\Update`.

## Keep these private

- **Your `.msi` files.** They contain your console's address and identity.
- **`%LOCALAPPDATA%\Setu\console-identity.bin`** on the console PC. It is the private key that
  every lab PC trusts. If it is lost, build and install the agents again.
