# Builds the Microsoft Store package artifacts\msix\RelayDesk_<version>_x64.msix.
# The Store signs packages on ingestion, so the .msix is uploaded unsigned.
# -Register installs the unpacked layout for a local test (requires Windows Developer Mode).
[CmdletBinding()]
param(
    # Four-part package version ending in .0. Defaults to <Version> in RelayDesk.csproj.
    [string]$Version,
    [switch]$Register
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$project = "$root\src\RelayDesk\RelayDesk.csproj"
$source = "$root\packaging\msix"
$out = "$root\artifacts\msix"
$layout = "$out\layout"

function Find-SdkTool([string]$Name) {
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory -Filter '10.*' -ErrorAction SilentlyContinue |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { "$($_.FullName)\x64\$Name" } |
        Where-Object { Test-Path $_ } |
        Select-Object -First 1
    if (-not $tool) { throw "$Name was not found. Install the Windows SDK (Visual Studio Installer > Individual components > Windows 11 SDK)." }
    $tool
}
function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    $log = & $Exe @Arguments 2>&1
    if ($LASTEXITCODE) { $log | Write-Host; throw "$(Split-Path $Exe -Leaf) failed with exit code $LASTEXITCODE." }
}

$makeappx = Find-SdkTool makeappx.exe
$makepri = Find-SdkTool makepri.exe
if (-not $Version) {
    $base = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $base) { throw 'Set <Version> in RelayDesk.csproj or pass -Version.' }
    $Version = "$base.0"
}
$parsed = [version]$Version
if ($parsed.Revision -ne 0) { throw "The Store reserves the fourth version part. Use a version such as $($parsed.Major).$($parsed.Minor).$([Math]::Max($parsed.Build, 0)).0." }

$manifest = [xml](Get-Content "$source\AppxManifest.xml" -Raw -Encoding UTF8)
$identity = $manifest.Package.Identity
$identity.Version = $Version

if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
dotnet publish $project -c Release -p:PublishProfile=Store
if ($LASTEXITCODE) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
# Devolutions.IronRdp also copies its win-x64 and win-arm64 DLLs under runtimes\. The x64 app loads the
# root copy listed in RelayDesk.deps.json, and an ARM64 binary doesn't belong in an x64 package.
if (-not (Test-Path "$layout\DevolutionsIronRdp.dll")) { throw 'DevolutionsIronRdp.dll is missing from the publish output.' }
Remove-Item "$layout\runtimes" -Recurse -Force -ErrorAction SilentlyContinue

Copy-Item "$source\Assets" "$layout\Assets" -Recurse
$manifest.Save("$layout\AppxManifest.xml")

# resources.pri lets Windows pick the scale and target-size variants of each logo.
$pri = "$out\pri"
if (Test-Path $pri) { Remove-Item $pri -Recurse -Force }
New-Item "$pri\root" -ItemType Directory -Force | Out-Null
Copy-Item "$source\Assets" "$pri\root\Assets" -Recurse
Invoke-Tool $makepri @('createconfig', '/cf', "$pri\priconfig.xml", '/dq', 'ko-KR', '/pv', '10.0.0', '/o')
# The default config splits scales into separate .pri files for bundles. A single .msix needs them all in one.
$config = [xml](Get-Content "$pri\priconfig.xml" -Raw)
[void]$config.resources.RemoveChild($config.resources.packaging)
$config.Save("$pri\priconfig.xml")
Invoke-Tool $makepri @('new', '/pr', "$pri\root", '/cf', "$pri\priconfig.xml", '/mn', "$layout\AppxManifest.xml", '/of', "$layout\resources.pri", '/o')

$package = "$out\RelayDesk_$($Version)_x64.msix"
Invoke-Tool $makeappx @('pack', '/d', $layout, '/p', $package, '/o')

if ($Register) {
    Add-AppxPackage -Register "$layout\AppxManifest.xml" -ForceApplicationShutdown
    $installed = Get-AppxPackage -Name $identity.Name
    Write-Host "Registered $($installed.PackageFullName). Start RelayDesk from the Start menu or run RelayDesk.exe."
    Write-Host "Data folder: $env:LOCALAPPDATA\Packages\$($installed.PackageFamilyName)\LocalState"
}
if ($identity.Publisher -notmatch '^CN=[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}$') {
    Write-Warning 'The publisher is not a Partner Center value. Copy Name, Publisher and PublisherDisplayName from Partner Center > Product identity into packaging\msix\AppxManifest.xml before uploading.'
}
$size = [Math]::Round((Get-Item $package).Length / 1MB, 1)
Write-Host "Package: $package ($size MB)"
