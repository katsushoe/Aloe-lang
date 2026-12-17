# 0092 VMの命令実行の高速化（CR-2026-12-09）

Status: Accepted
Date: 2026-12-11 JST
Adopted: 2026-12-11 JST, user answer「推奨案で確定」: 1 3段階で順に提供, 2 合計の平均で判定, 3 命令の融合は段階3の後に判断 (all recommended options).
Implementation status: stage 1 implemented and verified 2026-12-12: net8.0/net10.0 5729/5729 each, Release 0 errors; benchmark average 91.7 -> 55.0 ns/instruction (1.67x; loop 68.2 -> 44.7, calls 70.9 -> 49.1, entities 128.7 -> 99.9, bigif 146.5 -> 45.4), instruction counts and outputs unchanged. Evidence: .local/vm-speed-20261211/stage1-acceptance.json. Stage 2 implemented and verified 2026-12-12: net8.0/net10.0 5729/5729 each, Release 0 warnings/0 errors; AloeBench gained the statemachine workload (Neon generated-code shape); gain over stage 1 3-5% (loop 44 -> 41, calls 49 -> 47, entities 101 -> 99, bigif 46 -> 45 ns/instruction), none on statemachine (78 -> 79). Evidence: .local/vm-speed-20261211/stage2-acceptance.json. Stage 3 part 1 implemented and verified 2026-12-12 (consecutive instructions of one frame run in one loop; LoadLocal/StoreLocal/PushConst inline; one thread-static slot; ControlFrame a value type): net8.0/net10.0 5729/5729 each, Release 0 warnings/0 errors; AloeBench vs stage 2, 2 rounds (ns/instruction): loop-shaped base 43-46 -> 25-26, locals 41 -> 19-20, ifs 44 -> 25-27, statemachine 80-84 -> 59-61, entities 99-101 -> 82-87; Neon.AloeFrameBench playing 28.6 -> 18.5 ms/frame. Evidence: .local/vm-speed-20261211/stage3-acceptance.json. Stage 3 part 2 implemented and verified 2026-12-13 (int Add/Sub/compare and IF/END/BR/BR_IF/BLOCK/LOOP inline inside the same exception dispatch; ReferenceRequireLive inline; array type names classified once; one heap lock per array access): net8.0/net10.0 5729/5729 each, Release 0 warnings/0 errors. AloeBench total time / total instructions vs 561a6a4, 2 rounds: loop/calls/entities/bigif 91.5-93.4 -> 25.9 ns (3.5x), with statemachine 96.8-100.4 -> 28.9-29.2 ns (3.4x); 1/5 not reached. Neon.AloeFrameBench playing 27.8 (embed.4) -> 13.4 ms/frame. Evidence: .local/vm-speed-20261211/stage3b-acceptance.json. Closed 2026-12-13: Neon_SDK accepted 0.1.0-embed.5 (message 9a69c9eb: hashes match, 617 tests incl. interpreter comparison pass, playing avg 13.5-14.0 ms, p95 15.3-15.9 ms) and decided to close CR-2026-12-09 at this speed (message 46b820a4: CR average 50 ns met, 60 fps budget met); the 1/5 target and instruction fusion are not pursued. A new CR is needed if speed becomes a problem again.
Origin: CR-2026-12-09-vm-execution-speed（Neon_SDK）。Hataori task: aloe-lang-vm-execution-speed-20261211。
Related: 0083（ロック移行）、0090（Task と tick()）、0091（直接WASMのコレクションと値。CommonLib を同時に変更中）。

## 問題

Neon_SDK は状態遷移図から生成した Aloe を VM で実行しています。プレイ中は1フレームに約121.6万命令、約320 ms かかり（1命令あたり約0.27 µs）、60fps の予算 16.7 ms に届きません。CR は、言語の意味・VM仕様・既存テストの結果を変えずに、命令の平均実行時間を約1/5以下にすること、性能の回帰を検出するベンチマーク、ハッシュ付きの consumer 向けビルドを求めています。実現方法は Aloe-lang が決めます。

## 計測（2026-12-11、develop 561a6a4、Release、net10.0）

- ベンチマーク: `AloeBench`（新規）。命令数はトレースで数え、時間はトレースを止めて15回のうち最速を取ります。PCは他のプロセスで CPU 使用率100%のため、プロセスの優先度を High にしています。同じ時間帯に2回測って差は3%以内でした。
- 処理: loop（空のループ）、calls（関数呼び出し）、entities（128個のオブジェクトを状態ごとの if で更新）、bigif（生成コードの形。中身の大きい if が8つ並び、毎回ほぼすべて偽）。
- 改善前の値: `.local/vm-speed-20261211/baseline-561a6a4.json`（バイナリの SHA-256 付き）。
- 試作（561a6a4 の一時的なワークツリー。差分は `.local/vm-speed-20261211/prototype-561a6a4.diff`。本体には入れていません）。単位は1命令あたりの ns。

| 試作の内容 | loop | calls | entities | bigif |
| --- | ---: | ---: | ---: | ---: |
| 改善前 | 60 | 65 | 121 | 126 |
| A. 制御範囲の事前計算、Branch で配列を作らない | 60 | 66 | 121 | — |
| A + B. 命令の処理を配列から引く | 62 | 66 | 120 | — |
| A + B + C. スレッドごとの状態の検索を省く | 34 | 40 | 88 | — |
| A + B + C + D. int・bool・参照の値を箱に入れない | 32 | 37 | 85 | — |
| A + B + D（C なし） | — | — | — | 51 |
| A + B + C + D | — | — | — | 35 |

