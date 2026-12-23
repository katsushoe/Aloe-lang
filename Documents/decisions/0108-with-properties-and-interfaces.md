# 0108 with ブロックの中のプロパティへの代入と、interface・trait を対象にした with

Status: Accepted
Date: 2026-12-23 JST
Adopted: 2026-12-23 JST, ユーザー「着手する」（「残りの作業」の1つ目）。
Related: 0047（クラスのプロパティの setter）、0062（trait）、0106（この2つを対象外とした決定）、0107（struct の setter）。
Spec: 言語仕様の with の注記 `with-properties-and-interfaces`（英日）、interface の注記（英日）、ReadMe（英日）。

## 問題

`with (x) { ... }` の `.Member` は `x.Member` の短い書き方です。次の2つは、`x.Member` と書けば動くのに、`with` の中ではコンパイルエラーでした。

- オブジェクトを対象にした、プロパティへの代入（`.N = 5;`）。`Unknown field 'N' in class 'C'` になりました。struct では決定0107から使えます。
- interface 型と trait 型の値を対象にすること。クラスへのキャストが必要でした。

## 設計

- **プロパティへの代入**: `対象.N = 値;` と同じ処理を使います。参照が有効かを確かめ、値を1回だけ評価し、setter を呼びます。getter だけのプロパティはコンパイルエラーです。
- **同じ名前のフィールドとプロパティ**: そのフィールドを宣言したクラスのコードと、フィールドに代入できる `own` ブロックの中では、これまでどおりフィールドに代入します。その他の場所ではプロパティに代入します。すでにコンパイルできるソースの意味は変わりません。
- **interface・trait の対象**: 対象を1回だけ評価して一時変数に保存し、その型のメソッドとプロパティを `.Member` で使えるようにします。呼び出しは、interface 型の変数と同じ振り分けを使います。
- 変更はコンパイラだけです。VM・AloeBC・syscall・直接WASMの変換は変わりません。

## 対象外

- `object` 型の値を対象にすること。メンバーが分からないので、キャストが必要です。
- 配列・List・Set・Map を対象にすること（今もコンパイルエラーです）。
- オブジェクトの中の struct のフィールドへの代入（`.p.x = 値;`）。

## 検証

Test_CompilerLib/WithPropertyAndInterfaceTests.cs の27件です。14件は VM と直接WASMの出力が同じことを、13件はコンパイルエラーを確かめます。

`InterfaceFlowTests` の1件は、`if (value is I) { with (value) { value.emit(...); } }` を拒否することを確かめていました。拒否の理由は interface 型を対象にできないことだけだったので、この決定で正しいソースになりました。その1件を、`with` の中で `value` を書き換えた場合と `delete` した場合は、これまでどおり拒否することを確かめる2件に替えました。
