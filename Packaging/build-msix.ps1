# Copyright (C) 2026 Cubic Postcode
# Part of CursorSight. Free software under the GNU General Public License, version 3 or (at your option) any later version.
# There is no warranty. See the LICENSE file, or <https://www.gnu.org/licenses/>.

<#
.SYNOPSIS
  Builds the CursorSight 2.0 MSIX package from a fresh self-contained publish.

.EXAMPLE
  # Local test package (install with -Register; needs Windows Developer Mode):
  .\build-msix.ps1 -SdkBin "C:\path\to\bin\10.0.28000.0\x64" -Register

.EXAMPLE
  # Store upload: use the three values from Partner Center > Product management > Product identity.
  .\build-msix.ps1 -SdkBin "..." -IdentityName "12345YourName.CursorSight" -Publisher "CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX" -PublisherDisplayName "Your Name"

  The Store signs the package itself, so no certificate is needed for upload.
#>
param(
    [string]$SdkBin = "",
    [string]$IdentityName = "CursorSight.LocalTest",
    [string]$Publisher = "CN=CursorSight Local Test",
    [string]$PublisherDisplayName = "CursorSight",
    [string]$Version = "2.0.0.0",
    [switch]$Register
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$pack = $PSScriptRoot
$out = Join-Path $pack "out"
$layout = Join-Path $out "layout"

if (-not $SdkBin) {
    $found = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if (-not $found) { throw "makeappx.exe not found. Install the Windows SDK, or pass -SdkBin with the folder that holds makeappx.exe and makepri.exe." }
    $SdkBin = $found.DirectoryName
}
$makeappx = Join-Path $SdkBin "makeappx.exe"
$makepri = Join-Path $SdkBin "makepri.exe"
if ($Version -notmatch '^\d+\.\d+\.\d+\.0$') { throw "Version must have four parts ending in .0, for example 2.0.0.0 (a Store rule)." }

Write-Host "1/4 Publishing (self-contained win-x64)..."
# Start from an empty folder so files from an older build can never end up in the package.
$publish = Join-Path $out "publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish (Join-Path $root "src\CursorSight.Desktop\CursorSight.Desktop.csproj") -c Release -f net11.0-windows -r win-x64 --self-contained true -o (Join-Path $out "publish") | Out-Host
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

Write-Host "2/4 Building the package layout..."
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item -ItemType Directory -Force $layout | Out-Null
Copy-Item (Join-Path $out "publish\*") $layout -Recurse
New-Item -ItemType Directory -Force (Join-Path $layout "Assets") | Out-Null
Copy-Item (Join-Path $pack "Assets\*.png") (Join-Path $layout "Assets")
Get-ChildItem $layout -Filter *.pdb -Recurse | Remove-Item -Force
# Build-time link libraries are not needed at runtime.
Get-ChildItem $layout -Filter *.lib -Recurse | Remove-Item -Force

# Third-party notices must match the exact versions being shipped (regenerate with: python make_notices.py).
$notices = Join-Path $pack "THIRD-PARTY-NOTICES.txt"
if (-not (Test-Path $notices)) { throw "THIRD-PARTY-NOTICES.txt is missing. Run: python make_notices.py" }
$noticeText = Get-Content $notices -Raw
$deps = Get-Content (Join-Path $layout "CursorSight.deps.json") -Raw | ConvertFrom-Json
foreach ($lib in $deps.libraries.PSObject.Properties.Name) {
    $id, $ver = $lib -split '/', 2
    $id = $id -replace '^runtimepack\.', ''
    if ($id -like 'CursorSight*') { continue }
    if ($noticeText -notmatch [regex]::Escape("$id $ver")) { throw "THIRD-PARTY-NOTICES.txt does not cover $id $ver. Run: python make_notices.py" }
}
Copy-Item $notices (Join-Path $layout "THIRD-PARTY-NOTICES.txt")
$manifest = Get-Content (Join-Path $pack "Package.appxmanifest") -Raw
$manifest = $manifest.Replace('$IdentityName$', $IdentityName).Replace('$Publisher$', [System.Security.SecurityElement]::Escape($Publisher)).
    Replace('$PublisherDisplayName$', [System.Security.SecurityElement]::Escape($PublisherDisplayName)).Replace('$Version$', $Version)
[System.IO.File]::WriteAllText((Join-Path $layout "AppxManifest.xml"), $manifest, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "3/4 Indexing scaled logos (resources.pri)..."
$priConfig = Join-Path $out "priconfig.xml"
& $makepri createconfig /cf $priConfig /dq en-US /pv 10.0.0 /o | Out-Null
# One resources.pri for a single .msix: drop the automatic split by scale, which is only for bundles.
[xml]$cfg = Get-Content $priConfig
$cfg.resources.SelectNodes("packaging") | ForEach-Object { [void]$cfg.resources.RemoveChild($_) }
$cfg.Save($priConfig)
& $makepri new /pr $layout /cf $priConfig /mn (Join-Path $layout "AppxManifest.xml") /of (Join-Path $layout "resources.pri") /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri failed." }

$msix = Join-Path $out "CursorSight_${Version}_x64.msix"
Write-Host "4/4 Packing $msix ..."
& $makeappx pack /d $layout /p $msix /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makeappx failed." }
Write-Host ("Package: {0} ({1:N0} MB)" -f $msix, ((Get-Item $msix).Length / 1MB))

if ($Register) {
    Write-Host "Registering the layout for local testing (Developer Mode)..."
    Get-AppxPackage -Name $IdentityName | Remove-AppxPackage
    Add-AppxPackage -Register (Join-Path $layout "AppxManifest.xml")
    Write-Host "Installed. Start CursorSight from the Start menu."
}
