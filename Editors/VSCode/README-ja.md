# VS Code用のAloe拡張

[English](README.md) | [日本語](README-ja.md)

Aloeのソースファイル（`.aloe`）に色を付けます。コメントの記号、かっこの対応、かっこと引用符の自動補完もVS Codeに設定します。入力補完、エラー表示、整形の機能はありません。整形は `aloec format <ファイル>` で行います。

## 導入

PowerShell 7とVS Codeが必要です。Marketplaceでは公開していません。このフォルダーで、パッケージを作ります。

```powershell
pwsh -File build-vsix.ps1
```

次に、VS Codeに入れます。

```powershell
code --install-extension bin/aloe-lang-0.1.0.vsix
```

VS Codeを開いている場合は、コマンドパレットで `Developer: Reload Window`（ウィンドウの再読み込み）を実行します。`.aloe` ファイルを開き、右下の言語モードに `Aloe` と出れば成功です。

取り除くには、`code --uninstall-extension aloe-lang.aloe-lang` を実行します。

## ほかのエディター

`syntaxes/aloe.tmLanguage.json` はTextMate形式の文法（`source.aloe`）です。確認したのはVS Codeだけです。

## 保守

- 文法は `CompilerLib/AloeLexer.cs` に合わせています。字句解析器に予約語を追加して文法に追加しないと、`Test_CompilerLib/VsCodeSyntaxTests.cs` が失敗します。
- 文法は1行ずつ見るため、型の情報を持ちません。大文字で始まる名前は型として色を付けます。
- 決定: `Documents/decisions/0109-vscode-syntax-highlighting.md`。
