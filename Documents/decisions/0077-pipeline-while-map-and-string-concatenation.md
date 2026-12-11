# 0077 Pipeline `|: while` / `|: map` stages and string concatenation

Status: Accepted (option A)
Date: 2026-12-03 JST
Adopted: 2026-12-03 JST, user response「案A (推奨)」
Implementation status: Implemented 2026-12-03 (built-in stages -51 while / -52 map; string + string; PipelineWhileMapTests; EN/JA standard filters 4.1.1, language spec, README). Product acceptance: `.local/pipeline-while-map-20261203/acceptance.json`.
Rubric: none yet (outside the v2 baseline; README sample reconciliation). Related: 0055 (conditional stage `|: (condition)`), 0056 (switch stage), standard filters 1.1 (`|: NAME` shorthand).

## 問題

READMEの入力処理サンプルは、パイプラインの結果を `foreach` で受けて `break` と `print` を書いています。

```aloe
stdin | filter(utf8) | filter(lineSplit) | lines;
foreach (line in lines) {
    if (line == "") { break; }
    print("LINE: " + line);
}
```

これをパイプラインだけで書くには、次の3つが足りません。

1. 条件が偽になった時点で流れを止める段がありません。`|: (条件)`（0055）は合わない要素を捨てるだけで、止まりません。
2. 各要素を式で変換する段がありません。1件ずつ変換するには、毎回ユーザー定義の `filter` 宣言が必要です。
3. 文字列連結の演算子がありません。`string + string` はコンパイルエラーになります（2026-12-01確認）。このため現在のREADMEのサンプルはコンパイルできません。

## 案A（推奨）

```aloe
function main(args: string[]): int {
    stdin
        |: utf8
        |: lineSplit
        |: while (. != "")
        |: map ("LINE: " + .)
        | stdout;
    return 0;
}
```

1. `|: while (条件)`: 各要素について条件を評価し、真の間はそのまま次の段へ流します。最初に偽になった要素は捨て、出力を閉じます。以降の入力は読みません（上流は通常のパイプの close と同じ扱い）。条件の書き方と `.` は0055の `|: (条件)` と同じです。
2. `|: map (式)`: 各要素 `.` について式を評価し、その値を次の段へ流します。出力の型は式の型です（`pipe<T>` → `pipe<U>`）。式は副作用のない式に限り、関数呼び出しは自由関数の同期呼び出しまでとします。
3. 文字列連結 `+`: 両辺が `string` のときだけ連結します。片方だけが `string` の場合（`"n=" + 3` 等）はコンパイルエラーのままとし、暗黙の文字列変換は入れません。
4. 型検査はコンパイル時に行います。`while` の条件は `bool`、`map` の式は要素型から決まる任意の値型です。
5. READMEのサンプルを上の形に書き換えます（`stdin` / `stdout` はコンパイラ未実装のため、READMEには「仕様上の記法」と明記するか、実装済みの範囲の例を併記します）。

## 実装上の確定事項（2026-12-03）

- `while` は組み込みフィルター -51、`map` は -52 として、0055の条件評価（JSONの式木）を拡張して実行します。新しいsyscall・opcode・AloeBCコンテナ形式の変更はありません。
- `while` が止まった後の入力は、読まずに放置するのではなく「読み捨て」ます。読まずに放置すると、上流の段やmainの書き込みが待ち続けてデッドロックとして終了するためです。出力はその時点で閉じるので、下流から見た結果は案Aの1と同じです。
- `map` の式で使える要素は、0055の条件と同じもの（`.`、`.Field`、リテラル、enumメンバー、比較、`and` / `or` / `not`、括弧）に `+ - * / %` と単項 `-` を加えた範囲です。関数呼び出しは今回は入れていません（案Aの2の「自由関数の同期呼び出しまで」は上限であり、必要になった時点で追加します）。
- `map` の結果型は int、byte、bool、string、char、float、decimal です。構造体やenumを結果にする式はコンパイルエラーです。
- 算術はVMの演算命令と同じ規則（int32の桁あふれ・ゼロ除算は実行時エラー、byte同士はint、decimalとfloatの混在はコンパイルエラー）です。
- 0055の `|: (条件)`・`elseif` の条件でも `+ - * / %` が使えるようになります（上位互換）。
- 文字列連結 `+` は通常の式でも使えます（VMの既存のAdd命令をそのまま使用）。直接WASMではコンパイル時に拒否します。

## 不採用案

- 案B: 専用フィルター `prefix` / `takeWhile` を標準フィルターに追加する。用途が狭く、組み合わせの数だけフィルターが増えるため推奨しません。
- 案C: 文字列補間（`$"LINE: {.}"` 等）を先に入れる。表現力は高いものの字句解析・エスケープ・書式の決定が大きく、連結 `+` より後に別決定で扱うのが妥当です。

## 受入テスト（実装時）

`while`: 途中で止まる・最初の要素で止まる・最後まで真・空入力、止めた後に上流が書き込んでもデッドロックしないこと。`map`: 型の変わる変換（string→int 等）、連鎖、`|: (条件)` / `switch` との組み合わせ、副作用のある式の拒否。連結: string+string、ネスト・優先順位、string+int 等のコンパイルエラー、定数畳み込みの有無。AloeBC round-trip、両TFM全テスト、Release、英日の言語仕様・標準フィルター仕様・READMEの更新。
