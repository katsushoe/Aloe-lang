# Windows MSI Scope and Identity

Status: Accepted, 2026-10-19. All-user installation scope selected by the user.

## Context

At decision time, Windows x64 MSI was the project's distribution standard, but no WiX source or lifecycle acceptance existed. The applications share `%INSTALL_ROOT%` with `bin`, `config`, `logs`, and `data`; `ALOE_INSTALL_ROOT` may override the default. Install scope and upgrade identity had to be established before authoring an installer or performing real install tests.

## Decision

- Install for all users as a 64-bit per-machine product. Installation and maintenance require elevation. The default root is the 64-bit Program Files directory under `Aloe`; the MSI may allow a user-selected root.
- Preserve the existing `ALOE_INSTALL_ROOT` override. The MSI may create a machine environment value pointing to its chosen root only when no machine-level value exists; it must not overwrite an administrator's existing value. A per-user environment override retains normal Windows precedence.
- Keep installed binaries and configuration administrator-managed. Grant standard users the minimum write access needed for the `logs` and `data` subdirectories; do not grant write access to the binary directory.
- Preserve `logs` and `data` on uninstall. Remove installer-owned files and empty directories; do not recursively delete user data.
- Use one stable UpgradeCode for the Aloe product family: `{60A2445F-3183-4842-9170-3C9E72A75C93}`.
- Use ProductCode `{0FDC5E40-27FB-4891-997D-255CA29F47E6}` for the initial MSI version `0.1.0`. Every major upgrade increments the three-field Windows Installer ProductVersion and receives a new ProductCode while keeping the UpgradeCode. Downgrades are rejected; minor/small updates are not the distribution path.
- Version `0.2.0` uses ProductCode `{18533CB9-F301-40DA-9E76-9E9F2F142622}`.
- Version `0.2.1` uses ProductCode `{929DD40B-E16A-4594-B7B2-7B324EF1508F}`.
- Give each built MSI a unique PackageCode. Preserve component identity across upgrades for unchanged resources, and author components according to Windows Installer component rules.

## Alternatives

- Per-user installation: rejected because the user selected all-user installation and the public distribution target is Windows x64 MSI.
- A per-machine install that replaces an existing machine `ALOE_INSTALL_ROOT`: rejected because it could silently redirect other Aloe hosts or administrator configuration.
- Reusing ProductCode for major upgrades: rejected because major upgrades require a new ProductCode; the stable UpgradeCode identifies the product family.
- Removing the entire root on uninstall: rejected because it would delete logs or user data.

## Impact and security conditions

The installer is elevated and writes only within the selected install root and the Windows Installer product registration/environment entries. Standard users cannot modify installed executables. Writable directories are limited to application logs/data. Existing environment overrides are preserved. Uninstall preserves nonempty logs/data directories.

## Implementation and acceptance

`Installer/Aloe.Installer.wixproj`, `Package.wxs`, and `BuildMsi.ps1` implement the initial `0.1.0` x64 all-user MSI for the CLI, VM host, WASM host, Native REPL, and sample. `Test-MsiArtifact.ps1` decompiles the built MSI and checks package identity, architecture, host/config payloads, debug-symbol exclusion, writable-directory ACL entries, and machine environment-value authoring. These build and static checks do not establish Windows Installer lifecycle acceptance.

Acceptance requires ICE validation and isolated Windows Installer tests for first install, upgrade, downgrade rejection, repair, uninstall, environment-value precedence, directory ACLs, file hashes, and preservation of logs/data. Real system-wide installation tests must use a disposable VM or equivalent isolated Windows environment.

As of 2026-10-21, ICE/static validation and the designated disposable VM's GUI install, missing-file repair, major upgrade, downgrade rejection, uninstall and sentinel-presence checks have passed. These observations do not establish content hashes, installer exit codes/logs, registry cleanup, effective standard-user ACLs or override precedence. `Installer/Test-MsiLifecycle.ps1` collects payload hashes, targeted registration cleanup and optional pre-existing machine-value preservation. `Installer/Test-MsiUserAccess.ps1` separately checks true standard-user access and optional Windows user environment composition; it does not create accounts or change ACLs. Both default to a plan.

On 2026-12-27 the `0.1.0` MSI built from commit `829f11a` (SHA-256 `94ab73905675e667c9150b8de7b5e766874d9d47afbdd83fc2838c7fc02371fc`) passed the remaining items in three clean Windows Sandbox runs without .NET and without drive E:

