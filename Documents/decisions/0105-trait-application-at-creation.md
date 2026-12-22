# 0105 オブジェクトの生成時に trait を適用する（new C() with T）

Status: Accepted (option A)
Date: 2026-12-22 JST
Adopted: 2026-12-22 JST, user response「案Aで実装」.
Implementation status: implemented 2026-12-22 (CompilerLib/AloeCompiler.Traits.cs `CollectTraitApplications`, `ParseNewObject`). Tests: Test_CompilerLib/TraitApplicationTests.cs, ModuleFileTests.cs.
Related: 0062（trait）、0063（interface の取り決めと trait の役割分担）、0089（直接WASMのクラス）。

## 問題

クラスの宣言で trait を適用する `class Player with Greeter { ... }` は、決定0062で実装済みです（2026-11-24）。まだないのは、ReadMe の設計スケッチにある、オブジェクトへの適用 `var p = u with Printable;` です。現在はコンパイルエラーです。

今でも、派生クラスを書けば同じことができます。2026-12-22 に develop 4357f1c で確認しました。

```aloe
class LoudPlayer extends Player with Loud { }
var p = new LoudPlayer();
```

ただし、1か所で使うだけでもクラスの宣言が必要です。また、基底クラスのコンストラクタに引数がある時は、派生クラスから渡す構文がないため書けません。

## 案

### A. 生成時だけ適用する（採用）

```aloe
var p = new User("alice") with Printable;
p.printSelf();
let q: Printable = new User("bob") with (Printable, Loud);
```

1. コンパイラが、`User` を継承して trait を適用した名前のないクラスを作り、そのオブジェクトを生成します。VM・AloeBC・syscall は変えません。
2. 適用する trait が1つなら `with T`、複数なら `with (T1, T2)` と書きます。かっこを付けるのは、引数の並びのコンマと区別するためです。
3. コンストラクタの引数は、そのまま `User` のコンストラクタへ渡します。
4. 結果は `User` と各 trait の両方の型に代入でき、`is`・`as` も両方で成り立ちます。`var` で受けると、両方の公開メソッドを呼べます。
5. 同名メソッドの衝突、`require` の充足は、派生クラスに trait を適用した時の今の規則（決定0062）と同じです。
6. 同じクラスと同じ並びの trait の組み合わせは、同じ1つのクラスになります。
7. `print` は `User_with_Printable` と表示します。提案時は `User with Printable` でしたが、VM はクラス名に英数字と `_` しか許さないため、VM を変えない方を優先しました。同じ名前の型が宣言されている時は番号を付けます。
8. 対象はクラスだけです。struct・Task・exception・sealed のクラス・作成済みのオブジェクトは、コンパイルエラーです。
9. 直接WASMも、クラスの継承と trait に対応しているため、同じ結果にします。

### B. 作成済みのオブジェクトにも適用する（u with Printable）

ReadMe のスケッチの形です。次のどちらかが必要で、どちらも問題があります。

- 元のオブジェクトを包む別のオブジェクトを作る: `p == u` が偽になり、`delete u` の後の `p`、`p as User` の結果など、同一性と寿命の規則を新しく決める必要があります。
- 元のオブジェクトの型を実行中に変える: VM にオブジェクトごとの型の変更と、trait の実行時の表が必要です。「検出はコンパイラ、VM は軽く」の方針に反します。

### C. 追加しない

ReadMe のスケッチを消し、クラスの宣言での適用だけにします。引数付きのコンストラクタを持つクラスへの後付けは、できないままです。

## 直した文書

- ReadMe（英日）: trait の宣言と適用を「実装していない」とする記述。2026-11-24 から誤りです。
- 言語仕様7.5: 「class は implements によって trait を適用できる」という古い箇条書き。
- 言語仕様7.5の決定0062の注記: 「直接WASMはクラスとtraitに対応していません」という文。決定0089で対応済みです。

## 受入テスト

1つと複数の trait、引数付きのコンストラクタ、`var`・基底クラス・trait 型での受け取り、引数・戻り値・配列の要素での使用、`is`・`as`・`==`・`print`、`require` の充足と不足、衝突、同じ組み合わせの再利用、対象外の型と作成済みのオブジェクトの拒否、AloeBC の往復、VM と直接WASMの出力の一致。

## 実装中に確認した既存の制限

この変更とは関係なく、以前からある制限です。最初の2つは決定0106で対応しました。

- 直接WASMは、オブジェクトを対象にした `with (x) { ... }` ブロックに対応していません。
- 直接WASMは、実装したクラスが1つもない interface や trait のメソッド呼び出しを含むソースをコンパイルできません（`Direct WASM requires a non-empty dispatch descriptor.`）。
- `with (x) { ... }` の対象に、interface 型や trait 型の値は使えません。

## 対象外

trait の状態（フィールド）、struct への適用、別名・除外による衝突の解決、trait の static メンバー（決定0062の後続のまま）。
