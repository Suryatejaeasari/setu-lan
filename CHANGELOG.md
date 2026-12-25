# What's new

## 1.8.0

- **One download for every lab.** `Setu-Console.msi` no longer contains an address or an identity.
  Nobody has to build Setu to use it.
- **Set up lab PCs.** The console makes the installer for its own lab PCs. They trust that console
  and no other. For another PC later: **Add PC > Set up a new PC**.
- Installing a newer version keeps the console that a lab PC already trusts.
- The installer for the lab PCs refuses to install when it does not know a console.
- `build.bat` asks no questions and prints the SHA-256 of the result.

## 1.7.3

- Moved from .NET 8 to .NET 10.
- `build.bat` finds WiX by itself and says which tool is missing.

## 1.7.1

- First version in this repository: lab map, notifications, class chat, private chats between
  students, Busy mode, updates from the console, and live code sharing in VS Code.
