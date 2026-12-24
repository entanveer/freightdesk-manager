<#
.SYNOPSIS
  Builds the unsigned MSI (plan Â§6, Â§8.5 step 1): publishes the service and the tray self-contained for
  win-x64 into one folder, builds the WiX package, and writes SHA256SUMS.txt for the MSI and every
  shipped .exe/.dll.

.EXAMPLE
  .\build\build-msi.ps1 -Version 2.0.5
  â†’ installer\FreightDesk.Manager.Installer\bin\Release\FreightDeskManager-2.0.5-x64.msi
#>
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = '2.0.5'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$local = Join-Path $root '.dotnet\dotnet.exe'
$dotnet = if (Test-Path $local) { $local } else { 'dotnet' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

$publishRoot = Join-Path $root 'artifacts\publish'
$servicePub = Join-Path $publishRoot 'service\'
$trayPub = Join-Path $publishRoot 'tray\'
$app = Join-Path $publishRoot 'app\'
$installerProject = Join-Path $root 'installer\FreightDesk.Manager.Installer'
$out = Join-Path $installerProject 'bin\Release'
Remove-Item -Recurse -Force $servicePub, $trayPub, $app, $out -ErrorAction SilentlyContinue

Write-Host "Publishing service $Version (self-contained win-x64)..."
& $dotnet publish (Join-Path $root 'src\FreightDesk.Manager.Service') -c Release -r win-x64 --self-contained `
    -p:Version=$Version -p:DebugType=none -o $servicePub
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Publishing tray $Version (self-contained win-x64)..."
& $dotnet publish (Join-Path $root 'src\FreightDesk.Manager.Tray') -c Release -r win-x64 --self-contained `
    -p:Version=$Version -p:DebugType=none -o $trayPub
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# One install folder for both apps (plan Â§2.3). Where both publishes contain a file with the same name but
# different bytes, keep the higher (assembly version, file version), which is the rule the .NET host itself
# uses when frameworks overlap. Seen with SDK 10.0.402: System.Drawing.dll and Microsoft.VisualBasic.dll
# (facades in Microsoft.NETCore.App, full assemblies with the same forwards in Microsoft.WindowsDesktop.App),
# System.CodeDom.dll (NuGet 10.0.12 vs runtime pack 10.0.13), and EventLog/Pkcs/Xml (same version, built
# into two runtime packs). A higher assembly version satisfies the other app's references.
function Get-FileVer([string]$path) {
    $v = (Get-Item $path).VersionInfo.FileVersion
    if ([string]::IsNullOrWhiteSpace($v)) { return $null }
    return [Version]($v -replace '[^\d.].*$', '')
}
function Get-AsmVer([string]$path) {
    try { return [Reflection.AssemblyName]::GetAssemblyName($path).Version } catch [BadImageFormatException] { return $null } # native
}

Write-Host "Merging into $app..."
New-Item -ItemType Directory -Force $app | Out-Null
Copy-Item -Recurse (Join-Path $servicePub '*') $app
Get-ChildItem $trayPub -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($trayPub.Length)
    $dest = Join-Path $app $rel
    if (-not (Test-Path $dest)) {
        New-Item -ItemType Directory -Force (Split-Path -Parent $dest) | Out-Null
        Copy-Item $_.FullName $dest
        return
    }
    if ((Get-FileHash $_.FullName).Hash -eq (Get-FileHash $dest).Hash) { return }
    $trayVer = Get-FileVer $_.FullName
    $svcVer = Get-FileVer $dest
    if ($null -eq $trayVer -or $null -eq $svcVer) { throw "Service and tray ship different $rel and it has no file version" }
    $trayAsm = Get-AsmVer $_.FullName
    $svcAsm = Get-AsmVer $dest
    if (($null -eq $trayAsm) -ne ($null -eq $svcAsm)) { throw "$rel is managed in one app and native in the other" }
    $trayWins = if ($null -ne $trayAsm -and $trayAsm -ne $svcAsm) { $trayAsm -gt $svcAsm } else { $trayVer -gt $svcVer }
    if ($trayWins) {
        Copy-Item -Force $_.FullName $dest
        Write-Host "  $rel : tray's $trayAsm / $trayVer replaces service's $svcAsm / $svcVer"
    } else {
        Write-Host "  $rel : service's $svcAsm / $svcVer kept over tray's $trayAsm / $trayVer"
    }
}

Write-Host "Building MSI..."
& $dotnet build (Join-Path $installerProject 'FreightDesk.Manager.Installer.wixproj') -c Release `
    -p:Version=$Version -p:PublishDir=$app
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$msi = Join-Path $out "FreightDeskManager-$Version-x64.msi"
if (-not (Test-Path $msi)) { throw "MSI not found: $msi" }

# Hashes for customers' allow-listing and antivirus submissions (unsigned releases, plan Â§9.1).
$sums = @(Get-FileHash $msi -Algorithm SHA256 | ForEach-Object { "$($_.Hash.ToLower())  $(Split-Path -Leaf $_.Path)" })
$sums += Get-ChildItem $app -Recurse -Include *.exe, *.dll | Sort-Object FullName | ForEach-Object {
    $h = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower()
    "$h  $($_.FullName.Substring($app.Length))"
}
$sums | Set-Content -Encoding ascii (Join-Path $out 'SHA256SUMS.txt')

$size = [math]::Round((Get-Item $msi).Length / 1MB, 1)
Write-Host "Built $msi ($size MB)"
Write-Host "SHA-256: $((Get-FileHash $msi -Algorithm SHA256).Hash.ToLower())"
