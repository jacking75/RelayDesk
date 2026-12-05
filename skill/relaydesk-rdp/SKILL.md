---
name: relaydesk-rdp
description: Inspect a user-designated Windows RDP session through RelayDesk, or operate that remote GUI on explicit request, without using the local desktop mouse, keyboard, clipboard, or focus.
---

# RelayDesk RDP

Run `scripts/rdp.ps1` on the PC that runs RelayDesk. Use `Open` with the designated executable and device profile or host/account. RelayDesk connects directly using RDP. All commands target its local session ID.

- Use `observe` for inspection and `control` for a requested action. `List` also shows read-only shares of existing RelayDesk tabs. Match host, port, account and mode. A fresh login can displace someone using the same remote Windows account.
- Inspect the original PNG from `Snapshot`. Use its one-use `Frame` for one click or keyboard command, then take a fresh snapshot to verify the result. After a timeout, inspect before retrying.
- End the connection you opened. Ending a shared tab session releases its local grant. If the grant ends or the target changes, stop.

From PowerShell, with `$rdp` pointing to the bundled script:

```powershell
& $rdp List
$s = & $rdp Open -App $relayDeskExe -Device $deviceId -Mode observe
& $rdp Status -Session $s.session
$shot = & $rdp Snapshot -Session $s.session -OutputPath $pngPath
& $rdp End -Session $s.session
```

For an explicitly requested action, open with `-Mode control` and use that session ID:

```powershell
$shot = & $rdp Snapshot -Session $sessionId -OutputPath $pngPath
# Read $shot.Path and identify the actual button before using its coordinates.
& $rdp Click -Session $sessionId -Frame $shot.Frame -X $x -Y $y
```

`Text -Value` takes up to 128 printable UTF-16 units. `Key -Value` accepts Enter, Escape, Tab, Backspace, Space and the four arrow names. Both require the latest frame. A frame expires after 60 seconds, a new capture or a size change.

For an explicit host use `Open -App $relayDeskExe -HostName $hostName -Account $account -PasswordEnv $variableName -Mode control`. Pass only the environment variable name. Registered devices can use their Windows Credential Manager entry; add `-Workspace` for a nondefault profile. New connections require NLA with NTLM credentials. Windows validates the host name and certificate chain by default. For a known private certificate use `-CertificateSha256` with the independently verified fingerprint. If the user only needs a view of an already authenticated tab, use its read-only grant from **세션 설정 → AI 화면 확인 허용**.
