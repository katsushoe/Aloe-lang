# 0093 直接WASMの pipe と filter（W16）

Status: Accepted
Date: 2026-12-14 JST
Adopted: 2026-12-14 JST, user answers: 1「JSPIで切り替え」, 2「文字列・バイト列から」 (both recommended options). 2026-12-15: 3 W16 completion scope「推奨案で確定」.
Related: 0068（Result<T> と filter の出力）、0082（直接WASMの例外）、0089（直接WASMの Object・参照）、0090（直接WASMの Task）、0091（直接WASMのコレクションと値）
Rubric: W16（pipe・filter pipelineのlowering）。

## 問題

直接WASMでは、pipe と filter を使う関数は変換できません。W16 は、pipe の生成・書き込み・読み取り・close、`foreach` による読み取り、利用者の filter（`filter 名前 { in; out; bound(input, output) {...} }`）と標準 filter の結合（`source |: f | result`、`source | filter(f) | result`）を、VMと同じ結果で直接WASMへ変換することを求めています。

## 調査結果（2026-12-14、develop fe20155）

- **pipe（VM）**: `pipe<T>.create()` は容量なし、`create(n)` は容量 n の待ち行列です（`PipeState`）。書き込みは型を検査し、close 後の書き込みは VmException です。読み取り（`foreach`・`tryRead`）は値がなく close されていなければ待ちます。
- **filter の実行（VM）**: 結合した filter は、入力 pipe に値が書かれるか close されたときに実行待ちになる、独立した実行文脈（`VmExecutionContext`）です。今の文脈が読み取りか書き込みで待つと、スケジューラーが次の文脈を動かします。すべての文脈が待つと「Pipe scheduler deadlock」の VmException です。
- **実行の順序（実測）**:
  - 容量なしで「全部書く→close→読む」場合、filter は main が読み取りで待ってから動きます（`w1 w2 close fin1 fin2 main…`）。
  - 容量 1 の場合、main は書き込みの途中で待ち、filter と交互に動きます（`w1 w2 fin1 w3 fin2 close main2 fin3 main4 main6`）。
  - つまり、VM と同じ順序を出すには、main と filter の両方を **関数の途中で止めて、あとで同じ場所から再開** できなければなりません。
- **標準 filter**: 約50種あります。文字列の変換（tolower、trim、camelcase、urlencode、htmlspecialchars など）、バイト列（bin2hex、base64、utf8）、ハッシュ（sha1、sha256、md4、crc32）、AES-GCM、JSON、CSV、parse_str、number_format、sort・shuffle（.NET と同じ乱数列が要る）、zip・tar、条件・switch・while・map の段です。
- **Result<T>**: 決定0068 の Result filter（出力が `pipe<Result<T>>`、失敗の転送、`unwrap`）も pipe の上に作られています。
- **WASM の再開の手段**: 実行環境の Node 26 は JSPI（`WebAssembly.Suspending` / `promising`）を標準で持ちます。JSPI は Chrome 137 以降も持ちますが、Safari はまだ持ちません。WASM の stack switching 提案は、Node では実験用のフラグが要ります。

## 選択肢

1. **JSPI で文脈を切り替える（推奨）。** main と各 filter を WASM の別々の呼び出しとして始め、待つときは Suspending の import で止めます。どの文脈を次に動かすかは WASM の中にVMと同じ待ち行列で持ち、ホスト側の glue は「止める・再開する」だけにします。VM と同じ順序・同じ deadlock の検出になります。代わりに、pipe を使うモジュールは JSPI のあるホスト（Node 24 以降、Chrome 137 以降）が必要で、`_start` の呼び出しが非同期になります。pipe を使わないモジュールは今のままです。
2. **コンパイラが関数を再開できる状態機械に書き換える。** どの環境でも動き、VM と同じ順序になりますが、pipe の操作を含む関数とそれを呼ぶ関数をすべて、局所変数の保存と再開位置への分岐に書き換える必要があり、実装量が最も大きくなります。
3. **filter を出力の読み取り時に最後まで実行する（簡略化）。** 容量なしの pipe で「全部書く→close→読む」形だけを VM と同じ順序で扱い、容量付きの pipe や途中で読み取る形はコンパイルエラーにします。実装は最も小さいですが、受入条件（VM と同じ出力）を満たす範囲が狭くなります。

標準 filter の範囲は、別に決めます。

- **(a) 文字列・バイト列の変換を先に入れ、ハッシュ・AES・JSON・CSV・sort・shuffle・zip・tar・条件の段は後の段階にする（推奨）。** 後の段階の filter は、直接WASMではコンパイルエラーにします。
- (b) 標準 filter をすべて一度に入れる。

## ユーザーの決定

