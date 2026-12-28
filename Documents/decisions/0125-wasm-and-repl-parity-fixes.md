# 0125 直接WASMとREPLをVMの動作に合わせる

Status: Accepted
Date: 2026-12-28 JST
Adopted: 2026-12-28 JST, ユーザー「修正を始める」（調査で見つけた8件の修正）。
Related: 0013（REPL）、0076（exit）、0081・0091（直接WASMの配列、参照）、0082（直接WASMの例外）、0090（直接WASMのTask）、0093（pipe）、0120（標準例外）。
Spec: 言語仕様（英日）の15章の直接WASMの注記・17.2.1・Taskの注記、VM仕様（英日）のTaskの注記。
Files: `Aloe2WasmLib/AloeWasmCompiler*.cs`、`CompilerLib/AloeCompiler.ReferenceValidity.cs`、`CompilerLib/AloeCompiler.Arrays.cs`、`RuntimeLib/AloeVM.cs`、`RuntimeLib/AloeVM.Tasks.cs`、`AloeRepl.Core/AloeReplSession.cs`、`Test_CompilerLib/WasmParityFixTests.cs`、`WasmPipeTests.cs`、`AloeReplSessionTests.cs`、`TaskEntryTests.cs`。

## 問題

同じプログラムをVM・直接WASM・REPLで動かして比べると、仕様書に制限として書いていない差が8件ありました。

## 決定

直接WASM:

1. 値を返す関数の末尾に到達しない場合（`if` と `else` の両方で `return` する、抜けない `while (true)` など）も、読み込めるモジュールを作ります。
2. `delete` した配列の読み書き、`Length`、`foreach`、`Array.fill` は `InvalidReferenceException` です。
3. フィールドにある配列の要素を `delete` できます。
4. フィールドと配列の要素を `unbox` できます。
5. Taskが、例外で動いている `finally` の中で自分を `delete` した時は、その例外を呼び出し元へ渡します。
6. Task・filter・エラーハンドラーのコードから呼んだ `exit` は、VMと同じ文の `VmException` です。ハンドラーの中では、ほかの例外と同じく無視します。

REPL:

7. `else`・`catch`・`finally` で始まる入力を、コンパイルの前に拒否します。
8. トップレベルの宣言は、`const` を除いてどれも1つの入力にできます。宣言の前にコメントがあってもかまいません。

VM:

9. `AloeVm.ReplaceModule` は、今のモジュールのTask型をすべて同じ形で含むモジュールを受け付けます。REPLで `task` を宣言するために必要です。Task型の削除と変更は、これまでどおり例外です。

## 理由

- 7は、前の入力がもう実行済みで、条件の結果も残っていないので、続きとして実行できません。入力を待ち続ける方法は、`if` だけの入力をいつ実行するかが決まらないので採りません。
- 9は、生きているTaskが古い形のフィールドを持つので、変更を認めると値と型が合わなくなります。
- `const` は、REPLではローカルの `const` として動いています（決定0121）。今回は変えません。

## 実装

- 1は、関数の末尾に `unreachable` を書きます。
- 2は、配列のGC型ごとに検査のヘルパーを作ります。参照が有効かを調べる命令（`ReferenceRequireLive`）があるモジュールにだけ入れます。
- 3と4は、対象を入れる一時変数に、配列の型を残します。
- 5は、`finally` を動かしている例外を `Pending` のグローバルに持ちます。VMの `PendingCleanupFailure` と同じ役割です。
- pipeとTaskの両方を使うモジュールで、同期呼び出しの深さとTaskの時刻が同じローカル変数を使っていたので、分けました。Taskの自己削除で動く `finally` の中で例外を捕まえると、trapしていました。
- AloeBCの命令と形は変わりません。

## 影響

- 直接WASMで、Task・filterのコードから `exit` で終わっていたプログラムは、例外になります。VMでは前からエラーです。
- それ以外は、動かなかったものが動くか、壊れていた結果が直るだけです。
