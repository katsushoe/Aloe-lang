# 0129 型を宣言の順序に関係なく使う

Status: Accepted
Date: 2026-12-29 JST
Adopted: 2026-12-29 JST, ユーザー「推奨の方法で直す」。
Related: 0058（名前空間とimport）、0059（例外の宣言）、0062・0105（trait）、0069（staticフィールド）、0121（トップレベルの `const`）。0059と0062の「先に宣言したものだけ」という制限を置き換えます。
Spec: 言語仕様（英日）の7.3・7.4・trait・例外の宣言・17.2.1。
Files: `CompilerLib/AloeCompiler.TypeDeclarations.cs`、`AloeCompiler.cs`、`AloeCompiler.InterfaceTypes.cs`、`AloeCompiler.Traits.cs`、`AloeCompiler.ExceptionValues.cs`、`AloeCompiler.Structs.cs`、`AloeCompiler.StaticState.cs`、`Test_CompilerLib/TypeDeclarationOrderTests.cs`、`ModuleFileTests.cs`。

## 問題

コンパイラは型の宣言を上から1回だけ読み、その時点で出ていない型をエラーにしました。複数ファイルでは `main` のあるファイルを先頭に置くので、importした型は、基底にも、フィールドや引数の型にも使えませんでした。2つのクラスが互いをフィールドに持つ形も書けませんでした。

## 決定

1. class・interface・trait・例外は、宣言の順序とファイルに関係なく使えます。
2. `extends`・`implements`・`with`・例外の基底が循環すると、コンパイルエラーです。
3. staticフィールドの初期化と、Taskの `tick()` の順序は、宣言順のままです。

## 理由

- C#と同じです。structとトップレベルの `const` は、すでに順序に関係なく使えます。
- `main` のファイルを最後に置くだけの方法は、ライブラリどうしの継承と相互参照が直らず、staticフィールドの初期化順も変わるので採りません。

## 実装

- メンバーを読む前に、トップレベルの型の名前と位置を集めます。フィールドや引数の型は、名前だけで決まります。
- 型の見出しに出た型がまだ読まれていなければ、先に読みます。読んでいる途中の型に戻れば、循環です。
- 今まで通っていたプログラムでは、型を読む順序は変わりません。

## 影響

- エラーだったプログラムが通るようになります。
- 型が見つからない時のエラー文から「先に宣言した」という言葉がなくなります。