1. **JSPI で文脈を切り替えます**（ユーザー決定）。
   - 不採用：状態機械への書き換え。どの環境でも動きますが、実装量が最も大きくなります。
   - 不採用：最後まで実行する簡略化。容量付きの pipe などで VM と同じ出力になりません。
2. **標準 filter は文字列・バイト列の変換から入れます**（ユーザー決定）。ハッシュ・AES・JSON・CSV・sort・shuffle・zip・tar・条件の段は後の段階とし、それまで直接WASMではコンパイルエラーにします。
   - 不採用：すべて一度に入れる。実装と試験の量が大きくなります。
3. **W16 の完了範囲**（2026-12-15、ユーザー決定「推奨案で確定」）。pipeline の言語機能はすべて、標準 filter は VM との一致を試験で確かめられるものまでを W16 に含めます。
   - 第3段（言語機能）: `pipe<Result<T>>` と Result filter（0068）、条件・switch・while・map の段（0077）、コレクションの pipe（`string[]`・`map` など）、Task との併用。
   - 第4段（表や規則が要る標準 filter）: `html_entity_decode`、`number_format`、`csvenode`・`csvdecode`、`parse_str`、`json`、`sort`。
   - 第5段（ハッシュ）: sha1、sha256、md4、crc32。
   - W16 の外: `shuffle`（乱数のため一致を試験できません）、AESencrypt・AESdecrypt（暗号の自前実装の危険が大きく、Web Crypto には Host import の設計が別に要ります）、zip・unzip・tar・untar（Deflate の実装量が大きく、言語機能ではありません）。これらは直接WASMではコンパイルエラーのままとし、仕様に明記します。必要になった時点で別の評価項目と決定を立てます。
   - 不採用：言語機能だけで完了とする案。標準 filter の約半分が直接WASMで使えないまま残ります。
   - 不採用：すべて入れる案。AES・zip で完了が大きく遅れ、`shuffle` は一致を試験できません。

## 受入（実装時）

pipe の生成・書き込み・読み取り・close、容量の有無、close 後の書き込みの失敗、deadlock の検出、利用者の filter の結合と連結、採用した範囲の標準 filter について、VM と直接WASM の出力が同じになること。pipe を使わないモジュールの出力が変わらないこと。既存の試験がすべて通ること。

## 実装の状況

### 第1段（2026-12-14、実装・検証済み、949c807）

- **範囲**: pipe の生成（容量の有無）・書き込み・close・読み取り（`foreach`）、利用者の filter の結合と連結、deadlock の検出。
- **実装**: `Aloe2WasmLib/AloeWasmCompiler.Pipes.cs`。
  - 実行待ち行列・待ち行列・文脈は WASM の GC 配列で持ち、VM の `EnqueueContext`・`SchedulePipeFilters`・`WakeOnePipe*` と同じ規則で動かします。
  - 各 AloeBC 命令の WASM の前で quantum を1つ数えます。命令を1024個実行すると次の文脈へ移ります。
    - IF の条件が偽のときの END、ELSE の後の END も、VM と同じく数えます。
    - 待ちのあと再実行する命令は、もう一度数えます。
    - 同期呼び出し（プロパティgetter、interface のプロパティ、static メンバー）の中は数えません。その中で待つ操作は VM と同じ VmException です。try の入口で深さを保存し、catch で戻します。
  - ホストとの約束:
    - `aloe.pipe_switch(self, next)`（`WebAssembly.Suspending`）で切り替えます。
    - `aloe.pipe_deadlock(stalled, readers, writers)` は VM と同じメッセージの Error を投げます。
    - `aloe_pipe_context(id)` を `WebAssembly.promising` で呼んで filter を始めます。
    - `_start` は main を実行し、ほかの文脈がなくなるまで実行し、最後に deadlock を検査します。
    - glue は `AloeWasmCompiler.PipeSchedulerScript` です。
- **コンパイラ**: pipe の局所変数と、foreach・pipeline・容量が使う隠れた局所変数に、直接WASM 用の型を付けました。
- **試験**: `Test_CompilerLib/WasmPipeTests.cs`。次の点で、VM と直接WASM の出力・順序が同じことを確かめます。
  - 容量なし・容量1
  - main の後の filter
  - 2段の連結と quantum をまたぐ交互実行
  - 文字列、close 後の書き込み、容量の誤り
  - 呼び出しと同期メンバー
  - deadlock のメッセージ
  - filter の例外の失敗
- **第1段の時点で対応しないもの（コンパイルエラー）**: 標準 filter（第2段で一部対応）、`pipe<Result<T>>` と Result filter、コレクションの pipe、Task との併用。

### 第2段（2026-12-14、実装・検証済み、e112434）

