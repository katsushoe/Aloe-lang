# 0128 名前だけのメソッド呼び出しをthisの呼び出しと同じにする

Status: Accepted
Date: 2026-12-29 JST
Adopted: 2026-12-29 JST, ユーザー「1と2を直す」。
Related: 0083・0084（guarded）、0088（公開メソッドの同期呼び出し）、0095（`|>`）、0127（名前だけの呼び出しの探す順序）。
Spec: 言語仕様（英日）の4.3.1・19.17。
Files: `CompilerLib/AloeCompiler.cs`、`AloeCompiler.PublicMethods.cs`、`Test_CompilerLib/UnqualifiedCallTests.cs`。

## 問題

クラスの中の `h()` と `this.h()` の動作が2つ違っていました。

- `h` が `virtual` で、派生クラスが `override` しているとき、`h()` は基底クラスのメソッドを呼びました。`this.h()` は派生クラスのメソッドを呼びます。
- `h` が `guarded` のとき、`h()` は `lock (this)` の外でもコンパイルできました。`this.h()` はコンパイルエラーです。

## 決定

クラスとTaskのインスタンスメソッドに決まった `h()` は、`this.h()` と同じ呼び出しにします。`値 |> h` も同じです。

## 理由

- C#でも `h()` と `this.h()` は同じです。
- guardedの検査を通らない呼び出しがあると、lockなしの書き込みをコンパイラが防げません。

## 実装

- `h()` でもguardedの検査をします。`virtual` メソッドは、`this.h()` と同じ `InstanceDispatchCall` で呼びます。新しい命令はありません。

## 影響

- `h()` で `virtual` メソッドを呼ぶ基底クラスのコードは、派生クラスの `override` を実行するように変わります。
- `lock (this)` の外で guarded メソッドを `h()` と呼んでいるプログラムは、コンパイルエラーになります。
