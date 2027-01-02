# AloeRepl.Wasm

Browser-hosted Aloe REPL written in C# with Blazor WebAssembly.

The browser host and native host use the same `AloeRepl.Core` session engine.

## Run

A .NET 10 SDK with the WebAssembly workload is required.

```text
dotnet workload install wasm-tools
dotnet run --project AloeRepl.Wasm
```

The application contains no custom JavaScript execution engine. Aloe parsing, compilation, REPL state management, and VM execution remain C# code running under .NET WebAssembly. The only JavaScript is the standard Blazor WebAssembly host and a small function in `wwwroot/index.html` that scrolls the output area to the start of the new output.

The browser host disables VM Host API capabilities. The REPL executes synchronously and has no browser input adapter, so `readLine()` and `sleep(ms)` are rejected with a capability error rather than reading native console input or blocking the browser UI.
