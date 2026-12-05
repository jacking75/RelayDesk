---
name: relaydesk-rdp
description: Inspect a user-designated Windows RDP session through RelayDesk, or operate that remote GUI on explicit request, without using the local desktop mouse, keyboard, clipboard, or focus.
---

# RelayDesk RDP

Run `scripts/rdp.ps1` on the PC that runs RelayDesk. `Open` runs `RelayDesk.exe` in the background and returns a session ID after the first remote frame. Use that ID for subsequent commands.

- Use `observe` for inspection and `control` for a requested action on a dedicated connection. To inspect an existing tab, use its read-only grant from **세션 설정 → AI 화면 확인 허용** and find it with `List`. The tab must be displayed for capture. Match host, port, account and mode. A fresh login can displace someone using the same remote Windows account.
- Inspect the original PNG from `Snapshot`. Use its one-use `Frame` for one click or keyboard command, then take a fresh snapshot to verify the result. After a timeout, inspect before retrying.
- End the connection you opened. Ending a shared tab session releases its local grant. If the grant ends or the target changes, stop.

From PowerShell, with `$rdp` pointing to the bundled script:

```powershell
& $rdp List
$s = & $rdp Open -App $relayDeskExe -Device $deviceId -Mode observe
try {
    & $rdp Status -Session $s.session
    $shot = & $rdp Snapshot -Session $s.session -OutputPath $pngPath
} finally {
    & $rdp End -Session $s.session
}
```

For an explicitly requested action, open with `-Mode control` and use that session ID:

```powershell
$shot = & $rdp Snapshot -Session $sessionId -OutputPath $pngPath
# Read $shot.Path and identify the actual button before using its coordinates.
& $rdp Click -Session $sessionId -Frame $shot.Frame -X $x -Y $y
```

`Text -Value` takes up to 128 printable UTF-16 units. `Key -Value` accepts Enter, Escape, Tab, Backspace, Space and the four arrow names. Both require the latest frame. A frame expires after 60 seconds, a new capture or a size change.

For an explicit host, use `Open -App $relayDeskExe -HostName $hostName -Account $account -PasswordEnv $variableName`. Pass the environment variable name that holds the password. Add `-Port` when the host uses a port other than 3389. Registered devices can use their Windows Credential Manager entry. Add `-Workspace` when reading a nondefault workspace.

Dedicated connections require NLA with NTLM credentials. Windows validates the host name and certificate chain by default. For a known private certificate, pass the independently verified 64-digit hex fingerprint to `-CertificateSha256`.
