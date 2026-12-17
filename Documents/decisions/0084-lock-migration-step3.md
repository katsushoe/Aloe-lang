# 0084 lock migration step 3: lock, guarded, own and owners alongside the CallBuffer

Status: Accepted
Date: 2026-12-05 JST
Decided: 2026-12-05 JST, user answers: 1「4語とも予約語」, 2「3a・3bに分ける」, 3「持ち主と同じ規則」, 4「すべての参照型」 (the recommended "class instances only" was not chosen); items 5–8「OK」.
Parent: 0083 (lock-based state model), migration step 3.
Implementation status: Step 3a implemented 2026-12-06 (compiler, reference VM, `Test_CompilerLib/LockTests.cs`; language spec note `lock-step3a-status`, VM spec note `lock-step3a-vm`). Step 3b implemented 2026-12-07 for the warnings (`AloeCompiler.Warnings`, `Test_CompilerLib/LockWarningTests.cs`, language spec note `lock-step3b-status`); guarded function types are deferred to a decision that adds function types and lambdas (user answer 2026-12-07「警告だけ先に実装 (推奨)」). Guarded function types were implemented 2026-12-16 by decision 0094 part 2.
Rubric: none (outside rubric v2).

## 問題

決定0083は、lock・guarded・own・owners を古い CallBuffer と共存させて先に追加し（段階3）、Volatile State / CallBuffer / Tick Commit は段階5で外すと決めました。段階3では、まだ Volatile State と CallBuffer が動いているため、次を決める必要があります。

- 新しいキーワードの扱い（予約語にするか）。
- 段階3で実装する範囲と、後に回すもの。
- Volatile State が残っている間、own / lock の中で他のオブジェクトのフィールドを読み書きしたときの見え方。
- lock の対象にできる値。
- 例外で抜けたときに lock を確実に外す仕組み（public async メソッドでは `finally` を使えないため）。

## 調査結果（2026-12-05、develop b1ac488）

- 字句解析器の予約語に `lock`・`own`・`owners`・`guarded` はありません。試験コードとサンプルで、この4語を識別子として使っている箇所は見つかりませんでした（変数・フィールド・関数・メソッド名と `名前:` の形を検索）。
- 今は、他のオブジェクトのフィールドは読み書きできません。フィールドは宣言したクラスに対して private として扱われ（`ResolveWithField`）、外からは public property だけで読みます。`public field` はエラーです。
- public async メソッドの中では `finally` がコンパイルエラーです（`AloeCompiler.Finally.cs`）。
- 新しい命令は、これまでの決定と同じく syscall の末尾追加で足せます（現在の最後は NumericToDecimal = 83）。opcode と AloeBC の形式は変えずに済みます。
- C# の参照VMでは、別のオブジェクトへの async 呼び出しが別々の VMThread で並列に動きます。ブラウザーのホストは1つのスレッドで順に処理します。

## 提案（推奨案）

1. **キーワード**：`lock`・`own`・`owners`・`guarded` の4語を予約語にします。既存の試験とサンプルに衝突はありません。
2. **範囲を2つに分けます。**
   - 段階3a：`lock` 文、`guarded field`・`guarded method`、`own` ブロックと `.名前` の省略形、`owners`（同じパッケージは列挙不要、パッケージ外は名前空間付きのクラス名と interface）、公開範囲の変更（言語仕様19.20）、言語仕様19.24の「エラー」の行すべて。
   - 段階3b：guarded 関数型（19.18）と、19.24の「警告」の行（逆順の入れ子の lock、guarded メソッド内の `lock(this)`、lock の外での guarded の decimal・struct 読み取り、パッケージ外の interface を owners に書いた場合）。
