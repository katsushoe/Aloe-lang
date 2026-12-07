# 0085 .NET-implemented static methods, packages that declare them, and an embedding VM

Status: Accepted (all four recommended options)
Date: 2026-12-06 JST
Adopted: 2026-12-06 JST, user answers「extern static method (推奨)」「読み込み時にエラー (推奨)」「mainを初期化として1回 (推奨)」「ローカルNuGet＋ハッシュ (推奨)」
Source: CR-2026-12-05-neon-native-library-and-frame-driven-vm（Neon_SDK、実行責任タスク aloe-lang-neon-native-library-20261205）
Related: 0045・0069（static メソッドと static 状態）、0067（ホストAPIは static 同期メソッド）、0058（パッケージと internal）、0071（`.aloepkg`）、0083・0084（lock モデルへの移行）
Implementation status: Implemented 2026-12-07 JST (uncommitted). Syscall 86 HostCall; `AloeExternRegistry`, `AloeHost`, `AloeScriptException`, `HostException`; `scripts/Pack-EmbeddingPackages.ps1`. Product acceptance: `.local/extern-host-20261206/acceptance.json`. Notes: namespace names are lowercase (decision 0058), so the binding name is `neon.Input.isDown`; only extern methods the program calls need an implementation; the CompilerLib package id is `Aloe.CompilerLib` (the assembly stays `CompilerLib.dll`).
Rubric: none (outside rubric v2). W14（直接WASMのホスト import）と設計を共有します。

## 問題

Neon_SDK は、状態遷移図を Aloe のソースへ変換して実行する方式へ移ります。Neon ライブラリの大半は Aloe のクラスと static メソッドで書けますが、キー入力・音・描画・フレーム時間は .NET 側でしか実装できません。依頼は次の4点です（Neon 専用ではなく、Aloe の一般機能として）。

1. 本体を .NET で実装する static メソッドを、ライブラリのクラスで宣言できること（int・float・bool・string・enum、型検査あり、組み込み側が許可したものだけ、決定0067の同期実行と例外）。
2. その宣言を Aloe のソースと一緒にパッケージとして配布し、Aloe のツールだけでコンパイルできること。
3. 組み込み側が1つの VM を保持し、毎フレーム引数付きで関数を呼び、戻り値か例外を受け取れること。オブジェクトと static 状態はフレームをまたいで残ること。
4. Neon が固定して使える、ハッシュ付きのビルド。

## 調査結果（2026-12-06、develop 39784c1）

- ホストの機能は、`AloeHostCapability`（ConsoleInput・Timer）で許可を制御する組み込みの syscall だけです。組み込み側が自前のメソッドを足す宣言・登録の仕組みはありません。`AloeVm.RegisterSyscall(EnumSyscall, Action<AloeVm>)` は既存の syscall 番号の実装を差し替えるだけです。
- VM の公開APIは `RunFromEntryPoint()` と、REPL が使う `RunFromEntryPoint(ip, locals, preserveRuntimeState: true)` です。後者は実行の状態を残したまま続けて実行できますが、関数を名前で指定して引数を渡し、戻り値を受け取るAPIはありません。
- コンパイル済みの `Module` は関数の表（名前・引数の数）を持っています。名前から関数を探すことはできます。
- パッケージ（決定0071）は `package.abc` と `package.meta.json`（`exports.types`・`functions`・`methods`）を ZIP にした `.aloepkg` です。ソースのパッケージルート（決定0058）もあります。
- プログラムには `main` がちょうど1つ必要です。
- CallBuffer は段階5（決定0083）まで残ります。async メソッドの呼び出しは `tick()` で処理されます。

## 提案（推奨案）

### A. .NET 実装の static メソッドの宣言

1. **構文**：クラスの中に、本体のない `extern static method` を書きます。`extern` を予約語にします。

   ```aloe
   namespace neon;
   class Input {
       extern static method isDown(key: Key): bool;
       extern static method mouseX(): float;
   }
   ```

   - 呼び出す側からは、Aloe で書いた static 同期メソッド（決定0045）と区別がつきません。
   - `extern` は static 同期メソッドだけに付けられます。インスタンスメソッド・async・property・field への `extern` はエラーです。
   - 1つのクラスに、普通の static メソッドと `extern` メソッドを混ぜて書けます。
