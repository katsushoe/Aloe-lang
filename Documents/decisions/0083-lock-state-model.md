# 0083 lock-based state model

Status: Accepted (the open `|>` item was decided by decision 0095 on 2026-12-18)
Date: 2026-12-05 JST
Adopted: 2026-12-05 JST. User decisions in the 2026-12-05 handoff (`Aloe-handoff.zip`, HANDOFF.md 3章): Volatile State / CallBuffer / Tick Commit / 強制Commitを廃止しlockのみで同期する、ownできるクラスはクラス宣言のfriendで定める。This session, user responses:「CallBufferを使う場合はasyncかそうでないかを常に気を付ける必要がある。lockモデルはC#などで有名なのでプログラマが混乱しない」「C#と同じ仕様にすればいいのでは？」「C#でも起きる問題なら問題なし」「あまりVMに負担をかけたくない。コンパイラで検出できるものは検出したい」「guarded field balance: int;　にする」「エラーでいいよ」（guarded readonly）「プログラマ的にはownを残した方が「今からこのオブジェクトを触るよ」という宣言になるのでいいなと。逆にfiriendは今書いてるコードとクラス定義を複数見ないといけないので面倒」「すべて推奨で良い。ただfriendは誤解の元なのでownersがいい？」「RustやC++のプログラマはAloeを使わないだろうからいいよ。ownersに決定。ownブロック内の省略記法は残したい。あいまいさについてはwithでも同じ問題があるし」「ドット付きの .hp でよい」「同じパッケージ内のクラスは、owners に書かなくてもownできるようにする→OK」「this以外のオブジェクトの場合面倒そうなので宣言しない。withdrawの中でguarded fieldにアクセスした際、lockを持っていなければ例外とする。よい案があれば出して」「guarded method withdraw(....) と定義すればlock(this)を検査できるのでは」「guarded field onTick: () ->  guarded void; と書けばいいような」「jsかなんかでキャプチャする記述なかったっけ」「よい」（呼び出し時の持ち主をthisとする方式）「メモリの安全性→ガチガチにしてほしい。解放済みのメモリにアクセスした場合は最低限例外」「不要になったオブジェクトは分かるようにして、アクセスした場合は例外にして」「ローカルだけで使う変数は参照カウントしなくていいような気がする」「よい、先ほどもまとめて推奨案でよい」（決定12と、詳細の節の一括承認）「先ほどのは推奨案でOK」（決定13）「OK」「それはメソッドを提供するライブラリ側の仕様とすればいいのでは」（決定14）「よい」（決定15、配列の推奨案）「OK」（決定16、移行計画）.
Implementation status: Migration step 2 done 2026-12-05: the target model is written in language spec 19.14–19.25 and VM spec 4.11 and 8.17–8.21 (EN/JA), with notes on the replaced parts (language spec 19 intro, VM spec 4.4, 4.6, 8 intro) and in decisions 0051 and 0065. Step 3 done in two parts (decision 0084: 3a committed as 39784c1, 3b as 17a781f). Step 4 done 2026-12-08 (decision 0087: tick() frees unreachable objects, including cycles; the existing 64-bit never-reused object numbers and tagged stack values stand in for generation numbers and slot maps; VM spec 4.11, 8.18, 8.21). Step 5 (decision 0088) done 2026-12-08: 5a done 2026-12-08 (synchronous public methods next to async ones; language spec 19.4, VM spec 8.4); 5b done 2026-12-08 (async, CallBuffer, Tick Quiescence and the class / static / Task `on error` removed; Task notifications run at the call site); 5c done 2026-12-08 (Volatile / Committed State and Tick Commit removed; writes are visible at once and a failed tick() rolls nothing back). Step 6 is decided by decision 0089 (2026-12-09, part 13a of W13: lock in direct WASM checks only for an invalid target, without a re-entry count) and was implemented 2026-12-09 with 13a; `own`, `guarded` and `owners` keep their compile-time checks there. All migration steps are done. Language spec 19.1–19.13 and VM spec 8.1–8.16 remain only as records of the removed model.
Sources: handoff `01_specs/Aloe-lock-model-v2.md` and `01_specs/Aloe-array-spec-lock-integrated.md`. This decision supersedes their write-permission checks, working copies, publication on unlock and rollback (lock v2 3.1, 4章; array 5.1–5.3). Rules in those documents that are not listed below are proposals, not decisions.
Revision: the first version of this record (same day) used the handoff semantics (writes require the lock, unlocked reads see the last unlocked value, rollback on exception, per-target publication, chunked copy-on-write for arrays). The user then chose C# lock semantics, so those rules and the answers given for them were withdrawn.

## 問題

今の状態管理は、Objectの状態をそのObject自身だけが変え、外部からはasyncメソッドの呼び出し（CallBuffer）で変更を頼み、Tickの終わりにVolatile StateをCommitted Stateへ確定する方式です。プログラマは、呼び出しがasyncかどうか（すぐ実行されるか、後でまとめて実行されるか）を常に意識しなければなりません。