3. **Volatile State との共存**：own / lock の中での他のオブジェクトのフィールドの読み書きは、そのオブジェクト自身が読み書きした場合と同じ規則に従います。Tick 中の書き込みは Volatile State へ入り、own / lock の中の読み取りは最新の Volatile の値を読みます。public property を外から読んだ場合は、これまでどおり Committed State を読みます。この違いは段階5で Volatile State を外すときになくなります。
4. **lock の対象**（ユーザー決定）：C# と同じく、すべての参照型（クラスのインスタンス、配列、List・Set・Map、Task など）を対象にします。値型（struct、`T[N]`）はエラーです（決定0083のとおり）。`null` を lock すると実行時に例外です（C# と同じ。具体的な例外型は実装時に既存の null 参照の扱いに合わせます）。
5. **lock の解除**：VMは、呼び出しのフレームごとに取得した lock を記録します。lock 文を普通に抜けるとき（`return`・`break`・`continue` を含む）はコンパイラが解除の命令を出し、例外でフレームを抜けるときはVMがそのフレームの lock をすべて解除します。`finally` を使わないため、public async メソッドの中でも使えます。
6. **VM**：syscall を2つ末尾に追加します（LockEnter、LockExit）。lock の管理情報（持ち主のコンテキストと再入の回数）は、初めて lock したときに Object 表の項目へ作ります。待つ側の VMThread は、その lock が外れるまで止まります。デッドロックは検出しません（C# と同じ）。
7. **直接WASM**：段階6まで、`lock`・`own`・`guarded`・`owners` を含むソースは「直接WASMは未対応」のコンパイルエラーにします。
8. **既存の規則との関係**：`private field` は `this` からだけ使えます（決定0083の13）。公開範囲の指定がないフィールドは、今は宣言したクラスに対して private ですが、段階3からは own できるクラスが own ブロックの中で読み書きできます。外からの読み取りを public property だけに限る今の規則は、own ブロックの外では変わりません。

## ユーザーに決めてもらうこと

- 1〜8すべて決定済みです（上記）。

## 実装結果（段階3a、2026-12-06）

- 受入テストのうち、次は今のサブセットの事情で形を変えました。List・Set・Map はまだ言語にないため、lock の対象の試験はクラス・配列・Task で行いました。`null` のクラス型の変数はまだ書けないため、`delete` した参照の lock が InvalidReferenceException になることを試験しました。
- guarded メソッドは段階5まで同期の private / protected のインスタンスメソッドだけなので、`x.m()` の形の呼び出しと、override・interface の guarded の一致（virtual・override は public async メソッドだけ）は、段階5で試験します。
- 追加した規則：lock・own の対象の変数は、そのブロックの中で代入し直せません（別名経由の書き込みを防ぐため）。同じクラスの別のインスタンスへの own の中の読み書きは、これまでの with の規則どおり宣言したクラスの中で許します。

## 受入テスト（採用後に実装する時）

段階3a：lock 文の排他（2つの VMThread からの同時実行）、再入、例外での解除（同期メソッド・public async メソッド・Task）、`return`/`break`/`continue` での解除、各参照型（クラス・配列・List・Set・Map・Task）の lock、`null` の lock、値型・lock 中の `tick()` のエラー、guarded の書き込み可否（lock の中・guarded メソッド・コンストラクタ・別名経由のエラー・配列要素は対象外）、`guarded readonly field` のエラー、guarded メソッドの呼び出し可否と override・interface の一致、own の可否（owners・同じパッケージ・パッケージ外のクラスと interface・main）、省略形とあいまいさのエラー、private field、Volatile との共存（own の中の読み取りと外からの property 読み取り）、AloeBC の往復、直接WASMのエラー、英日の仕様書の更新。

## 実装結果（段階3b、2026-12-07）

- ユーザーの判断（2026-12-07）：「警告だけ先に実装 (推奨)」「対象の型で比べる (推奨)」。
- Aloe には関数型とラムダがまだないため、guarded 関数型（19.18）は、関数型とラムダを入れる決定の中で扱います。
- 警告の仕組みを追加しました。`AloeCompiler.Warnings` がコンパイルごとに警告（コード・内容・場所）を返し、`aloec build` / `aloec run` は標準エラーに表示します。警告ではコンパイルは止まりません。
- 警告4種：`lock-order`（lock の対象の静的な型で比べ、プログラム全体で逆順の入れ子を見つけます。同じ型どうしは比べません）、`lock-this-in-guarded`、`guarded-torn-read`（同じ変数の lock の外での guarded の decimal・struct フィールドの読み取り。guarded メソッドとコンストラクタでの this の読み取りは除きます）、`owners-foreign-interface`。
- 19.24の「64KiBを超える1つの値」の警告は段階3bの範囲外です。
