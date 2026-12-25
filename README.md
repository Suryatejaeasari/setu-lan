<div align="center">

<img src="docs/images/logo.png" width="88" alt="">

# Setu

**Messaging, live code sharing and updates for Windows PCs on the same local network.**

### [Download Setu 1.8.0 for Windows](https://github.com/Suryatejaeasari/setu-lan/releases/latest)

[Get started](#get-started) &nbsp;|&nbsp; [User guide](QUICKSTART.txt) &nbsp;|&nbsp; [What's new](CHANGELOG.md) &nbsp;|&nbsp; [Build it yourself](docs/BUILD.md) &nbsp;|&nbsp; [Security](SECURITY.md)

</div>

![The Setu console: a grid of lab PCs with their status, and details of the selected PC](docs/images/console.png)

*Setu* is Sanskrit for "bridge". One console connects every PC in the room: see who is online,
send a notification, chat, and edit the same file together in VS Code. It needs no internet
connection and no account.

It began as a solution for a computer lab, and works for any group of Windows PCs that share a
network. The app and this guide still say "lab" for that group.

**New in 1.8.0:** one download works for everyone. You no longer have to build your own installer:
the console makes the one for your lab PCs.

## What it does

| Feature | What it gives you |
|---|---|
| **Lab map** | Every PC with its status, CPU and RAM. Arrange the tiles like the room |
| **Notifications** | Send one to a single PC or to all of them |
| **Chat** | A class chat, private chats, and student chats that start only after **both agree**. Chats are **never saved** |
| **Busy mode** | Silences chat notifications. Notifications from the console still arrive |
| **Report and Block** | A student can block another one, or report a chat |
| **Live code sharing** | Several people edit one file in VS Code and see each other's cursors |
| **Updates** | Send a new version of Setu to one PC or to all, without visiting them |

## Get started

1. Download **Setu-Console.msi** from the [latest release](https://github.com/Suryatejaeasari/setu-lan/releases/latest) and install it on the PC that will
   run the console. It is the only file you need.
2. Open **Setu Console** and click **Set up lab PCs**. Save the installer that it makes for you.
3. Run that file on a lab PC. Try one PC first.
4. In the console, click **New PCs waiting**, compare the ID with the one on that PC, and approve it.

<div align="center">
<img src="docs/images/set-up-lab-pcs.png" width="480" alt="The window Set up lab PCs, with the address of the console and the button Save the installer">
</div>

For another PC later, click **Add PC**, then **Set up a new PC**.

Setu runs on 64-bit Windows 10 and 11 and needs nothing else. The installers are not code-signed, so
Windows warns about an unknown publisher. To check your download, compare the SHA-256 on the release
page with the result of `certutil -hashfile Setu-Console.msi SHA256`.

Only install Setu on PCs you are allowed to manage, and tell the people who use them.

## On every lab PC

A small app that starts with Windows. It shows the chats, who is online and the map of the lab.

![The Setu window on a lab PC, showing the class chat](docs/images/student-window.png)

## In VS Code

Setu brings its own extension. On a lab PC, right-click the Setu icon near the clock and choose
**Add Setu to VS Code**. Then share the file you have open and choose who may edit or only view.

![VS Code with the Setu panel: a private chat on the left, and a shared Python file with the cursors of two other people](docs/images/vscode-live-sharing.png)

The same file on the second PC:

![The same Python file on the second PC](docs/images/vscode-second-pc.png)

<sub>The VS Code pictures are screenshots of the extension. The Setu windows are drawn from the app's design. All names and data are examples.</sub>

## How it works

```mermaid
flowchart LR
  subgraph P[Each lab PC]
    Code[VS Code extension]
    Agent[Setu app]
    Service[Update service]
  end
  subgraph C[Console PC]
    Console[Setu Console]
  end
  Code -- named pipe --> Agent
  Agent -- TLS --> Console
  Service -- TLS --> Console
```

Each lab PC opens the connection to the console and keeps it open, so messages arrive at once
and nothing listens on the lab PCs. When several people edit a file, the PC that shares it puts
all edits in order (operational transformation), so everyone ends up with the same text.

`Setu-Console.msi` is the same for everybody. Each console creates its own key the first time it
starts, and writes its public fingerprint into the installer it makes for the lab PCs. That is how
they recognise their console and refuse every other one.

## Security

| Risk | What Setu does |
|---|---|
| Fake console | Lab PCs accept one console, pinned by its public key, over TLS. The key comes with the installer, not from the network |
| A PC pretending to be another | Every user on a PC has a private key, proves it with a signed challenge, and is approved once |
| Fake or damaged update | Only the pinned console can send one. Version and SHA-256 are checked, and older versions refused |
| Flooding | Limits on messages, connections and packet size |

**Know the limits:**

- Whoever controls the console user's Windows account can install software on every lab PC. Lock that PC.
- Chat is encrypted on the network but not end-to-end: it passes through the console.
- The installers are not code-signed, and nobody independent has audited Setu.
- Setu carries .NET 10 inside its installers, so security fixes for .NET reach your PCs only with a new version of Setu.

## For developers

| Folder | What is in it |
|---|---|
| `src/Setu.Core` | protocol, identities, approval, updates, code relay |
| `src/Setu.Console`, `src/Setu.Agent`, `src/Setu.Ui` | the Windows apps (WPF) |
| `src/Setu.Update` | the Windows service that installs updates |
| `vscode` | the VS Code extension |
| `installer` | WiX files and `build.bat` |
| `tests` | a simulated lab with attack tests |

```
cd tests/Setu.Tests
dotnet run -c Release          # fake consoles, copied names, changed updates, floods
node ../../vscode/test/fuzz.js # random simultaneous edits
```

## Credits

Made by Surya Teja, [base.easari.com](https://base.easari.com), with Claude as an AI coding
assistant. [MIT licence](LICENSE). Not related to any other product or company called Setu.
