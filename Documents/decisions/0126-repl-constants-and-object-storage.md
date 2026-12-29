# 0126 REPLの定数と式、直接WASMのobjectとキャスト

Status: Accepted
Date: 2026-12-29 JST
Adopted: 2026-12-29 JST, ユーザー「REPLと直接WASMに残る差の修正を始める」。
Related: 0013（REPL）、0068（Error）、0091・0104（直接WASMの `object`）、0093（pipe）、0094（関数の値）、0121（トップレベルの `const`）、0125（前回の修正）。
Spec: 言語仕様（英日）の15章の直接WASMの値の注記・17.2.1。
Files: `AloeRepl.Core/AloeReplSession.cs`、`CompilerLib/AloeCompiler.WasmObjects.cs`、`AloeCompiler.Casts.cs`、`AloeCompiler.InterfaceTypes.cs`、`AloeCompiler.Results.cs`、`AloeCompiler.cs`、`Test_CompilerLib/AloeReplSessionTests.cs`、`WasmObjectStorageTests.cs`。

## 問題

決定0125の後も、VMとの差がREPLに5件、直接WASMに3件残っていました。仕様書には書いていませんでした。

## 決定

REPL:

1. `const` の入力は、トップレベルの `const` としてコンパイルできれば、トップレベルに置きます。関数・class・段の式・ほかの `const` から使えます。値が実行時に決まる `const` は、これまでどおりローカルです。
2. トップレベルの `const` と同じ名前の `const` は、値が実行時に決まるものでもエラーです。入力済みの変数と同じ名前の `const` もエラーです。
3. 式か文かは、最後の字句で決めます。`;` で終われば文、`}` で終わる入力は、式としてコンパイルできれば式、できなければ文です。宣言と、`var`・`let`・`if`・`while`・`print` で始まる入力は、これまでどおり文です。
4. 入力が続くかを調べる時に、文字リテラルとブロックコメントの中のかっこと引用符を数えません。
5. 次の2つは制限として仕様書に書きます。filterをつないだpipeの `write`・`close`・読み取りは1つの入力にまとめます。後で宣言する名前を使う宣言も、1つの入力にまとめます。

直接WASM:

6. 関数の値とpipeを `object` に入れられます。
7. 配列・List・Set・Mapを、一致することのない型へ `as`・`is` で調べるとき、コンパイルエラーにせず、VMと同じく実行時に `InvalidCastException` か `false` にします。
8. `Error` の `cause` に、`on error` の引数など例外の値を渡せます。

## 理由

- 1で、すべての `const` をトップレベルに限ると、`const a: int = x + 1;` のような今動く入力が使えなくなります。
- 2は、ローカルの `const` がトップレベルの `const` を隠すと、式と関数で違う値が見えるためです。
- 3で、文の先頭の字句だけで決める方法は、文を始めるキーワードの一覧をREPLにも持つことになるので採りません。
- 5で、待っているfilterを入力をまたいで残すには、VMの実行文脈を保存する設計が要ります（決定0013）。

## 実装

- 1は、`main` の中に置いた形でコンパイルを確かめてから、トップレベルに置いた形を試します。トップレベルの `const` は命令を出さないので、実行済みの命令の位置は変わりません。
- 6は、直接WASMの関数の値とpipeがもともと、要素0に型名を持つレコードなので、検査だけを緩めました。
- 7は、配列を決定0104のレコードで包んでから、`object` からのキャストと同じ命令を使います。
- 8は、例外の `Message` と `TypeName` を一時変数に入れてから `ExceptionInfo` を作ります。
- 直接WASM用だけの変更で、通常のAloeBCの命令と形は変わりません。

## 影響

- REPLで、トップレベルにできる `const` と同じ名前の関数やclassは、後から宣言できません。通常のプログラムと同じです。
- それ以外は、エラーだったものが動くだけです。
