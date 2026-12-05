param(
    [string]$Executable = "$PSScriptRoot\..\src\RelayDesk\bin\Release\net11.0-windows\RelayDesk.exe",
    [int]$WarmRuns = 30, [int]$StabilizeSeconds = 60, [int]$SampleSeconds = 300
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$dir = Join-Path "$PSScriptRoot\..\artifacts" ("idle-" + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item $dir -ItemType Directory -Force | Out-Null
$devices = @(1..4 | ForEach-Object {
    @{ Id = [guid]::NewGuid(); Name = "bench-$_"; Address = 'localhost'; SshOnly = ($_ -eq 4);
       RdpPort = $(if ($_ -lt 4) {3389} else {$null}); SshPort = 22; SshUser = 'benchmark' }
})
@{Version=1;Devices=$devices;Sets=@();History=@()} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir 'workspace.json') -Encoding utf8
function Start-RelaySample {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    # Measure the interactive window. SW_HIDE suppresses its first ShowWindow and UI Automation cannot select a device.
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = (Resolve-Path $Executable).Path
    $info.Arguments = '--workspace "' + (Resolve-Path $dir).Path + '"'
    $info.UseShellExecute = $false
    $proc = [Diagnostics.Process]::Start($info)
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty,'bench-1')
    do {
        $proc.Refresh()
        if ($proc.HasExited) { throw "RelayDesk exited before the device selector was ready." }
        if ($proc.MainWindowHandle -ne 0) {
            $root = [Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
            $button = $root.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
            if ($button -and $button.Current.IsEnabled) { break }
        }
        if ($watch.Elapsed.TotalSeconds -gt 15) {
            $title = $proc.MainWindowTitle
            if (-not $proc.CloseMainWindow() -or -not $proc.WaitForExit(2000)) { $proc.Kill() }
            throw "Device selector readiness timed out. Window title: $title"
        }
        Start-Sleep -Milliseconds 10
    } while ($true)
    [pscustomobject]@{Process=$proc;ReadyMs=$watch.Elapsed.TotalMilliseconds}
}
function Stop-RelaySample($proc) {
    [void]$proc.CloseMainWindow()
    if (-not $proc.WaitForExit(5000)) { throw "RelayDesk did not exit after WM_CLOSE." }
    $proc.Dispose()
}
$times = @()
for ($i=0; $i -le $WarmRuns; $i++) {
    $item = Start-RelaySample
    $times += [pscustomobject]@{Run=$i;Milliseconds=[math]::Round($item.ReadyMs,2)}
    Stop-RelaySample $item.Process
}
$times | Export-Csv (Join-Path $dir 'startup.csv') -NoTypeInformation
$item = Start-RelaySample
$proc = $item.Process
try {
    Start-Sleep -Seconds $StabilizeSeconds
    $proc.Refresh()
    $startCpu = $proc.TotalProcessorTime.TotalSeconds
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $samples = @()
    do {
        $proc.Refresh()
        $privateWs = $null
        $perf = Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "IDProcess = $($proc.Id)" -ErrorAction SilentlyContinue
        if ($perf) { $privateWs = $perf.WorkingSetPrivate }
        $samples += [pscustomobject]@{ElapsedSec=[math]::Round($watch.Elapsed.TotalSeconds,2);PrivateBytes=$proc.PrivateMemorySize64;PrivateWorkingSet=$privateWs;Handles=$proc.HandleCount;CpuSec=$proc.TotalProcessorTime.TotalSeconds}
        $remaining = $SampleSeconds - $watch.Elapsed.TotalSeconds
        if ($remaining -gt 0) {Start-Sleep -Milliseconds ([int](1000 * [math]::Min(5,$remaining)))}
    } while ($watch.Elapsed.TotalSeconds -lt $SampleSeconds)
    $proc.Refresh()
    $warm = @($times | Select-Object -Skip 1 | Sort-Object Milliseconds)
    $samples | Export-Csv (Join-Path $dir 'idle.csv') -NoTypeInformation
    $summary = [ordered]@{Time=(Get-Date -Format o);OS=[Environment]::OSVersion.VersionString;LogicalCores=[Environment]::ProcessorCount;
        FirstSampleMs=$times[0].Milliseconds;WarmRuns=$WarmRuns;WarmP95Ms=$warm[[math]::Ceiling($WarmRuns*0.95)-1].Milliseconds;
        StabilizeSeconds=$StabilizeSeconds;SampleSeconds=$watch.Elapsed.TotalSeconds;PeakPrivateMiB=[math]::Round(($samples.PrivateBytes | Measure-Object -Maximum).Maximum/1MB,2);
        MeanSingleCoreCpuPercent=[math]::Round(100*($proc.TotalProcessorTime.TotalSeconds-$startCpu)/$watch.Elapsed.TotalSeconds,4)}
    $summary | ConvertTo-Json | Tee-Object -FilePath (Join-Path $dir 'summary.json')
} finally { Stop-RelaySample $proc }

