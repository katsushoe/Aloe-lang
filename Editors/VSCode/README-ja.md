# VS Code用のAloe拡張

[English](README.md) | [日本語](README-ja.md)

Aloeのソースファイル（`.aloe`）に色を付けます。コメントの記号、かっこの対応、かっこと引用符の自動補完もVS Codeに設定します。Aloeのコンパイラ（`aloec`）があれば、入力中のエラーと警告の表示、整形、名前の宣言の表示、定義への移動、宣言の一覧、入力補完もできます。

## 導入

PowerShell 7とVS Codeが必要です。Marketplaceでは公開していません。このフォルダーで、パッケージを作ります。

```powershell
pwsh -File build-vsix.ps1
```

次に、VS Codeに入れます。

```powershell
code --install-extension bin/aloe-lang-0.4.0.vsix
```

VS Codeを開いている場合は、コマンドパレットで `Developer: Reload Window`（ウィンドウの再読み込み）を実行します。`.aloe` ファイルを開き、右下の言語モードに `Aloe` と出れば成功です。

取り除くには、`code --uninstall-extension aloe-lang.aloe-lang` を実行します。

## エラー表示、整形、定義への移動、入力補完

`aloec lsp` があるバージョンのコンパイラが必要です。

1. `aloec` がPATHにあれば、設定は不要です。ない場合は、VS Codeの設定で `aloe.compilerPath` に `aloec.exe` のフルパスを書きます。
2. `.aloe` ファイルを開きます。エラーの場所に波線が付き、「問題」パネルに一覧が出ます。関数ごとに最初のエラーだけを表示します。
3. 整形は「ドキュメントのフォーマット」（Windowsでは Shift+Alt+F）で行います。保存時に整形するには、設定の `editor.formatOnSave` を有効にします。かっこの閉じ忘れなどがある間は、整形しません。
4. 名前にマウスを置くと、その宣言を表示します。「定義へ移動」（F12）で、別のファイルの宣言も開けます。
5. 「アウトライン」、エディター上部の階層表示、「エディターでシンボルに移動」（Windowsでは Ctrl+Shift+O）に、ファイルの宣言が出ます。
6. 名前を書き始めるか `.` を入力すると、そこに書ける名前の候補が出ます。Ctrl+Space でも出せます。`.` の後には、使えるメンバーだけが出ます。コンパイラが古くて入力補完を持たない場合、候補は出ません。

| 設定 | 意味 |
|---|---|
| `aloe.compilerPath` | `aloec` のフルパス。PATHにある場合は名前だけ（既定値は `aloec`）。ワークスペースの設定では変えられません |
| `aloe.sourceRoot` | `aloec --source-root` と同じ。空の場合は、ファイルの `namespace` とフォルダーから決めます |
| `aloe.packageRoots` | `aloec --package-root` と同じ。フォルダーの一覧 |

- 組み込みの名前と標準ライブラリの名前には、表示する宣言がありません。エラーのある関数では、エラーより後の変数は分かりません。宣言や `import` のエラー、かっこの閉じ忘れがある間は、そのファイルのほとんどの名前で使えません。
- `import` と `namespace` の行では、候補は出ません。同じ関数の前の部分にエラーがあると、メンバーと変数の候補が出ないことがあります。
- 信頼していないワークスペースでは、色分けだけが動きます。
- コンパイラを入れ替える時は、先にVS Codeを閉じます。サーバーが `aloec` を使っているためです。
- 動かない場合は、「出力」パネルの `Aloe` を確認します。コマンドパレットの `Aloe: Restart Language Server` で起動し直せます。

## ほかのエディター

`syntaxes/aloe.tmLanguage.json` はTextMate形式の文法（`source.aloe`）です。色分けを確認したのはVS Codeだけです。それ以外の機能は、Language Server Protocolに対応したエディターで `aloec lsp` を起動すれば使える作りですが、確認していません。

## 保守

- 文法は `CompilerLib/AloeLexer.cs` に合わせています。字句解析器に予約語を追加して文法に追加しないと、`Test_CompilerLib/VsCodeSyntaxTests.cs` が失敗します。
- 文法は1行ずつ見るため、型の情報を持ちません。大文字で始まる名前は型として色を付けます。
- `extension.js` はnpmのパッケージを使いません。
- 決定: `Documents/decisions/0109-vscode-syntax-highlighting.md`、`Documents/decisions/0111-language-server-stage1.md`、`Documents/decisions/0112-language-server-stage2.md`、`Documents/decisions/0113-language-server-stage3.md`。
