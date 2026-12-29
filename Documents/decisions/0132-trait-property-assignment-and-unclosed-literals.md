# 0132 traitからのプロパティの代入と、閉じていないリテラルのエラー

Status: Accepted
Date: 2026-12-29 JST
Adopted: 2026-12-29 JST, ユーザー「traitの代入と文字列改行のエラー表示を推奨の方法で直す」「with (this)からのメソッド呼び出しも推奨の方法で直す」。
Related: 0062（trait）、0108（withのプロパティ）、0111（`aloec check`）、0124（文字列の途中の改行）、0131（自分のクラスのプロパティをthisで読む）。
Spec: 言語仕様（英日）の1.4（リテラル）と7.5。
Files: `CompilerLib/AloeCompiler.cs`、`AloeCompiler.PropertySetters.cs`、`AloeCompiler.ThisCalls.cs`、`AloeCompiler.Traits.cs`、`AloeFormatter.cs`、`AloeModuleResolver.cs`、`Test_CompilerLib/TraitPropertyAndLiteralErrorTests.cs`。

## 問題

1. traitのメソッドは、適用先のクラスのプロパティを `this.Name` で読めません（決定0131）。ところが `this.Name = v;` の代入はコンパイルできました。`with (this) { .Name = v; }` では、代入も読み取りもできました。`with (this) { .m(); }` では、traitが宣言も `require` もしていないクラスのメソッドを呼べました。`this.m()` ではエラーです。
2. 文字列リテラルの途中で改行すると、「`{` が閉じていない」というエラーになることがありました。閉じる引用符が次の文字列の始まりとして扱われ、その行の残りの `}` が文字列に含まれるためです。エラーの位置も、ファイルの終わりでした。

## 決定

1. traitのメソッドの中では、適用先のクラスのプロパティへの代入もコンパイルエラーにします。`with (this)` の中の代入と読み取りも同じです。エラーは、フィールドを使ったときと同じ文です。`with (this)` の中のメソッド呼び出しも、`this.m()` と同じく、traitが宣言・取り込み・`require` したメソッドだけに限ります。
2. クラスの値を使うには、traitに `require method` を書いて呼びます。`let c: C = this;` のようにクラスの型の変数を通すアクセスは、依存するクラスが書かれているので、これまでどおり使えます。
3. 同じ行で閉じていない文字列リテラルと文字リテラルは、ほかの検査より先に、リテラルの開始位置を示して「A string or character literal is not closed.」と報告します。`aloec check` と同じ文です。

## 影響

- traitから `this.Name = v;` と書いていたプログラムや、`with (this)` でtraitの知らないメンバーを使っていたプログラムは、コンパイルエラーになります。CHANGELOGに代わりの書き方を載せます。
- 命令、VM、直接WASMは変わりません。
