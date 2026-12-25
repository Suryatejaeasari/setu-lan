<div align="center">

<img src="docs/images/logo.png" width="88" alt="">

# Setu

**Messaging, live code sharing and updates for a computer lab, over the local network only.**

**[Download Setu](https://github.com/Suryatejaeasari/setu-lan/releases/latest)** &nbsp;|&nbsp; [Get started](#get-started) &nbsp;|&nbsp; [User guide](QUICKSTART.txt) &nbsp;|&nbsp; [What's new](CHANGELOG.md) &nbsp;|&nbsp; [Security](SECURITY.md)

</div>

![VS Code with the Setu panel: a private chat on the left, and a shared Python file with the cursors of two other people](docs/images/vscode-live-sharing.png)

*Setu* is Sanskrit for "bridge". One console connects every PC in the room: see who is online,
send a notification, chat, and edit the same file together in VS Code. It needs no internet
connection and no account.

## The console

A live map of the room. Notify everyone or one PC, run a class chat, and send new versions of
Setu to the lab PCs.

![The Setu console: a grid of lab PCs with their status, and details of the selected PC](docs/images/console.png)

## On every lab PC

A small app that starts with Windows. Two students can chat only after **both agree**, chats are
**never saved**, and **Busy** silences chat notifications.

![The Setu window on a lab PC, showing the class chat](docs/images/student-window.png)

## In VS Code

Share the file you have open and choose who may edit or only view. Everyone types at the same
time and sees the others' cursors. This is the same file as above, on the second PC:

![The same Python file on the second PC](docs/images/vscode-second-pc.png)

<sub>The VS Code pictures are screenshots of the extension. The two Setu windows are drawn from the app's design. All names and data are examples.</sub>

## Get started

1. Download **Setu-Console.msi** from the [latest release](https://github.com/Suryatejaeasari/setu-lan/releases/latest)
   and install it on the PC that will run the console. It is the only file you need.
2. Open **Setu Console** and click **Set up lab PCs**. It saves `Setu-Agent.msi`, an installer
   made for your console.
3. Run that file on a lab PC. Try one PC first.
4. In the console, click **New PCs waiting**, compare the ID with the one on that PC, and approve it.

Setu runs on 64-bit Windows 10 and 11 and needs nothing else. The installers are not code-signed, so
Windows warns about an unknown publisher. Compare the SHA-256 on the release page with
`certutil -hashfile Setu-Console.msi SHA256`, or [build it yourself](docs/BUILD.md).

The download is the same for everybody. Each console creates its own identity, and the installer
it saves makes the lab PCs trust that console and no other. Newer versions are sent to the lab PCs
from the console. To set up another PC later, click **Add PC**, then **Set up a new PC**.

Only install Setu on PCs you are allowed to manage, and tell the people who use them.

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
