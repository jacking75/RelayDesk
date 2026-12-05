# Run inside the remote Windows session when measuring mstsc and RelayDesk.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DisplayProbeDpi {
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
}
'@
[void][DisplayProbeDpi]::SetThreadDpiAwarenessContext([IntPtr](-4))
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$form = New-Object Windows.Forms.Form
$form.Text = 'RelayDesk display probe'
$form.KeyPreview = $true
$form.ClientSize = New-Object Drawing.Size(580,200)
$label = New-Object Windows.Forms.Label
$label.Dock = 'Fill'
$label.TextAlign = 'MiddleCenter'
$label.Font = New-Object Drawing.Font('Consolas',18)
$form.Controls.Add($label)
$counter = @{ KeyCount = 0 }
$refresh = {
    $bounds = [Windows.Forms.Screen]::FromControl($form).Bounds
    $dpi = [DisplayProbeDpi]::GetDpiForWindow($form.Handle)
    $label.Text = "$($bounds.Width) x $($bounds.Height) px   $dpi DPI" + [Environment]::NewLine + "Key events: $($counter.KeyCount)"
}
$form.Add_Shown($refresh)
$form.Add_Move($refresh)
$form.Add_KeyDown({
    $counter.KeyCount++
    $label.BackColor = if ($counter.KeyCount % 2) { [Drawing.Color]::Black } else { [Drawing.Color]::White }
    $label.ForeColor = if ($counter.KeyCount % 2) { [Drawing.Color]::White } else { [Drawing.Color]::Black }
    & $refresh
})
$timer = New-Object Windows.Forms.Timer
$timer.Interval = 500
$timer.Add_Tick($refresh)
try { $timer.Start(); [Windows.Forms.Application]::Run($form) }
finally { $timer.Dispose(); $form.Dispose() }

