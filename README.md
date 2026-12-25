# Setu

Messaging, live code sharing and updates for a computer lab, over the local network only.
*Setu* is Sanskrit for "bridge".

![The same file open on two PCs, with live cursors](docs/images/live-sharing.png)

- **Console**: see every PC on a map of the room, notify everyone or one PC, run a class chat.
- **Lab PCs**: a small tray app for notifications, class chat and private chat. Students can
  chat with each other only after both agree.
- **VS Code**: chat beside the code, and several people editing the same file at once.
- **Updates**: the console sends new versions to the lab PCs.

Windows 10/11 only. This project is not related to any other product or company called Setu.

## How it fits together

```mermaid
flowchart LR
  subgraph C[Console PC]
    Console[Setu Console]
  end
  subgraph P[Each lab PC]
    Agent[Setu app]
    Service[Update service]
    Code[VS Code extension]
  end
  Agent -- TLS, port 50600 --> Console
  Service -- TLS, port 50600 --> Console
  Code -- named pipe, same user only --> Agent
```

Each lab PC opens one connection out to the console and keeps it open, so nothing has to
listen on the lab PCs.

## Security design

| Risk | What Setu does |
|---|---|
| Fake console | Agents accept one console, pinned by its public key, over TLS |
| A PC pretending to be another | Each Windows user on a PC has a private key, proves it by signing a fresh challenge, and is approved once |
| Fake or damaged update | Only the pinned console can send one. The service checks version and SHA-256, and refuses older versions |
| Flooding | Limits on messages, connections and packet size |
| Chats left behind | Chats stay in memory and are gone after a restart |

Know the limits before you use it:

- **The console is the key to the lab.** Whoever controls the console user's Windows account
  can install software on every lab PC. Lock that PC.
- Chat is encrypted on the network but **not end-to-end**: it passes through the console program.
- The installers are not code-signed.
- Nobody independent has audited it.

See [SECURITY.md](SECURITY.md) to report a problem.

## Build and install

You need the .NET 8 SDK and WiX Toolset v3 on the PC that will run the console.

1. Put that PC's address in `src/Setu.Agent/setu.json` and `src/Setu.Console/setu.json`.
2. Run `installer\build.bat` and answer **Y**.
3. Install `Setu-Console.msi` there and `Setu-Agent.msi` on a lab PC, and approve it in the console.

The full guide is in [QUICKSTART.txt](QUICKSTART.txt). Only install Setu on PCs you are
allowed to manage, and tell the people who use them.

## Layout

```
src/Setu.Core      protocol, identities, approval, updates, code relay
src/Setu.Ui        shared theme and chat view
src/Setu.Agent     tray app for lab PCs
src/Setu.Console   console: lab map, chats, updates
src/Setu.Update    Windows service that installs updates
vscode             VS Code extension (setu-vscode.vsix is the built one)
installer          MSI installers and build script
tests              a simulated lab, including attack tests
```

## Tests

```
cd tests/Setu.Tests && dotnet run -c Release
node vscode/test/fuzz.js
```

The first runs a whole simulated lab against a real server, including fake consoles, copied
names, tampered updates and floods. The second checks that random simultaneous edits always
end in the same text on every PC.

## Credits

Made by Surya Teja, [base.easari.com](https://base.easari.com), with Claude as an AI coding
assistant. MIT licence.
