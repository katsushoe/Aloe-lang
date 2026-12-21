# 0101 直接WASMで Task の失敗の記録（LastTaskFailure）を読む

Status: Accepted
Date: 2026-12-20 JST
Adopted: 2026-12-20 JST, ユーザー「着手する」（評価基準の外の残り「直接WASMの並列 Task と LastTaskFailure」）. 下の設計は Claude Code が決めた。
Related: 0051（LastTaskFailure）、0086（文字列の受け渡し）、0088（Task と tick()）、0090（直接WASMの Task）
Spec: 言語仕様と VM 仕様の注記 `wasm-tasks`（英日）、ReadMe（英日）。

## 問題

VM では、`tick()` が呼んだ `run()` から例外が出ると、ホストは `AloeVm.LastTaskFailure`（TaskId・TaskType・MethodName・ExceptionType・Message）で最後の失敗を読めます。直接WASMにはこれを読む手段がありませんでした（決定0090 の範囲外、2026-12-20、develop 1f089c9 で確認）。

また VM の記録は、Aloe のコードが `throw` した例外だけ、ExceptionType が内部の C# のクラス名 `AloeThrownException`、Message が `型名: メッセージ` になり、`catch` と埋め込み API（AloeScriptException）の値と違っていました。

## 設計

- Task を使うモジュールは、次の2つをエクスポートします。import は増えません。
  - `aloe_task_failure_id(): i64` — 最後に `run()` が失敗した Task の番号。失敗がなければ 0（番号は 1 から始まる）。
  - `aloe_task_failure_text(part: i32): externref` — part 0 は Task の型名、1 はメソッド名、2 は例外の型名、3 はメッセージ。失敗がないときと、ほかの part では null。文字列の参照は、決定0086 の `aloe_string_length` / `aloe_string_char` で読みます（Task を使うモジュールは、この2つも必ずエクスポートします）。
- 記録するのは VM と同じく、`tick()` が呼んだ `run()` から出た例外だけです。コンストラクタ、`tick()` の外でのメソッドの呼び出し、`run()` の中で捕まえた例外、Task が自分を削除するときの巻き戻しは記録しません。次の失敗で上書きし、後の `tick()` が成功しても消えません。
- 失敗の記録は、`main` がトラップした後も読めます。VM は実行し直すと記録を消しますが、直接WASMではモジュールの新しいインスタンスが新しい実行に当たるため、消す操作は設けません。
- VM の記録は、`throw` された例外について Aloe の型名とメッセージにします（RuntimeLib/AloeTaskScheduler.cs）。
- Task を使わないモジュールの出力は変えません。

不採用: 失敗のたびにホストの関数（import）を呼ぶ。既存のホストは新しい import を用意しないとモジュールを読み込めなくなり、決定0051 の「通知の仕組みは設けない」とも合わないため。

## Task の並列実行

範囲に入れません。VM の `tick()` も `run()` を1つずつ順に呼び、並列実行は言語としてまだ決まっていません（決定0088 の「ユーザーの決定」1 と不採用の案）。直接WASMだけの制限ではないので、ReadMe と仕様の「直接WASMの制限」からは外します。行う場合は、先に言語の規則（出力の順序、`tick()` での待ち方、lock との関係）を別の決定で決めます。

## 検証

Test_CompilerLib/WasmTaskFailureTests.cs の13件。11件で VM の `LastTaskFailure` と直接WASMの値・出力の一致を確かめ、ほかにトラップの後の読み出しと、Task を使わないモジュールにエクスポートがないことを確かめます。