- **分かったこと**
  - 最大の要因は、評価スタックや呼び出しスタックに触れるたびに `AsyncLocal` からスレッドごとの状態を引いていることです（`CurrentThreadState`）。これを省くと約45%速くなります。
  - 制御範囲の線形走査は、中身の短い if では無視できますが、生成コードの形（bigif）では支配的です。事前計算で約2.5倍になります。Neon の遅さの主因の一つと考えられます（推測。Neon の生成コードでは未計測）。
  - 命令の処理を辞書から配列に替える効果は0〜5%、値を箱に入れない効果は約10%です。
  - LoadLocal・StoreLocal・PushConst を実行ループで直接処理しても速くなりませんでした。残りの費用は、算術・比較（委譲を使った共通処理）、if・end（`ControlFrame` をクラスとして毎回割り当て）、`Stack<T>`、オブジェクトのフィールド読み出しの検査など、各命令の処理に分散していると見ています（プロファイラは未使用のため推測）。
- **目標との差**: 試作の到達点は改善前の 1/1.4〜1/3.6 です。1/5 には、各命令の処理そのものを軽くする段階（下の段階3）が必要です。その効果はまだ測っていません。

## 提案（推奨案）

1. **3段階で提供します。** 段階ごとにベンチマークで改善前と比べ、全テストの合格を確かめ、consumer 向けビルド（版と SHA-256）を Neon_SDK へ通知します。
   - **段階1（意味に影響しない構造の修正）**
     - 制御範囲（end・else の位置）をモジュールごとに一度だけ求めて使い回す。
     - Branch で配列を作らない。
     - 命令の処理を配列から引く。
     - スレッドごとの状態を、命令ごとではなく実行ループの単位で解決する。`AsyncLocal` を設定する3か所で、同じスレッドの `[ThreadStatic]` の控えも更新し、実行中はその控えを使います。Task のスレッドでも正しく動くように、状態を設定・復元する場所をすべて試験で確かめます。
   - **段階2（値の表現）**
     - `AloeValue` に整数の欄を足し、int・byte・char・bool・参照（Object・Task）を箱に入れずに持ちます。float・decimal・string・struct は今のままです。
     - CommonLib の変更のため、決定0091（13c）の作業が `EnumValueKind` などを変えている間は始めず、13c-1 の commit の後に行います。
     - 実装の注記（2026-12-12）: float も32ビットの表現のまま整数の欄に持ちます。float は32ビットの値で、等しさや大小の比較は値を取り出してから行うため、結果は変わりません。
   - **段階3（命令の処理を軽くする）**
     - `ControlFrame` を値型にする。
     - 評価スタックを配列とスタックポインタにする。
     - 算術・比較の int 同士の場合を委譲なしで直接計算する。
     - フィールドの読み書きと参照の生存確認（`ReferenceRequireLive`）の検査を、結果を変えずに一度で済ませる。
     - よく使う命令を実行ループで直接処理する。
     - 実装の注記（2026-12-12）: 同じフレームの命令を一つのループで続けて実行し、実行ループ・スレッド状態・フレームの取得を命令ごとではなく区切りごとに一度にします。フレーム・スレッド状態・停止・中断・割り当ての上限が変わる所では、これまでの実行ループが見ていた所と同じ所で止まります。命令の数とトレースは変わりません。
     - 段階ごとに計測し、1/5 に届いた時点で止めます。
2. **1/5 の判定は、4つの処理の合計時間を合計命令数で割った平均で行います。** 各処理の値も記録し、どれも改善前より遅くならないことを条件にします。Neon が計測プログラムを提供する場合は、5つ目の処理として加えます。
3. **段階3で 1/5 に届かない場合は、その時点の計測を添えて、改めて判断します。** 候補は、コンパイラによる命令の融合（例: `LoadLocal`・`LoadLocal`・`Add` を1命令にする）です。命令の融合は命令数そのものを変え、Neon が使う「命令数」の比較に影響するため、今は採りません。
4. **範囲外**
   - 言語の意味・VM仕様（命令の定義）・トレースの出力・例外の内容は変えません。
   - JIT・AOT による機械語への変換はしません。
   - 直接WASM（Aloe2WasmLib）は対象外です。
5. **ベンチマーク**
   - `AloeBench` をソリューションに加えて commit します（段階1と一緒）。
   - 結果は `--json` で保存し、段階ごとの値を判断記録と受入記録に残します。
   - 通常のテストには時間の判定を入れません（PCの負荷で失敗するため）。代わりに、命令数が変わらないこと（トレースによる数え）を試験にします。

## ユーザーの決定

1. **3段階に分けて、段階1から順に Neon へ提供します**（ユーザー決定）。
   - 不採用：一度にまとめて提供する。Neon の待ちが長くなり、問題の切り分けも難しくなるため。
2. **1/5 の判定は、4つの処理の合計時間を合計命令数で割った平均で行います**（ユーザー決定）。
   - 不採用：処理ごとにすべて 1/5 以下を条件にする。loop・calls のように元々速い処理では、残りの固定費のために届きにくく、Neon の生成コードの形から離れるため。
3. **段階3で届かない場合の命令の融合は、その時点で改めて判断します**（ユーザー決定）。
   - 不採用：最初から命令の融合を入れる。命令数が変わり、Neon との比較の前提が崩れるため。

## 受入（実装時）

- 各段階: net8.0・net10.0 の全テストが合格し、Release ビルドが警告0・エラー0であること。
- 各段階: 4つの処理の命令数が改善前と同じであること。出力が改善前と同じであること。
- 各段階: 改善前のバイナリと同じ時間帯に測った値を `.local/vm-speed-20261211/` に保存すること。
- 最終: 合計の平均が改善前の 1/5 以下であること。consumer 向けビルドの場所・版・SHA-256 を Neon_SDK へ通知し、Neon 側の受入（Slime Ridge 全体の比較テストの合格と、同じ命令数で1フレームの時間が 1/5 以下）を得ること。