## 決定（ユーザーが決めたこと）

1. **同期はlockだけにします。** Volatile State / Committed State の区別、CallBuffer（async呼び出しの積み込み）、Tick Commit、強制Commitを廃止します。
2. **lockの意味はC#と同じです。** lockは対象ごとの排他制御だけを行い、書き込みの許可や変更禁止の印は持ちません。C#でも起きる問題（デッドロック、lockを取らないコードとの競合）は言語として許容します。
3. **VMの負担を小さくし、静的に分かるものはコンパイラが検出します。**
4. **アクセス許可は対象クラスの宣言で決めます。** ownできるクラスを列挙します（当初の `friend` は決定8で `owners` に改名）。
5. **`guarded` を付けたフィールドは、lockを持っている場所でしか書けません。** 例: `guarded field balance: int;`。書ける場所は、同じ変数を対象にした `lock(x) { }` の中と、`guarded method` の中（`this` のフィールド）です。それ以外での書き込みはコンパイルエラーで、実行時の検査はしません（同日の「lockを持たなければ実行時に例外」案は、決定9・10で置き換えました）。`guarded` を付けないフィールドは、C#と同じくlockなしで書けます。
6. **`guarded readonly field` はコンパイルエラーです。** readonly はコンストラクタ以外で書けず、guarded が意味を持たないためです。
7. **`own` を残します。** `own(x) { ... }` は「今からこのオブジェクトを触る」という使う側の宣言で、コンパイル時だけの意味を持ち、VMは何もしません。
8. **own の規則。** 他のオブジェクトのフィールドの読み書きは own ブロックの中だけで許可し、外ではコンパイルエラーです（`this` は不要）。`lock(a) { ... }` の中は `a` を own しているものとみなします。own ブロック内では、with と同じく `.hp` の形でメンバー名を省略できます（対象を複数並べて曖昧になればコンパイルエラー）。own してよいクラスは対象クラスの宣言の `owners` に列挙し、コンパイラが確認します（例: `class Player owners Enemy, GameManager { ... }`）。`owners` は own の許可だけを表し、オブジェクトの寿命とは関係しません。同じパッケージ内のクラスは `owners` に列挙しなくても own できます。

