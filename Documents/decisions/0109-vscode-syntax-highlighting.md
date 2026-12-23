# 0109 VS Code 用の色分け（TextMate 文法）

Status: Accepted
Date: 2026-12-24 JST
Adopted: 2026-12-24 JST, ユーザー「色分けに着手」。
Related: 0056（`_`）、0060（標準の定数）、0095（`|>`）、0098（識別子は ASCII だけ）。
Files: `Editors/VSCode/`、`Test_CompilerLib/VsCodeSyntaxTests.cs`、`Test_CompilerLib/TextMateTokenizer.cs`。

## 問題

Aloe のソース（`.aloe`）に色を付ける定義がなく、エディターでは色のない文字として表示されました。

## 設計

- **形式**: TextMate 文法を JSON で書き、VS Code の拡張の形で `Editors/VSCode/` に置きます。プログラムを含まない、宣言だけの拡張です。
- **基準**: 字句の規則は `AloeLexer` に合わせます（コメント、文字列、文字、10進・16進・2進の整数、float、`:d` の付いた decimal、演算子）。
- **場所で意味が変わる語**: `get`・`set`・`filter`・`internal`・`virtual`・`override`・`require`・`property`・`exception`・`drop`・`default` などは字句解析器の予約語ではありません。宣言やパイプラインの中など、決まった形で現れた時だけ予約語の色にし、その他の場所では普通の名前の色にします。
- **字句解析器の予約語で、まだ使われていないもの**: `yield`・`do`・`for`・`case`・`super`・`throws`・`abstract` なども名前には使えないので、予約語の色にします。`main` は関数名の色にします。
- **使えないエスケープ**: コンパイラが拒否する `\q` などは、不正な字句として表示します。
- **配布**: `Editors/VSCode/build-vsix.ps1` が `.vsix` を作ります。npm と vsce は使いません。Marketplace には公開しません。
- **ずれの防止**: テストが文法を実際に動かし、`AloeSample/` の全ソースと、リテラル・コメントを集めたソースで、`AloeLexer` の結果と比べます。字句解析器の予約語はすべてテストするので、追加して文法を直し忘れると失敗します。

言語・コンパイラ・VM・AloeBC は変わりません。

## 制約

- 文法は型の情報を持ちません。大文字で始まる名前は、型として色を付けます（`:` の前ではフィールド名）。
- `|` の後の出力先の pipe は、ビット演算の `|` と区別できないので、普通の変数の色になります。
- 1つの宣言を複数の行に分けて `class` と名前を別の行に書くと、名前は宣言の色ではなく、通常の規則の色になります。
- テストの字句解析は、この文法が使う機能だけの小さな実装です。VS Code が使う `vscode-textmate` そのものではありません。

## 対象外

- 入力補完、エラー表示、整形（formatter と LSP）。
- VS Code 以外のエディターでの確認。

## 検証

- `VsCodeSyntaxTests`: 予約語、場所で意味が変わる語、サンプル、リテラルとコメント、拡張のファイルの参照を確かめます。
- VS Code に入っている `vscode-textmate` と `vscode-oniguruma` で、`AloeSample/` の5本と、構文を集めた1本を解析し、色分けを確かめました。
- 作った `.vsix` を、一時フォルダーの VS Code の設定に入れ、導入できることを確かめました。フォルダーのコピーだけでは、拡張の一覧（`extensions.json`）がすでにある環境で認識されなかったので、手順にしていません。