- **範囲**: 文字列・バイト列の標準 filter 23種です。
  - 文字列: `tolower`、`toupper`、`ltrim`、`rtrim`、`trim`、`lineSplit`、`startswith`、`contains`、`strstr`、`join`、`camelcase`、`pascalcase`、`snakecase`、`quote_meta`、`urlencode`、`urldecode`、`htmlspecialchars`、`htmlspecialchars_decode`、`strip_tags`
  - バイト列: `bin2hex`、`base64encode`、`base64decode`、`utf8`
- **実装**: `Aloe2WasmLib/AloeWasmCompiler.StandardFilters.cs`。
  - 標準 filter も実行文脈です。実行の順番が来るたびに、VM の `RunStringTransformFilterQuantum` 系と同じ1歩（値1つの変換、または出力1つ）を実行します。その後、VM と同じく実行待ち行列の最後へ戻るか、待ちます。
  - 大文字・小文字の変換、空白（`char.IsWhiteSpace`）、`Regex.Escape` は、コンパイラの .NET 実行環境から作った表を data segment に置いて引きます。
    - 調べた結果、.NET の Invariant の変換はコードポイントごとに独立しています（前後の文字に左右されません）。変換で UTF-16 の長さは変わりません。
  - Base64 の復号と UTF-8 の厳密な復号は、.NET と同じ規則で実装しました。それぞれ40万件の無作為な入力で .NET と一致することを確かめています。
  - 誤りは VM と同じメッセージの VmException です。filter の文脈の中で起きるので、VM では実行の失敗、直接WASM では trap です（利用者の filter と同じ）。
- **試験**: `WasmPipeTests`。標準 filter 3件で VM と出力・順序が同じことを、誤りの入力3件で VM の失敗と WASM の trap を確かめます。
- **後の段階に残すもの（直接WASMではコンパイルエラー）**:
  - `html_entity_decode`（`WebUtility.HtmlDecode` の実体参照の表と規則が要ります）
  - ハッシュ（sha1、sha256、md4、crc32）、AES、JSON、CSV、parse_str、number_format
  - sort・shuffle、zip・tar、条件・switch・while・map の段
  - `pipe<Result<T>>` と Result filter、コレクションの pipe、Task との併用
- **注意**: 大文字・小文字の表はコンパイルした .NET の版の Unicode に従います。VM を別の .NET の版で動かすと、新しく追加された文字で結果が違うことがあります。

### 第3段（2026-12-15、実装・検証済み、a569bbe）

- **範囲**: 決定の3の第3段のすべてです。
  - 条件・switch・while・map の段: `Aloe2WasmLib/AloeWasmCompiler.Stages.cs`。VM は段の schema を要素ごとに解釈しますが、直接WASM は結合した段ごとに型付きのコードを1回だけ作ります。そのため、コンパイラは schema の `.` と `.Field` に値の種類（`"t"`）を書きます（VM は読みません）。実行は標準 filter と同じく、実行の順番ごとに VM の1歩です。
  - `pipe<Result<T>>` と Result filter: `Aloe2WasmLib/AloeWasmCompiler.Results.cs`。Result は記録 [IsOk, Value, Error] に目印の4つ目の要素を足したものです。Err の `Value` と Ok の `Error` は VM と同じ InvalidOperationException です。失敗の素通し、失敗した filter と段の記録は VM の `ForwardResultFailures` と同じ順序です。
  - コレクションの pipe: pipe の値は参照のまま渡すので、配列・List・struct などの pipe は追加の変換なしで動きます。
  - Task との併用: VM は Task の入口（`tick()` の `run()`、Task のメソッド・コンストラクタ）を同期の呼び出しとして実行し、そこで待ちになる pipe の操作を「would block」の VmException にします。直接WASM も Task の入口の前後で同期の深さを増減し、同じ例外にします。
- **試験**: `Test_CompilerLib/WasmPipeStageTests.cs`。VM と出力・順序が同じことを17件（条件・elseif・or・not、switch の文字列と int、while、map の文字列・bool・算術・decimal、float の段、struct のフィールドをまたぐ段、Result の pipe と filter、コレクションの pipe、Task との併用）で、VM の失敗と WASM の trap を5件（map の0除算・桁あふれ、Err の Value、tick() の中での書き込み・読み取りの待ち）で確かめます。
- **引き継ぎ**: 第3段は別の作業者が書き始め、2026-12-15 に Claude Code が引き継いで、試験・Task との併用・文書を仕上げました。

### 第4段（2026-12-16、実装・検証済み、5b1f939）

