# Aloe 標準ライブラリ仕様書（ドラフト、日本語版）

edit-version: 10\
edit-date: 2026-12-30T05:00:36+09:00

Draft • Japanese • Core System / Log / Globals

## Chapters

- [0. 概要](#ch0)
- [1. 名前空間と import ルール](#ch1)
- [2. 命名規則（関数 / 定数）](#ch2)
- [3. グローバル定数（aloe）](#ch3)
- [4. aloe.system（システム関数）](#ch4)
- [5. aloe.log（ログレベル / ログ関数）](#ch5)
- [6. エラーハンドラと LogLevel の扱い](#ch6)
- [7. Aloe Runtime Object / Tick Integration](#ch7)

> この文書は Aloe 言語仕様書の上に構築される **標準ライブラリ（StdLib）のコア部分** のドラフトである。\
> 現時点では次の 3 つのコンポーネントにフォーカスする：

- `aloe` 名前空間に属する **グローバル定数**
- `aloe.system` 名前空間に属する **システム関数群**（print / exit / エラーハンドラなど）
- `aloe.log` 名前空間に属する **ログレベル定数とログ関数**

> 今後、ファイル I/O やコレクション操作などのライブラリを別章として追加する予定だが、本稿では扱わない。

---

<a id="ch0"></a>

## 0. 概要

Aloe 標準ライブラリは、言語仕様書に定義された構文・型システム・例外体系の上に、実用的なアプリケーションを構築するための共通機能を提供する。\
本仕様書では、Aloe の実行環境に強く依存する次の要素を定義する：

- コンパイル時・実行時の環境情報にアクセスするための **グローバル定数**
- 標準出力・標準エラー・プロセス終了などを扱う **システム関数**
- ログレベル定数およびログ出力 API と、それに紐づく **グローバルエラーハンドラ**

---

<a id="ch1"></a>

## 1. 名前空間と import ルール

### 1.1 コア名前空間

- `aloe`
  - バージョンやターゲット情報など、Aloe 全体に関わる **グローバル定数** を定義する。
  - 特別扱いされる名前空間であり、**import なし** で全ての定数を参照できる。
- `aloe.system`
  - 標準出力・標準エラー・プロセス終了・エラーハンドラ等の **システム関数**を定義する。
  - この名前空間も **import なし** で利用できる。
- `aloe.log`
  - ログレベルを表す `bitfield enum LogLevel` と、ログ出力関数群を提供する。
  - `aloe`, `aloe.system` と異なり、**明示的な import が必要** である。

### 1.2 import の例

```
import aloe.log.LogLevel;
import aloe.log.log;
import aloe.log.log_ex;


function main(args: string[]): int {
    log(LogLevel.Info, "Application started");
    return 0;
}
```

---

<a id="ch2"></a>

## 2. 命名規則（関数 / 定数）

### 2.1 システム関数 / ライブラリ関数

標準ライブラリが提供する **関数** の名前は、次の規則に従う：

- 形式：**ローワースネークケース（`lower_snake_case`）**
- 例：
  - `print`
  - `println`
  - `echo`
  - `exit`
  - `set_error_handler`
  - `clear_error_handler`
  - `log`
  - `log_ex`

### 2.2 グローバル定数 / マジック定数

Aloe 標準ライブラリが提供する **グローバル定数** および **マジック定数** は、すべて次の規則に従う：

- 形式：**アッパースネークケース（`UPPER_SNAKE_CASE`）**
- 例：
  - `ALOE_VERSION`, `ALOE_MAJOR_VERSION`
  - `ALOE_TARGET`, `ALOE_OS`, `ALOE_DEBUG`
  - `ALOE_INT_MIN`, `ALOE_INT_MAX`
  - `ALOE_BINDIR`, `ALOE_PLUGINDIR`
  - `__FILE__`, `__LINE__`, `__FUNCTION__`

---

<a id="ch3"></a>

## 3. グローバル定数（`aloe` 名前空間）

決定0060（実装済み）：コンパイル時の定数（コンパイラーの版、コンパイル設定による `ALOE_DEBUG`、int32とbinary32の範囲、`ALOE_EOL` = " "、位置の定数）は値として埋め込みます。`ALOE_OS`、`ALOE_TARGET`、`ALOE_BINDIR`、`ALOE_PLUGINDIR`、`ALOE_DIR_SEPARATOR`、`ALOE_MAX_PATHLEN` は実行時に実行中のVMから取得します（ブラウザーではtargetが"wasm"、パス系は空、MAX_PATHLENは0）。`__FILE__` はソースのルートからの論理パスで区切りは常に"/"です（ファイルがない場合は `<stdin>` または `<repl>`）。絶対パスは埋め込みません。`__FUNCTION__`、`__METHOD__`、`__CLASS__` は対応する宣言の外ではコンパイルエラー、`__TRAIT__` はtraitの実装まで使用できません。`ALOE_` で始まる名前と `__名前__` の形の名前は予約されています。

ここで定義する定数はすべて `aloe` 名前空間に属するが、特別に **import なしで参照可能** とする。

### 3.1 バージョン / ビルド情報

```
namespace aloe {
    const ALOE_VERSION:         string;
    const ALOE_MAJOR_VERSION:   int;
    const ALOE_MINOR_VERSION:   int;
    const ALOE_RELEASE_VERSION: int;


    const ALOE_TARGET: string;
    const ALOE_OS:     string;


    const ALOE_DEBUG: bool;
}
```

- `ALOE_VERSION`
  - Aloe のフルバージョン文字列（例：`"5.2.7-extra"`）。
- `ALOE_MAJOR_VERSION`
  - メジャーバージョン（例：`"5.2.7-extra"` → `5`）。
- `ALOE_MINOR_VERSION`
  - マイナーバージョン（例：`"5.2.7-extra"` → `2`）。
- `ALOE_RELEASE_VERSION`
  - リリース（パッチ）番号（例：`"5.2.7-extra"` → `7`）。
- `ALOE_TARGET`
  - ビルド時ターゲット（例：`"x86"`, `"x64"`, `"arm"`, `"wasm"`）。
- `ALOE_OS`
  - ビルド時 OS ファミリー。
  - 値は次のいずれか：
    - `"Windows"`, `"BSD"`, `"Darwin"`, `"Solaris"`, `"Linux"`, `"Unknown"`
- `ALOE_DEBUG`
  - デバッグビルド時のみ `true`、それ以外（リリースビルド等）は `false`。
  - 値はコンパイル時に確定し、実行時には変化しない。

### 3.2 数値レンジ

```
namespace aloe {
    const ALOE_INT_MIN:   int;
    const ALOE_INT_MAX:   int;
    const ALOE_FLOAT_MIN: float;
    const ALOE_FLOAT_MAX: float;
}
```

- `ALOE_INT_MIN` / `ALOE_INT_MAX`
  - Aloe における `int` 型が取りうる最小値 / 最大値。
  - ビット幅は VM 実装依存だが、常にその実装の「安全な範囲」を表す。
- `ALOE_FLOAT_MIN`
  - `float` 型の **最小正の正規化値**（0 より大きい最小の有限値）。
- `ALOE_FLOAT_MAX`
  - `float` 型の **最大有限値**（Infinity は含まない）。

### 3.3 パス・ディレクトリ・改行

```
namespace aloe {
    const ALOE_BINDIR:        string;
    const ALOE_PLUGINDIR:     string;
    const ALOE_MAX_PATHLEN:   int;
    const ALOE_DIR_SEPARATOR: string;
    const ALOE_EOL:           string;
}
```

- `ALOE_BINDIR`
  - Aloe バイナリ（実行ファイル／ホストランタイム）が存在するディレクトリのパス。
  - 実装上は絶対パスであることが推奨される。
- `ALOE_PLUGINDIR`
  - 拡張プラグイン（フィルタ／アノテーションなど）がインストールされているディレクトリのパス。
- `ALOE_MAX_PATHLEN`
  - Aloe 標準ライブラリがサポートするパス文字列の最大文字数。
  - この値を超えるパスをファイル API に渡した場合の扱いは標準ライブラリ仕様で定義される。
- `ALOE_DIR_SEPARATOR`
  - OS 依存のパス区切り文字を表す 1 文字の文字列。
  - Windows 系では `"\"`、Unix 系（Linux / BSD / Darwin 等）では `"/"` を想定。
- `ALOE_EOL`
  - 論理的な改行文字列。
  - デフォルト実装では `"\n"` を用いる。

### 3.4 マジック定数（位置・コンテキスト）

```
namespace aloe {
    const __FILE__:     string;
    const __DIR__:      string;
    const __LINE__:     int;
    const __FUNCTION__: string;
    const __METHOD__:   string;
    const __CLASS__:    string;
    const __TRAIT__:    string;
}
```

- `__FILE__`
  - 現在のソースファイルの論理パス。
- `__DIR__`
  - `__FILE__` のディレクトリ部分。
  - 親ディレクトリを持たない場合は `"."` を用いる。
- `__LINE__`
  - 現在の行番号（1 始まり）。
- `__FUNCTION__`
  - 現在の関数／メソッドの単純名。
- `__METHOD__`
  - 現在のメソッドの完全名（例：`"Aloe.Sample.App.Run"`）。
- `__CLASS__`
  - 現在の class / struct / enum の完全名。
  - 該当する宣言の内部でのみ定義される。
- `__TRAIT__`
  - 現在の trait の完全名。
  - trait 宣言の内部でのみ定義される。

---

<a id="ch4"></a>

## 4. `aloe.system`（システム関数）

`aloe.system` は、標準出力・プロセス終了・エラーハンドラなど、実行環境に密接に関係するシステム関数を提供する。\
他の名前空間と異なり、**import なしで全ての関数にアクセスできる。**

### 4.1 標準出力

```
namespace aloe.system {
    function print(message: string): void;
    function println(message: string): void;
    function echo(message: string): void;
}
```

- `print(message: string)`
  - `message` を標準出力に出力する。
  - 出力の最後に改行は付加しない。
- `println(message: string)`
  - `message` を標準出力に出力し、その後に `ALOE_EOL` を出力する。
- `echo(message: string)`
  - `print` と等価であり、改行なしで文字列を出力する。

### 4.2 プロセス終了

```
namespace aloe.system {
    function exit(): void;
    function exit(code: int): void;
}
```

- `exit()`
  - プロセスを終了する。
  - 戻り値（終了コード）は `0` とみなされる。
- `exit(code: int)`
  - プロセスを終了し、指定された `code` を終了コードとして返す。

決定0076（実装済み）：

- 呼べるのは `main` と、mainから同期的に呼ばれた自由関数（Tickの外）だけです。classのメソッド内はコンパイルエラー、Object・Taskのコード、フィルター、Tickの処理中、エラーハンドラからの呼び出しはVMエラーです。
- `exit` は例外ではなく、`catch` で捕捉できず、`finally` も実行しません。VMはその場で停止します。
- 待機中のパイプ・フィルターは破棄し、デッドロックとして扱いません。標準出力・標準エラー出力はflushします。`set_error_handler` は呼ばれません。
- 終了コードはそのまま使います（int32、範囲検査なし）。`aloec run` と `aloevm` は、`exit` が呼ばれればそのコードを、呼ばれなければ `main` の戻り値を返します。実行時エラーは1です。
- REPLでは、その入力の実行を止めて `exit code N` を表示し、セッションを `:reset` と同じ状態に初期化します。REPL自体は終了しません。
- importは不要です。利用者が同名の関数 `exit` を宣言した場合は利用者の宣言が優先され、その場合 `aloe.system.exit` は他の `aloe.system` の名前と同じくコンパイルエラー（宣言に隠される）です。直接WASMではホストの import `aloe.exit` を呼びます（決定0086）。

### 4.3 数値の変換

```
namespace aloe.system {
    function to_int(value): int;         // int, byte, char, float, decimal
    function to_float(value): float;     // int, byte, float, decimal
    function to_byte(value): byte;       // int, byte, char, float, decimal
    function to_char(value): char;       // int, byte, char
    function to_decimal(value): decimal; // int, byte, float, decimal
}
```

決定0080（実装済み）：

- 数値の型を変える方法はこれらの関数だけです。`as` は変換をしないままで、暗黙の変換も追加しません。それ以外の引数の型（bool、string、enum、struct、object など）はコンパイルエラーです。文字列の解析は別の機能とします。
- int・byte・char への変換は0方向へ切り捨てます。`char` はUTF-16のコード単位の値と相互に変換します。float への変換は最も近いbinary32に丸めます（同じ距離なら偶数側）。float の `to_decimal` は、元に戻せる最短の10進表記の値にします（0.1は0.1）。int と byte は正確に変換します。
- 結果が変換先の範囲（int32、0〜255、0〜65535、decimal の範囲）の外になる場合と、0でない値が0に丸められる場合は、実行時に `OverflowException` になります。引数が定数でも同じです。
- import は不要で、同じ名前のユーザー定義関数が優先されます。直接WASMは、decimal を使うものを含むすべての変換を同じ結果で実装します（決定0091）。失敗は同じ `OverflowException` になり、捕捉しなければtrapになります。

---

<a id="ch5"></a>

## 5. `aloe.log`（ログレベル / ログ関数）

`aloe.log` は、ログレベルを表す bitfield enum と、ログ出力用の基本関数を提供する。\
**この名前空間は明示的な import が必要** である。

### 5.1 LogLevel（ログレベル定数）

```
namespace aloe.log {
    bitfield enum LogLevel {
        None  : b(0),


        Fatal : b(1),
        Error : b(2),
        Warn  : b(3),
        Info  : b(4),
        Debug : b(5),
        Trace : b(6),


        All   = Fatal | Error | Warn | Info | Debug | Trace
    }
}
```

- `LogLevel` は `bitfield enum` であり、ビット OR による組み合わせ指定が可能。
- 典型的な用途：
  - ロガー側で「どのレベルまで出力するか」を設定する。
  - エラーハンドラ登録時に「どのレベルのエラーを対象とするか」を指定する。

### 5.2 ログ出力関数

```
namespace aloe.log {
    function log(level: LogLevel, message: string): void;
    function log_ex(level: LogLevel, message: string, ex: Exception): void;
}
```

```
import aloe.log.*;

function main(args: string[]): int {
    log(LogLevel.Warn, "disk low");
    try { save(); } catch (e: Exception) { log_ex(LogLevel.Error, "save failed", e); }
    return 0;
}
// [2026-12-01 10:00:00.000 +09:00] [WARNING] disk low
// [2026-12-01 10:00:00.001 +09:00] [ERROR] save failed (IOException: denied)
```

決定0074。2026-12-01に実装しました。

- どちらもVMのロガーを通して1行を出力します。出力先（コンソール・ファイル）、時刻の付加、絞り込みは `aloevm.json` の `logging`（`enabled`、`consoleEnabled`、`fileEnabled`、`includeTimestamp`、`minimumLevel`）に従います。新しい設定項目は追加しません。
- レベルの表示: `Fatal` → FATAL、`Error` → ERROR、`Warn` → WARNING、`Info` → INFO、`Debug` → DEBUG、`Trace` → TRACE。VMの `minimumLevel` に `Trace`（Debugより下）と `Fatal`（Errorより上）を追加しました。既定の `minimumLevel` はDebugのままなので、Traceは既定では出力されません。
- `log_ex` は例外の `(TypeName: Message)` を末尾に付けます。`ex` は例外の値（組み込み・宣言された例外型、または `ExceptionInfo`）です。
- `level` は1つのレベルだけを持つ値でなければなりません。複数のビットを持つ値（`All` を含む）や `None` は実行時のVMエラーです。
- 引数の型はコンパイル時に検査します。どちらも値を返さない文です。importするか完全修飾名を使います（決定0058）。同名の利用者の関数は、importした関数より優先されます。
- Tick中のObject・Taskのコードを含め、どこからでも呼べます。`set_error_handler` で登録したハンドラーは呼ばれません。

---

<a id="ch6"></a>

## 6. エラーハンドラと LogLevel の扱い

決定0066。2026-12-01に実装しました。`set_error_handler` は**報告専用の最終ハンドラー**を登録します。プログラムを終わらせる失敗の報告を受けますが、終了を止めたり処理を続行させたりはできません。

- その場で処理する: `try`/`catch`。クラス内の `on error` と `CallBuffer.onError` は決定0088で削除しました。
- 最後に報告を受ける: `set_error_handler`（本章）。

### 6.1 エラーハンドラ登録 API

```
import aloe.log.LogLevel;

function onFatal(level: LogLevel, message: string, ex: ExceptionInfo): void {
    print(ex.TypeName);
    print(message);
}

function main(args: string[]): int {
    set_error_handler(onFatal, LogLevel.Error | LogLevel.Fatal);
    // ...
    clear_error_handler();
    return 0;
}
```

- `set_error_handler(handler[, levels])` と `clear_error_handler()` は `aloe.system` にあり、importは不要です。`LogLevel` は `aloe.log` にあり、importするか完全修飾名 `aloe.log.LogLevel` を使います（決定0058）。
- `handler` は、シグネチャが `(level: LogLevel, message: string, ex: ExceptionInfo): void` の自由関数の名前です。一般的な関数値は導入しません。それ以外の引数はコンパイルエラーです。
- `levels` は `LogLevel` の値（レベルのビットOR）で、省略時は `LogLevel.All` です。それ以外の型はコンパイルエラーです。
- 最後に登録したものが有効です。`clear_error_handler()` は登録を解除し、VMの既定の動作に戻します。
- 設定・解除できるのはObjectの外のコード（`main` と自由関数）だけです。classのメソッド・コンストラクター・Taskの中ではコンパイルエラー、`tick()` がTaskのエントリを実行している間はVMエラーです。

### 6.2 呼ばれる場面

- `main` から例外が抜けたとき（Tick失敗を含む）: `level = LogLevel.Fatal`。
- 実行中のVMの致命的エラー（VM内部エラー等）: `level = LogLevel.Fatal`。
- ハンドラーが戻った後は既定の動作をそのまま続けます。エラーを標準エラーへ出力し、VMは終了コード1で終了します。
- `message` は既定の動作が報告する文字列（送出された例外では `TypeName: Message`）、`ex` は例外の `Message` と `TypeName` です。
- 呼ばれない場面: `try`/`catch` で捕捉された例外（`main` で捕捉したTick失敗を含む）、`aloe.log` の関数の呼び出し、プログラムの通常の終了。
- `levels` に該当のレベルが含まれない場合は呼ばれず、既定の動作だけが行われます。
- ホストAPIのエラーは通常の同期の例外です（決定0067）。`main` から抜けた場合だけハンドラーに届きます。

### 6.3 ハンドラー内のエラーとREPL

- ハンドラーの中で起きた例外は無視します。ハンドラーを再度呼ばず、元のエラーで終了処理を続けます。
- REPLではハンドラーを呼び、その出力をその入力のエラーと一緒に表示します。REPL自体は終了しません。従来どおり、実行時エラーの後はセッションのリセット（`:reset`）が必要です。
- 登録には末尾に追加したsyscall（71）を1つ使います。既存のsyscall番号・opcode・AloeBCコンテナ形式は変更しません。

---

<a id="ch7"></a>

## 7. Aloe Runtime Object / Tick Integration

本章は、標準ライブラリと Aloe Runtime の Object / Tick 実行モデルの境界を定義する。 Object ownership、`lock`、`tick()`、Reference Group の意味論そのものは言語仕様・VM仕様で定義する。

> <a id="stdlib-step5b"></a>決定0088の段階5b（2026-12-08）で、`async`、CallBuffer、Tick Quiescence を削除しました。Host API を含むメソッドは呼んだ場所で実行し、`tick()` は Running の Task の `run()` を1回ずつ呼びます。段階5c（2026-12-08）で Volatile / Committed State と Tick Commit を削除しました。本章は現在の動作を説明します。

### 7.1 Object state access

- 標準ライブラリ / Host API が class Object の状態を公開する場合、外部からの同期取得は public property を使用する。
- 外部からの状態変更要求は public method を使用し、呼んだ場所で実行する。
- public property setter や class member variable の外部直接 Write を標準 API の設計パターンとして使用しない。

### 7.2 tick() の位置付け

- `tick()` は main から VM Tick を同期実行する Runtime intrinsic または専用 statement とする。
- `tick()` は `aloe.system` の通常ライブラリ関数として固定しない。
- return 時には、Running の各 Task の `run()` を1回ずつ呼び終え、Runtime Temporary Root を更新し、到達できない Object を解放し、Reference Graph の更新が完了している。物理 GC の Plan / Sweep / Move / FreeBlock は実行しない。

### 7.3 Host synchronous Query

決定0067により7.3〜7.5を解消します。ホストAPIはstatic同期メソッドで、呼び出した場所でその場で実行されます。Taskの `run()` から呼べばTickの中で、mainから呼べばTickの外で実行されます。例外は通常の同期の例外で、呼び出した場所で捕捉できます。捕捉されなかった例外は呼び出し元へ伝わります。Taskの `run()` から出ると `tick()` の失敗になり、mainではmainの外へ伝わります（決定0088）。ホストAPIの副作用はTickが失敗しても巻き戻されません（`print` と同じ）。避けたい場合は、Tickの中ではObjectの状態だけを変え、`tick()` が戻った後でmainからホストAPIを呼びます。同時に呼ばれた場合の安全性は各ホストAPIの実装の性質で、APIごとに記載し、言語仕様の対象外です。旧7.4の「ホストへの命令をpublic static asyncメソッドとして表す」記述は取り下げます。

Keyboard.isDown / isPressed 等、Host 状態を同期的に問い合わせる static method を提供できる。これらは呼び出した thread 上でその場で値を返す。

- Host は複数の VM を別々の thread で動かすことがある。同時に呼ばれた時の安全性は API ごとに説明する（決定0067）。

### 7.4 Host command

- Audio.play、Network.send、Renderer command 等は static 同期 method として提供でき、呼んだ場所で実行する（決定0067）。

### 7.5 Host side effect と Tick Atomicity

Audio / Network / File / Renderer 等の Host 副作用は、呼んだ場所ですぐに起きる。 `tick()` の終わりまで遅らせず、`tick()` が失敗しても元に戻さない（決定0067）。

### 7.6 Standard Library の責務外

- `lock`、Task の scheduler、`tick()` は AloeVM / Runtime の責務である。
- Reference Counting、Reference Group、Destruction Candidate、Runtime Temporary Reference は VM の寿命管理仕様である。
- 標準ライブラリはこれらの内部構造を public API として露出させない。

### 7.7 現行VMのHost intrinsic

現行VMは `readLine()` と `sleep(ms)` をグローバルな Host intrinsic として公開する。これらは `aloe.system` の通常関数ではなく、import も不要である。

- `readLine(): string` は設定された Host 入力プロバイダー（既定値: `Console.ReadLine`）から1行を同期的に取得する。入力終端でプロバイダーが行を返さない場合は空文字列を返す。
- `sleep(ms: int): void` はミリ秒単位の非負 signed int32 値を受け取り、設定された Host タイマーハンドラー（既定値: `Thread.Sleep`）を呼び出し元のVM thread 上で同期実行する。
- `readLine` は `AloeHostCapability.ConsoleInput`、`sleep` は `AloeHostCapability.Timer` を必要とする。`AloeVmSettings.AllowedHostCapabilities` でアクセスを制御し、既定値は `AloeHostCapability.All` とする。必要な capability が許可されていない場合、Host handler の呼び出し前にVM例外を送出する。
- Browser REPL では Host capability を無効化するため、両 intrinsic は拒否される。[Browser REPL のHost capability決定](../decisions/0019-browser-repl-host-capabilities.md)を参照。
- 直接WASM（決定0097 項目6）では、両 intrinsic は同期のホストの import `aloe.read_line()`・`aloe.sleep(ms)` を呼ぶ。用意するかどうかはホストが決める。言語仕様の直接WASMの実行時の機能の注記を参照。

---

<a id="editor-notes"></a>

## Appendix: 編集ポリシー（仕様書本文ではない）

> **生成 AI 向け編集ポリシー（Aloe 標準ライブラリ仕様書）：**\
> ・この文書は Aloe 言語仕様書 / AloeVM 仕様書と同じ編集ポリシーで運用する。\
> ・日本語版・英語版の内容（章構成・見出し・本文の意味）は常に一致させる。片方だけを勝手に簡略化 / 拡張しない。\
> ・`edit-version` は標準ライブラリ仕様書内で単調増加とし、仕様本文（サンプルを含む）を変更したときだけ +1 する。減らしたり巻き戻したりしない。\
> ・`edit-date` には、編集を反映した「その瞬間の Asia/Tokyo の現在時刻」を ISO 8601 形式で必ず書く。推測や他タイムゾーンの時刻を書いてはいけない。\
> ・関係ない箇所については原則変更禁止。意味が同じでも、変数名やメソッド名、文言を「良かれと思って」書き換えない。\
> ・新しい仕様追加や既存仕様の意味が変わる修正をしたくなった場合は、必ず一度ユーザーに相談し、合意を取ってから反映する。\
> ・直前にユーザーが「正」として提示した全文を常に正本とみなし、その版に対する最小限の差分だけを適用する。\
> ・もし直前の文書が手元で再現できなくなった場合や、どこまでが最新かわからなくなった場合は、編集を続けず、必ずユーザーに確認する。
