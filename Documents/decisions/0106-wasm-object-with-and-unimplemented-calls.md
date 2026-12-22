# 0106 直接WASMの、オブジェクトを対象にした with と、実装クラスのない型の呼び出し

Status: Accepted
Date: 2026-12-22 JST
Adopted: 2026-12-22 JST, ユーザー「1に着手」（評価基準の外の残りの1つ目）。
Related: 0089（直接WASMのクラス）、0091（直接WASMの struct と箱）、0105（この2つの制限を記録した決定）。
Spec: 言語仕様と VM 仕様の直接WASMのクラスの注記（英日）、言語仕様の箱の with の注記と struct の注記（英日）、ReadMe（英日）。

## 問題

VM では動く次の2つのソースが、直接WASMではコンパイルできませんでした（2026-12-22、develop 8017adc）。

- オブジェクトと名前付きの箱を対象にした `with (x) { ... }`。struct のローカル変数を対象にした `with` は、決定0091から動きます。
- 実装したクラスが1つもない interface や trait のメソッドかプロパティの呼び出し（`Direct WASM requires a non-empty dispatch descriptor.`）。実行されない関数の中にあるだけでも失敗しました。

## 原因と設計

- **with**: コンパイラは対象を隠れた一時変数に保存します。VM は一時変数の型を使いませんが、直接WASMはすべてのローカル変数の型が要ります。直接WASM向けのときに、対象の型を付けます（CompilerLib/AloeCompiler.cs の `ParseWithTarget`）。箱の `with` も同じ一時変数を使うので、同じ修正で動きます。
- **実装クラスのない呼び出し**: 直接WASMは、引数と結果の型を実装の関数から取るため、実装がないと型が分かりませんでした。
  - コンパイラは、直接WASM向けで実装がないときだけ、`InstanceDispatchCall` と `InterfacePropertyDispatch` の第2オペランドに結果の型を付けます（クラスのフィールドの読み出しと同じ書き方で、void は 0）。引数の数は、命令の前の定数から分かります。
  - 実装するクラスがない型の参照は、必ず無効です。呼び出しの前の `ReferenceRequireLive` が、引数を評価する前に `InvalidReferenceException` を投げるので、呼び出しには到達しません。そのため、直接WASMは振り分けの関数を作らず、呼び出しの位置に `unreachable` を置きます。
- VM 向けのコードの第2オペランドは 0 のままで、VM・AloeBC・syscall は変わりません。

## 対象外

次の書き方は VM でもコンパイルエラーで、今回も変えていません。

- `with` の対象に interface 型や trait 型の値を使うこと。
- オブジェクトを対象にした `with` の中での、プロパティへの代入（`.Name = 値;`）と、struct のフィールドの中への代入（`.p.x = 値;`）。

## 検証

Test_CompilerLib/WasmWithAndDispatchTests.cs の15件で、VM と直接WASMの出力の一致を確かめます。

- with（9件）: プロパティの読み出し、`this` のフィールド、メソッド、対象を1回だけ評価すること、入れ子、ループの中の break、削除済みと無効な対象、7種類の箱、キャストした箱。
- 実装クラスのない呼び出し（6件）: 呼ばない場合、void と値を返すメソッド、引数より前の例外、プロパティの読み書き、trait、キャスト。戻り値の型は int・string・float・decimal・struct・List・配列・interface を含みます。

Test_CompilerLib/BoxWithTests.cs の、直接WASMが箱の `with` を拒否することの確認は削除しました。
