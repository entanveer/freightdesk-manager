<#
.SYNOPSIS
  Installs the .NET SDK pinned in global.json into .dotnet\ (repo-local; nothing system-wide).
  Use when the machine has only an older SDK. Then build with .\.dotnet\dotnet.exe.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = (Get-Content (Join-Path $root 'global.json') -Raw | ConvertFrom-Json).sdk.version
$dir = Join-Path $root '.dotnet'
$dotnet = Join-Path $dir 'dotnet.exe'

if ((Test-Path $dotnet) -and ((& $dotnet --list-sdks) -match [regex]::Escape($version))) {
    Write-Host ".NET SDK $version already in $dir"
    return
}

$script = Join-Path $env:TEMP 'dotnet-install.ps1'
Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
& $script -Version $version -InstallDir $dir -NoPath
& $dotnet --list-sdks
