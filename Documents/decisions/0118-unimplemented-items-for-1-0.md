# 0118 仕様にあって未実装の項目を、1.0に入れるか外すか

Status: Accepted
Date: 2026-12-27 JST
Adopted: 2026-12-27 JST, ユーザー「採用して始める」（未実装の15項目の推奨案）。
Related: 0059（例外の宣言）、0083（配列の残り。時期を変更）、0115（コンストラクタの初期化の検査）、0116（仕様書の訂正。3を置き換え）、0117（単項の `-` と `+`）。
Spec: 言語仕様（英日）の1.3・2.1・2.3・2.4・2.4.2・4・4.2・4.4・5.3・7.2・8・9・15.1・16・18.2・19.23、VM仕様の2.4、パッケージ仕様の3.9。
Files: `CompilerLib/AloeLexer.cs`、`Editors/VSCode/syntaxes/aloe.tmLanguage.json`、`Test_CompilerLib/ReservedUsingTests.cs`。

## 問題

言語仕様には、実装のない項目が残っていました。1.0で仕様を固めるには、項目ごとに、実装するか、仕様から外すかを決める必要があります。

## 判断の基準

1. 今の言語で代わりに書く方法がないものと、短い変更で言語の不ぞろいがなくなるものは、1.0に入れます。
2. 1.0の後から足しても既存のプログラムが壊れないものは、急ぎません。
3. VMは軽く保ち、検出はコンパイラで行います。

## 1.0に入れる項目

仕様書には「未実装（1.0に入れる）」と書き、実装したときに外します。細部は、実装のときの決定で定めます。

| 項目 | 範囲 |
| :--- | :--- |
| 文字列から数値への変換 | `Integer`・`Byte`・`Float`・`Decimal` の `Parse`。失敗は `FormatException`、範囲外は `OverflowException`。`TryParse` は設けない |
| 標準例外 | 配列とリストの範囲外は `IndexOutOfRangeException`、マップにないキーは `KeyNotFoundException`。`FormatException` を加える |
| `catch (e)` | `catch (e: Exception)` の省略形。`catch_else` は設けない |
| 引数のある基底コンストラクタ | 派生クラスのコンストラクタの最初の文に `super(引数);` と書く |
| 配列 | `new T[n]` と `Array.fill(arr, v)`。`T[N]`、`T[,]`、`immutable T[]` と `freeze()`、`default(T)` は1.0の後に回す |
| トップレベルの `const` | 初期値は、コンパイル時に決まる式に限る |
| 単独の `{ ... }` ブロック | すべて |
| 型を対象にした `with` | 静的プロパティの読み書き。structの静的メンバーは設けない |

## 仕様から外す項目

| 項目 | 理由 |
| :--- | :--- |
| `using` ブロック、Dispose後の検査、`ObjectDisposedException` | 解放が必要な標準機能がない。後始末は `try / finally` で書ける。検査はメンバーを使うたびの処理をVMに足す |
| `@StructLayout`、`@FieldOffset` | 外部とメモリを直接やり取りする機能がなく、付けても動作が変わらない |
| 配列・リスト・セット・マップの `with` | 省略できるメンバーがほとんどない |
| struct・例外の値・enum・`Result<T>`・Taskを `object` に入れること | 後から広げても既存のプログラムは壊れない。structはクラスのフィールドに入れて渡せる |
| 型の別名 `integer` | `int` だけで足りる。`Integer` と紛らわしい |
| `is` の右辺のプリミティブ型と、左辺の値型 | `o is Integer` で調べられる。値型は型がコンパイル時に決まっている |
| 使わない標準例外（`NotImplementedException`、`TimeoutException`、`ArgumentNullException`、`ArgumentOutOfRangeException`、`IOException`、`FileNotFoundException`、`EndOfStreamException`） | 投げる標準機能がない。必要なら `exception` で宣言できる |

## 今回の変更

- `using` を予約語にしました。構文はありません。後から `using` ブロックを足しても、既存のプログラムと名前が衝突しないようにするためです。
- 仕様書から上の項目を外し、1.0に入れる項目に印を付けました。`IndexOutOfBoundsException` は、実装とC#に合わせて `IndexOutOfRangeException` に直しました。
- VM仕様からレイアウトのアノテーションの節を外しました。フィールドの配置の規則は変わりません。
- パッケージ仕様の `exports.annotations` は残し、常に空の配列になると書きました。

`using` の予約のほかに、コンパイラ、VM、AloeBC、直接WASMの動作は変わりません。

## 影響

- `using` を名前に使っているプログラムは、コンパイルエラーになります。
- `IndexOutOfRangeException` などを実装すると、範囲外を `catch (VmException)` で受けているプログラムの動作が変わります。1.0より前に行います。
