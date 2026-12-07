# Package inventory

[English](PACKAGES.md) | [日本語](PACKAGES.ja.md)

This file records direct NuGet package references. Project-to-project references are source dependencies and are not repeated here. `Directory.Packages.props` owns exact package versions; project files own the references and their metadata. On 2026-10-20, solution and separate WiX locked restores and online dependency audits passed without changing resolved package versions.

## Direct package references

| Package | Version | Referencing project | Purpose / metadata |
| :--- | :--- | :--- | :--- |
| `Microsoft.AspNetCore.Components.WebAssembly` | `10.0.13` | `AloeRepl.Wasm` | Blazor WebAssembly runtime and build integration. |
| `Microsoft.AspNetCore.Components.WebAssembly.DevServer` | `10.0.13` | `AloeRepl.Wasm` | Local development server; `PrivateAssets="all"`. |
| `coverlet.collector` | `6.0.4` | `Test_CompilerLib` | Test coverage collector; private to the test project. |
| `Microsoft.NET.Test.Sdk` | `18.0.1` | `Test_CompilerLib` | .NET test execution infrastructure. |
| `NUnit` | `4.4.0` | `Test_CompilerLib` | Unit test framework. |
| `NUnit.Analyzers` | `4.11.2` | `Test_CompilerLib` | NUnit diagnostics; private to the test project. |
| `NUnit3TestAdapter` | `5.2.0` | `Test_CompilerLib` | VSTest adapter for NUnit tests. |
| `WixToolset.Util.wixext` | `7.0.0` | `Installer/Aloe.Installer.wixproj` | WiX utility extension; validate rebuilt MSI artifacts after updates. |

## Embedding packages

Aloe also produces NuGet packages for applications that embed the compiler and VM ([decision 0085](Documents/decisions/0085-native-static-methods-and-embedding-vm.md)).

| Package | Contents | Note |
| :--- | :--- | :--- |
| `Aloe.CommonLib` | Bytecode module format, values and exceptions | Assembly `Aloe.CommonLib.dll` |
| `Aloe.CompilerLib` | Compiler (`AloeCompiler.Compile`) | Assembly name stays `CompilerLib.dll` |
| `Aloe.RuntimeLib` | VM and embedding API (`AloeVm`, `AloeHost`, `AloeExternRegistry`) | Assembly `Aloe.RuntimeLib.dll` |

- **Targets and license**: `net8.0` and `net10.0`; MIT (`PackageLicenseExpression`). Shared metadata is in `EmbeddingPackage.props`.
- **Delivery**: the packages are not published to nuget.org. `./scripts/Pack-EmbeddingPackages.ps1 -Version <version>` writes them to `.local/nuget` with `SHA256SUMS-<version>.txt` and `PACKAGE-INFO-<version>.txt` (full commit, target frameworks, license). A host copies the folder, checks the SHA-256 list, and restores from it with `packageSourceMapping` for `Aloe.*`.
- **Committed source only**: the pack script refuses a working tree with changes, so every delivered version matches one commit, which is also recorded in each `.nuspec`. `-AllowDirty` is for local trials only and is marked in `PACKAGE-INFO`.
- **Check**: `./scripts/Test-EmbeddingPackages.ps1 -Version <version>` checks the hashes, restores the packages into a new empty folder outside the repository with an isolated package cache, and builds and runs `scripts/embedding-consumer` for both targets (extern static methods, `AloeHost`, 120 `update(dt)` calls, `HostException`, `AloeScriptException`).
- **Versions**: `0.<minor>.<patch>-embed.<n>`. A version is never rebuilt: any change, including metadata, gets a new version. Hosts pin an exact version (`[x]`).
- **Compatibility**: before 1.0 there is no compatibility promise between versions. A version's public API, bytecode format and language behavior are fixed. Hosts compile Aloe source with the same version they run it with; bytecode made by another version is not supported. Each delivery notice lists the changes that affect hosts (public API, bytecode, language behavior, extern binding rules).
- **Limits**: the VM is not a security boundary for hostile code (see `SECURITY.md`). `AloeHost.Call` does not call `tick()`, static fields hold only numbers, `bool`, `string` and enums, and objects cannot be kept between calls.

## Maintenance

- Update this inventory in the same change as any direct `PackageReference` addition, removal, version change, or metadata change.
- Project references such as `ProjectReference` are tracked by the `.csproj` files and are not third-party packages.
- Package restore sources and credentials are supplied by the active NuGet configuration; this file does not store credentials or machine-specific source settings.
- Follow accepted [decision 0022](Documents/decisions/0022-package-and-dependency-management.md): exact central versions, no transitive pinning, and version-controlled `packages.lock.json` files for the test, Browser REPL, and installer projects. The WiX SDK version remains in its project declaration.
- Run `./scripts/Test-Dependencies.ps1` for CI/release dependency validation. It checks locked restores and online audits for both the solution and WiX and saves JSON reports under `.local/dependency-audit`. Audit-source failures and high/critical findings fail validation; moderate findings require a recorded disposition before release. Low findings are reviewed during maintenance.
- Review updates during .NET servicing and at least quarterly. Update central versions and lock files together, then build, test, and validate affected hosts/installers. CI provider integration and automatic update services remain deferred until ownership is selected.
- The Browser project declares `RuntimeFrameworkVersion=10.0.13` so ordinary locked restore and release publish select the same SDK-managed dependencies. Its internal ASP.NET assets, ILLink tasks, and WebAssembly pack lock at 10.0.13; installed Emscripten workload tools are separate.

