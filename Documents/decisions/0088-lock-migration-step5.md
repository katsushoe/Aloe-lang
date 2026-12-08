# 0088 lockモデルへの移行 段階5（async・CallBuffer・Volatile State の削除）

Status: Accepted
Date: 2026-12-08 JST
Adopted: 2026-12-08 JST, user answers「今のまま (推奨)」「一旦asyncを削除」「その場で実行 (推奨)」「すべて削除」.
Implementation status: 5a implemented 2026-12-08 (synchronous public instance, static, interface, trait and virtual / override methods; Syscall InstanceDispatchCall 87; Test_CompilerLib/PublicSyncMethodTests.cs; EN/JA language spec 19.4 and VM spec 8.4 notes; evidence `.local/lock-step5a-20261208/acceptance.json`). 5b implemented 2026-12-08 (`async`, class / static / Task `on error` and `CallBuffer.onError` are compile errors with removal messages and `async` stays reserved; CallBuffer, Tick Quiescence, the async call graph, the VMThread pool and the Task notification queue are removed; Task notifications run at the call site; Syscalls 10, 19, 20 and 67 are reserved; Test_CompilerLib/AsyncRemovalTests.cs; EN/JA language spec 7.1, async-errors and 19, VM spec 1.2 and 8, opcode CALL rows; evidence `.local/lock-step5b-20261208/acceptance.json`). 5c implemented 2026-12-08 (Volatile State, Committed State and Tick Commit removed: each object-table entry and static type keeps one field array, a write is visible at once, a property query reads the current state and stays read-only, and a failed `tick()` rolls back neither fields, static fields nor Task fields; bytecode and syscall numbers unchanged; EN/JA language spec 19 intro, 19.2 and static visibility, VM spec 4.4, 4.x object table, 8 intro, 8.18, 8.19, stdlib 7 note, ReadMe EN/JA; evidence `.local/lock-step5c-20261208/acceptance.json`). Each part is committed separately with all tests passing.
Related: 決定0083（1・13・14・16、タスクとTick）、0084（段階3）、0087（段階4）、0051（Task）、0052（Task の通知の効果）、0065（CallBuffer.onError と Tick の失敗）. Rubric: 対象外（決定0083の移行）。

## 問題

決定0083の移行計画（16）の段階5は、Volatile State / CallBuffer / Tick Commit / Quiescence を削除し、async を前提にした試験を書き換え、CallBuffer なしでの Task の通知と `on error` の扱いを決める段階です。

調べると、今の言語では public なインスタンスメソッドは必ず `async` で、戻り値を持てず、呼び出しは CallBuffer に積まれて後で実行されます（自分自身への呼び出しを除く）。同期で呼べるのは private / protected のメソッドと、スカラーだけを扱う static メソッドです。interface と trait のメソッド、virtual / override も async だけです。試験では104ファイル・332か所が async を使っています。

## 決定

1. **Task の run() は今のままです。** `tick()` の中で、Running の Task の run() をソースの順に1回ずつ呼びます。決定0083の「タスクはTickをまたいで動ける」と、ループの先頭・関数呼び出しでの安全点の確認、Task の並列実行は、この段階では行わず、別の段階として後で決めます。
2. **`async` を言語から削除します（一旦）。** メソッドに `async` を書くとコンパイルエラーにし、外すよう案内します。将来、別の意味で使う可能性があるため、予約語としては残します。
3. **メソッドはすべて、呼んだ場所ですぐ実行します（C#と同じ）。** public なインスタンスメソッド・static メソッド・interface と trait のメソッド・virtual / override は同期の呼び出しになり、戻り値を持てます。引数と戻り値の型の制限は、private のメソッドと同じにします。async の呼び出しの循環の検査（言語仕様19.5）はなくなり、再帰はC#と同じく許します。
4. **外から Task のメソッドを呼ぶこと（通知）も、その場で実行します。** 待ち行列に積んで次の `tick()` で実行する仕組みはなくなります。Task の try/catch/finally の中で外部の async 呼び出しを禁じる規則（決定0051）も、対象がなくなるため削除します。
5. **`on error` はすべて削除します。** クラスの `on error`、`CallBuffer.onError`、Task の `on error` は、書くとコンパイルエラーです。メソッドの例外はC#と同じく呼び出し元へ伝わり、try/catch で受けます。run() から出た例外は `tick()` の失敗になり、今と同じく `tick()` から呼び出し元へ投げます。書いた内容を元に戻す処理はありません（決定0083 の lock の規則と同じ）。
6. **Volatile State / Committed State と Tick Commit を削除します。** フィールドと static フィールドへの書き込みは、すぐにほかの場所から見えます。`tick()` は Task の処理と安全点の処理（決定0087）だけを行います。

## 段階の分け方（実装の順序）

各段階でテストがすべて通る状態を保つため、次の順に分けてcommitします。

- **5a 同期の public メソッドを足す。** `async` のない public メソッドを、ほかのオブジェクトからも同期で呼べるようにします（戻り値、virtual / override、interface、trait、static を含む）。この時点では async も残り、両方が使えます。
- **5b async と CallBuffer を外す。** `async` と3種類の `on error` をコンパイルエラーにし、試験・サンプル・文書の async を書き換えます。CallBuffer、Tick Quiescence、async の呼び出しの循環の検査、Task の通知の待ち行列を削除します。
- **5c Volatile State を外す。** Volatile / Committed State と Tick Commit を削除し、関係する試験を書き換えます。

## 代替案（不採用）

- **Task を並列に実行し、tick() で待つ**: lock が Task どうしで意味を持ちますが、Task の出力の順序が決まらなくなり、移行の作業と同時に行うと試験の書き換えが大きくなるため。
- **Task を Tick をまたいで動かす（決定0083のとおり）**: 安全点の確認とスレッドを止める仕組みが要り、最も作業が大きいため。後の段階で改めて決めます。
- **`async` を警告にして無視する**: ユーザーが削除を選んだため。
- **Task 専用の待ち行列を残す**: 決定0083の「積み込んで後で実行する呼び出しはない」と合わないため。
- **Task の `on error`、またはクラスの `on error` を残す**: ユーザーがすべて削除を選んだため。

## 受入（実装時）

- 5a: public メソッドの同期呼び出し（戻り値、引数の型、virtual / override、interface、trait、static）が、VMで期待どおりに動くこと。既存の試験がすべて通ること。
- 5b: `async` と3種類の `on error` がコンパイルエラーになること。Task への通知がその場で実行されること。run() の未捕捉の例外が `tick()` の失敗になること。書き換えた試験がすべて通ること。
- 5c: フィールドへの書き込みがすぐに見えること。`tick()` が Volatile の確定を行わないこと。
- 英日の言語仕様19章・VM仕様8章と、決定0051・0052・0065の該当部分に、この決定を反映すること。
