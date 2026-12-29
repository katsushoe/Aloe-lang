# 0131 自分のクラスのプロパティをthisで読む

Status: Accepted
Date: 2026-12-29 JST
Adopted: 2026-12-29 JST, ユーザー「直す」。
Related: 0047（setter）、0062（trait）、0130（メンバーを続けて書く呼び出しと代入）。
Spec: 言語仕様（英日）の7.1.1。
Files: `CompilerLib/AloeCompiler.cs`、`Test_CompilerLib/WasmMemberChainTests.cs`、`MemberChainErrorTests.cs`。

## 問題

クラスの中で `this.Name = v;` とプロパティに代入できるのに、`this.Name` と読むと「Unknown field」のコンパイルエラーでした。`this.名前` の読み取りが、フィールドだけを探していたためです。

## 決定

1. `this.Name` の名前のフィールドがなければ、自分のクラスと基底クラスのプロパティを読みます。
2. フィールドとプロパティが同じ名前なら、代入と同じくフィールドを使います。これまでの動作は変わりません。
3. traitのメソッドの中では、適用先のクラスのプロパティは読めません。traitはプロパティを宣言できず、読めると適用先のクラスに暗黙に依存するためです。

## 実装

- `local.Name` と同じgetterの呼び出しを使います。新しい命令はなく、直接WASMも同じです。
