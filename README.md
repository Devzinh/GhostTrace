# GhostTrace

> **Find what software left behind on Windows, before it finds its way back.**

GhostTrace is a local Windows forensic trace hunter for incident responders, system administrators, and security-minded power users. It maps persistence, execution, activity, and leftover artifacts into a reviewable record, then offers tightly constrained cleanup only when you explicitly choose it.

[![CI](https://github.com/Devzinh/GhostTrace/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/Devzinh/GhostTrace/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Devzinh/GhostTrace?display_name=tag&sort=semver&style=flat-square)](https://github.com/Devzinh/GhostTrace/releases/latest)
![Windows](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-1F8FFF?style=flat-square)
![.NET](https://img.shields.io/badge/.NET-10-17B47E?style=flat-square)
[![License](https://img.shields.io/badge/license-MIT-F39C3D?style=flat-square)](LICENSE)

**[Download](https://github.com/Devzinh/GhostTrace/releases/latest)** | **[Requirements](#requirements)** | **[Quick start](#quick-start)** | **[Capabilities](#what-it-collects)** | **[Safety model](#forensic-safety)** | **[Roadmap](docs/roadmap.md)** | **[Portuguese (Brazil)](docs/README_PT_BR.md)**

---

## Why GhostTrace

Uninstalling an application does not always remove its operational footprint. Startup entries, scheduled tasks, cached execution evidence, registry values, services, and folders can remain long after the installer reports success.

GhostTrace turns that broad question into a focused, local investigation:

- **One focused hunt** across 19 forensic modules, plus 3 directed collectors (22 in total).
- **Evidence by source**, with findings, errors, and metadata kept per module.
- **Offline by design**, with no telemetry, uploads, or cloud dependency. The only network access is the update check, and only when you ask for it.
- **Audit-ready output**, including TXT records, JSON outputs for directed collectors, and cleanup logs.
- **Human-controlled cleanup**, never automatic remediation.

## Requirements

| Item | Requirement |
| --- | --- |
| Operating system | Windows 10 or 11, x64 |
| Privileges | Administrator, required to read protected artifacts |
| Runtime | None. The MSI is self-contained. |
| Disk | <!-- CONFIRME --> ~NN MB installed, plus space for report output |

## Verify your download

GhostTrace reads protected Windows artifacts and runs elevated. Verify the installer before executing it, especially on a host you are investigating.

```powershell
Get-FileHash .\GhostTrace-1.5.0-x64.msi -Algorithm SHA256
```

Compare the result against `SHA256SUMS.txt` published with each release.

The installer is not code-signed yet, so SmartScreen and some EDR products will flag it on first run. Verify the hash rather than dismissing the warning.

## Quick start

### Install

Download the latest x64 MSI from [Releases](https://github.com/Devzinh/GhostTrace/releases/latest):

```text
GhostTrace-<version>-x64.msi
```

The package is self-contained, so the target machine does not need a pre-installed .NET runtime. Run GhostTrace as Administrator to access protected Windows artifacts.

### Hunt a software name

```powershell
GhostTrace.CLI scan --name nvidia
```

The interactive flow shows progress, groups findings by technique, and can export a record of the investigation. If safe cleanup candidates exist, you must select them and type a confirmation phrase before any removal occurs.

A trimmed example of what that produces:

```text
$ GhostTrace.CLI scan --name nvidia

  MODULE                        FINDINGS  STATUS
  PersistenceScanModule                2  OK
  ScheduledTasksScanModule             1  OK
  TaskCacheScanModule                  1  PartialSuccess
  PrefetchScanModule                   4  OK

  [Persistence] HKLM\...\Run\NvBackend
      -> C:\Program Files\NVIDIA Corporation\Update Core\NvBackend.exe (missing)

  [Ghost Task] TaskCache\Tree entry with no COM counterpart (T1053.005)
      \NvProfileUpdaterOnLogon_{...}

  TaskCacheScanModule: PartialSuccess. 2 keys unreadable (access denied).
```

<!-- CONFIRME: substitua pelo output real de uma execução sua, redigido -->

![GhostTrace running in the terminal](assets/readme/demo.gif)

### Run it in automation

```powershell
GhostTrace.CLI scan --name nvidia --quiet --output C:\Cases\Host1
```

`--quiet` creates a non-interactive TXT record. A report write failure returns a non-zero exit code, so automation does not silently succeed without an artifact.

### Essential commands

| Goal | Command |
| --- | --- |
| Open the interactive menu | `GhostTrace.CLI` |
| Run a full triage | `GhostTrace.CLI scan` |
| Hunt a named application | `GhostTrace.CLI scan --name <n>` |
| Write a script-friendly scan record | `GhostTrace.CLI scan --name <n> --quiet --output <directory>` |
| Correlate Task Scheduler COM and TaskCache | `GhostTrace.CLI scan-tasks-correlate-json --output <report.json>` |
| Inspect a directory, Registry key, or Event Log | `scan-fs-json`, `scan-reg-json`, `scan-evt-json` |
| Check for a newer version / update | `GhostTrace.CLI update --check` / `GhostTrace.CLI update` |

Choose the interface language with `--lang`:

```powershell
GhostTrace.CLI scan --name nvidia --lang en
GhostTrace.CLI --lang pt-BR
```

### Exit codes

`scan`:

| Code | Meaning |
| --- | --- |
| `0` | Every module completed (or was skipped) and the requested report was written |
| `1` | Partial success: at least one module could not read every source. Check its errors in the report |
| `2` | A module failed, or the output directory / report could not be written |
| `3` | Not running as Administrator |
| `130` | Cancelled by the operator (`Ctrl+C`) |

The `scan-*-json` collectors return `0` when the JSON report was written, `1` on invalid arguments or a write failure, and `130` when cancelled. Invalid command-line syntax also returns `1`.

`update` returns `0` when already up to date or once the installer has started, `1` when the check, download or verification failed, `2` when a newer version exists and was not installed (`--check`, or no console to confirm), and `130` when cancelled.

### Updating

Pick **Check for updates** in the menu, or run `GhostTrace.CLI update` from an elevated prompt (`--yes` skips the confirmation). GhostTrace reads the latest published release on GitHub, downloads its MSI and runs it **only if** its SHA-256 matches the release's `SHA256SUMS.txt`. The MSI upgrades the installed version in place. Nothing is checked automatically: scans never touch the network.

## From collection to review

![GhostTrace investigation workflow](assets/readme/workflow.svg)

1. GhostTrace runs the modules available for the selected collection.
2. Each module returns its own findings, errors, and metadata.
3. The CLI renders a concise summary and writes a local record when requested.
4. Any selected cleanup operation is written to a separate audit log.

## What it collects

| Area | Evidence sources |
| --- | --- |
| Persistence | Run/RunOnce, Startup, services, Winlogon, IFEO, AppInit, LSA, Active Setup, WMI, and scheduled tasks |
| Execution | Prefetch, Shimcache, BAM/DAM, UserAssist, and MUICache |
| User activity | PowerShell history, outbound RDP history, RecentDocs, USB, and network artifacts |
| Installed software and leftovers | Uninstall entries, StartupApproved, Program Files, ProgramData, and AppData traces |
| Scheduled task correlation | COM and TaskCache discrepancies used to investigate Ghost Tasks (T1053.005) |

![GhostTrace module coverage](assets/readme/modules.svg)

<details>
<summary>Module reference (internal collector names)</summary>

**Persistence**

| Module | Source |
| --- | --- |
| `PersistenceScanModule` | Run/RunOnce and Startup folders |
| `ServicesScanModule` | Service and driver `ImagePath` values |
| `AsepScanModule` | Winlogon, IFEO, AppInit, LSA, and Active Setup |
| `ScheduledTasksScanModule` | Task Scheduler COM, including hidden tasks |
| `TaskCacheScanModule` | `TaskCache\Tree` anomalies |
| `WmiPersistenceScanModule` | `__EventFilter`, `__EventConsumer`, and bindings |

**Execution and activity**

| Module | Source |
| --- | --- |
| `PrefetchScanModule` | Windows 10/11 `.pf` files, including XPRESS-Huffman compression |
| `ShimcacheScanModule` | AppCompatCache |
| `BamScanModule` | BAM/DAM records by SID |
| `UserAssistScanModule` | GUI launches and usage counts |
| `MuiCacheScanModule` | Shell MUICache |
| `PowerShellHistoryScanModule` | PSReadLine history and suspicious command signals |
| `RdpConnectionScanModule` | Outbound RDP connection history |
| `RecentDocsScanModule` | Explorer RecentDocs |
| `UsbDeviceScanModule` | USBSTOR history |
| `NetworkArtifactsScanModule` | Hosts file and known network profiles |

**Installed software and leftovers**

| Module | Source |
| --- | --- |
| `UninstallEntriesScanModule` | Installed programs (HKLM, WOW64 and HKCU `Uninstall` keys) |
| `StartupApprovedScanModule` | Startup items enabled/disabled by the user, with the disable date |
| `FileSystemTraceScanModule` | Files and folders named after the target in Program Files, ProgramData and every profile's AppData |

**Directed collectors** (not part of `scan`; run through `scan-fs-json`, `scan-reg-json`, `scan-evt-json`)

| Module | Source |
| --- | --- |
| `FilesystemScanModule` | File metadata in one directory |
| `RegistryScanModule` | Values under one Registry key |
| `EventLogScanModule` | Recent Application / System events |

</details>

## Forensic safety

GhostTrace is a **read-only collector by default**. Its cleanup workflow targets software leftovers, not automatic malware remediation.

- Scans make no network calls. There is no telemetry, evidence upload, or cloud account. The network is used only by `update`, when you run it.
- Cleanup starts with no preselected item and requires explicit selection plus typed confirmation.
- Execution caches and activity histories are never cleanup candidates.
- A directory is removable only when it is directly under a trusted root, exactly matches the target name, and is not a junction or symlink.
- Shared Windows folders (`Microsoft`, `Common Files`, `Temp`, `Packages`, `WindowsApps`, …) are never removable, even when they exactly match the hunted name.
- Partial name matches become `FilesystemTraceHint`: reportable, never removable.
- JSON reports are written atomically, preserving an existing report until a replacement completes.
- `Ctrl+C` cooperatively cancels every scan. A cleanup already in progress is never interrupted half-way, and its log is always written.

> A finding is evidence, not a verdict. Interpret it with the host timeline, your environment, and your incident-response process.

### What GhostTrace is not

- Not an antivirus and not a malware remediation tool.
- Not a memory forensics tool. It reads disk and Registry artifacts only.
- Not a remote collector. It inspects the local host.
- Not a verdict engine. It reports evidence for an analyst to interpret.

## Outputs that fit the investigation

| Output | Best for |
| --- | --- |
| Interactive table | Fast analyst review |
| TXT report | Local record from `scan`, including `--quiet` automation |
| JSON report | Directed collectors and scheduled-task correlation |
| Cleanup log | Auditing removed, skipped, and failed cleanup actions |

`PartialSuccess` means a module produced findings but also encountered a limitation. Read that module's errors before treating an absent result as a clean source.

## Built to be trusted

- Pull requests restore, build, and test on Windows with .NET 10.
- The release gate tests the full `GhostTrace.sln` before building the MSI.
- Both `src/GhostTrace.Tests` and `tests/GhostTrace.Tests.Unit` are included in the solution and CI.
- Pushes to `main` that change the product publish a release of the latest `main` automatically, with the patch number bumped (`1.5.0` → `1.5.1`). Pushes that land while a release is running ship together in the next one. Docs-only and workflow-only changes do not release. Raise `GhostTraceVersion` in `Directory.Build.props` to release a new minor/major version, or run the release workflow by hand and choose `patch`, `minor` or `major`.
- Stable releases accept only `v<major>.<minor>.<patch>` tags.
- GhostTrace is released under the [MIT License](LICENSE).

## Uninstall

Remove GhostTrace through **Settings > Apps > Installed apps**, or from an elevated prompt:

```powershell
msiexec /x GhostTrace-1.5.0-x64.msi /qn
```

Reports and cleanup logs written to your output directory are not removed by the uninstaller. Delete them manually when the case is closed.

## Documentation

- [Scheduled Tasks Correlation Playbook](docs/playbooks/scheduled-tasks-correlation.md)
- [Product roadmap](docs/roadmap.md)
- [Test project guide](tests/README.md)
- [README in Portuguese (Brazil)](docs/README_PT_BR.md)

## Contributing

Contributions are welcome. Keep collectors read-only, propagate `CancellationToken`, surface coverage gaps as result errors, and include tests with behavior changes. The [roadmap](docs/roadmap.md) highlights the next high-impact areas.

---

GhostTrace supports investigation. Validate every artifact in the context of the host, its timeline, and your operating procedures.
