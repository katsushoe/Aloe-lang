# Changelog

Changes that users of Aloe see in each release. Design decisions are recorded in `Documents/decisions/`.

## 0.1.0

First public release. Aloe is experimental: syntax, bytecode and tools may change without compatibility before 1.0.

- Windows x64 MSI for all users, with the .NET runtime included.
- `aloec`: compile and run Aloe source, format it (`aloec format`), a language server for editors (`aloec lsp`), and packages from folders or `https://` addresses.
- `aloevm`: run compiled `.aloebc` files.
- `aloe2wasm`: compile Aloe directly to WebAssembly.
- `aloe-repl`: interactive console.