9. **`guarded method` は、呼び出し側が `lock(this)` を持つことを表します。** 中では `this` の guarded field をlockなしで書けます。`x.m()` は `lock(x)` の中か、別の guarded method の中の `this.m()` だけで呼べ、それ以外はコンパイルエラーです。guarded method の中で `lock(this)` を取り直すのは再入で、コンパイラが警告します。override と interface の実装では guarded の有無を一致させます。
10. **関数型にも `guarded` を付けられます。** 例: `guarded field onTick: () -> guarded void;`。この型の値は `x.onTick()` の形で、`lock(x)` の中か guarded method の中（`this`）だけで呼べます。guarded な関数の中の `this` は、作った場所ではなく呼び出したときの持ち主 `x` を指します（JavaScript の `function` と同じ）。このため lock の対象と `this` が必ず一致します。作った場所の `this` は中で使えず、使う場合は `let self = this;` のように名前を付けます。持ち主なしの呼び出し（`let f = a.onTick; f();`）と、中での `this` 以外の guarded field への書き込み（中で `lock(b)` を取る場合を除く）はコンパイルエラーです。guarded でない関数は guarded な型へ代入でき、逆はエラーです。guarded でないラムダの本体は、外側の lock を引き継ぎません。
11. **メモリの安全性は厳格にします。** 不要になったオブジェクトはVMが印を付けて分かるようにし、印の付いたオブジェクトや解放済みの領域へのアクセスは必ず例外（`InvalidReferenceException`）にします。具体的には、決定12の手順で安全点にどこからも参照されていないと確かめたオブジェクトに「不要」の印を付け、解放します。参照は表の番号と世代番号の組で表し、解放のたびに世代番号を進め、アクセス時に照合します。解放した枠の再利用は安全点の後にします。同じ参照が直前に検査済みだとコンパイラが証明できる箇所では、照合を省いてよいです。言語には生のポインタ、弱参照、明示的な解放を設けません。直接WASMは WasmGC の参照がダングリングにならないため、追加の照合は不要です。
12. **ローカルの参照は参照カウントしません（遅延参照カウント）。** 参照カウントを増減するのは、フィールド・配列要素・グローバルからの参照だけです。ローカル変数・引数・一時値への代入や関数呼び出しでは増減しません。カウントが0になったオブジェクトは候補の表に入れます。安全点で全タスクのスタックの参照型スロットを調べ（位置の表はコンパイラが出力）、どこからも参照されていない候補だけを不要として解放します。候補の表が空なら調査を省きます。lockなしの競合で、ローカルに読み込んだ直後に元のフィールドが書き換えられても、スタック調査で見つかるためオブジェクトは残ります。今のVM仕様4.6（スタック上の参照も数える）を置き換えます。
13. **公開範囲。** `public field` は今と同じくエラーです。`private field` は `this` からだけ使え、own しても触れません。指定のない field は、own できるクラス（owners に列挙したクラスか同じパッケージのクラス）が own ブロックの中で読み書きできます。メソッドの公開範囲は今の public / protected / private / internal のままで、呼び出しに own は不要です（CallBuffer をなくすので、C#と同じくその場で実行されます）。パッケージ外の owners は名前空間付きのクラス名で書き、interface も書けます（実装したクラスがすべて own できます）。パッケージ外の interface を owners に書くとコンパイラが警告します。main は書かれたパッケージに属するものとして扱い、同じパッケージのクラスは own でき、別のパッケージのクラスは own できません。
14. **Host の同期問い合わせ（VM仕様8.15）は残します。** CallBuffer を前提にしていないため、そのまま使えます。同じTickの中で問い合わせるたびに値が変わり得るかどうか（フレーム開始時点の値に固定するか）は、VMでは保証せず、そのメソッドを提供するライブラリの仕様として定めます。
15. **配列の残り（配列文書8章の6〜9）。** 要素まで書き換えられない配列型 `immutable T[]` を導入し、`arr.freeze()` でコピーを作ります（lockなしで複数タスクから共有できます。`readonly field` と混同しないよう別の単語にします）。矩形配列 `T[,]` を導入し、要素は連続配置です。`T[N]` の大きさに上限は設けず、1つの値が64KiBを超えたら警告します。`new T[n]` はC#と同じく既定値で埋め、値の指定は `Array.fill(arr, v)`、`default` はC#と同じく `default(T)` の意味で使います。
16. **移行計画。** 新しい仕組みを先に足し、古い仕組みは最後に外して、各段階でテストが通る状態を保ちます。(1) 未commitの W15（0082）を先に仕上げてcommitする。(2) 言語仕様19章・VM仕様4・8章（英日）を書き直し、0051・0065の該当部分に置換を追記し、この記録を Accepted にする。(3) lock・guarded・own・owners を追加する（VMはlockの管理情報だけ、古い CallBuffer と共存）。(4) 遅延参照カウント、世代番号付き参照、スタックの位置の表、安全点の確認を入れる。(5) Volatile State / CallBuffer / Tick Commit / Quiescence を削除し、async 前提の試験を書き換え、Task の通知と `on error` の扱いを決める。(6) 直接WASMは、コンパイル時の検査をそのまま使い、lockは再入カウントだけの実装、メモリの安全性は WasmGC に任せる。(3)〜(5) は別の判断記録に分け、段階ごとにcommitします。

## 決定した詳細（ユーザーが推奨案を一括承認）

- **lock**: `lock(x) { }` は x のインスタンスを排他的にlockします。同じコンテキストからの再入は待ちません。例外で抜けてもlockは解除し、書いた内容は元に戻しません。lockの管理情報は、初めてlockしたときにVMが作ります。複数の対象を一度に取る `lock(a, b)` は設けず、C#と同じく入れ子で書きます。
- **読み書き**: lockなしの読み取りは、その時点の値を読みます。複数フィールドの値がそろって見えることは、lockを取らない限り保証しません。64ビット以下の値と参照は途中の値が見えず、decimal と struct は途中の値が見えることがあります（C#と同じ）。
- **`guarded` の検査の補足**: コンパイラが同じ対象だと確かめられない書き込み（`lock(a) { b.f = 1; }` のような別名経由など）はエラーです。コンストラクタ内の `this` への書き込みは、まだ他から見えないのでlockなしで許可します。guarded は配列フィールドの要素への書き込み（`this.items[0] = 1`）を対象にしません。
- **コンパイラの検出**: 値型（struct、`T[N]`）を対象にしたlock、lockを持ったままの `tick()`、readonly への書き込みはエラー。入れ子のlockの順序が別の箇所と逆、lockの外での decimal / struct のフィールド読み取り（guarded のもの）は警告。
- **タスクとTick**: タスクはTickをまたいで動けます（C#のスレッド / Taskと同じ）。`tick()` は安全点として、不要になったオブジェクトの解放などだけを行います。安全点の確認位置（ループの先頭と関数呼び出し）はコンパイラが入れます。
- **並列map**: 要素のlockを自動では取りません（C#の `Parallel.ForEach` と同じ）。
- **配列**: 作業用コピーは使わず、要素は連続配置のまま（VM仕様2.4）です。

## 未決

1. `|>` 演算子（pipe の接続構文を先に決め、それに合わせる）。→ 2026-12-18 決定0095 で決定（`x |> f(a)` は `f(x, a)`。pipe の接続には使わない）。
