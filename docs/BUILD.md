# Build Setu yourself

You do not need this to use Setu: the [latest release](https://github.com/Suryatejaeasari/setu-lan/releases/latest)
has a ready-made installer. Build it when you change the code, or when you prefer not to trust a
download. It takes a few commands.

## 1. Install the tools

You need these only on the PC that builds. No other PC needs them.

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

## 3. Build

```powershell
cd installer
.\build.bat
```

The first build downloads some packages, so it needs the internet. At the end it prints the
SHA-256 of the result.

| File | What it is |
|---|---|
| `Setu-Console.msi` | the installer. It contains everything, also the part for the lab PCs |
| `Setu-Agent.msi` | only that part. It refuses to install, because it does not know a console yet |

Nothing about your PC or your lab goes in, so you can share `Setu-Console.msi`.

## 4. Install

1. Install `Setu-Console.msi` on your PC and open **Setu Console**.
2. Click **Set up lab PCs** and save the installer to a USB stick or a shared folder. Once the
   console has PCs, the same window is under **Add PC > Set up a new PC**.
3. Run it on **one** lab PC first. Windows may warn about an unknown publisher, because the
   installers are not code-signed.
4. In the console, click **New PCs waiting**. Compare the ID with the one at the bottom of the
   Setu window on that PC, then approve it.
5. When that PC works, install the rest.
6. For VS Code: right-click the Setu icon near the clock, choose **Add Setu to VS Code**, and
   open VS Code again.

## 5. Update later

```powershell
.\build.bat 1.8.1
```

Use a higher number every time. Close the console, install the new `Setu-Console.msi`, then
click **Updates** in the console. Try one PC before **Update all**.

## How one installer fits every lab

The console creates its own key the first time it starts. When you click **Set up lab PCs**, it
copies the `Setu-Agent.msi` it came with and writes two properties into the copy: `SETUPIN`, the
fingerprint of its public key, and `SETUADDRESS`, its address. Installing that copy stores both in
`HKEY_LOCAL_MACHINE\Software\Setu`, where only administrators can write. The updates it sends are
the same kind of copy.

## If something goes wrong

| What you see | What to do |
|---|---|
| `dotnet was not found` or `WiX v3 was not found` | Install the tool from step 1 and open a new window |
| `Your .NET SDK is too old` or `NETSDK1045` | Install the .NET 10 SDK and open a new window. An older one can stay installed |
| The build cannot delete or write a file | Close Setu Console and any window showing the `installer` folder, then build again |
| `This installer does not know your console` | You ran the `Setu-Agent.msi` from the build. Use the one that the console saves, see step 4 |
| Setup says a newer version is already installed | Build with a higher number |
| A lab PC never appears in the console | Check the address in **Add PC > Set up a new PC**, that both PCs are on the same network, and that no other firewall blocks TCP port 50600 on the console PC |

Logs are in `%LOCALAPPDATA%\Setu`. Update logs on a lab PC are in `C:\Program Files\Setu\Update`.

## Keep these private

- **`%LOCALAPPDATA%\Setu\console-identity.bin`** on the console PC. It is the private key that
  every lab PC trusts. If it is lost, save a new installer and install it on every lab PC again.
- The `Setu-Agent.msi` that the console saves holds no secret, but it contains your console's
  address and works only with your console. There is no reason to publish it.