- Lifecycle: install, repair, upgrade to a `0.1.1` test build with `0.1.1.0` file versions, downgrade rejection (exit code 1603) and uninstall, with payload hashes, registration cleanup and preserved `logs`/`data` files.
- Existing machine `ALOE_INSTALL_ROOT`: the same lifecycle left the value unchanged.
- Standard user: creating, changing and deleting files works in `logs` and `data`, creating files in `bin` and `config` is denied, and a per-user `ALOE_INSTALL_ROOT` takes precedence.

In each run the installed `aloec`, `aloevm`, `aloe2wasm` and `aloe-repl` were executed successfully. `AloeSample.exe` was only checked for presence. The acceptance holds for this MSI; a rebuilt release candidate needs its own run. It was published the same day, not code-signed, as [release `v0.1.0`](https://github.com/katsushoe/Aloe-lang/releases/tag/v0.1.0); the downloaded file has the same SHA-256. Earlier builds of `0.1.0` (`68cf7f7`, `123bde9`) passed the same runs but were not published.

On 2026-12-30 the `0.2.0` MSI built from main commit `a0663ae` (SHA-256 `eddc6b1f62678a65076b24afc54989b5362bd9eed8dd69f470b61fac45ddf38c`) passed the same three runs in clean Windows Sandboxes without .NET and without drive E:

- Lifecycle: install of the published `0.1.0` MSI, repair, upgrade to `0.2.0`, downgrade rejection (exit code 1603) and uninstall.
- Existing machine `ALOE_INSTALL_ROOT`: the lifecycle from `0.2.0` to a `0.2.1` test build left the value unchanged, and the programs wrote their logs under that root.
- Standard user: the same access and precedence checks as for `0.1.0`, and the programs append to a log file that an administrator created. The first attempt ended without a result because the sandbox closed for an unknown reason; the second attempt passed.

In each run `aloec`, `aloevm`, `aloe2wasm` and `aloe-repl` of `0.2.0` were executed successfully. It was published the same day, not code-signed, as [release `v0.2.0`](https://github.com/katsushoe/Aloe-lang/releases/tag/v0.2.0); the downloaded file has the same SHA-256.

On 2027-01-02 the `0.2.1` MSI built from main commit `797dd40` (SHA-256 `1eeb56911c90476c7658da48e8b6b3dde416f379b0889412955a22e4286eb720`) passed one lifecycle run in a clean Windows Sandbox without .NET and without drive E: install of the published `0.2.0` MSI, repair, upgrade to `0.2.1`, downgrade rejection (exit code 1603) and uninstall. `aloec`, `aloevm`, `aloe2wasm` and `aloe-repl` of `0.2.1` were executed successfully, including the tutorial of the REPL. The runs for a standard user and for an existing machine `ALOE_INSTALL_ROOT` were not repeated, because nothing in the installer changed except the version and the ProductCode. It was published the same day, not code-signed, as [release `v0.2.1`](https://github.com/katsushoe/Aloe-lang/releases/tag/v0.2.1); the downloaded file has the same SHA-256.

## Installed configuration (2026-12-27)

The MSI installs `aloec.json`, `aloevm.json` and `aloe2wasm.json` from the repository unchanged. Their `logging.directory` and `dataDirectory` are empty, which selects `logs` and `data` under the install root (`ALOE_INSTALL_ROOT`, or `E:\Aloe` when it is not set). They named `E:\Aloe` before, so the installed `aloec` and `aloevm` stopped with an error on a PC without drive E:; the check in Windows Sandbox found this. A test loads the three files with another install root.

## File versions (2026-12-27)

The executables and DLLs of Aloe carry the product version (`0.1.0.0` for `0.1.0`), and `ALOE_VERSION` returns the same version. The builds before this change had the SDK default `1.0.0`. Windows Installer compares file versions in an upgrade, so publishing `1.0.0.0` and correcting it later would lower the file versions between releases. `AloeVersion` in `Directory.Build.props` holds the version; `BuildMsi.ps1` passes the MSI version to it, `Test-MsiArtifact.ps1` checks the files in the MSI, and a unit test compares `AloeVersion` with the default version of the installer project. The `Version` property stays unset because the lock files record it for project references.
