[CmdletBinding()]
param(
    [Parameter(Mandatory,Position=0)]
    [ValidateSet('Open','List','Info','Status','Snapshot','Click','Text','Key','End')]
    [string]$Action,
    [Guid]$Session, [Guid]$Frame, [int]$X, [int]$Y, [string]$Value, [string]$OutputPath,
    [string]$App, [Guid]$Device, [string]$Workspace, [string]$HostName, [int]$Port=3389,
    [string]$Account, [string]$PasswordEnv, [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$CertificateSha256, [ValidateSet('observe','control')][string]$Mode='observe'
)
$ErrorActionPreference='Stop'
$prefix='RelayDesk.Rdp.'+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value+'.'
function Invoke-Session([Guid]$Id,[string]$Message,[int]$ConnectTimeout=2000) {
    $p=[IO.Pipes.NamedPipeClientStream]::new('.', $prefix+$Id.ToString('N'), [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::Asynchronous, [Security.Principal.TokenImpersonationLevel]::Identification)
    try {
        $p.Connect($ConnectTimeout)
        $bytes=[Text.Encoding]::ASCII.GetBytes($Message+"`n")
        $p.Write($bytes,0,$bytes.Length)
        $reader=[IO.StreamReader]::new($p,[Text.Encoding]::UTF8)
        $read=$reader.ReadLineAsync()
        if (-not $read.Wait(22000)) { throw 'Response timeout. Inspect the session before issuing another action.' }
        $reply=$read.Result
        if (-not $reply) { throw 'Session closed. Check whether the user took control.' }
        if ($reply.StartsWith('error|')) { throw $reply.Substring(6) }
        return $reply
    } finally { $p.Dispose() }
}
if ($Action -eq 'List') {
    foreach ($path in [IO.Directory]::GetFiles('\\.\pipe\')) {
        $name=[IO.Path]::GetFileName($path)
        if ($name.StartsWith($prefix)) {
            $id=[Guid]::Empty
            if ([Guid]::TryParseExact($name.Substring($prefix.Length),'N',[ref]$id)) {
                try { (Invoke-Session $id 'info' 300).Substring(3) | ConvertFrom-Json } catch { Write-Verbose $_ }
            }
        }
    }
    return
}
if ($Action -eq 'Open') {
    if (-not $App) { $App=(Get-Command RelayDesk.exe -CommandType Application).Source }
    if (-not $Device -and (-not $HostName -or -not $Account)) { throw 'Specify -Device or -HostName and -Account.' }
    if ($Device -and $HostName) { throw 'Use only one target.' }
    if ($Port -lt 1 -or $Port -gt 65535) { throw 'Invalid port.' }
    $Session=[Guid]::NewGuid()
    $options=@{session=$Session;mode=$Mode;host=$HostName;port=$Port;account=$Account}
    if ($Device) { $options.device=$Device }
    if ($CertificateSha256) { $options.certificateSha256=$CertificateSha256 }
    if ($Workspace) { $options.workspace=[IO.Path]::GetFullPath($Workspace) }
    $exe=(Resolve-Path -LiteralPath $App).Path
    $psi=[Diagnostics.ProcessStartInfo]::new()
    $psi.EnvironmentVariables.Remove('RELAYDESK_AGENT_PASSWORD')
    if ($PasswordEnv) {
        $secret=[Environment]::GetEnvironmentVariable($PasswordEnv)
        if (-not $secret) { throw 'Password environment variable is empty.' }
        $psi.EnvironmentVariables.Remove($PasswordEnv)
        $psi.EnvironmentVariables['RELAYDESK_AGENT_PASSWORD']=$secret
    }
    $json=$options | ConvertTo-Json -Compress
    $wire=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
    $psi.FileName=$exe
    $psi.Arguments="--agent-session $wire"
    $psi.UseShellExecute=$false
    $psi.CreateNoWindow=$true
    $proc=[Diagnostics.Process]::Start($psi)
    try {
        $deadline=[DateTime]::UtcNow.AddSeconds(35)
        do {
            if ($proc.HasExited -and $proc.ExitCode -eq 2) { throw "RDP authentication failed. Check the server identity, certificate and NLA settings." }
            if ($proc.HasExited) { throw "RelayDesk exited ($($proc.ExitCode)). Check authentication and the device profile." }
            try { $reply=Invoke-Session $Session 'info' 250; return $reply.Substring(3) | ConvertFrom-Json }
            catch [TimeoutException] { }
            catch [System.Management.Automation.MethodInvocationException] {
                if ($_.Exception.GetBaseException() -isnot [TimeoutException]) { throw }
            }
        } while ([DateTime]::UtcNow -lt $deadline)
        $proc.Refresh()
        throw 'RDP login timed out. Check the server address, account and certificate.'
    } catch {
        if (-not $proc.HasExited) {
            $proc.Kill(); $proc.WaitForExit()
        }
        throw
    } finally { $proc.Dispose() }
}
if (-not $Session) { throw 'Specify -Session (use List to identify the device).' }
switch ($Action) {
    Snapshot {
        if (-not $OutputPath) { throw 'Specify -OutputPath for the PNG.' }
        $parts=(Invoke-Session $Session 'snapshot').Split('|')
        if ($parts.Count -ne 5 -or $parts[0] -ne 'image') { throw 'Invalid snapshot.' }
        $png=[Convert]::FromBase64String($parts[4])
        $path=[IO.Path]::GetFullPath($OutputPath)
        [IO.File]::WriteAllBytes($path,$png)
        [pscustomobject]@{Session=$Session;Frame=[Guid]$parts[1];Width=[int]$parts[2];Height=[int]$parts[3];Path=$path}
        return
    }
    Info { (Invoke-Session $Session 'info').Substring(3) | ConvertFrom-Json; return }
    Status { (Invoke-Session $Session 'status').Substring(3); return }
    End { Invoke-Session $Session 'end'; return }
}
if (-not $Frame) { throw 'Specify the Frame returned by the latest Snapshot.' }
$ticket=$Frame.ToString('N')
switch ($Action) {
    Click {
        if (-not $PSBoundParameters.ContainsKey('X') -or -not $PSBoundParameters.ContainsKey('Y')) { throw 'Specify -X and -Y.' }
        Invoke-Session $Session "click|$ticket|$X|$Y"
    }
    Text {
        if (-not $Value -or $Value.Length -gt 128 -or $Value -match '\p{Cc}') { throw 'Use 1-128 printable UTF-16 characters.' }
        $encoded=[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Value))
        Invoke-Session $Session "text|$ticket|$encoded"
    }
    Key {
        if ($Value -cnotin 'Enter','Escape','Tab','Backspace','Space','Left','Up','Right','Down') { throw 'Unsupported key.' }
        Invoke-Session $Session "key|$ticket|$Value"
    }
}
