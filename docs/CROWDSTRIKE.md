# CrowdStrike / EDR notes (JumpDock)

JumpDock is an unsigned WinForms tray/edge tool built with `csc.exe` into `bin\`. CrowdStrike and similar EDR products commonly score that shape even when the app is local-only.

**Do not disable, bypass, or hide from CrowdStrike.** The durable fix is Authenticode signing plus a Program Files install. Until then, IT can allowlist the items below.

## Allowlist targets

| Item | Why EDR may score it |
| --- | --- |
| `JumpDock.exe` from repo `bin\` | Unsigned .NET Framework exe |
| `JumpDockLauncher.exe` | Separate unsigned exe; stamps Chrome AUMIDs |
| Copy of launcher under `%LOCALAPPDATA%\JumpDock\` | Required so jump-list launches find the helper next to config |
| Startup `JumpDock.lnk` | Sign-in persistence (off by default; user enables in Settings) |
| `WmiMonitorBasicDisplayParams` | EDID diagonal for display scaling |

## What this build changed

- Start with Windows is **off** on first run. JumpDock no longer writes a Startup shortcut unless a leftover WorkApps shortcut is migrated, or the user turns the setting on.
- Startup shortcuts are written with in-process `IShellLink`, not `WScript.Shell`.
- Restart uses `Process.Start` of JumpDock itself (`--wait-pid`) instead of hidden `cmd.exe /c timeout & start`.
- The launcher is copied into LocalAppData only when missing or the repo binary changed.

## Expected local APIs

- Per-monitor WinForms, `SetWindowPos` z-order, virtual-desktop pin COM
- `ShowWindow` restore after Win+D minimize/cloak

Signing and installing under Program Files remain the real EDR fix.
