# 0079 L29 completion boundary: the bounded nonthrowing try proof

Status: Accepted
Date: 2026-12-04 JST
Adopted: 2026-12-04 JST, user response「現状範囲で確定 (Recommended)」
Implementation status: Implemented (the proof is the one built up to 534a5ac); this decision fixes its scope as the final L29 rule. Acceptance: `.local/flow-boundary-20261204/acceptance.json`.
Rubric: L29 (Broader reference/field/index/complex-expression CFG precision).

## 問題

L29 は、try/catch・分岐・ループをまたいでinterfaceの絞り込み（narrowing）を保つため、コンパイラが「例外を出さない」と証明できる式を段階的に広げてきました。完了とする範囲が決まっていなかったため、項目を閉じることができませんでした。

## 決定

1. 一般的な制御フローグラフ・データフロー解析・交差型は実装しません。現在の有限の解析を確定規則とします。
2. try本文で次の分類だけからなる文は「例外を出さない」と証明し、catch節を到達不能として絞り込みを保ちます。
   - scalarのリテラル（int・bool・char・byte・float・decimal・string）
   - 失敗しない定数演算（int・float・decimalの `+ - * /` と括弧。0除算・overflowが起きる定数式は除く）
   - ローカル変数・引数の直接の読み取り、既存のstruct値・参照のコピー、参照の等価比較と有効性の検査（既存の個別の注記のとおり）
   - 型が確定したstructのフィールドの読み取り（入れ子の連鎖を含む）
   - 比較と論理条件（証明済みの値どうし）
   - 証明済みの文字列どうしの連結（決定0077）
   - 全フィールドを証明済みの値で指定したstructリテラル（例外・Error・Resultのリテラルは除く）
   - 宣言されたenumの要素（同名のローカル変数で隠されていないもの）
   - 証明済みの値の代入
3. 次は恒久的に保守的に扱います（catch節を到達可能とみなし、絞り込みを外します）: 関数・メソッドの呼び出し、`new` による生成、propertyのgetter、添字による読み取り・書き込み、メンバーへの書き込み、変数を含む算術、失敗する定数演算、キャスト、パイプの操作、呼び出しを含む文字列連結、フィールドを省略したstructリテラル（初期化処理が実行されるため）。
4. 保守的な扱いは安全側です。誤った型付けは起きず、利用者は `is` 検査やキャストで絞り込みを取り直せます。
5. 証明の範囲を広げる場合は、新しい決定が必要です。

## 受入

分類ごとの代表例を FlowPrecisionBoundaryTests（証明11件・保守的11件）で確認し、既存の個別試験（Interface*FlowTests）と合わせて両TFM全テスト、Release、英日の言語仕様への確定規則の追記。
