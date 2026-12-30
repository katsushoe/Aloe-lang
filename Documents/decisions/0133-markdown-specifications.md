# 0133 仕様書の形式をMarkdownに統一

Status: Accepted
Date: 2026-12-30 JST
Adopted: 2026-12-30 JST, ユーザー「Documents以下の文書がHTML形式とMD形式と２方式あり統一性がない。MD形式で統一して」。
Files: `Documents/en/*.md`、`Documents/ja/*.md`（各7文書）、`Test_CompilerLib/AloeFormatterTests.cs`、`Test_CompilerLib/Test_CompilerLib.csproj`。

## 問題

`Documents/decisions` はMarkdown、`Documents/en` と `Documents/ja` の仕様書はHTMLで、形式がそろっていませんでした。HTMLはGitHubの画面でそのまま読めず、差分もタグが混ざって読みにくくなります。

## 決定

1. `Documents` の文書はMarkdown（UTF-8、LF）で書きます。HTML版は残しません。
2. フォルダとファイル名は変えず、拡張子だけを `.md` にします。
3. HTMLの `id` は `<a id="..."></a>` として残します。`#ch4` のようなリンクはこれまでどおり使えます。
4. 注記の枠は引用（`>`）、コード例はフェンス、目次は文書の先頭のリストで表します。画面の色や配置を決めるCSSと、命令表を切り替えるJavaScriptは引き継ぎません。命令表は全カテゴリを続けて表示します。
5. HTMLの `<meta>` にあった `edit-version` と `edit-date` は、文書の先頭に書きます。仕様の内容は変わらないので、値は上げません。
6. 日本語の直前で `**` が太字にならない箇所は `<strong>` を使います。

## 影響

- 編集ポリシーの「HTML」は「文書」などに直しました。仕様本文の意味は変わりません。
- フォーマッターのテストは、言語仕様（英語版）のコード例をMarkdownのフェンスから読みます。
- 以前のHTMLファイルへの外部からのリンクは、`main` に入った後は切れます。
