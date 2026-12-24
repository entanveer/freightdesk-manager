# FreightDesk Manager

The Windows agent that lets FreightDesk Online (FDO) print labels silently and read serial weight scales. It is a C#/.NET 10 rebuild of the FreightDesk Print Manager. It runs as a Windows service and listens on `ws://localhost:24444`, the socket FDO pages already open.

- **Wire protocol:** [docs/protocol-v0.md](docs/protocol-v0.md) (frozen legacy text protocol, including the PR 2335 scale commands).
- **Mac app:** [docs/mac-release.md](docs/mac-release.md) covers building, signing and releasing it without a Mac.

## Layout

| Path | What |
|---|---|
| `src/FreightDesk.Manager.Core` | v0 codec, weights and units (`decimal`), stability filter, SemVer, contracts |
| `src/FreightDesk.Manager.Protocol` | WebSocket session, v0 dispatcher, v1 `hello`, origin policy |
| `src/FreightDesk.Manager.Printing` | Printer discovery, label download policy, layout, PDFium → GDI, job queue |
| `src/FreightDesk.Manager.Scales` | Serial scale engine: framing, protocol presets, `ScaleManager` (PR 2335 contract) |
| `src/FreightDesk.Manager.Service` | Windows service host, Kestrel on both loopbacks, logging |
| `src/FreightDesk.Manager.Mac` | The Mac app: CUPS printing, Mac scale ports, menu bar icon and window |
| `packaging/macos` | Mac installer, signing and test scripts |
| `tools/FreightDesk.ProtocolProbe` | Command-line WebSocket client for the agent |
| `tools/FreightDesk.ScaleSim` | Serial scale simulator (Fairbanks, Toledo, Cardinal, Condec, Weightronix, SMA, NCI, SICS) |
| `tests/` | Unit and integration tests |

## Build and test

The SDK version is pinned in `global.json` (10.0.402). If the machine has only an older SDK, install the pinned one repo-locally first:

```powershell
.\build\bootstrap-sdk.ps1      # installs into .dotnet\ (git-ignored)
.\build\test.ps1               # build + all tests
```

## Run locally

```powershell
$env:FDM_DATADIRECTORY = "$env:TEMP\fdm-data"   # keeps config/logs out of ProgramData while developing
.\.dotnet\dotnet.exe run --project src\FreightDesk.Manager.Service
```

Then exercise it:

```powershell
.\.dotnet\dotnet.exe run --project tools\FreightDesk.ProtocolProbe -- loadprinters scales "read_weight,COM5,9600,8,N,1"
curl http://localhost:24444/health
```

To test a serial scale without hardware, create a com0com pair (for example COM20↔COM21) and run the simulator on one end:

```powershell
.\.dotnet\dotnet.exe run --project tools\FreightDesk.ScaleSim -- --port COM20 --protocol fairbanks --curve ltl
```

The agent detects the scale on COM21 by itself (passive detection writes nothing to the port). It also reads any port named in a `read_weight` frame.

## Build the installer

```powershell
.\build\build-msi.ps1 -Version 2.0.0
```

This writes `artifacts\installer\FreightDeskManager-2.0.0-x64.msi` and `SHA256SUMS.txt`. It publishes the service self-contained (the target PC needs no .NET install), then builds the WiX v5 package in `installer\`. Releases are unsigned, so expect SmartScreen's "More info → Run anyway".

The MSI installs to `C:\Program Files\FreightDesk\Manager` and registers the auto-start service `FreightDeskManager`. It removes earlier FreightDesk agents (the 2025 MSI, the Python-era and Electron services), and upgrades or uninstalls cleanly. To test-install from an elevated prompt:

```powershell
msiexec /i artifacts\installer\FreightDeskManager-2.0.0-x64.msi /qn /l*v "$env:TEMP\fdm-install.log"
msiexec /x artifacts\installer\FreightDeskManager-2.0.0-x64.msi /qn      # uninstall
```

Settings are read in this order, last wins: the shipped `appsettings.json`, then `%ProgramData%\FreightDesk\Manager\config\settings.json`, then `FDM_*` environment variables.