- **範囲**: 表や規則が要る標準 filter です。`html_entity_decode`、`number_format`、`csvenode`、`csvdecode`、`parse_str`、`json`、`sort`（-32・-35・-36・-38・-40・-43 のすべての変種）。
- **共通の考え方**: filter の中で捕まらなかった誤りは、VM では実行の失敗、直接WASM では trap で、メッセージは外から見えません。そのため、VM が受け付ける入力では同じ結果を返し、VM が受け付けない入力では必ず trap することを一致の基準にしました。
- **実装**:
  - `html_entity_decode`（`AloeWasmCompiler.StandardFilters.cs`）: `WebUtility.HtmlDecode` と同じ規則です。名前付き文字参照253件の表は、コンパイラの .NET（`WebUtility.HtmlEntities`）から読みます。数値参照は .NET の `uint.TryParse` の規則（前後の空白、符号、末尾の NUL）とサロゲートの除外に合わせました。
  - `sort`（`AloeWasmCompiler.Sort.cs`）: 6つの変種を1つの文脈（関数 -32）にまとめ、コンパイル時にキーの種類・降順・struct のフィールドを記述子にします。VM と同じく入力が閉じるまで集め、安定なマージソート（LINQ の OrderBy・OrderByDescending と同じ順）で並べ、1回に1つ書きます。int は int32 の範囲、float は有限であることを VM と同じく確かめます。
  - `csvenode`・`csvdecode`・`parse_str`・`json`（`AloeWasmCompiler.TableFilters.cs`）: VM の `EncodeCsvRecord`・`DecodeCsvRecord`・`ParseQueryString`・`DecodeJsonStruct` と同じ結果です。parse_str の map はコレクションの表現（13c）で作り、キーは最初の位置・値は最後の値です。json は System.Text.Json が受け付ける文書のうち、struct のフィールドに合うもの（int・bool・string の平らなオブジェクト）だけを受け付けます。入れ子の値はどれもフィールドに合わないので、深さの上限は結果に影響しません。
  - `number_format`（`AloeWasmCompiler.NumberFormat.cs`）: 不変カルチャの `decimal.ToString(format)` です。decimal を .NET の NumberBuffer（数字・桁位置・符号）にし、RoundNumber、標準書式 C・E・F・G・N・P・R、カスタム書式（NumberToStringFormat）の手順をそのまま移しました。書式は定数なので、標準書式の文字と精度、カスタム書式の区切りごとの解析はコンパイル時に済ませます。.NET が受け付けない書式は、VM と同じく値ごとに失敗します。先に C# で同じ手順を書き、.NET と 178,770 組の値・書式で比べて一致を確かめてから WASM にしました。
- **試験**: `Test_CompilerLib/WasmTableFilterTests.cs`。html_entity_decode（固定の境界と無作為な入力300件）、sort（要素の種類ごとの昇順・降順、struct のキー7種の昇順・降順、容量のある pipe の連結）、CSV・parse_str・json（無作為な入力を VM で受け付けるものと受け付けないものに分け、前者は VM と出力が同じこと、後者は VM の失敗と WASM の trap）、number_format（固定の書式50件と無作為なカスタム書式100件、それぞれ25の値。受け付けない書式4件は trap）。
- **既知の差（第4段とは別）**: 直接WASMの `print` は float の -0.0 を「0」と書きます（VM は「-0」）。

### 第5段（2026-12-16、実装・検証済み、W16 完了）

- **範囲**: ハッシュの標準 filter `sha256`（-21）、`sha1`（-24）、`md4`（-31）、`crc32`（-42）。これで決定の3の W16 の範囲はすべて実装済みです。
- **実装**: `Aloe2WasmLib/AloeWasmCompiler.Hashes.cs`。
  - 入力の読み方は VM と同じです。sha1・sha256 は1回の実行で最大4096バイト（VM の `IncrementalHash` の入力バッファ）、crc32 はたまっているバイトをすべて、md4 は1回に1バイトを読みます。そのため、ほかの文脈との実行の順番も VM と一致します。
  - バイトは入力が閉じるまで文脈にため、閉じた時に一度にハッシュします。結果のバイト列は VM と同じく1回に1バイト書きます。
  - SHA-256・SHA-1 は FIPS 180-4、MD4 は RFC 1320（VM の `Md4HashState` と同じ手順）、CRC-32 は VM と同じ反転多項式 0xEDB88320 で、結果は上位バイトから書きます。
- **試験**: `Test_CompilerLib/WasmTableFilterTests.cs` の `HashMatchesTheVm`。4種それぞれで長さ0・1・3・55・56・63・64バイト（パディングの境界）、4396バイト（4096バイトのバッファをまたぐ）、容量4の pipe、4種の連結の、合わせて37件で VM と出力が同じことを確かめます。`shuffle` が直接WASMでコンパイルエラーのままであることも確かめます。
