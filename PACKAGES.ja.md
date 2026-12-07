# パッケージ一覧

[English](PACKAGES.md) | [日本語](PACKAGES.ja.md)

この文書にはNuGetの直接参照を記録します。プロジェクト間参照はソース依存関係のため一覧に含めません。厳密なパッケージバージョンの正本は`Directory.Packages.props`、参照とメタデータの正本は各プロジェクトファイルです。2026-10-20に解決済みバージョンを変更せず中央管理へ移行し、Solutionと別管理のWiXでlocked restore・オンライン依存監査が成功しました。

## 直接参照パッケージ

| パッケージ | バージョン | 参照プロジェクト | 用途・メタデータ |
| :--- | :--- | :--- | :--- |
| `Microsoft.AspNetCore.Components.WebAssembly` | `10.0.13` | `AloeRepl.Wasm` | Blazor WebAssemblyの実行・ビルド統合。 |
| `Microsoft.AspNetCore.Components.WebAssembly.DevServer` | `10.0.13` | `AloeRepl.Wasm` | ローカル開発サーバー。`PrivateAssets="all"`。 |
| `coverlet.collector` | `6.0.4` | `Test_CompilerLib` | テストカバレッジ収集。テストプロジェクト内でのみ使用。 |
| `Microsoft.NET.Test.Sdk` | `18.0.1` | `Test_CompilerLib` | .NETテスト実行基盤。 |
| `NUnit` | `4.4.0` | `Test_CompilerLib` | 単体テストフレームワーク。 |
| `NUnit.Analyzers` | `4.11.2` | `Test_CompilerLib` | NUnit診断。テストプロジェクト内でのみ使用。 |
| `NUnit3TestAdapter` | `5.2.0` | `Test_CompilerLib` | NUnit用VSTestアダプター。 |
| `WixToolset.Util.wixext` | `7.0.0` | `Installer/Aloe.Installer.wixproj` | WiXユーティリティ拡張。更新後はMSI成果物を再検証します。 |

## 組み込み用パッケージ

コンパイラとVMを組み込むアプリケーションのために、NuGetパッケージも作成します（[決定0085](Documents/decisions/0085-native-static-methods-and-embedding-vm.md)）。

| パッケージ | 内容 | 備考 |
| :--- | :--- | :--- |
| `Aloe.CommonLib` | バイトコードのモジュール形式、値、例外 | アセンブリ `Aloe.CommonLib.dll` |
| `Aloe.CompilerLib` | コンパイラ（`AloeCompiler.Compile`） | アセンブリ名は `CompilerLib.dll` のまま |
| `Aloe.RuntimeLib` | VMと組み込みAPI（`AloeVm`、`AloeHost`、`AloeExternRegistry`） | アセンブリ `Aloe.RuntimeLib.dll` |

- **対象とライセンス**: `net8.0` と `net10.0`、MIT（`PackageLicenseExpression`）。共通の情報は `EmbeddingPackage.props` にあります。
- **受け渡し**: nuget.org には公開しません。`./scripts/Pack-EmbeddingPackages.ps1 -Version <版>` で `.local/nuget` に作成し、`SHA256SUMS-<版>.txt` と `PACKAGE-INFO-<版>.txt`（commit の完全なハッシュ、対象、ライセンス）を添えます。ホストはフォルダーを写し、SHA-256 を確かめ、`Aloe.*` を `packageSourceMapping` でそのフォルダーに限定して復元します。
- **commit 済みのソースだけ**: 作成スクリプトは、未コミットの変更がある作業ツリーでは作成しません。渡す版は必ず1つの commit に対応し、その commit は各 `.nuspec` にも記録されます。`-AllowDirty` は手元の試験用で、`PACKAGE-INFO` にその旨が書かれます。
- **確認**: `./scripts/Test-EmbeddingPackages.ps1 -Version <版>` は、ハッシュを確かめ、リポジトリの外の空のフォルダーへ、他と分けたパッケージキャッシュで復元し、`scripts/embedding-consumer` を両方の対象でビルド・実行します（extern static method、`AloeHost`、`update(dt)` 120回、`HostException`、`AloeScriptException`）。
- **版**: `0.<minor>.<patch>-embed.<n>`。同じ版を作り直すことはしません。情報だけの変更でも新しい版にします。ホストは版を完全に固定します（`[x]`）。
- **互換性**: 1.0 までは、版の間の互換性を約束しません。1つの版の公開API・バイトコード形式・言語の動作は変わりません。ホストは、実行する版と同じ版でAloeのソースをコンパイルします。別の版で作ったバイトコードには対応しません。新しい版を渡すときは、ホストに影響する変更（公開API、バイトコード、言語の動作、extern の結び付け規則）を一覧にして知らせます。
- **制限**: VMは、悪意のあるコードを隔離する境界ではありません（`SECURITY.ja.md`）。`AloeHost.Call` は `tick()` を呼びません。static フィールドに入れられるのは数値・`bool`・`string`・enum だけで、呼び出しの間でオブジェクトを保持できません。

## 更新ルール

- 直接参照の追加・削除、バージョンまたはメタデータの変更と同じ作業で、この一覧も更新します。
- `ProjectReference` などのプロジェクト間参照は第三者パッケージではなく、各`.csproj`を正本とします。
- パッケージソースと認証情報は実行中のNuGet設定に委ねます。この文書には認証情報や端末固有のソース設定を保存しません。
- 採用済みの[設計判断0022](Documents/decisions/0022-package-and-dependency-management.md)に従い、厳密な中央バージョン指定、推移的依存のpinning無効、テスト・Browser REPL・インストーラーの`packages.lock.json`のバージョン管理を行います。WiX SDKの版はプロジェクト宣言に残します。
- CI・リリースの依存検証には`./scripts/Test-Dependencies.ps1`を実行します。SolutionとWiXを別々にlocked restore・オンライン監査し、JSON結果を`.local/dependency-audit`へ保存します。監査ソース取得失敗とHigh/Critical検出は失敗扱いです。Moderateはリリース前に対応判断を記録し、Lowは保守時に確認します。
- .NET保守更新時および最低四半期ごとに更新を確認します。中央バージョンとlock fileを同時更新し、ビルド・テスト・影響するホストとMSIを検証します。CIプロバイダーへの接続と自動更新サービスは担当決定後に導入します。
- Browserプロジェクトは`RuntimeFrameworkVersion=10.0.13`を宣言し、通常のlocked restoreとRelease publishのSDK依存を一致させます。暗黙のASP.NET内部assets、ILLink tasks、WebAssembly packは10.0.13でlockします。インストール済みEmscripten workload toolsの版とは別です。

