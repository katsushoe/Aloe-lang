# AloeRepl.Core


Shared C# REPL engine used by both the native console host and the browser/WASM host.


The REPL accepts the same language as `aloec`. The language is described in the [language specification](../Documents/en/Aloe-lang-spec.html), not here.

## Inputs

- A top-level declaration, such as a function, class, struct, enum or Task, is kept for later inputs. A `const` is declared at the top level when its value is known at compile time ([decisions 0125](../Documents/decisions/0125-wasm-and-repl-parity-fixes.md) and [0126](../Documents/decisions/0126-repl-constants-and-object-storage.md)).
- A statement runs inside a `main` that the REPL makes. Its local variables stay for later inputs.
- An expression without a trailing semicolon is printed and is not kept.
- A complete program with `function main(...)` runs in a VM of its own, and the session stays unchanged. The program can use the declarations already entered in the session.

For each input the REPL compiles all successful inputs again but runs only the new instructions. The same `AloeVm`, heap and local variables stay in use, so earlier statements and Host API effects such as `readLine()` are not repeated.

## Errors

A compile error leaves the active session unchanged. A runtime error faults the interactive session; use `:reset` to discard it. The REPL does not replay prior source to recover from a runtime error, because that could repeat input, sleep, or other host effects. Interactive resumption currently requires that no pipe execution context remains active. See the [persistent REPL decision](../Documents/decisions/0013-persistent-repl-vm.md).

The native REPL uses the VM settings loaded by `AloeVmSettings.Load()`. The browser REPL explicitly disables Host API capabilities because its synchronous execution loop has no browser input adapter and a blocking timer would freeze the UI. As a result, `readLine()` and `sleep(ms)` fail with a capability error in the browser REPL; the native host retains the configured capability behavior.

## Host memory diagnostics

When an executed program enables `GC.debug`, the REPL appends a `[REPL-PERF]` line after the VM's `[PERF] Program end` summary. It separates compile, VM construction, and VM execution timing/allocation (`compileAllocatedBytes`, `vmCreateAllocatedBytes`, `runAllocatedBytes`, and `totalAllocatedBytes`) and reports managed-memory start/end values. Normal submissions that do not request GC diagnostics keep their existing output.

`:hostgc` is a diagnostic-only REPL command. It explicitly runs the host .NET GC (`Collect` / pending-finalizer wait / `Collect`) and reports `beforeBytes`, `afterBytes`, `reclaimedBytes`, and Gen0/1/2 collection deltas. Normal Aloe execution never forces host GC through this command path.

## Tests

The CompilerLib WASM execution tests require Node.js on PATH, or an executable path in ALOE_TEST_NODE. They instantiate generated modules in the Node.js WebAssembly engine and compare results and invalid-input failures with the VM.