2. **型**：引数と戻り値に使える型は int・float・bool・string・enum と、戻り値の void です。enum は .NET 側には int として渡します。ほかの型（decimal・byte・char・配列・オブジェクト・struct）は後の決定で追加し、今はエラーにします。
3. **結び付け**：実装は「名前空間付きのクラス名.メソッド名」（例 `neon.Input.isDown`。名前空間は小文字です）で結び付けます。組み込み側は VM を作るときに名前と .NET のデリゲートを登録します。
4. **許可**：登録したものだけが使えます。VM はモジュールを読み込むとき、参照している `extern` メソッドがすべて登録済みかを確かめ、足りなければ実行前に、足りない名前を並べたエラーにします。
5. **呼び出しと例外**：決定0067のとおり、呼び出した場所で同期に実行します。.NET 側の例外は `HostException`（Message に元の型と内容）として呼び出し元の try/catch で捕まえられます。同時に呼ばれても安全かどうかは実装側の性質です（決定0067の5）。
6. **VM の形**：syscall を1つ末尾に追加し（`HostCall`、引数は定数表の名前）、AloeBC の形式は変えません。

### B. パッケージ

7. `extern` の宣言はソースにそのまま書き、パッケージのソース・`package.abc`・`package.meta.json` の `exports.methods`（`"extern": true` を追加）に入ります。Aloe のツールだけで、実装なしにコンパイル・`aloe pack` ができます。
8. 実装の .NET アセンブリはパッケージに入れません。組み込み側（Neon）がアプリケーションと一緒に配布し、A-3 の登録を行います。

### C. 組み込み用の VM

9. 新しい公開クラス `AloeHost`（仮称）を設けます。
   - `AloeHost.Load(module, settings, externs)`：VM を作り、`extern` を確かめ、`main` を1回実行します（初期化）。`main` の戻り値は `InitResult` で受け取れます。
   - `host.Call("update", AloeValue.FromFloat(dt))`：トップレベルの関数（または public static 同期メソッド `Class.method`）を名前で呼び、戻り値を返します。例外は `AloeScriptException`（Aloe の例外の型名と Message）として投げます。
   - オブジェクトと static 状態は呼び出しの間ずっと残ります。
   - `Call` の中で `tick()` を自動では呼びません。async メソッドを使う場合は、呼ばれた関数の中で `tick()` を呼びます（CallBuffer がなくなる段階5で見直します）。
   - 1つの `AloeHost` への `Call` は同時に呼べません（前の呼び出しが終わるまで待たずにエラー）。
10. 直接WASMは本決定の範囲外です。`extern` を含むソースは直接WASMでエラーにし、WASM の import との対応は W14 で決めます。（2026-12-07 追記: 決定0086で、直接WASMでは `aloe_extern` の import にしました。）

### D. 組み込み側向けのビルド

11. Release ビルドの `Aloe.CommonLib`・`Aloe.CompilerLib`・`Aloe.RuntimeLib` を、版付きの NuGet パッケージ（`.nupkg`）としてローカルのフォルダーへ出力し、各ファイルの SHA-256 の一覧を添えます。場所・版・ハッシュは Itoguruma で Neon_SDK へ通知します。（2026-12-07 追記: CR-2026-10-19 の完了条件に合わせ、パッケージにライセンス等の情報を付け、未コミットの作業ツリーからは作成しないようにし、空のフォルダーでの復元・実行を確かめる `scripts/Test-EmbeddingPackages.ps1` を加えました。版と互換性の方針は `PACKAGES.md` の「Embedding packages」にあります。）

## ユーザーの判断（2026-12-06 採用）

1. 宣言の構文：`extern static method` を採用。
2. 未登録の実装：読み込み時にエラーを採用。
3. 毎フレーム呼ぶAPI：`main` を初期化として1回実行し、名前で関数を呼ぶ方式を採用。
4. 組み込み側向けのビルド：ローカルの NuGet パッケージと SHA-256 の一覧を採用。

### 検討した選択肢

1. 宣言の構文（A-1）：`extern static method`（推奨）／属性 `@host("名前")` を付けた static メソッド／`native` キーワード。
2. 実装が登録されていないとき（A-4）：読み込み時にエラー（推奨）／呼び出した時点で例外。
3. 毎フレーム呼ぶAPI（C-9）：`main` を初期化として1回実行し、名前で関数を呼ぶ（推奨）／`main` を必須にせず、初期化も名前で呼ぶ。
4. 組み込み側向けのビルドの形（D-11）：ローカルの NuGet パッケージとハッシュ一覧（推奨）／DLL を ZIP にしたものとハッシュ。

## 受入テスト（採用後に実装する時）

`extern` の宣言と型検査（使えない型・インスタンスメソッド・async へのエラー）、登録済み実装の呼び出しと戻り値、未登録の検出、.NET 側の例外を Aloe の try/catch で捕まえる、パッケージ（ソースルートと `.aloepkg`）からの `import` とコンパイル、`AloeHost` で `update(dt)` を複数回呼んで static 状態とオブジェクトが残る、`Call` の例外、直接WASMのエラー、AloeBC の往復、英日の言語・標準ライブラリ・VM・パッケージ仕様の更新、組み込み側向けビルドのハッシュ。
