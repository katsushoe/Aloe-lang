# 0098 識別子は ASCII だけ（コメントと文字列は任意の文字）

Status: Accepted
Date: 2026-12-18 JST
Adopted: 2026-12-18 JST, user「ソースコード内のコメントはマルチバイト文字OKだが識別子としてマルチバイト文字は許容しない」.
Spec: 言語仕様 1.2 Identifiers（英日）。

## 問題

言語仕様 1.2 は「使用可能文字は英字・数字・_」と「ユニコード文字も使用できる」の両方を書いており、矛盾していました。字句解析は char.IsLetter を使い、日本語などの文字も識別子として受け付けていました。また、識別子の文字にも数字にも当たらない文字は1文字の識別子として扱われていました。

## ユーザーの決定

コメントには ASCII 以外の文字（マルチバイト文字）を書けます。識別子には使えません。

## 設計（Claude Code、2026-12-18）

- 識別子は ASCII の英字・数字・`_` だけです。先頭は英字か `_`。
- 数値リテラルの数字も ASCII だけです（全角の数字は数字として読まない）。
- 文字列リテラルと文字リテラルは、これまでどおり任意の文字を書けます。
- コメント・文字列・文字の外にある ASCII 以外の文字は、続く ASCII 以外の文字とまとめて1つの字句にし、コンパイルエラー「Identifiers may use only ASCII letters, digits and '_'; '名前' is not allowed outside comments, strings and chars.」にします（行と列つき）。読み込んだモジュールのファイルにも同じ規則が当てはまります。
- 空白として扱われる文字（全角の空白など）はこれまでどおり空白です。
- ソースの先頭の BOM（U+FEFF）はプログラムの一部ではないので読み飛ばします。

## 実装の状況

2026-12-18 実装: CompilerLib/AloeLexer.cs（識別子と数字を ASCII に限定、ASCII 以外の文字の並びを1つの字句にする）、CompilerLib/AloeCompiler.cs（CompileProgram の最初に検査）。テスト Test_CompilerLib/AsciiIdentifierTests.cs（8件）。
