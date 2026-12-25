# Aloe for VS Code

[English](README.md) | [日本語](README-ja.md)

Syntax highlighting for Aloe source files (`.aloe`). It also gives VS Code the comment marks, the bracket pairs and the automatic closing of brackets and quotes. With the Aloe compiler (`aloec`) it also shows errors and warnings while you type, and formats. It has no completion, no hover and no go to definition.

## Install

You need PowerShell 7 and VS Code. The extension is not in the Marketplace. In this folder, build the package:

```powershell
pwsh -File build-vsix.ps1
```

Then install it:

```powershell
code --install-extension bin/aloe-lang-0.2.0.vsix
```

If VS Code is open, run `Developer: Reload Window` from the command palette. The language mode at the bottom right shows `Aloe` when you open an `.aloe` file.

To remove it, run `code --uninstall-extension aloe-lang.aloe-lang`.

## Errors and formatting

You need a version of the compiler that has `aloec lsp`.

1. No setting is needed when `aloec` is on PATH. Otherwise set `aloe.compilerPath` in the VS Code settings to the full path of `aloec.exe`.
2. Open an `.aloe` file. Errors are underlined and listed in the Problems panel. A function shows its first error only.
3. Format with Format Document (Shift+Alt+F on Windows). To format on save, turn on `editor.formatOnSave`. A file with, for example, an unclosed bracket is not formatted.

| Setting | Meaning |
|---|---|
| `aloe.compilerPath` | Full path of `aloec`, or its name when it is on PATH (default: `aloec`). A workspace cannot change it |
| `aloe.sourceRoot` | Same as `aloec --source-root`. When empty, it is taken from the `namespace` and the folder of each file |
| `aloe.packageRoots` | Same as `aloec --package-root`; a list of folders |

- In a workspace that is not trusted, only the highlighting works.
- Close VS Code before you replace the compiler: the server is a running `aloec`.
- If it does not work, look at `Aloe` in the Output panel. `Aloe: Restart Language Server` in the command palette starts the server again.

## Other editors

`syntaxes/aloe.tmLanguage.json` is a TextMate grammar (`source.aloe`). The highlighting was tested in VS Code only. For errors and formatting, an editor that supports the Language Server Protocol can start `aloec lsp`; this was not tested.

## Maintenance

- The grammar follows `CompilerLib/AloeLexer.cs`. `Test_CompilerLib/VsCodeSyntaxTests.cs` fails when the lexer has a keyword that the grammar does not have.
- A grammar sees one line at a time and does not know types. A name that starts with a capital letter is shown as a type.
- `extension.js` uses no npm packages.
- Decisions: `Documents/decisions/0109-vscode-syntax-highlighting.md`, `Documents/decisions/0111-language-server-stage1.md`.
