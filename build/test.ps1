<#
.SYNOPSIS
  Builds the solution and runs every test project (what CI runs on each push, plan §10.1–§10.2).
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$local = Join-Path $root '.dotnet\dotnet.exe'
$dotnet = if (Test-Path $local) { $local } else { 'dotnet' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

& $dotnet build (Join-Path $root 'FreightDesk.Manager.slnx') -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $dotnet test (Join-Path $root 'FreightDesk.Manager.slnx') -c Release --no-build
exit $LASTEXITCODE
