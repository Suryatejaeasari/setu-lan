# Security

Please do not open a public issue for a security problem. Use **Report a vulnerability** on
the Security tab of this repository instead, with the steps to reproduce it.

Useful things to look at: the console identity check, PC approval, the update service (it runs
as LocalSystem), the named pipe used by the VS Code extension, and the code sharing messages.

Never publish these files from a real installation: `console-identity.bin`, `agent-key.bin`,
`approved-pcs.json`, `layout.json` and the log files. The first one is the identity that every
lab PC trusts.
