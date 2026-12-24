# Aloe for VS Code

[English](README.md) | [日本語](README-ja.md)

Syntax highlighting for Aloe source files (`.aloe`). It also gives VS Code the comment marks, the bracket pairs and the automatic closing of brackets and quotes. It has no completion, no error display and no formatter; to format a file, run `aloec format <file>`.

## Install

You need PowerShell 7 and VS Code. The extension is not in the Marketplace. In this folder, build the package:

```powershell
pwsh -File build-vsix.ps1
```

Then install it:

```powershell
code --install-extension bin/aloe-lang-0.1.0.vsix
```

If VS Code is open, run `Developer: Reload Window` from the command palette. The language mode at the bottom right shows `Aloe` when you open an `.aloe` file.

To remove it, run `code --uninstall-extension aloe-lang.aloe-lang`.

## Other editors

`syntaxes/aloe.tmLanguage.json` is a TextMate grammar (`source.aloe`). Only VS Code was tested.

## Maintenance

- The grammar follows `CompilerLib/AloeLexer.cs`. `Test_CompilerLib/VsCodeSyntaxTests.cs` fails when the lexer has a keyword that the grammar does not have.
- A grammar sees one line at a time and does not know types. A name that starts with a capital letter is shown as a type.
- Decision: `Documents/decisions/0109-vscode-syntax-highlighting.md`.
