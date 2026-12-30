# AloeVM 仕様書

edit-version: 79\
edit-date: 2026-12-30T05:00:36+09:00

（現時点のドラフト。今後変更・拡張される可能性があります。）

## Chapters

- [0. 概要](#vm-ch0)
- [1. 実行モデル](#vm-ch1)
- [2. VM 値モデル](#vm-ch2)
- [3. コールスタックとフレーム](#vm-ch3)
- [4. ヒープとメモリ管理方針](#vm-ch4)
- [5. パイプ / フィルタの表現](#vm-ch5)
- [6. AloeBC バイナリ形式](#vm-ch6)
- [7. 命令セットと WASM 対応](#vm-ch7)
- [8. Object / lock / Tick 実行モデル](#vm-ch8)
- [9. 未決事項・TODO](#vm-ch9)

<a id="vm-ch0"></a>

## 0. 概要

AloeVM は、Aloe 言語の実行用に設計された **スタックベースの仮想マシン** です。\
ここでは以下を定義します：

- 実行モデル（スタックマシン／フレーム構造）
- VM レベルの値モデル（プリミティブ・構造体・クラス・enum・pipe/filter 等）
- ヒープとメモリ管理の方針
- パイプ / フィルタの VM 上での表現
- AloeBC（Aloe バイトコード）バイナリ形式
- WebAssembly（WASM）との対応ポリシー

> AloeVM には 2 つの想定ランタイムがあります：
>
> - C# 実装（.NET 上で動作する VM）
> - WASM ネイティブ実装（aloe2wasm によって直接 WASM にコンパイルされたコード）
>
> 本仕様は主に「C# 実装 VM + AloeBC」の振る舞いを定義し、\
> WASM 側は「命令セットをほぼ 1:1 でマッピングする」「GC は WASM 実行系に任せる」という方針を示します。

<a id="vm-ch1"></a>

## 1. 実行モデル

### 1.1 スタックマシンとしてのモデル

- VM は **オペランドスタック** を中心としたスタックマシンである。
- 算術命令・比較命令などはスタックトップから値を取り出し、結果を再びスタックに積む。
- ローカル変数・引数は **フレーム内ローカル領域** に保持される。

### 1.2 実行単位

- 実行単位は関数 / method invocation であり、同期呼び出しは現在の VMThread 上でその場で実行する。
- ほかの Object の public method の呼び出しを含め、すべての呼び出しは現在の VMThread 上で呼んだ場所ですぐ実行する（決定0088）。
- `main()` は通常 method と異なる Root / Tick Driver である。
- `tick()` は Running の Task の `run()` をソースの順に1回ずつ呼ぶ（決定0088）。
- 各関数は AloeBC 内の関数テーブルに登録され、コードオフセット、ローカル変数数、引数数、例外ハンドラ参照等を保持する。

### 1.3 例外処理モデル

- Aloe の `try / catch / finally` は VM レベルでも例外ハンドラテーブルに展開される。
- 例外は VM 内で **オブジェクト参照** として扱い、スロー時にスタックを巻き戻す。
- WASM 実装では、ホストの例外モデルまたは多値戻り＋エラーコードパターンへマッピングする。例外ハンドラテーブルのフォーマットは 6.6 節で定義する。

### 1.4 実行モード

- **VM 実行モード**:
  - C# 実装 VM が AloeBC を直接読み込み、命令を逐次解釈または JIT コンパイルする。
- **WASM ネイティブモード**:
  - aloe2wasm により、AloeVM 命令列をほぼ 1:1 対応で WASM 命令列へ変換し、AloeVM 自体は存在しない。
  - GC・低レベルのメモリ管理は WASM ランタイム（実行系）に委譲する。

<a id="vm-ch2"></a>

## 2. VM 値モデル

### 2.1 VM 値のカテゴリ

VM 上で扱う値は、概念的に以下のカテゴリに分かれる。

| カテゴリ | 例 | 備考 |
| --- | --- | --- |
| 整数（int32） | `int`, `enum`, `bitfield enum` | 32bit 符号付き整数。enum は常に int ベース。 |
| 整数（その他） | `byte` | 内部的には int32 にパックして扱ってもよい。 |
| 浮動小数点 | `float` | IEEE 754 binary32（`float`）。浮動小数点演算の結果は binary32 精度に丸める。 |
| decimal | `decimal` | C# decimal と同程度の精度を持つ 128bit 近似表現（実装依存）。 |
| bool | `bool` | 内部表現は 1byte or int32。命令セットでは int と同じ比較命令を再利用可。 |
| char | `char` | 16bit の UTF-16 コード単位1個。サロゲートコード単位も表現できるため、1つの `char` が Unicode スカラー値1個を表すとは限りません。 |
| オブジェクト参照 | `class` インスタンス、`string` | ヒープオブジェクトへのハンドル（例: 64bit ID）。 |
| 構造体 | `struct` | VM 上では「値の塊」であり、常に inline 値として扱われる（共通ヒープオブジェクトとしての boxing は行わない）。 |
| pipe | `pipe<T>` | VM レベルで専用タグを持つ。実装は OS パイプ／ソケット等。 |
| filter | `filter Foo` | VM レベルで専用タグ。関数＋接続情報のラッパ。 |

> **enum / bitfield enum** は VM レベルでは **常に int32** として表現される。\
> bitfield enum の有効ビットは 0～31（最大 32 bit）に制限される。

### 2.2 AloeObject とヒープオブジェクト

C# 実装 VM では、ヒープ上のオブジェクトは **オブジェクト ID（例: 64bit 整数）** で識別される。

- VM 上でのオブジェクト値:
  - スタックやローカルには単に `objectId: long` が積まれる（**AloeObject**）。
- メモリマネージャ側で、オブジェクト ID → メタデータを管理する:
  - クラス／構造体の **フィールドリスト（参照スロット定義）**
  - フィールドごとの **値スロット**（プリミティブ値 or 他オブジェクト ID）
  - trait 合成後の最終的なフィールドレイアウト
- 構造体も同じ枠組みで扱える:
  - 構造体インスタンスは常に「親オブジェクト／配列／スタックフレームの一部」として inline で配置される。
  - VM の観点では、構造体単体を AloeObject としてヒープ管理することはなく、**boxing は行わない**。
  - 構造体を含むクラス／配列オブジェクト自体は、通常どおり AloeObject としてスロット上に配置される。

### 2.3 pipe / filter の VM タグ

- `pipe<T>` と `filter` は、クラスインスタンスとは別の **専用 VM 値タグ** を持つ。
- ただし WASM 対応のため、内部表現は「ref 型」（例: `externref` / `funcref` / `anyref` 相当）にマッピングしやすい構造にする。
- pipe は「末端バッファ＋同期オブジェクトへの参照」、filter は「バインド済みハンドラ関数＋ in/out メタ情報」などを持つ。

### 2.4 構造体のレイアウトとアライメント

構造体は VM 上では常に inline 値として扱われ、そのメモリレイアウトは以下のルールに従う。

- フィールドの配置（配置を指定するアノテーションはない。決定0118）:
  - フィールドは **ソースコードで定義された順番** に並べる。
  - 各フィールドの先頭オフセットは構造体先頭からの **8 バイト境界** に揃える。必要に応じて前のフィールドの直後にパディングバイトを挿入する。
  - 構造体全体のサイズも 8 バイトの倍数になるよう末尾にパディングを入れてよい。
- 構造体の配列:
  - 配列要素は **構造体サイズ単位で連続** に配置される。つまり `N` 要素の配列は `N × sizeof(Struct)` バイトの連続領域を占有する。
  - このレイアウトにより、3D ベクトルなどの大量の構造体を `memcpy` 等で一括コピーしやすい。

> 構造体はインタフェースを実装せず、VM から見ても仮想ディスパッチの対象にならない単純な値型として扱う。\
> メソッド呼び出しは「構造体を引数に取る通常の関数」として表現されるため、boxing を前提とした呼び出しパターンは存在しない。

<a id="vm-ch3"></a>

## 3. コールスタックとフレーム

### 3.1 フレーム構造

各関数呼び出しは「フレーム」を生成する。フレームは少なくとも以下を持つ。

- 戻りアドレス（次に実行する命令の PC）
- 前のフレームへのリンク
- ローカル変数領域
- 引数領域
- 一時値スロット（必要なら）

### 3.2 呼び出し規約（概要）

- 関数呼び出し命令（例: `CALL`）は、引数をスタック上に積んだ状態で実行される。
- フレーム作成後、引数はローカル領域に移される（またはスタック上に残したままインデックス指定）。
- 戻り値はスタックトップに 1 つだけ積まれる。
- void 関数は戻り値を積まない。

### 3.3 例外フレーム

- 例外ハンドラテーブルに基づき、スタックのどこまで巻き戻すかを決定する。
- 巻き戻し後、catch ブロック先頭にジャンプし、例外オブジェクトをローカルまたはスタックに渡す。

<a id="vm-ch4"></a>

## 4. ヒープと参照・寿命管理方針（C# 実装 VM）

> <a id="array-runtime-subset"></a>2026-10-13配列プロトタイプ：primitive／string／enum／struct配列は通常のAloeヒープハンドルと固定フィールド数を使用し、別名はハンドルを共有します。組み込みSYSCALL 21 ArrayCreateは個数・型名文字列・個数分の要素を逆順にpopしてハンドルをpush、22 ArrayGetは添字・ハンドルをpopして要素をpush、23 ArraySetは値・添字・ハンドルをpopして要素を更新、24 ArrayLengthはハンドルをpopして長さをpushします。型名はint[]、bool[]、byte[]、char[]、float[]、decimal[]、string[]、enum:\<Name>[]、struct:\<Name>[]です。enum記述子のNameは空でない識別子（先頭は文字またはアンダースコア、以降は文字・数字・アンダースコア）を要求します。enum要素は符号付きint32で、enum型の区別はコンパイラーが検査します。VMは記述子・int値種別・範囲を検査し、個々のenumタグや宣言照合は行いません。有効な配列ハンドル、添字範囲、要素の値種別、int要素の符号付きint32範囲、float要素の有限binary32値を検査し、範囲外の添字はIndexOutOfRangeException、ほかの不正オペランドはVmExceptionです。読み取りは現在の状態を返し、書き込みはすぐに見えます。property getterの中でも同じです（決定0088・0124）。内部操作なのでhost capabilityは不要で、既存Syscall／AloeBC形式を再利用します。直接WASMの配列は決定0081に従います。class／object配列の検査は以下に記載します。[設計判断（英語）](../decisions/0001-basic-array-subset.md)を参照してください。 struct記述子の型名も同じ識別子規則で検査し、生成／読み取り／書き込みにはTypeNameが一致するStructスナップショットを要求します。既存の変更不能・参照フィールドを持たない値を保持するため独立した値コピーを維持し、間接GC辺は追加しません。要素全体の置き換えは配列の別名に反映され、以前の値コピーは維持されます。フィールド構成の検査は既存のstruct生成／ソース型検査に従います。 入れ子配列は内側のVM型名へ[]を追加し、int[\][]やstruct:Point[\][]などとします。生成／読み取り／書き込みには有効なObject配列ハンドルと、親の型名から最後の[]を除いた内側型名の完全一致を要求します。null、異なる型／階層数、無効なハンドルは拒否します。配列フィールドは既存の参照数付き強参照を使用し、重複要素も数えます。置き換え時に参照をすぐに更新します（決定0088）。GCは外側から内側へ参照をたどり、外側のrootだけでも内側の配列を保持します。各階層の長さは個別に固定で、Syscall ID・opcode・AloeBC形式は変更しません。 string配列の記述子はstring[]とstring[\][]などの入れ子型です。末端要素の生成／読み取り／書き込みはString値を要求し、Null・char・他の値種別を拒否します。既存の変更不能な管理文字列を保持するAloeValue.String表現を使用し、Aloe ObjectIdやObjectへの参照辺は追加しません。配列ハンドル共有、添字範囲、入れ子配列の強参照規則は維持します。 class末端記述子はclass:\<Base>|\<Derived>[]やclass:\<Name>[]で、有効な識別子の空でない重複のないリストを要求します。生成／読み取り／書き込みは有効なObjectと、そのヒープTypeNameがリスト内の型名に完全一致することを要求します。コンパイラーが閉じた継承許可リストを供給し、生のバイトコード／runtime呼び出し元はこの記述子契約を供給します。VMの独立した継承表や真正性検査は追加しません。object[]は有効なAloeヒープObjectハンドルを要求し、Null・scalar／string／struct／pipe値を拒否します。[]を重ねた型は他の入れ子配列と同じく直下の記述子一致を要求します。class／object要素は通常の参照数付き強参照を追加し、object配列の循環は既存SCC／参照グループGCで扱います。間接参照先の回収には複数パスが必要な場合があります。Syscall ID・opcode・codec・Tick／Query・インスタンス状態初期化規則は変更しません。

> <a id="list-runtime-subset"></a>List runtime記述子は通常配列と単一階層Listの既存名（int[\][]、list:int[]）を維持します。入れ子階層にはnested:list:\<child>またはnested:array:\<child>を使います。例：int()()はnested:list:list:int[]、int()[]（配列のList）はnested:array:list:int[]です。入れ子要素はchild記述子とTypeNameが完全一致する有効なObject handleである必要があります。既存ArrayCreate／Get／Set／Length Syscallが各階層を検査し、参照edgeとGCを再利用します。opcode／Syscall ID／codec形式は変更せず、旧runtimeは新記述子を拒否します。[入れ子コレクションの設計判断（英語）](../decisions/0012-nested-list-collections.md)を参照してください。

> <a id="object-equality-runtime"></a>Object等価比較プロトタイプ：CmpEq／CmpNeは2つのObject値の安定したObjectIdを比較し、ヒープを読み取らず有効性も検査しません。GC移動後も同じIDは同じ参照を表し、classフィールド、配列内容、class名は比較しません。生のruntimeで異なる値種別はfalse、Null同士はtrueという既存規則を維持します。Object順序比較は未対応です。CMP命令はStructの値を受け取らず、structの比較はコンパイラが作る関数で行います（[決定0107](../decisions/0107-struct-setters-and-equality.md)）。opcode／codec、参照グラフ、割り当て、Tick状態は変更しません。[設計判断（英語）](../decisions/0002-object-identity-equality.md)を参照してください。

### 4.1 スロットベースのヒープレイアウト

- C# 実装 VM の **Heap Slot** は **8 バイト固定**とし、Bank 内のヒープ配置における最小割り当て単位かつ配置境界とする。
- Object の占有サイズは実データサイズを 8 バイト単位に切り上げる。たとえば実データが 20 バイトの Object は 3 Heap Slot = 24 バイトを占有し、末尾 4 バイトは padding / unused 領域となる。
- C# 実装 VM のヒープは、8 / 16 / 32 / 64 / 128 / 256 / 512 / 1024 バイト等のサイズクラス別アリーナで管理できる。size class は Object の分類であり、Heap Slot のサイズとは別概念とする。
- 各アリーナは、物理メモリの確保・返却単位である **Bank** に分割してよい。Bank は複数の Heap Slot を含む連続領域とする。
- ヒープ Object は ObjectId / Handle で識別し、Bank 内の連続 Heap Slot を占有する。ObjectId / Handle は Object の物理 Bank / Heap Slot 位置とは独立である。
- Bank 内の Object 開始位置は常に 8 バイト境界となる。Object table は物理位置を Bank と Heap Slot index で表現してよい。
- Bank の具体的なサイズ、Heap Slot 数、free-list 構造は実装詳細とする。
- <a id="heap-large-objects"></a>配列・List・Set・Map の要素数と、ヒープ Object の大きさには、ホストが使えるメモリ以外の上限はありません。C# 実装 VM の通常の Bank は128個の Heap Slot を持ちます。それより多くの Slot が要る Object（128要素を超える List・Set・Map・配列など）には、その Object 専用の Bank を、容量を2のべき乗に切り上げて作ります。128 Slot を超えたまま伸び縮みするコレクションは、その容量に収まる間は同じ場所で大きさを変え、収まらなければ新しい専用の Bank へ移ります。128 Slot 以下の Object は専用の Bank を使いません。専用の Bank は、その Object が `tick()` の安全点で回収されたとき、または Object がそこから移ったときに解放します（CR-2026-12-08）。List・Set・Map を変更すると、今もコレクション全体を写し直すため、1回の変更に要素数に比例した時間がかかります。
- 本節の **Heap Slot** は、VM stack / call frame 上の local slot や value slot とは別の概念である。

### 4.2 Object table と Runtime metadata

ObjectId から物理位置と Runtime metadata を引く Object table を持つ。

- Arena / slot position / object size / type metadata。
- Object の現在の状態を持つ field の配列（1項目につき1つ、決定0088）。
- Reference Count、Reference Group Handle、Reference Dirty、Destruction Candidate 等の寿命管理 metadata。
- C# reference VM の現行 prototype では、class instance field 値を Object table entry の runtime metadata として保持する。field 1 個につき少なくとも 1 Heap Slot（8 byte）を物理占有量として予約し、Object Reference 型 field の書き換え時は outgoing reference edge を同時に更新する。
- prototype compiler の `new Type(args)` は Object を先に確保し、同期 `construct(...)` を通常の VM call frame として実行してから Object Reference を caller に返す。constructor 中の `this.field` read/write は内部 Object field runtime operation に lower される。
- C# reference VM の現在の class 実装では、Object field 値と class type name metadata は Object table entry の instance state / type metadata として保持する。property getter と private/protected instance method は通常の VM call frame として同期実行し、暗黙の `this` Object Reference を第 1 引数として受け取る。public method と property setter も同じく呼んだ場所で実行する（決定0047・0088）。

### 4.3 Reference Counting と Reference Group

- Object Reference の基本寿命管理には **Reference Counting** を使用する。
- Object Reference Graph 上の Strongly Connected Component を **Reference Group** とし、一意の Group Handle を付与する。
- 同一 Reference Group 内の Object 間参照は Group を生存させる External Reference に数えない。
- Group 外部から Group member へ入る Reference を Group External Reference として数える。
- Group External Reference Count が 0 の Group は Destruction Candidate となる。
- Group member の個別 Reference Count 情報も保持してよく、Group split / dissolve / Debug / Reference 再計算等に使用できる。

### 4.4 Reference member の Committed / Volatile lifetime（決定0088で削除）

> <a id="lock-reference-members"></a>決定0083：移行の段階5で Volatile State とともに取り除きます。段階5c（決定0088、2026-12-08）で取り除きました。Reference member への書き込みは、古い参照の辺をすぐに置き換えます。下の一覧は、削除したモデルの記録としてだけ残します。

- Object Reference 型 member も通常 member と同じ Committed / Volatile 規則に従う。
- Tick 中に Reference member が変更された場合、Object 自身は Volatile Reference を参照するが、外部 Property からは Tick 終了まで Committed Reference が見える。
- Committed Reference と Volatile Reference が異なる場合、Tick 終了までは両方の参照対象を生存させる。
- Tick Commit 後、Volatile Reference を新しい Committed Reference とし、旧 Committed Reference を release する。

### 4.5 Reference Graph / Group 更新

- Reference Graph と Reference Group の更新は基本的に Tick 境界で行う。
- Reference 型 member が変更された Object / Group を **Reference Dirty** として記録できる。
- Tick 終了時は Dirty 領域を優先的に再解析し、全 Object Graph を毎 Tick SCC 解析する必要はない。
- 新規 edge により複数 SCC が一つになった場合は Group merge、edge 削除で SCC が分割された場合は Group split を行う。
- Map の class／object 値は既存の collection 強参照の機構を使用する。Array／List／struct 経由の Object Reference の詳細な扱いは引き続き未決事項とする。

### 4.6 Destruction Candidate と Runtime Temporary Reference

> <a id="lock-temporary-references"></a>決定0083：移行の段階4で、スタック上の参照の規則を4.11（遅延参照カウント）に置き換えました。

- Reference Count が 0 になった Object / Reference Group は即座に free せず、まず Destruction Candidate として mark する。
- Tick 終了処理で Runtime Temporary Reference を含めて安全確認した後に destroy する。
- VM Stack 上の Object Reference と実行中の method argument は Runtime Temporary Reference として寿命計算に含める。
- Weak Reference は初期仕様では導入しない。

### 4.7 Bank 配置と evacuation

- Object allocation は size class に応じた arena / Bank / slot を使用する。
- Reference Group に属する Object は、可能な範囲で同一 Bank または少数の Bank に集約する。これは Group 単位の回収とメモリ局所性を高めるための配置方針であり、Reference Group が複数 Bank にまたがること自体は禁止しない。
- Bank 内の全 Object が破棄可能であり、Runtime Temporary Reference も存在しない場合、個々の slot を解放する代わりに Bank 全体を一括して FreeBlock 対象にできる。
- 一部の live Object のために低 occupancy Bank を保持する必要がある場合、live Object を空きのある別 Bank へ **evacuation** し、元 Bank を空にして一括解放してよい。
- ObjectId / Handle は移動前後で不変とし、移動時は Object table の Bank / slot location を更新する。したがって参照元 Object や VM Stack 上の Handle を一括書き換えする必要はない。
- 高 occupancy Bank は無理に evacuation せず、そのまま保持するか Bank 内 compaction を行ってよい。
- 物理メモリ配置最適化は、Object の状態と Reference lifetime の観測可能な意味を変えてはならない。

### 4.8 GC の 3 フェーズ

C# VM は `GC.require()` や `GC.finish()` など GC work を明示的に要求された場合だけ、次の物理 GC 3 フェーズを進める。Tick 境界では実行しない。Tick 境界の Reference Graph / Reference Group 更新はこれと分離する。

1. **Plan phase**
   - Reference Group、External Reference、Runtime Temporary Reference、Destruction Candidate、Bank occupancy を確認する。
   - sweep 対象、evacuation 元 Bank、移動先 Bank、FreeBlock 候補を決定する。
   - 少ない移動量で多くの Bank / byte を回収できる計画を優先してよい。
   - 計画中は原則として Object の物理位置を変更しない。
2. **Sweep / Move phase**
   - Plan に従って dead slot を Available にし、必要な live Object を別 Bank へ移動する。
   - Object 移動ごとに Object table の物理 location を更新する。
   - GC work step の移動予算に達した場合、その時点で Move を中断し、未完了の計画を次の明示的な GC work step へ持ち越してよい。
3. **FreeBlock phase**
   - Sweep / Move 完了後、live Object が 0 になった Bank / backing block を allocator から切り離し、物理メモリを一括して返却する。
   - まだ live Object が残る Bank は FreeBlock してはならない。

### 4.9 GC work step ごとの budget

- GC は 1 回の GC work step 中に過大なメモリ移動を行ってはならない。Sweep / Move phase には必ず work step ごとの有限な移動予算を設ける。
- 少なくとも移動 Object 数または移動 byte 数のいずれかを work step ごとに制限し、実装は両方を制限してよい。
- たとえば GC work step あたり最大 256 Object の移動という上限を設定できるが、具体的な上限値は実装およびランタイム設定に依存する。
- Plan phase 自体も 1 回の GC work step で巨大 heap を全走査しないよう、走査 Bank 数・処理 Object 数・処理時間等の budget を持ってよい。
- budget 到達により evacuation が複数の GC work step にまたがってもよい。途中状態でも、すでに移動した Object の ObjectId / Handle は有効でなければならない。
- 完全に dead な Bank を一括解放できる場合、その処理は Object 移動 budget を消費しない。

### 4.10 WASM 実装時のメモリ管理

> WASM ネイティブ実装では物理 GC / allocation を WASM 実行環境へ委譲できる。\
> ただし Aloe の観測可能な意味として、Object ownership と、 Tick 境界の参照更新と破棄安全性を維持する。

<a id="lock-lifetime"></a>

### 4.11 lockモデルでの寿命管理（決定0083）

この節は、4.4と、4.6のうちスタック上の参照の規則を置き換えます。

<a id="lock-lifetime-step4"></a>**移行の段階4（決定0087、2026-12-08実装）。** VMは、すでに持っている仕組みで次の規則を満たします。

- 参照の数を数えるのは、オブジェクトのフィールドと配列の要素からの参照だけです。スタックやローカル変数の参照は、回収するときにだけ調べます。
- 参照は、番号と世代番号の組ではなく、一度も再利用しない64ビットのオブジェクト番号です。解放した番号が別のオブジェクトを指すことはなく、アクセスは必ず `InvalidReferenceException` になります。番号と世代番号の組への変更は、動作を変えない速度の最適化として後から行えます。
- コンパイラは位置の表を出力しません。VMは、スタックとローカル変数の値が持つ参照の印で参照を見つけます。
- 循環する参照は参照グループとして扱います。`tick()` の最後に、別のグループ、ホストからの参照、実行時の参照（スタック、パイプ、タスク）のどれからも参照されていないグループを解放し、解放したグループだけが参照していた別のグループも同じ `tick()` で続けて解放します。オブジェクトは解放するだけで、移動しません。前の安全点からヒープの寿命に関わる状態が変わっていなければ、参照の調査を省きます。
- `delete x;` は今までどおり変数 `x` だけを無効にします（決定0007）。別名は使い続けられ、最後の参照がなくなった後の最初の安全点でオブジェクトを解放します。

<!-- -->

- 参照カウントを増減するのは、フィールド・配列要素・グローバルからの参照だけです。ローカル変数・引数・一時値と関数呼び出しでは増減しません（遅延参照カウント）。4.6の「VMスタック上の参照も数える」規則を置き換えます。
- カウントが0になったオブジェクトは候補の表に入れます。安全点で、コンパイラが出力した位置の表を使って全タスクのスタックの参照型スロットを調べ、どこからも参照されていない候補だけを解放します。候補の表が空なら調査を省きます。
- 参照はObject表の番号と世代番号の組で表します。解放するとオブジェクトに不要の印を付け、世代番号を進めます。アクセスのたびに世代番号を照合し、不一致、印の付いたオブジェクト、解放済みの領域へのアクセスは `InvalidReferenceException` にします。解放した枠の再利用は安全点の後にします。
- 同じ参照が直前に検査済みだとコンパイラが証明できる箇所では、照合を省いてよいです。
- 生のポインタ、弱参照、明示的な解放は設けません。
- Object表の項目にlockの管理情報を加えます。初めてlockしたときに作ります（8.17）。Volatile State、dirty fieldの重ね書き、CallBufferの管理情報は移行の段階5（決定0088）で取り除き、各項目はfieldの配列を1つだけ持ちます。
- 直接WASMは WasmGC の参照がダングリングにならないため、世代番号の照合は不要です（4.10）。

<a id="vm-ch5"></a>

## 5. パイプ / フィルタの VM 表現

### 5.1 pipe\<T>

- VM レベルで **PIPE** タグを持つ値として表現する。
- 内部には以下のような情報を持つ想定:
  - バッファ（リングバッファ／キュー）
  - 同期プリミティブ（ロック／条件変数など）
  - 要素の型情報（ランタイム型情報への参照）
- 複数スレッドからアクセスしても壊れないよう、実装は **すべての pipe オブジェクトをスレッドセーフ** にする必要がある。
  - これは AloeVM 全実装に共通の仕様上の要求であり、C# 実装に限らない。
  - ロック方式（ミューテックス、スピンロック、ロックフリーキュー等）は実装依存とする。
- 実装例:
  - OS パイプ／ソケット
  - メモリマップドファイル上のリングバッファ

### 5.2 filter

- filter は専用タグ（FILTER）を持つ値として表現される。
- filter 値は、概念的には
  - 「bound 関数へのポインタ」
  - フィルタ定義メタ情報（in/out 型）

  をまとめた構造体。
- ユーザ定義フィルタも同じ仕組みで表現できる。

### 5.3 パイプライン文の実行モデル

```aloe
A | filter(F) | B;
```

- VM はこの文を「接続構築命令」の列に展開する。
- 典型的な流れ:
  1. `A` の出力 pipe を解決する。
  2. `filter(F)` のインスタンスを生成し、`bound(input, output)` を別タスク／スレッドとして起動。
  3. 出力 pipe を `B` に接続する。
- ただし、実際に「フィルタごとにスレッドを起こすかどうか」は VM 実装に依存する。
  - 仕様としては、「各 filter / producer / consumer がどのスレッドで実行されるか」は **VM 実装依存** とし、Aloe 言語仕様および AloeVM 仕様では固定しない。
  - C# 版 AloeVM のデフォルト実装では、**パイプライン全体を 1 本のスレッドで実行するモデル** を採用し、実装を簡潔に保つ。
  - 他の実装（例えば高スループットなサーバ向け実装）では、ワーカースレッドプールで共有実行するモデルを採用してもよい。
- このため、Aloe プログラム側は「どの filter がどのスレッドで動くか」に依存したロジック（スレッドローカル変数に依存する挙動など）を書いてはならない。
  - スレッド数やスケジューリング戦略は、VM のチューニングや環境によって自由に変更されうる。

### 5.4 パイプのライフサイクルと VM 命令

pipe は VM レベルでは、概ね次の 4 フェーズを持つライフサイクルとして扱う： **生成** → **接続** → **切断** → **削除**。それぞれのフェーズは、7 章で定義する「pipe / filter / 接続カテゴリ（カテゴリ ID = 0x0A）」の命令によって操作される。

- **生成フェーズ（Create）**
  - 新しい pipe インスタンスを確保し、バッファや同期オブジェクトを初期化する。
  - 代表的な命令（例）:
    - `PIPE_NEW`:
      - 引数として要素型 ID、バッファサイズ、オプションフラグなどを取る。
      - 戻り値として pipe ハンドル（VM 値としての PIPE タグ付きハンドル）をスタックに積む。
- **接続フェーズ（Connect）**
  - 既存の pipe に対して、producer / consumer / filter を接続する。
  - 代表的な命令（例）:
    - `PIPE_BIND_PRODUCER`:
      - pipe ハンドルと producer 側エンドポイント（メソッド／タスク）を結び付ける。
    - `PIPE_BIND_CONSUMER`:
      - pipe ハンドルと consumer 側エンドポイントを結び付ける。
    - `PIPE_CONNECT`:
      - 複数の pipe と filter をまとめて「パイプライン」として接続する高レベル命令として定義してもよい。
- **切断フェーズ（Disconnect）**
  - producer / consumer / filter を pipe から切り離し、新たなデータの流入・流出を止める。
  - 代表的な命令（例）:
    - `PIPE_DISCONNECT`:
      - 指定したエンドポイントを pipe から切り離す。
      - 既にバッファ内に存在するデータの扱い（破棄する／最後まで読み出させる）は実装ポリシーで決める。
- **削除フェーズ（Delete / Close）**
  - pipe 自体をクローズし、関連するバッファや同期オブジェクトを解放する。
  - 代表的な命令（例）:
    - `PIPE_CLOSE`:
      - pipe ハンドルをクローズし、GC から見て到達不能になった時点で、ヒープ上の pipe オブジェクトが解放候補となる。
  - Aloe 言語レベルの `delete` や `with` ブロック終了時の暗黙クローズは、これらの命令にコンパイルされる想定である。

> producer / consumer として動作するコードは、通常は「通常の関数／メソッド＋スレッド（またはタスク）」の組み合わせで表現される。\
> 必要に応じて、`PRODUCER_START`, `PRODUCER_STOP`, `CONSUMER_START`, `CONSUMER_STOP` のような制御専用命令を 0x0A カテゴリ内に追加してもよい。

### 5.5 C# 版 AloeVM の協調スケジューラ

- C# 版 AloeVM は、main とバインドされた各 filter を 1 本の VM スレッド内の別々の**実行コンテキスト**として実行する。各コンテキストは自身のコールフレームと評価スタックを持ち、切り替え時に保存・復元される。
- 実行可能なコンテキストは FIFO キューで管理する。1 回の実行は一定の命令数（現在 1024 命令）までとし、その後キュー末尾へ戻す。同じコンテキストを重複してキューへ入れない。
- 満杯の bounded pipe への書き込みは、読み取りで空きができるか pipe が close されるまで書き込み側を待機させる。空で close されていない pipe からの読み取りは、値が届くか close されるまで読み取り側を待機させる。
- コンテキストの最外フレームからの return は、そのコンテキストだけを完了させる。他のコンテキストは停止しない。main が残した値がプログラムの戻り値となる。
- 未完了のコンテキストが残っているのに実行可能なコンテキストがない場合、VM は未完了数と読み取り待ち・書き込み待ちの件数を含む `Pipe scheduler deadlock` エラーを報告する。
- プロパティ getter と `tick()` が処理するインスタンス呼び出しは、1 つの SYSCALL 内で同期的に実行され、中断できない。この中で待機が必要になる pipe 操作は VM エラーとする。待機を伴わない pipe 操作は許可する。
- 待機中のコンテキストが持つフレームローカルと評価スタックの値は GC ルートとして扱う。

<a id="vm-ch6"></a>

## 6. AloeBC バイナリ形式

### 6.1 全体構造

AloeBC（Aloe Byte Code）は、AloeVM 向けコンパイル結果を格納するバイナリフォーマットである。

### 6.2 ヘッダ

| オフセット | サイズ | フィールド | 内容 |
| --- | --- | --- | --- |
| 0 | 6 byte | Magic | ASCII 文字列 `"ALOEBC"` |
| 6 | 1 byte | VersionMajor | メジャーバージョン |
| 7 | 1 byte | VersionMinor | マイナーバージョン |
| 8 | 1 byte | VersionBuild | ビルド番号 |
| 9 | 1 byte | Reserved | 予約（0 固定） |
| 10 | 4 byte | HeaderSize | ヘッダ全体のサイズ（リトルエンディアン） |
| 14 | 4 byte | ConstPoolOffset | 定数プールの先頭オフセット |
| 18 | 4 byte | TypeTableOffset | 型テーブルの先頭オフセット |
| 22 | 4 byte | FuncTableOffset | 関数テーブルの先頭オフセット |
| 26 | 4 byte | CodeSectionOffset | コードセクションの先頭オフセット |

エンディアンは **リトルエンディアン** を前提とする。

#### 6.2.1 C# リファレンス実装の 0.1 セクションプロファイル

> 現行 C# リファレンス実装の `AloeBcCodec` は、最終的な TypeId ベース形式へ移行する前段階として、 10 byte の固定ヘッダに続けて自己記述的な section を並べる 0.1 プロトタイププロファイルを実装する。このプロファイルは C# VM / compiler 間の round-trip と verifier 接続を先に成立させるための実装プロファイルであり、下記 6.4 の完全な TypeId 形式へ段階的に統合する。

```
Header:
  Magic        6 byte  "ALOEBC"
  VersionMajor 1 byte  0
  VersionMinor 1 byte  1
  VersionBuild 1 byte  0
  Flags        1 byte  0

Section:
  SectionId    u8
  PayloadSize  i32 little-endian
  Payload      byte[PayloadSize]
```

| SectionId | 名前 | C# 0.1 プロファイルの内容 |
| --- | --- | --- |
| `0x01` | TYPE | 関数ごとの型メタデータ。型付き関数では引数型、全 local slot 型、戻り値型を保持する。旧 FunctionInfo は parameter/local count のみを保持する。 |
| `0x02` | CONSTANT | 定数列。現行 codec は `int`、IEEE 754 binary32 の `float`（4byte）、`bool`、`decimal`、UTF-8 `string` を格納する。decimal payload はC# decimalの内部表現に対応する符号付き32bit値4個（little-endian）である。 |
| `0x03` | FUNCTION | EntryPointIndex、関数名、命令配列中の EntryIp を格納する。 |
| `0x04` | CODE | 命令数と、各命令の `opcode:u16 + operand0:i32 + operand1:i32` を格納する。 |
| `0x80-0xFF` | Custom / Extension | 未知の場合でも PayloadSize により読み飛ばしてよい。 |

- `0x01-0x7F` の未知 core section はロードエラーとする。
- 同一 core section の重複、必須 section 欠落、payload 境界超過、無効 UTF-8、未知 opcode / value kind はロードエラーとする。
- デシリアライズ後の `Module` は AloeVM 実行前に verifier を通過しなければならない。
- 現行 C# 実装の `int` 定数は `AloeValue` の内部表現に合わせて signed 64-bit で保存する。言語仕様上の最終 int 幅と AloeBC 正規表現は TypeId 形式確定時に再固定する。

### 6.3 定数プール（概要）

- 文字列リテラル、数値リテラル、型情報などを一元管理する。
- 各エントリは「タグ + 長さ + 本体」で構成される可変長レコード。
- タグの例:
  - 0x01: UTF-8 文字列
  - 0x02: int32
  - 0x03: float32（binary32）
  - 0x04: decimal

### 6.4 型テーブル

AloeBC の型情報は、プリミティブ型・複合型・関数型を含めて **TypeId** で一元参照する。命令や関数シグネチャが型を必要とする場合は、可能な限り TypeId を使用する。

- 各 Aloe 型（primitive / class / struct / enum / bitfield enum / `pipe<T>` / function type など）に TypeId を割り当てる。
- `pipe<T>` は単なる `PIPE` タグではなく、要素型の TypeId を保持する複合型として表現する。したがって `pipe<int>` と `pipe<string>` は異なる型である。
- 関数型は引数 TypeId 列と戻り値 TypeId（`void` の場合は戻り値なし）を保持する。
- enum / bitfield enum は VM 上では **int32 値型** として表現するが、TypeId 上は元の Aloe 型を識別できる。
- bitfield enum の有効ビット数（0～31）はメタ情報として保持してもよい（警告発生などに利用）。

> Type Table は「関数シグネチャ専用表」ではなく、AloeBC 全体の型を表す正規の型表とする。これにより verifier は `PIPE<T>`、ローカル、引数、戻り値を同じ TypeId 空間で検証できる。

### 6.5 関数テーブル・コードセクション

- 関数テーブル:
  - 関数シグネチャ（引数の型、戻り値の型）
  - ローカル変数の数
  - コードセクション内のオフセット・長さ
  - 例外ハンドラテーブルのエントリ数および先頭オフセット
- コードセクション:
  - VM 命令列をバイト列として格納。
  - 命令セットの詳細は第 7 章参照。

### 6.6 例外ハンドラテーブル

各関数には 0 個以上の例外ハンドラエントリを持つテーブルを関連付ける。関数テーブル内の情報を用いて、当該関数のコード先頭からの相対オフセットとエントリ数を取得できる。

| フィールド名 | 型 | 内容 |
| --- | --- | --- |
| TryStartOffset | uint32 | 関数コード先頭からのオフセット（バイト単位）。`try` ブロックの開始位置（inclusive）。 |
| TryEndOffset | uint32 | `try` ブロックの終了位置（exclusive）。範囲は `[TryStartOffset, TryEndOffset)` と解釈する。 |
| HandlerStartOffset | uint32 | 対応するハンドラブロック（`catch` / `finally` / `filter`）の先頭オフセット。 |
| HandlerEndOffset | uint32 | ハンドラブロックの終了オフセット（exclusive）。 |
| HandlerKind | uint8 | ハンドラ種別。例: 0 = catch, 1 = finally, 2 = filter（将来拡張用に 3 以降は予約）。 |
| Reserved | uint8[3] | パディングおよび将来拡張用。現行仕様では 0 固定。 |
| ExceptionTypeId | uint32 | `HandlerKind == catch` の場合に有効な例外型 ID（型テーブルへのインデックス）。<br>0 を指定した場合は「任意の例外（catch-all）」を意味する。<br>`finally` の場合は 0 固定、`filter` の場合の扱いは将来拡張。 |

- 1 つの `try` 範囲に対して複数の `catch` を持つ場合、 `TryStartOffset` / `TryEndOffset` が同一で `HandlerKind = catch` のエントリを複数並べる。
- `catch` の評価順序はテーブル内の並び順に従う。
- `finally` ブロックは、同じ `try` 範囲に対して 0 または 1 個のエントリを持つことができる。

### 6.7 AloeBC verifier

AloeVM は関数コードを実行する前に AloeBC を検証する。検証済みコードでは、VM は各命令ごとに型・ローカル index・関数 index・branch depth を再検証する必要はない（実装上の defensive check は許可する）。

- 未知 opcode、範囲外の constant / local / function / TypeId を拒否する。
- オペランドスタックの underflow と型不一致を拒否する。`int32` と `bool` は実装表現が同じでも型として区別する。
- `BLOCK` / `LOOP` / `IF` / `ELSE` / `END` のネストが正しいことを検証する。
- `BR` / `BR_IF` の branch depth が現在の control stack 内に収まることを検証する。
- v0.1 の structured block は結果値を持たない。block / loop / if の正常終了時および branch 時には、オペランドスタック高さが対象 control frame の開始時と一致しなければならない。
- `CALL` は callee の関数型に従い、引数型を pop し、戻り値があればその型を push する。
- `pipe<T>` 命令は要素型まで検証する。たとえば `pipe<string>` への int32 書き込みは validation error とする。
- 非 `void` 関数は、到達可能なすべての終了経路で正しい戻り値を返さなければならない。

`BR` または `RET` 後の到達不能領域では、WebAssembly と同様にスタックを polymorphic として扱ってよい。ただし opcode、index、control structure 自体の構造検証は継続する。

### 6.8 validation error と runtime trap

- **validation error**: 型不一致、stack underflow、不正 index、不正 branch depth、壊れた control nesting など。実行開始前に拒否する。
- **runtime trap / exception**: 0 除算、closed pipe への write、空 pipe に対する不正な read、host runtime failure など。bytecode 自体は構造上正しいため実行時に処理する。

<a id="vm-ch7"></a>

## 7. 命令セットと WASM 対応（概要）

### 7.1 命令カテゴリ

命令セットはおおよそ以下のカテゴリに分かれる想定であり、各カテゴリには 1 バイトのカテゴリ ID を割り当てる。

- スタック操作命令
  - PUSH, POP, DUP, SWAP など
- 算術・論理命令
  - ADD, SUB, MUL, DIV, MOD
  - AND, OR, XOR, SHL, SHR
- 比較命令
  - CMPEQ, CMPNE, CMPLT, CMPLE, CMPGT, CMPGE
- 制御フロー命令
  - BLOCK, LOOP, IF, ELSE, END, BR, BR_IF
- 関数呼び出し命令
  - CALL, RET
- オブジェクト操作命令
  - NEWOBJ, GETFIELD, SETFIELD など
- 配列・コレクション操作命令（将来）
- pipe / filter / producer / consumer / 接続・切断命令
- 例外処理・VM 管理・デバッグ命令

> 本仕様書では、命令カテゴリと ID 構成のポリシーのみを定義する。\
> 個々の命令ごとのオペコード値やビット配置は、別資料「AloeVM 命令セットリファレンス」で詳細に定義する。

### 7.2 命令 ID の構成（カテゴリ + 連番）

AloeVM の各命令には、**16bit（2 バイト）の命令 ID** を割り当てる。\
命令 ID は上位 1 バイトを **カテゴリ ID**、下位 1 バイトを **カテゴリ内連番** として扱う。

- 16bit 命令 ID の構成:
  - 上位 8bit: カテゴリ ID（例: スタック操作 = 0x01, 算術 = 0x02 など）
  - 下位 8bit: カテゴリ内での連番（そのカテゴリのオペコード表の並び順）
- 数式で表すと、命令 ID は次のように求めることができる：

  ```
  OpcodeID = (Category << 8) | IndexInCategory
  ```
- 具体例:
  - スタック操作カテゴリ（カテゴリ ID = `0x01`）の 1 番目の命令 → `0x0101`
  - 同カテゴリの 2 番目の命令 → `0x0102`
  - 算術カテゴリ（カテゴリ ID = `0x02`）の 3 番目の命令 → `0x0203`

| カテゴリ ID（上位 1 バイト） | カテゴリ名（例） | 備考 |
| --- | --- | --- |
| 0x01 | スタック操作命令 | `PUSH`, `POP`, `DUP`, `SWAP` など |
| 0x02 | 算術命令 | `ADD`, `SUB`, `MUL`, `DIV`, `MOD` など |
| 0x03 | 論理・ビット演算命令 | `AND`, `OR`, `XOR`, `SHL`, `SHR` など |
| 0x04 | 比較命令 | `CMPEQ`, `CMPNE`, `CMPLT`, `CMPLE`, `CMPGT`, `CMPGE` |
| 0x05 | 制御フロー命令 | `BLOCK`, `LOOP`, `IF`, `ELSE`, `END`, `BR`, `BR_IF` |
| 0x06 | 呼び出し・戻り命令 | `CALL`, `RET` など |
| 0x07 | メモリアクセス命令 | ローカル／引数／グローバル／フィールドの load/store など |
| 0x08 | オブジェクト / 配列命令 | `NEWOBJ`, `NEWARR`, `GETFIELD`, `SETFIELD` など |
| 0x09 | 例外・エラー命令 | `THROW`, `RETHROW`, `LEAVE` など |
| 0x0A | pipe / filter / 接続命令 | pipe 生成・接続・切断・producer/consumer 起動など |
| 0x0B | VM 管理・デバッグ命令 | `NOP`, `HALT`, `BREAKPOINT` など |
| 0xF0〜0xFF | 実装依存・実験用命令 | 特定実装でのみ使用される拡張命令の予約領域 |

### 7.3 命令セット詳細の参照先

個々のオペコード ID・オペランド形式・バイナリ表現の詳細な一覧は、本仕様書ではなく別資料「**AloeVM 命令セットリファレンス**」で定義する。\
実装者は、本章のポリシーとカテゴリ設計を前提としたうえで、命令セットの具体的な定義については命令セットリファレンスを参照すること。

### 7.4 Structured control flow

AloeBC v0.1 の制御フローは、任意 byte offset への `JMP` ではなく、WebAssembly と同系統の **structured control flow** を採用する。

- `BLOCK` / `LOOP` / `IF` は control label を作成し、`END` で閉じる。
- `ELSE` は直前の未完了 `IF` に対応する。
- `BR depth` / `BR_IF depth` は byte offset ではなく、現在位置から何段外側の control label を対象にするかを unsigned depth で指定する。最内側を depth 0 とする。
- `BR 0` の対象が `LOOP` の場合は loop 先頭へ戻り、`BLOCK` / `IF` の場合は対応する `END` の直後へ移る。
- 任意アドレス分岐命令 `JMP` / `JMP_IF_*` は v0.1 core opcode として定義しない。

### 7.5 WASM への 1:1 マッピング方針

- `BLOCK`, `LOOP`, `IF`, `ELSE`, `END`, `BR`, `BR_IF` は WASM の対応命令へ直接的にマッピングする。
- 基本算術・比較命令は、可能な限り WASM の `i32.add`, `i32.lt_s` などへ 1:1 でマッピングする。
- 例外処理は、WASM の exception handling 拡張またはエラーコード + structured block の組み合わせで表現する。
- pipe / filter は、WASM の `ref` 型＋ runtime / host function を用いて lowering する。

### 7.6 aloe2wasm の役割

- Aloe ソース → AloeBC → AloeVM 実行 という経路とは別に、
  - Aloe ソース → 中間 IR → WASM という **ネイティブ WASM ビルド** 経路を用意する。

  > <a id="wasm-scalar-subset"></a>公開bool引数は入口で0/1を検査し、それ以外のi32値はtrapにします。現行の直接WASMスカラープロトタイプ（2026-10-20）：aloe2wasmは型付きInt／Float／Bool／Byte／Char／enumの引数、local、戻り値を持つ同期free functionに対応します。Intはi64、FloatはIEEE 754 binary32（WASM f32）、Bool／Byte／Charはi32へ対応付け、CharはUTF-16コード単位をゼロ拡張します。関数入口ではIntのsigned-int32範囲、Byteの0..255とCharの0..65535を検査し、surrogateコード単位も保持します。Intをi64へ格納しても言語上の値域は拡張しません。Floatを1つ以上含む数値演算はFloat／Int／Byteオペランドに対応し、算術演算はVMと同じbinary32へ昇格します。比較はf64へ拡張してint32対FloatのVM順序を保ちます。非有限値、非ゼロオペランドによる乗除算結果のゼロへのunderflow、ゼロ除算、範囲外数値オペランド、非有限Float引数は実行時guardでtrapになります。Float剰余はbinary32の精度を保つ段階的な2倍化と減算で実行し、被除数の符号を維持します。非有限被除数、NaNの除数、ゼロ除数はtrapになり、無限大の除数では有限な被除数を返します。引数なしのtick()、GC.require()、GC.finish()は、文字列・配列を実行環境が回収するため、no-opへloweringします。ただしTaskを持つモジュールでは、tick()はTaskを実行します（[Taskの注記](#wasm-tasks)）。GC.debugのbool状態は、初期値falseの非公開なインスタンス別globalへloweringします。同じインスタンスの呼び出し間とtrap前に完了した書き込みを保持し、別インスタンスとは分離します（決定0027）。直接バックエンドはGC phase／timingログを出力せず、host debug設定の注入も行いません。スカラーprintは決定0029の明示的な型別host importに対応し、数値変換は決定0080、文字列と配列は決定0081に従います。他のhost importとdecimal演算はlowering対象外で、classオブジェクトは決定0089に従います（[classオブジェクトの注記](#wasm-class-objects)）。AloeBCの型検査では物理WASM型が同じ場合もscalar種別を区別します。

  > <a id="wasm-scalar-print"></a>スカラーprint import（決定0029）：print(Int)／print(Bool)／print(Byte)／print(Char)を、同期host関数aloe.print_int(i64)／aloe.print_bool(i32)／aloe.print_byte(i32)／aloe.print_char(i32)へそれぞれ対応付けます。戻り値はvoidです。実際に使う型だけを最初の出現順で型ごとに1回importし、内部callとexportにはimport関数数のoffsetを加え、export名は維持します。hostはモジュール生成時にaloeオブジェクトを渡します。callback1回が出力1行に対応し、元の型付き値を受け取ります（JavaScriptではIntはBigInt、他はNumber。Boolは0/1、CharはUTF-16コード単位1個）。文字列化と出力先はhostが担当します。print(Float)は、VMと同じ文字（InvariantCultureのfloat.ToString：元の値に戻る最短の桁、負の0は`-0`、小数点の位置が最初の桁から右へ9桁を超えるか左へ3桁を超える場合は`d.dddE+XX`）をモジュールの中で作り、aloe.print_stringを呼びます。aloe.print_float(f32)はimportしません（決定0096）。不足または呼出し不能なimportは標準WASMの生成時検査で失敗します。callback例外は伝播し、それ以前に完了したGC.debug書込みを保持します。スカラーprintを使わないモジュールはimport不要です。string／object／arrayのprintと他のhost機能は未対応です。

  > <a id="wasm-string-array-values"></a>直接WASMの文字列・配列（決定0081）：string と、固定長の int[]・float[]・bool[]・byte[]・char[]・string[]・enum の配列を、ローカル変数と、モジュール内部の関数どうしの引数・戻り値で使えます。対応する操作は、文字列リテラル、`+`、`==`／`!=`、`print` と、配列リテラル、添字の読み書き、`Length`、`foreach`、同一性の比較で、結果はVMと同じです。範囲外の添字はtrapです。値は WebAssembly GC の参照で、回収は実行環境が行います。そのため、このモジュールには WasmGC に対応した実行環境（Node.js 22、Chrome 119 以降）が必要です。スカラーだけのモジュールには不要です。`print(string)` はホスト関数 `aloe.print_string(externref)` を呼び、ホストはエクスポートされた `aloe_string_length(ref): i32` と `aloe_string_char(ref, i32): i32`（UTF-16コード単位）で中身を読みます。文字列・配列を引数か戻り値に持つ関数はエクスポートしません。[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)（2026-12-22）からはエクスポートします（[境界の注記](#wasm-boundary)）。配列リテラルは10000要素までです。通常のコンパイルで作った .aloebc には文字列・配列の型情報がないため、aloe2wasm にはソースを渡してください。List・Set・Map、入れ子・decimal・struct・object の配列はこの決定の範囲外でした。決定0091と決定0097（項目5）から使えます。

  > <a id="wasm-class-objects"></a>直接WASMのclassオブジェクト（決定0089、13a、2026-12-09）：class（`extends`、virtualとoverrideのメソッド、trait を含む）、メソッドとgetだけのプロパティを契約に持つinterface、コンストラクタ、インスタンスのフィールド、publicプロパティのget、静的フィールド、静的プロパティ、静的メソッド、classとinterfaceの間の `is` と `as`、`lock` は、直接WASMでもVMと同じ結果になります。オブジェクトは WasmGC のレコードで、例外の値（決定0082）と同じ `(array (mut anyref))` です。要素0にclass名を持ち、その後にフィールドが続きます。int と float のフィールドは箱に入れ、bool、byte、char のフィールドは i31 にします。virtual、interface、traitビューの呼び出しは、呼び出し箇所の記述子ごとに生成する関数を通り、class名を比べて実装を選びます。静的フィールドは書き換え可能な anyref のグローバルです。`as` の失敗は InvalidCastException、無効な参照（一度も代入していない参照フィールドなど）の使用は InvalidReferenceException になり、メッセージはVMと同じです。捕まえなければトラップします。一度も代入していないスカラーや文字列のフィールドの読み取りは、VMでエラーになるのと同様にトラップします。直接WASMは1つのスレッドで動くため、`lock` は対象が有効かだけを検査し（InvalidReferenceException「lock target is null or invalid.」）、所有者や再入の回数を持ちません。`guarded`・`own`・`owners` のコンパイル時の検査はVMと同じです。オブジェクトを引数や戻り値に持つ関数はエクスポートしません。プロパティのset、オブジェクトのprint、配列・Mapへのキャストはコンパイルエラーです。List、Set、Mapは13c-2で対応します。Taskは[Taskの注記](#wasm-tasks)、struct・箱・オブジェクトの配列は[値の注記](#wasm-values)を参照してください。[決定0106](../decisions/0106-wasm-object-with-and-unimplemented-calls.md)（2026-12-22）から、オブジェクトと名前付きの箱を対象にした `with` ブロックを使えます。実装したクラスのないinterfaceやtraitのメソッドとプロパティの呼び出しを含むソースもコンパイルできます。その型の参照は必ず無効なので、VMと同じく、引数を評価する前に `InvalidReferenceException` になります。

  > <a id="wasm-tasks"></a>直接WASMのTask（決定0090、13b、2026-12-11）：Taskの生成、フィールド、`start()`、`stop()`、`delete`、メソッドの呼び出し（呼び出した場所で実行します）、`tick()`、Taskが自分を削除する場合は、直接WASMでもVMと同じ結果になります。Taskはオブジェクトと同じレコードで、要素0に型名、続いて番号、状態、実行中の入口の数、スロット、型の番号を持ち、その後にフィールドが続きます。Taskの型ごとに、スロットの表と空きスロットのスタックをグローバルに持ちます。VMのTaskプールと同じく、新しいTaskはその型で最後に空いたスロットを再利用し、番号は1から増えるだけで、Taskの `print` は `task#` と番号を表示します。`tick()` は、実行中のTaskを型の宣言順、次にスロット順で控え、その間に削除されていないものの `run()` を呼びます。`run()` から出た例外は `tick()` から出て、後の `tick()` は続けて動きます。失敗したコンストラクタはそのTaskを削除します。削除したTaskを使うと、VMと同じメッセージの InvalidReferenceException になります。Taskが自分を削除すると、`finally` だけが受け取る内部専用の例外を投げます。型のない catch を含め、catch はこれを捕まえません。その `finally` の中の catch は新しいエラーを処理でき、`finally` から出たエラーはTaskの入口の呼び出し元へ届き、それ以外ではその呼び出しは普通に戻ります。Taskを引数に持つ関数はエクスポートしません。決定0101（2026-12-20）から、Taskを使うモジュールの2つのエクスポートで、ホストはVMのLastTaskFailureと同じ内容を読めます。`aloe_task_failure_id()` は、`tick()` で最後に `run()` が失敗したTaskの番号（i64）を返し、失敗がなければ0です。`aloe_task_failure_text(part)` は、Taskの型名（0）、メソッド名（1）、例外の型名（2）、メッセージ（3）の文字列の参照を返し、なければ null です。ホストは `aloe_string_length` と `aloe_string_char` で読みます。次の失敗で上書きし、後の `tick()` が成功しても残り、トラップの後も読めます。VMと同じく、Taskは1つずつ順に実行します。decimalのTaskフィールドは決定0091（13c-3）から使え、VMと同じ結果になります。

  > <a id="wasm-values"></a>直接WASMのstruct・箱・オブジェクトの配列（決定0091、13c-1、2026-12-11）：structの値（リテラル、コンストラクタ、フィールド、入れ子のstruct、プロパティ、メソッド、`with`）、`object` と名前付きの箱（Integer、Byte、Char、Float、String、Boolean）への出し入れ、`ifnot` の有無を問わないプリミティブや箱への `as`、演算での暗黙の取り出し、`unbox`、`invalid`、ローカル・参照のフィールド・配列の要素の `delete`、class・interface・`object`・名前付きの箱の参照の配列は、直接WASMでもVMと同じ結果になります。structの値は例外の値と同じ記録で、フィールドへの書き込みはVMと同じく、変更したコピーを作ります。箱は、要素0にVMの箱の型名（`box:int` など）、要素1に値を持つ記録です。箱に入れるたびに新しい箱ができ、参照どうしの `==` は同じ実体かを比べます。キャストの失敗は InvalidCastException、無効な参照の `unbox` は InvalidReferenceException で、メッセージはVMと同じです。無効な参照は null 参照で表します。参照の配列は WasmGC の `(array (mut anyref))` で、添字の検査は他の配列と同じです。直接WASMの `object` にはclassのオブジェクトと箱を入れられ、decimal は決定0097（項目5）から、List・Set・Map は[決定0100](../decisions/0100-wasm-collection-fields.md)から、配列は[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)（2026-12-22）から入れられます。`object` に入れた配列は、要素0が `array:` と実行時の型名のレコードで包むので、`print`・`is`・`as`・`ifnot` は正確な型を見て、`==` は配列そのものを比べます。結果はVMと同じです。`Result<T>` はpipe（W16）、decimalの値と箱は13c-3（[decimalの注記](#wasm-decimal)）、List・Set・Mapは13c-2（[コレクションの注記](#wasm-collections)）で対応し、structの配列は決定0097（項目5）から使えます。

  > <a id="wasm-collections"></a>直接WASMのList・Set・Map（決定0091、13c-2、2026-12-14）：int、float、bool、byte、char、enum、string と、class・interface・object・名前付きの箱の参照を要素（Mapではキーと値）とするList・Set・Mapのローカル変数、引数、戻り値を、VMと同じ結果で直接WASMへ変換します。対象は、リテラル（Setは重複を最初の位置で1つにし、Mapの重複キーは最初の位置と最後の値を残す）、添字、`Length`・`Count`、`List.Add`・`List.RemoveAt`、Setの `Add`・`Remove`・`Contains`・`Clear`・`UnionWith`・`IntersectWith`・`ExceptWith`、Mapの添字・`Set`・`Remove`・`ContainsKey`、別名、挿入順の `foreach` です。コレクションは共有される1つの記録（実行時の型名、予備の容量を持つ中身の記録、個数）で、SetとMapは線形探索なので、順序は常にVMと同じです。範囲外の添字（IndexOutOfRangeException）、存在しないMapのキー（KeyNotFoundException）、32ビットを超えるint（VmException）は、VMと同じ例外とメッセージになります。コンパイラは各コレクションの完全な型名を、AloeBCの任意の型名セクション（0x06）に記録します。このセクションはコレクションを使う直接WASM用のモジュールにだけ書くため、ほかのモジュールは変わりません。[決定0100](../decisions/0100-wasm-collection-fields.md)（2026-12-20）から、List・Set・Map はクラスのインスタンスのフィールドと `object` にも入れられ、VMと同じ結果になります。フィールドの読み出しはコレクションの型を名前で示し、レコードは箱に入れずにそのまま格納します。print・is・as（ifnot を含む）・== はVMと同じように扱い、print はソースの型（int() など）を表示します。structのフィールドには、言語の規則で参照を入れられません。int()() や int()[] などの入れ子のコレクションは決定0097（項目5）から、コレクションのprintは決定0097（項目3）から使えます。

  > <a id="wasm-decimal"></a>直接WASMのdecimal（決定0091、13c-3、2026-12-14）：decimalのリテラル、ローカル変数、引数、戻り値、classのフィールド、`+ - * / %`、比較、int・byteとの混在、`print`、`to_int`・`to_byte`・`to_float`・`to_decimal`、`object` と `Decimal` への箱詰め（`as`・`ifnot`・`unbox` を含む）は、VMと同じく .NET の System.Decimal と同じ結果になります。decimalは `decimal.GetBits` と同じ並び（96ビットの仮数、小数点の位置、符号）の不変なWasmGCのstructです。生成するヘルパーが32ビット単位の多倍長で正確な結果を求め、.NETと同じ丸め（偶数への丸め、除算は同じ手順）で表現に収め、printはインバリアントの文字列を出します（負のゼロは符号なし）。あふれ、乗算・除算のアンダーフロー検査、0による除算・剰余、変換の範囲エラーは、VMと同じ例外とメッセージになります。decimalの型とヘルパーはdecimalを使うモジュールにだけ入れるため、ほかのモジュールは変わりません。公開する関数の境界のdecimalは、[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)から使えます（[境界の注記](#wasm-boundary)）。decimalの配列とList・Set・Mapのdecimalの要素は決定0097（項目5）から使え、例外のdecimalのフィールドもVMと同じ結果になります。+ は言語の規則で2つの文字列だけを連結します。

  > <a id="wasm-boundary"></a>直接WASMの公開する関数の境界（[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)、2026-12-22）：引数と戻り値が、スカラー・文字列・decimal・int・列挙型・float・bool・byte・char・文字列の配列だけの関数をエクスポートします。他の参照（classのオブジェクト、`object`、struct、Task、List・Set・Map、decimal・struct・オブジェクト・配列の配列）を持つ関数はエクスポートしません。ホストは文字列・配列・decimalを中身の見えない値として持ち、次のエクスポートで作って読みます。モジュールは、関数の型が使う種類のものだけを持ちます。文字列は `aloe_string_new`・`aloe_string_set_char`・`aloe_string_length`・`aloe_string_char`（決定0086）、配列は `aloe_array_length(array)` と、K = `int`（列挙型も、i64）・`float`（f32）・`bool`・`byte`・`char`（i32）・`string` ごとの `aloe_K_array_new(length)`・`aloe_K_array_get(array, index)`・`aloe_K_array_set(array, index, value)`、decimalは `decimal.GetBits` の4つの部分を使う `aloe_decimal_new(lo, mid, hi, flags)` と `aloe_decimal_bits(decimal, part)` です。新しい配列の要素は0（文字列の配列は空の文字列）で、setは要素を範囲に収めます（boolは0以外を1に、byteは下位8ビット、charは下位16ビット）。nullの引数、範囲外の添字、0〜3以外の部分、スケールが28を超えるか他のビットが立ったdecimalのflagsはtrapします。`_start` はスカラーだけのままです。

  > <a id="wasm-pipes"></a>直接WASMの pipe と filter（決定0093、W16 第1段、2026-12-14）：`pipe<T>.create()`・`create(n)`、`write`、`close`、pipe の `foreach`、利用者の `filter` の結合と連結（`|:`、`| filter(f) |`）は、VMと同じ出力・同じ順序になります。main と各 filter は実行文脈で、VMと同じ FIFO の実行待ち行列、待ち行列、1024命令の quantum を持ちます（実行した AloeBC 命令を1つずつ数え、待ちのあと再実行した命令はもう一度数えます。同期呼び出しのプロパティgetterとstaticメンバーは数えず、待つこともできません）。pipe の誤りはVMと同じメッセージの VmException で、catch できます。deadlock はVMと同じメッセージで実行を失敗させ、filter の中で捕まらなかった例外は trap します。pipe を使うモジュールは JSPI のあるホスト（Node 24以降、Chrome 137以降）が必要です。モジュールは `aloe.pipe_switch`（`WebAssembly.Suspending` の関数）と `aloe.pipe_deadlock` を import し、`aloe_pipe_context` を export します。`_start` は `WebAssembly.promising` を通して呼びます。glue は `AloeWasmCompiler.PipeSchedulerScript` です。標準 filter（第2段）：`tolower`、`toupper`、`ltrim`、`rtrim`、`trim`、`lineSplit`、`startswith`、`contains`、`strstr`、`join`、`camelcase`、`pascalcase`、`snakecase`、`quote_meta`、`urlencode`、`urldecode`、`htmlspecialchars`、`htmlspecialchars_decode`、`strip_tags`、`bin2hex`、`base64encode`、`base64decode`、`utf8` は、VMと同じく実行の順番ごとに1歩ずつ動き、VMと同じ結果になります。大文字・小文字の変換、空白、`Regex.Escape` はコンパイルした .NET の表を使うので、別の版の .NET で動く VM とは、新しく追加された Unicode の文字で結果が違うことがあります。第3段（2026-12-15）：条件・switch・while・map の段（決定0055・0056・0077）は、結合した段ごとに型付きのコードへ1回だけ変換します。`pipe<Result<T>>`、`Result.Ok`・`Result.Err`、失敗の素通しと失敗した filter・段の記録を含む Result filter、Err の `Value` と Ok の `Error` の InvalidOperationException は、VMと同じです。コレクション・struct などの値の pipe は参照を渡します。Task と pipe は併用でき、Task のコード（`tick()` の `run()`、Task のメソッド・コンストラクタ）の中で待ちになる pipe の読み書きは、VMと同じ「would block」の VmException で失敗します。第4段（2026-12-16）：`html_entity_decode`（WebUtility.HtmlDecode。名前付き文字参照の表はコンパイラの .NET のもの）、`number_format`（不変カルチャの decimal.ToString。標準書式 C・E・F・G・N・P・R とカスタム書式。.NET が受け付けない書式は値ごとに失敗）、`csvenode`、`csvdecode`、`parse_str`、`json`、すべての `sort`（int・string・byte・bool・char・float・decimal の要素、`desc`、struct のキー指定。VMと同じく安定な並べ替え）は、VMと同じ結果になります。VMが受け付けない入力は、VMでは実行の失敗、直接WASMでは trap になります。第5段（2026-12-16）：ハッシュ `sha256`・`sha1`・`md4`・`crc32` は、VMと同じダイジェストのバイト列を出します。入力の読み方もVMと同じ（sha1・sha256 は1回に最大4096バイト、crc32 はたまっている全バイト、md4 は1回に1バイト）なので、文脈をまたぐ出力の順序も一致します。`shuffle`、AES、zip・tar は直接WASMではコンパイルエラーのままです（決定0093の3）。pipe を使わないモジュールは変わりません。
- このとき、AloeVM 命令セットと WASM 命令セットが近いほど、コンパイラ実装が単純になる。
- 理想的には「AloeVM 命令列をそのまま WASM にシリアライズするだけ」で動作するレベルを目指す。

<a id="vm-ch8"></a>

## 8. Object / lock / Tick 実行モデル

Mutable State の所有単位は Task ではなく **Object** とする。外部 Object は public property によって状態を取得し、public method によって状態変更を要求する。呼び出しはすべて呼んだ場所で実行する（決定0088）。

> <a id="lock-model-status"></a>決定0083（2026-12-05採用）により、この章の Volatile State / CallBuffer / Tick Commit のモデルを、lockによる同期に置き換えました。移行は完了しています。見出しに「決定0088で削除」または「決定0088で置き換え」とある節は記録としてだけ残し、ほかの節は現在の動作を説明します。移行の段階：3 lock・guarded・own・owners を CallBuffer と共存させて追加、4 遅延参照カウント・世代番号付き参照・スタックの位置の表・安全点の確認、5 Volatile State / CallBuffer / Tick Commit / Quiescence の削除、6 直接WASM。段階ごとに判断記録を分けます。Host の同期問い合わせ（8.15）は残します。

> <a id="lock-step5b-vm"></a>移行の段階5b（決定0088、2026-12-08実装）：`async`、Instance / Static CallBuffer、async CallGraph、Tick Quiescence、VMThread pool（`AloeVm.MaxVmThreads`）と Task の通知の待ち行列を削除しました。呼び出しはすべて呼んだ場所で実行し、Task の通知は Task が止まっていてもすぐ実行します。`tick()` は Running の Task の `run()` をソースの順（Task の型、次にスロット）に1回ずつ呼びます。8.4、8.5、8.7〜8.10、8.13、8.16 は削除したモデルの記録としてだけ残します。Volatile / Committed State と Tick Commit（8.3）は段階5cで削除しました。

> <a id="lock-step5c-vm"></a>移行の段階5c（決定0088、2026-12-08実装）：Volatile State、Committed State と Tick Commit を削除しました。Object表の各項目と各 static 型は field の配列を1つだけ持ちます。field・要素・参照slotへの書き込みはすぐに見え、古い参照の辺もすぐに置き換えます。プロパティの問い合わせ（InstancePropertyGet 11 と、問い合わせの印を付けた StaticMemberInvoke 76）は現在の状態を読みます。決定0124からは、メソッドと同じく書き込みもできます。問い合わせ中の書き込みを拒否する検査は削除しました。本書の注記にあるこの検査の記述は、以前の版の記録です。StaticMemberInvoke の最後のオペランドは予約（0）です。`tick()` は Task の `run()` を呼んだあと、実行時の root を更新し、到達できないオブジェクトを解放し、Reference Graph を更新します。`run()` が例外を投げたときは、field・static field・Task の field を巻き戻さずにそのまま投げます。4.4 と 8.3 は削除したモデルの記録としてだけ残します。バイトコード、syscall の番号、AloeBC のコンテナは変わりません。

### 8.1 Object ownership

- class Object は自身の member state を所有する。ほかのコードは、その Object の method と property を通して、またはアクセスを許された `own` / `lock` のブロックの中で変更する（言語仕様19.17〜19.19）。
- それ以外の場所では、外部 Object から class member variable を直接 Read / Write しない。
- 書き込みは、Tick の途中でもすぐに見える（決定0088）。

### 8.2 public property と状態可視性

- public property getter は、どこから呼んでも対象 Object の現在の状態を読む（決定0088）。
- getter の規則は method と同じで、書き込みもできる（決定0124）。
- instance public property は scalar 型の setter を持てる（決定0047）。setter は同期実行する。

### 8.2.1 public static property

- public static property は Object instance ではなく type の static context に属する。
- `TypeName.Property` の TypeName は Object Reference ではなく型 / static 名前空間として解決するため、Object ownership の規則は適用しない。
- getter と setter を定義でき、setter は `TypeName.Property = value;` により同期実行する。

### 8.3 Volatile State（決定0088で削除）

- Object member の Write は Tick 中に Volatile State を直接更新する。
- 実装は全 Object State を copy せず、Dirty Member + Volatile Value の Lazy Copy を使用してよい。
- C# reference VM の現行 prototype は Object table entry ごとに Committed field と dirty な Volatile field overlay を保持する。async method 内の self/internal field read は dirty な Volatile 値を優先し、外部 `public property` query は同 Tick 中でも Committed 値を読む。
- Object Reference 型 field を Tick 中に変更した場合、旧 Committed Reference と新 Volatile Reference の両方を Tick Commit まで strong edge として保持する。これにより同 Tick 内の Query 可視性と GC liveness を一致させる。
- `tick()` は Instance CallBuffer が Quiescence に到達した後に dirty Volatile fields を Committed State へ昇格し、その後 Reference Graph を更新して main へ戻る。
- Tick Commit 後、Volatile State を破棄または reset する。
- **Field 変更履歴を記録する TaskChangeBuffer / Change Record 方式は廃止する。**

### 8.4 Instance CallBuffer（決定0088で削除）

決定0065：VMのCallBufferは1つです。「Instance CallBuffer」（本節）と「Static CallBuffer」（8.7）は、対象Objectごと・型ごとの2つの順序の保証を表す呼び方であり、別々のバッファではありません。

- 各 Object は CallBuffer を持つ。
- C# reference VM は public async instance method を対象 Object、function index、引数列を持つ pending entry として保持する。同一 Object 宛ての call は FIFO で逐次実行し、異なる Object 宛ての call は別 VMThread pool worker で並列実行できる。処理中に enqueue された call も含め、queue と worker が Quiescence になるまで `tick()` は待機する。
- pending entry の target Object と Object Reference 引数は、entry が未処理の間 Runtime Temporary Root として GC から保護する。これは将来の per-Object CallBuffer strong-reference metadata 実装と同じ生存意味を持つ。
- 外部 Object からの public async method call は即時実行せず CallBuffer に enqueue する。
- CallBuffer 追加は排他制御し、Buffer entry は記録順に実行する。
- CallBuffer entry は target Object と Object Reference argument を Call 完了まで Strong Reference として保持する。

<a id="lock-step5a-vm"></a>**移行の段階5a（決定0088、2026-12-08実装）。** 同期の public メソッドは、`CALL` 命令と同じくすぐに実行します。実行時のクラスが必要な呼び出し（`virtual` メソッドと interface の操作）は `Syscall InstanceDispatchCall`（87）を使います。コンパイラは、受け手・引数・記述子の文字列 `Class=index;Class=@index`（`@` は `async` の実装の印）の定数番号・引数の数を積みます。VMは受け手の実行時のクラスを調べ、同期の実装ならすぐに実行し、`async` の実装なら今までどおり CallBuffer に積みます。CallBuffer は段階5bで削除します。

<a id="type-name-text"></a>**型名の文字列（決定0097、2026-12-18）。** `Syscall TypeNameText`（90）は、型名の文字列と、参照またはstructの値を取り出し、`print` が表示する文字列を積みます。無効な参照は `null`、型名が空でなければその型名、空ならヒープのObjectの実行時の型名をソースの書き方に直したもの（`box:int` は `int`）です。コンパイラは `Syscall Print` の前に出します。

<a id="array-to-object"></a>**配列からobjectへ（[決定0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md)、2026-12-22）。** `Syscall ArrayToObject`（91）は、文字列（`array:` と配列の実行時の型名）を取り出し、その下の配列を `object` として残します。直接WASM向けにコンパイルしたコードだけが含みます。コンパイラは配列を `object` に入れる所で出し、直接WASMは配列をその名前のレコードで包みます。VMは参照をそのまま使います。

<a id="numeric-parse"></a>**文字列から数値へ（[決定0120](../decisions/0120-standard-exceptions-and-parse.md)）。** `Syscall IntegerParse`（92）、`ByteParse`（93）、`FloatParse`（94）、`DecimalParse`（95）は、文字列を取り出し、変換した int・byte・float・decimal を積みます。書式と例外は言語仕様の2.4.2のとおりです。文字列以外の値では `VmException` になります。

<a id="array-new-fill"></a>**配列の作成と一括設定（[決定0123](../decisions/0123-new-array-and-fill.md)）。** `Syscall ArrayNew`（96）は、配列の実行時の型名、長さ、全要素の最初の値を順に取り出し、新しい配列を積みます。参照型の要素の値はnull（無効な参照）です。長さが0〜16,777,216の範囲外なら `ArgumentException` です。`Syscall ArrayFill`（97）は、値と配列を取り出し、全要素をその値にします。配列以外と、要素の型に合わない値は `VmException` です。

<a id="function-values-vm"></a>**関数の値（決定0094、第1段、2026-12-16）。** 関数の値は、型名が `<function>` のヒープの Object です。フィールド0が関数番号、残りのフィールドがラムダが取り込んだ値です。コンパイラは `ObjectAllocate` と `ObjectFieldSet` で作ります。`Syscall FunctionValueCall`（88）は、引数の数・引数・関数の値を取り出し、取り込んだ値・引数の順に並べて、`CALL` 命令と同じく関数を呼びます。無効な関数の値、引数の数の誤り、関数の値でない Object は VmException です。ラムダは、取り込んだ値を先頭の引数に持つ普通の関数です。GC はほかの Object と同じくフィールドをたどります。第2段（guarded 関数型）：guarded ラムダは型名 `<guarded-function>` の Object で、引数0が `this` の関数です。`Syscall FunctionValueCallWithOwner`（89）は、引数の数・引数・関数の値・持ち主を取り出します。guarded 関数の値には持ち主・取り込んだ値・引数の順に渡し、`<function>` の値は持ち主を使いません。guarded 関数の値を `FunctionValueCall` で呼ぶと VmException です。第3段（直接WASM、2026-12-17）：直接WASM向けのコードだけ、両方の syscall の operand 1 に、呼び出しの型の文字列（例：`Int,String->Bool`）の定数番号に1を足した値を入れます。VM は使いません。

### 8.5 CallBuffer 順序と決定論（決定0088で削除）

- C# reference VM は CallBuffer と Heap 操作を同期し、同一 target Object 宛ての call を重複実行しない。
- 別 Object 間の処理順は scheduling によって変わる。同じ参照先 Object を複数 worker から操作するコードには所有権規約が必要だが、prototype は参照を辿った Object 所有権を強制しない。
- 完全決定論が必要な場合の Sender Object ID / Sender Sequence / Logical Call Order 等は将来仕様とする。

### 8.6 self call と同期処理

- `targetObject == currentObject` の self call は、ほかの method 呼び出しと同じく同期実行する。
- private / protected instance method は同期実行でき、戻り値を持てる。
- 通常 function と通常 static method は同期実行し、戻り値を持てる。

### 8.7 Static CallBuffer（決定0088で削除）

- public static async method は class / type ごとの Static CallBuffer を使用する。
- C# reference VM は type ごとの Static CallBuffer を FIFO で処理し、同一 type の call は同時実行しない。異なる type の call は並列実行できる。処理中に enqueue された call も同じ Tick 内で処理する。

### 8.8 async CallGraph（決定0088で削除）

- public async instance method と public static async method を CallGraph 解析対象とする。
- async → async call を edge とし、自己循環を含むすべての cycle を Compile Error とする。
- 動的 dispatch は静的に到達可能なすべての call 先候補を Graph に含め、必要なら最終 link 時にも検証する。
- SCC 等のアルゴリズムで cycle を検出できる。

### 8.9 Tick 中に生成された Call（決定0088で削除）

- Tick 開始時に存在した Call だけでなく、async method 実行中に enqueue された新規 Call も同じ Tick 中に実行する。
- 通常の CallBuffer entry は次 Tick へ持ち越さない。

### 8.10 Tick Quiescence（決定0088で削除）

```
Running async method count == 0
AND
all Instance CallBuffers == empty
AND
all Static CallBuffers == empty
AND
Scheduler pending work == 0
```

上記をすべて満たした状態を Tick Quiescence とする。新しい Call が追加された場合は Quiescence ではない。

### 8.11 main() と tick()

- `main()` はプログラム開始時に一度実行される Root Scope / Tick Driver である。
- main scope から直接または間接的に参照可能な Object Reference 集合を言語意味論上の Root とする。
- `tick()` は main からのみ呼び出せる Runtime intrinsic または専用 statement とする。
- `tick()` は同期実行する。return 時には、Running の各 Task の `run()` を1回ずつ呼び終え、到達できない Object を解放し（4.11）、Reference Graph / Reference Group / Reference Count の更新が完了している。Object の移動と Bank の解放（Plan / Sweep / Move / FreeBlock）は `tick()` から分離する。
- main が return するとプログラムを終了し、残存 Object Graph / Reference Group は破棄可能とする。

### 8.11.1 組み込み用の VM（決定0085）

- `AloeExternRegistry` は extern static method の実装（.NET のデリゲート）を完全修飾名で保持する。int は long または int、float は double または float、enum は .NET の enum・long・int に対応する。
- `new AloeVm(module, settings, externs)` は VM を作るときにモジュールを確かめる。プログラムが呼ぶ extern メソッドがすべて型の合う実装で登録済みでなければ、`VmException` でそれらをすべて示す。syscall 86 `HostCall`（オペランドは名前とシグネチャの文字列定数）がフレームの引数で実装を呼ぶ。AloeBC のコンテナ形式と既存の opcode は変えない。
- `AloeHost.Load(module, settings, externs)` は VM を作り、`main` を初期化として1回実行する（`InitResult`）。その後 `host.Call("update", AloeValue.FromFloat(dt))` で、トップレベル関数または public static 同期メソッドを名前で呼び、戻り値を受け取る。ヒープ・オブジェクト・static 状態は呼び出しの間ずっと残る。`Call` は `tick()` を実行しない。`tick()` は `main` からしか呼べないため、呼び出した関数の中でも実行できない。外へ出た Aloe の例外は `AloeScriptException`（TypeName・ScriptMessage）となり、VM は引き続き使える。1つの host への呼び出しは重ねられず、重なった呼び出しはエラーとなる。

### 8.12 VM Tick pipeline

```
tick()
  ↓
Running の Task の run() をソースの順に（決定0088）
  ↓
Runtime Temporary Reference の更新
  ↓
到達できない Object / Reference Group の解放
  ↓
Reference Graph / Reference Group の更新
  ↓
tick() return
```

### 8.12.1 明示 GC Runtime intrinsic

- `GC.debug` は Runtime が提供する読み書き可能な `public static property<bool>` とし、main から参照 / 変更できる。true の間は Reference Graph / Plan / Sweep / Move / FreeBlock 等の GC 診断ログを出力し、false で停止する。VM instruction trace の有効状態とは独立し、GC の生存判定や budget を変更しない。
- GC work の完了ログには計測可能な範囲で `elapsedMs`、`heapUsedBytes`、`heapReservedBytes` を含める。C# reference VM は参考値として `System.GC.GetTotalMemory(false)` による `managedBytes` も出力する。
- C# reference VM の GC debug は `[GC] Timing:` として `referenceGraphMs` / `planMs` / `sweepMs` / `moveMs` / `freeBlockMs` / `totalMs` を個別に出力し、cold-start や特定 phase のコストを判別できるようにする。
- `heapUsedBytes` は現在 live な Aloe Object が占有する固定長 Heap Slot の合計 byte 数、`heapReservedBytes` は現在確保されている全 Bank の容量合計とする。
- program 実行中に GC debug が一度でも true になった場合、C# reference VM は program 終了時に `[PERF] Program end` を出力する。`elapsedMs` は VM entry point 実行開始から終了までとし compile 時間を含めない。`gcElapsedMs` は同一 program run 中に実行した GC work の累積時間とする。
- `[PERF]` summary は Host managed heap の切り分け用に `managedStartBytes` / `managedBytes` / `managedDeltaBytes`、同一 program run 中の Host managed allocation 増分 `allocatedDeltaBytes`、および .NET GC collection 回数差分 `hostGcGen0` / `hostGcGen1` / `hostGcGen2` を出力してよい。これらは Aloe Heap の生存判定とは独立した Host 診断値であり、診断のために Host GC を強制実行してはならない。
- REPL 実装は GC 診断ログの出力先を REPL セッション出力へ接続してよい。
- `GC.require()` は main からのみ呼び出せる Runtime intrinsic とする。VM は現在の stack / frame local 等から Runtime Temporary Reference を更新し、通常の GC budget 内で 1 回の Plan / Sweep / Move / FreeBlock work を進める。
- `GC.require()` で Plan が完了しない場合、active Plan を後続の GC work に持ち越してよい。
- `GC.finish()` は main からのみ呼び出せる blocking Runtime intrinsic とする。active GC Plan が存在する場合、その現在要求された GC cycle が PlanCompleted になるまで同期的に処理する。active GC Plan が存在しない場合は no-op とし、新しい Plan / GC cycle を開始してはならない。
- `GC.finish()` は Object / Reference Group の生存判定規則を変更しない。完了を保証するため、実装はこの明示操作中だけ通常の移動 Object 数 / byte 数 budget を一時的に緩和してよい。
- VM は memory pressure 等に応じ、安全な実行点で `GC.require()` 相当の自動 GC を開始してよい。明示 API は通常の自動回収を無効化しない。

### 8.13 VMThread Pool と Scheduling（決定0088で削除）

- C# reference VM は worker ごとに operand stack と call stack を分離する。`AloeVm.MaxVmThreads` が worker 数の上限を定め、既定値は processor 数である。
- 同一 Object の Instance CallBuffer と同一 type の Static CallBuffer は同時に一件だけ実行し、異なる Object / type の call は並列実行できる。
- Heap 操作は同期する。Heap 構造と個々の field 操作を保護するが、複数 Object にまたがる transaction や、引数から辿れる Object の所有権までは保証しない。
- Host syscall callback は VM ごとに直列化する。Pipe 状態も同期し、worker 内の blocking pipe 操作は suspend せず VM error にする。
- `tick()` の worker queue 処理中は GC を実行できない。新規 enqueue を含む worker が終了してから Volatile State を commit する。
- 同期 Browser host は monitor の待機を使わず、現在の thread で CallBuffer を順に処理する。呼び出しは tick() まで遅延し、Object / type ごとの FIFO と最後の commit を維持する。新たに enqueue された呼び出しも戻る前に処理する。MaxVmThreads による Browser worker の並列化は行わない。

### 8.14 Game Frame との分離

- VM Tick と Game Render Frame は同一概念ではない。
- VM は Renderer / VSYNC / Frame Clear / GPU を認識しない。
- Host Runtime は Input 処理 → Aloe commands → tick() → Physics → Render 等の順で VM Tick を利用できる。

### 8.15 Host synchronous Query

- Keyboard.isDown / isPressed 等、Host 状態を同期的に問い合わせる static method を提供できる。
- C# reference VM は登録済み Host syscall callback を直列化する。この callback 経路外で Host state を共有する場合の安全性は Host 側の責任である。

### 8.16 async failure と Tick atomicity（決定0088で置き換え）

<strong>段階5b（2026-12-08）。</strong>3種類の `on error` と `CallBuffer.onError` を削除した。例外はC#と同じくメソッドの呼び出し元へ伝わる。Task の `run()` から出た例外は `tick()` の失敗になり、VMは失敗を `LastTaskFailure` に記録して `tick()` から投げ、次の `tick()` を受け付ける。Host の副作用は巻き戻さない。syscall 67 CallBufferSetErrorHandler は削除し番号は欠番として残す。68 ExceptionTypeTest、69 ExceptionCast、70 ErrorHandlerRethrow は残す（filter の `on error` と catch が使う）。以下は以前のモデルの記録である。

決定0065（2026-11-29実装）。public asyncインスタンスメソッド、public static asyncメソッド、Taskの通知から漏れた例外は、次の3段で処理する。(1) 呼び出し先のクラス（派生クラスを基底クラスより先に照合）、`static on error` の場合はその型、またはTask宣言の、最初に一致した `on error`。呼び出し先と同じ直列の文脈で実行し、Taskの場合は `this` をそのTaskとする Taskエントリとして実行する。(2) `CallBuffer.onError` に設定した自由関数。(3) Tick全体の失敗。いずれかの段が正常に終了すれば処理済みとし、失敗した呼び出しが途中まで行った変更は残してTickを続ける。 `throw;` は同じ例外を次の段へ渡し、新しい例外はそれに置き換わる。並列のworkerで失敗が起きても、 `CallBuffer.onError` の呼び出しはVM内で1つずつ直列に行う。`tick()` がCallBufferを処理している間に `CallBuffer.onError` を設定するとVMエラーとなり、Tickが失敗する。

Tick全体の失敗では、実行中のworkerを合流し、未開始の呼び出し・通知とTick中に積まれたものを破棄し、そのTickの全Volatile StateとTaskの fieldの変更を捨て、最初に記録した例外を `tick()` から投げる。複数の失敗を記録した場合はメッセージに件数を含める。その後VMは次の `tick()` を受け付ける。失敗したTickで作成した新しいObjectは削除せず、失敗前に完了したHost副作用も巻き戻さない（H12）。ハンドラー表はモジュールの定数に格納し、syscall 67 CallBufferSetErrorHandler、68 ExceptionTypeTest、 69 ExceptionCast、70 ErrorHandlerRethrow を末尾に追加した。opcode、既存のsyscall番号、AloeBCコンテナは変更していない。

<a id="lock-execution"></a>

### 8.17 lockの実行（決定0083）

- `lock(x)` はC#と同じ意味で、対象ごとの排他制御を行います。VMが持つのはlockの管理情報（持ち主のコンテキストと再入の回数）だけで、そのオブジェクトを初めてlockしたときに作ります。
- 同じコンテキストからの再入は回数を増やし、待ちません。
- lockのブロックを抜けると、例外で抜けた場合も含めて1段解除します。書いた内容は元に戻しません。
- `guarded`・`own`・`owners` はコンパイル時の規則です（言語仕様19.17〜19.19）。VMは実行時に検査せず、own ブロックに対しては何もしません。
- lockなしの読み書きは、その時点の値を扱います。64ビット以下の値と参照は書きかけの値が見えず、`decimal` と struct は見えることがあります（C#と同じ）。
- メソッド呼び出しは呼び出し側のスタックですぐ実行します。積み込んで後で実行する呼び出しはありません。

> <a id="lock-step3a-vm"></a>実装状況（決定0084、段階3a、2026-12-06）：syscall の `LockEnter`（84）と `LockExit`（85）は、対象の参照をスタックから取ります。持ち主は OS のスレッドとスケジューラのコンテキストの組です。同じ持ち主の再入は回数を増やし、別の VMThread は待ちます。同じ OS スレッドの別のコンテキストからの lock は、デッドロックにせず VM のエラーにします。呼び出しのフレームごとに保持中の lock を記録し、例外は巻き戻したフレームの lock をすべて解除し、捕まえたフレームではハンドラーを設定した後に取った lock を解除します。通常の出口と `return`・`break`・`continue` の前には、コンパイラが `LockExit` を出します。

<a id="lock-tasks-safepoints"></a>

### 8.18 タスクと安全点

- 開始したタスクは、Tickをまたいで動作中のままです。止めるか削除するまで、`tick()` のたびに `run()` を1回呼びます（決定0088）。
- `tick()` は安全点です。不要になったオブジェクトを解放します（4.11）。移行の段階4（決定0087）から、`tick()` の最後（Task の `run()` を呼び終えた時点）で到達できないオブジェクトを解放します。段階5c（決定0088）で、Volatile の確定を取り除きました。
- `GC.require()` も安全点です。オブジェクトを解放し、8.12.1のとおり予算の範囲で移動と Bank の解放を進めます。`GC.finish()` はそれを最後まで進めます。
- コンパイラは、ループの先頭や関数呼び出しに安全点の確認を入れません。Tickをまたいで別のスレッドで動くコードがない間は不要です。
- 並列 `map` は要素のlockを自動では取りません。

<a id="lock-removed"></a>

### 8.19 移行の段階5で取り除くもの

- Volatile State と Committed State（8.1〜8.3）、Instance / Static CallBuffer（8.4、8.5、8.7）、async CallGraph（8.8）、Tick中に生成された呼び出しと Tick Quiescence（8.9、8.10）、Tickの処理順のうち Volatile の確定に関わる段（8.12）。
- 段階5b（2026-12-08）で、CallBuffer、async CallGraph、Tick Quiescence、VMThread pool、Task の通知の待ち行列（8.4〜8.10、8.13）と、`on error`（8.16）を取り除きました。syscall 10 InstanceAsyncEnqueue、19 StaticAsyncEnqueue、20 InstanceVirtualAsyncEnqueue、67 CallBufferSetErrorHandler は削除し、番号は欠番として残します。
- 段階5c（2026-12-08）で、Volatile State、Committed State と Tick Commit（8.1〜8.3、8.12）を取り除きました。syscall と opcode は変わりません。

<a id="lock-direct-wasm"></a>

### 8.20 lockモデルでの直接WASM

- 直接WASMも同じコンパイル時の検査を使います。
- 直接WASMは1つのスレッドで動くため、lockは対象が有効かだけを検査し、所有者や再入の回数を持ちません（決定0089。ここで予定していた再入の回数を改めました）。メモリの安全性は WasmGC に任せます。

<a id="lock-vm-open"></a>

### 8.21 未決事項

1. `GC.require()` / `GC.finish()`（8.12.1）と安全点の関係：決定0087で決めました（8.18）。`tick()` は移動せずに解放し、`GC.require()` は予算の範囲で解放と移動を進め、`GC.finish()` は最後まで進めます。
2. CallBuffer なしでの Task の通知と `on error`：決定0088で決めました。通知は呼んだ場所ですぐ実行し、filter 以外の `on error` はすべて削除しました。

<a id="vm-ch9"></a>

## 9. 未決事項・TODO

### 9.1 まだ決まっていない事項

1. 決定0124で解決：property getter の規則はメソッドと同じである。
2. 将来、コードを複数の thread で動かす場合に、一般の mutable global variable / mutable static field と settable public static property の共有状態をどう同期するか。
3. 決定0083で解決：参照で共有した Object は `lock` で守る。
4. 決定0088で解決：constructor はほかの Object を呼んだ場所で呼ぶため、`this` が非同期に流出することはない。
5. 決定0065・0067・0088で解決：Tick failure では Host 副作用を rollback しない。例外は呼び出し元へ伝わり、Task の `run()` から出た例外は `tick()` の失敗になる（8.16）。
6. 決定0088で解決：Static CallBuffer はない。
7. 決定0124で解決：`tick()` の中の順序は決定0088・0090で決まる。入力を記録して再生する機能は、1.0の範囲に含めない。
8. 決定0088で解決：書き込みはすぐに見えるので、1 Tick の遅れはない。
9. Object Reference property と Collection 内 Object Reference の Graph edge 規則。
10. Reference Group merge / split / Dirty 局所 SCC 更新アルゴリズム。
11. 決定0090で解決：`tick()` の中で作った Task は、次の `tick()` から動く。
12. 決定0067で解決：Host の副作用は遅らせず、元に戻さない。
13. 同一 Tick 中の Pipe データ可視性。

### 9.2 将来の拡張候補

- JIT コンパイル層（ホット関数のネイティブコード化）
- デバッガフック（ブレークポイント・ステップ実行・変数ウォッチ）
- プロファイラ API（実行時間・割り当てメモリの計測）
- 分散実行（複数プロセス／ノードにまたがる pipe のサポート）

> 現在の仕様書の内容だけでも、**Aloe コンパイラ / C# 実装の AloeVM / aloe2wasm のプロトタイプ**は実装可能なレベルを目指している。\
> ただし、命令セット表やメモリ管理の細部は試行錯誤しつつブラッシュアップしていく前提。

---

<a id="editor-notes"></a>

## Appendix: 生成AI 向け編集ポリシー（仕様書本文ではない）

この付録は、AloeVM 仕様書を生成 AI（例: ChatGPT）で編集する際のルールを示すものであり、仕様書本文の一部では**ない**。本文の技術的内容よりも優先されることはない。

- 本文の技術内容・仕様の意味を変更しないこと。誤字脱字の修正や、明らかな表記ゆれの統一は許可されるが、アルゴリズムや仕様の挙動を変えてはならない。
- 章立てや見出しの順序は、ユーザーから明示的な指示がない限り変更しないこと。
- 既存のサンプルコードや擬似コードのロジックは保持し、見た目だけの書き換え（不要な大文字小文字変更など）は行わないこと。
- 「別資料で管理する」と明記された内容（例: 命令セット詳細）は、この仕様書内に勝手に再展開しないこと。詳細が必要な場合は「AloeVM 命令セットリファレンスを参照」といった参照文の追加にとどめる。
- メタ情報を更新する場合、ヘッダ内の `edit-version` と `edit-date` を必ず更新すること。
- **時刻の扱い:**
  - `edit-date` には、必ず **Asia/Tokyo の現在時刻** を使用すること。
  - 形式は ISO 8601（例: `2025-12-03T11:45:54+09:00`）とし、年月日・時分秒・タイムゾーンオフセットを含めること。
  - 推測や他タイムゾーンの時刻を用いてはならない。生成 AI は、ユーザーから与えられた現在時刻（または専用ツールから取得した Asia/Tokyo の現在時刻）をそのまま書き込むこと。
- この付録自体は、必要に応じて追記・修正してよいが、その場合も本文の仕様内容には影響を与えないようにすること。

> <a id="reference-cast-runtime"></a>参照cast runtimeプロトタイプ（2026-10-13）：Syscall 25 ObjectCastはString記述子、値の順にpopし、有効な元のObject参照を返します。値種別、Null、無効なハンドル、runtime型が不適合ならInvalidCastExceptionです。Syscall 26 ObjectTryCastは同じ入力を取り、参照（失敗時はNull）、成功Boolの順にpushします。両方とも記述子不正はVmExceptionです。object記述子は有効なヒープObject全般、class:Base|Derivedは重複のない識別子とruntime TypeNameの完全一致、array:int[]等は対応済みの配列型名の完全一致を要求し、末端の型名と階層数も検査します。class対象リストはコンパイラーの既存の型名許可リストを再利用し、独立した継承／真正性メタデータは追加しません。検査は割り当て、ヒープ変更、オブジェクト複製、参照の消費を行いません。コンパイラーはtryの成功フラグで分岐してifnot代替式を失敗時だけ評価し、代替参照もObjectCastで検査します。getter Query内の検査は読み取り専用で、rootと後続の状態読み取りは既存VM規則に従います。scalar変換は未対応です。直接WASMは[決定0089](#wasm-class-objects)で対応しました。boxing／非消費取り出しは以下に記載します。[参照castの設計判断（英語）](../decisions/0003-checked-reference-casts.md)を参照してください。

> <a id="primitive-cast-runtime"></a>primitive同型cast runtimeプロトタイプ（2026-10-13）：Syscall 27 PrimitiveCastと28 PrimitiveTryCastはString記述子、値の順にpopします。正規記述子はint、byte、char、float、decimal、string、boolで、ソースbooleanはboolへ正規化します。値種別の完全一致を要求し、intは符号付きint32範囲、floatは有限binary32値を検査します。Castは元の値を返すかInvalidCastException、TryCastは値／Null、成功Boolの順にpushします。不正またはString以外の記述子はVmExceptionです。scalar同型検査は変換や解析を行いません。型一致boxの取り出しとboxingは以下に記載します。コンパイラーの分岐でifnotを遅延評価し、代替値も再検査します。ソースenum／struct／pipe検査で型境界を維持し、任意バイトコードのInt値にenumタグはありません。直接WASMは[決定0091](#wasm-values)で対応しました。[primitive castの設計判断（英語）](../decisions/0004-primitive-identity-casts.md)を参照してください。

> <a id="boxing-runtime"></a>primitive boxing runtimeプロトタイプ（2026-10-13）：Syscall29 PrimitiveBoxは有効なprimitiveをpopし、box:<正規型名>の新しい1フィールドヒープobjectを割り当て、値を初期化してハンドルをpushします。既存ヒープロック内で完了します。型名はint／byte／char／float／decimal／string／boolで、int32／有限float範囲を割り当て前に検査し、不正な生の入力はVmExceptionです。Syscall27／28は、有効な型一致・1フィールドbox値の取り出し後にも値種別と範囲を検査します。参照は消費しません。無効参照、未初期化、構成／値種別不一致、不正な値はInvalidCastExceptionまたはtryのNull／falseです。取り出しは現在値を読み、ソースにbox書き込みAPIはありません。生のhostはヒープ値を変更でき、記述子・構成・値の整合に責任を持ちます。任意のIntバイトコードからソースenum型を復元しません。既存rootと参照数付きヒープ辺がboxを保持し、primitive／String値は出方向のObject辺を追加しません。codec／opcodeは変更せず、直接WASMは[決定0091](#wasm-values)で対応しました。名前付きbox APIは以下に記載します。[boxingの設計判断（英語）](../decisions/0005-primitive-boxing.md)を参照してください。

> <a id="named-box-runtime"></a>名前付きbox runtimeプロトタイプ（2026-10-13）：ObjectCast／ObjectTryCastは正規対象box:int／byte／char／float／decimal／string／boolにも対応し、有効参照・記述子完全一致・1フィールド構成・primitive値種別／範囲を検査します。記述子不正はVmException、型不一致・無効参照・値不正はInvalidCastExceptionまたはtryのNull／falseです。名前付きconstructor／ToXxxは既存PrimitiveBox／PrimitiveCastと参照castを再利用し、格納構成とIDを維持します。末端box配列記述子box:int[]等も同じ有効なbox値を検査し、入れ子階層は完全一致を要求します。既存参照辺／rootの規則に従い、新しいopcode、syscall ID、codec形式、ソースからの値変更APIは追加しません。生の呼び出し元は記述子・構成・値の整合に責任を持ちます。[名前付きboxの設計判断（英語）](../decisions/0006-named-box-types.md)を参照してください。

> <a id="local-reference-runtime"></a>ローカル参照有効性runtimeプロトタイプ（2026-10-13）：Syscall30 PrimitiveUnboxは正規primitive String記述子、参照の順にpopし、有効なObjectと型一致box値を検査してprimitiveをpushします。無効参照はInvalidReferenceException、型不一致／値不正boxはInvalidCastException、記述子不正はVmExceptionです。Syscall自体はローカル／ヒープを変更せず、コンパイラーが成功後だけ無効マーカー生成／StoreLocalで元のローカルを消費します。Syscall31 ReferenceRequireLiveは有効なヒープハンドルを保持して返すかInvalidReferenceExceptionです。Syscall32 ReferenceInvalidは既存AloeValue.Nullをソース無効マーカーとしてpushし、AloeBC定数形式を維持します（Null定数は未対応のままです）。既存StoreLocalと比較規則で繰り返し可能なdeleteと==／!= invalid検査を実装します。既存root／強参照／GCを使用し、マーカー生成をソース上の代入許可と混同しないでください。旧VMは新しいSyscall IDを実行できません。[ローカル参照有効性の設計判断（英語）](../decisions/0007-local-reference-validity.md)を参照してください。

> <a id="reference-slot-runtime"></a>参照slot runtimeプロトタイプ（2026-10-13）：Syscall33 ReferenceArrayInvalidateと34 ReferenceFieldInvalidateは添字、ownerの順にpopし、有効owner／範囲内参照slotを検査し、既存ヒープsetterでslotを無効化します。Syscall35 ReferenceFieldGetはObject／Null参照fieldを現在の状態から読み、primitiveの生のfield読み取り契約は維持します。参照配列のArrayGetは無効Nullマーカーを許可し、ArrayCreate／ArraySetはNull参照要素を引き続き拒否します。コンパイラーはowner／添字を一度評価してroot付きで保持し、Syscall30で取り出した後だけ無効化し、deleteでは要素読み取りを行いません。古い参照辺はすぐに取り除きます（決定0088）。物理破壊、新しいGC方式、値種別、codec／opcode格納形式は追加しません。旧VMは新しいID33／34／35を実行できません。独立したfield型表を追加しないため、生のfield helperは呼び出し元のfield／値整合を信頼します。[参照slot消費の設計判断（英語）](../decisions/0008-reference-slot-consumption.md)を参照してください。

> <a id="list-mutation-runtime"></a>変更可能List runtime（2026-10-14）：Syscall36 ListAddは値・List handleをpopし、厳密な要素型検査後に同じList ObjectIdへ末尾追加します。Syscall37 ListRemoveAtはint添字・handleをpopし、既存範囲を検査して該当要素を除き後続を左へ詰めます。別名は同じruntime objectを参照し、Lengthと要素の更新を共有します。変更はproperty getterを含めてすぐに見えます（決定0088）。commitまで旧／新双方の参照辺を保持し、commit時に旧辺を除きます。決定0124からは、property getterの中でも両syscallを実行できます。Heap field容量は安定ObjectIdを保ったまま必要に応じて再配置します。opcode／codecは変更しません。旧runtimeはSyscall36／37を認識しません。[設計判断（英語）](../decisions/0014-resizable-list-operations.md)を参照してください。

> <a id="set-runtime"></a>基本Set runtime（2026-10-14）：記述子はset:\<element-array-descriptor>です。ArrayCreateは要素を検証し、値の等価性で重複を除き、最初の挿入順を保持します。Syscall38 SetAdd／39 SetRemoveは値、live Set handleの順にpopし、記述子に対する要素型検証後、同じobjectをresizeします。既存値のAddと未存在値のRemoveはno-opです。Syscall40 SetContainsは値、handleをpopしてBoolをpushし、現在のfieldを読みます。Syscall48 SetClearはlive Set handleをpopし、全要素を削除してSet ObjectIdを維持します。空SetのClearはno-opです。Syscall49～51 SetUnionWith／SetIntersectWith／SetExceptWithはsource、destination handleの順にpopし、Set descriptorの完全一致を要求してdestinationを変更します。ObjectIdと挿入順を保ち、和集合はsourceにある新しい要素だけ追加します。同一Setを両引数に指定しても安全です。ArrayLengthはSet Countを返し、ArrayGetはforeach反復に使えます。ArraySetはSet handleを拒否します。変更はObjectId、別名、heap edgeを維持し、すぐに見えます（決定0088）。property getterの中でも変更できます（決定0124）。sourceはprimitive scalar、string、enum、静的に名前を指定したclass referenceに対応し、class referenceはObjectId identityで比較します。struct、generic object reference、その他の参照は未対応です。opcode／AloeBC形式は変更せず、旧VMはSyscall38～40と48～51を認識しません。直接WASMは[決定0091](#wasm-collections)で対応しました。[基本Setの設計判断（英語）](../decisions/0015-basic-set-subset.md)を参照してください。

> <a id="map-runtime"></a>基本Map runtime（2026-10-14）：map:\<key-array-descriptor>|\<value-array-descriptor>はkey/valueペアを交互のheap fieldに格納します。class key／value descriptorには内部区切り|が含まれるため、keyとvalue descriptorの候補検証によりMap delimiterを決定します。keyはprimitive scalar／enum／class配列descriptor、valueは加えてobject[]、class配列、名前付きbox配列に対応します。Syscall41 MapCreateはペア数・descriptor・逆順のkey/valueペアをpopし、記述子と各値を検査して有効なMap handleをpushします。重複キーは最初の位置と最後の値を保ちます。Syscall42 MapGetはkeyとhandleをpopして値をpushし、存在しないkeyはKeyNotFoundExceptionです。Syscall43 MapSetはvalue・key・handleをpopして追加または上書きします。Syscall44 MapRemoveはkey・handleをpopし、存在しないkeyは何もしません。Syscall45 MapContainsKeyはkey・handleをpopしてBoolをpushします。Syscall46 MapCountはhandleをpopしてペア数をpushします。Syscall47 MapKeyAtはint index・handleをpopして挿入順のkeyをpushし、有効handle・ペア構成・index範囲を検査します。現在のfieldを読みます。Mapの参照keyとvalueは既存の強参照edgeを使います。変更はObjectId／別名を維持し、property getterの中でも行えます（決定0124）。Map descriptor完全一致のcastに対応します。検索は線形でhash／性能保証はありません。旧VMはSyscall41～47を認識せず、opcode／AloeBC形式は変わりません。直接WASMは[決定0091](#wasm-collections)で対応しました。[基本Mapの設計判断（英語）](../decisions/0016-basic-map-subset.md)を参照してください。

> <a id="catch-exception-info-bindings"></a>Syscall52 CaughtExceptionInfoは入力なしで、現在のframeの最も内側の捕捉済みExceptionDispatchInfoからMessageとTypeNameのstring fieldを持つExceptionInfoを積みます。同じframeに捕捉中の例外がなければVmExceptionとなり、呼出元のhandlerは引き継ぎません。コピーの編集は再送出対象を変更しません。host callback・stack trace・opcode番号やAloeBC形式の変更は追加しません。既存バイトコードの動作は維持し、新しいsyscallを使うバイトコードには更新版VMが必要です。決定0049を参照してください。

> <a id="task-pool-foundation"></a>Pool基盤時点の記録（Schedulerの現状は8.12と8.18を参照）：内部Task Poolとrootの統合：Taskは通常heap Objectではなく型別チャンクと単調増加識別子で管理します。fieldにscalar種別/値域と生存Object参照を検査し、classの名目的な型結合はcompiler連携へ残します。非実行Taskの削除はfieldを消して型別LIFOへslotを戻し、実行entryが残る場合は全entry終了まで解放を保留します。削除済み識別子は再利用slotを操作できません。削除済み実行entryのfieldを含む通常Object rootは重複数を維持してcleanupまで保持します。既存Object/Reference Groupと物理GCの規則は維持します。ソースTaskの実行、通知dispatch、constructor callback、Scheduler、新しいwire値やsyscallは追加しません。

> <a id="task-scheduler-foundation"></a>先行する実装段階の記録（決定0088で、CallBuffer、通知のキュー、Volatileのコミットを削除しました。現在の動作は8.12と8.18を参照）：内部Task phaseはTick呼出し元で逐次実行し、その後に既存Object CallBufferを空になるまで処理しVolatileをコミット・参照更新します。通知の待機中・snapshot内・実行中Object引数は強いrootです。削除は待機引数を解放し実行引数はcleanupまで保持します。Task entryの未捕捉例外は新規dispatchを中止しTask/Objectキューを破棄、コミットを省略してTick境界で元の例外を報告し、リセットまで失敗状態を維持します。LastTaskFailureはTaskId/TaskType/MethodName/ExceptionType/Messageを公開し、例外Objectやstack traceは公開しません。状態維持submissionはキューを保持し、リセットはキュー・失敗・instanceを消して結合と単調増加識別子を保持します。既存Objectのworker順序/所有権、bytecode番号、物理GCの規則は維持します。Task別OS thread、自動ロールバック、Object Pool化、CallBufferバッチ化は追加しません。

> <a id="task-value-bridge"></a>EnumValueKind.Task=11とsyscall TaskAllocate53/TaskFieldGet54/TaskFieldSet55/TaskStart56/TaskStop57/TaskDelete58/TaskRequireLive59を末尾追加し、既存番号/opcodeを維持します。Allocateは登録済み型名stringをpopしTask識別子を返しますがconstructorは実行しません。Getはindex/Taskをpopし値を返し、Setはvalue/index/Taskをpopします。生存/開始/停止はTaskをpop、生存検査は同じ値をpushします。Deleteはnullの無効marker/削除済み識別子なら何もせず、ソース自己削除の巻き戻しは行いません。種別/値域・index・識別子生存を検査し、操作を既存のVMのgateで直列化します。VM固有Task識別子のModule定数化/定数payloadの直列化は禁止します。local型metadata11と新syscallは既存section配置を用いますが旧VMでの動作は保証しません。Object root・Scheduler・GC・物理回収時点の契約は維持します。

> <a id="task-bytecode-entries"></a>先行するbytecode段階の記録：任意core section0x05にTask型順、型名、field種別、constructor index（省略時-1）/引数種別、method名/function index/引数種別を保持します。Task定義がないModuleはこのsectionを出力せず従来の直列化を維持します。読込検証で型/method重複、引数なしrun、予約名、scalar/Object signature、関数範囲/名前/引数数、型付きthisのTask種別とvoid戻り値を検査します。既存番号を変更せずTaskConstruct60（引数・型名・件数→Task）、TaskInvoke61（Task・引数・method名・件数→void）を追加します。結合はModuleに属し、旧/新どちらかにTask metadataがあるModule置換は明示的に未対応とします。constructor/自己呼出しは独立したVM frame状態で実行し、親rootを保持し状態復元後も元の例外を維持します。通知/runのTick失敗方針は維持します。この段階の直接WASMはTask metadataを拒否します（Taskは[決定0090](#wasm-tasks)で対応しました）。ソース生成や自己削除の制御巻き戻しは有効化しません。

> <a id="task-source-subset"></a>先行する実装段階の記録：初回Taskソースのコード生成を有効化しました。task宣言から型順・配置・constructor/method対応をModuleへ出力し、new、scalar/通常Object field、同期constructor、local参照コピー、start/stop、通知、Scheduler専用runをTask VM操作へ接続します。TaskはObjectと区別し、宣言済み引数/戻り値/field/collectionへの移動やObject boxingを禁止し、異なるTask型同士の代入も拒否します。thisへの自己呼出しと同じ識別子のlocal aliasは同期実行します。Taskのtry/catch/finally内の直接外部Task/Object非同期呼出しは禁止し、自己参照と証明できないaliasの呼出しは保守的に拒否します（thisを使用）。推移的effect検査は行いません。Taskを含むModuleの置換は、Task型の追加だけに後から対応しました（決定0125）。自己削除の制御巻き戻し（[後の注記](#task-self-delete-unwind)）と直接WASM（[決定0090](#wasm-tasks)）は、後から対応しました。delete thisはコンパイルエラー、実行時の自己aliasは無効化前に拒否します。初回のソース部分対応で、Task仕様全体の完了ではありません。

> <a id="task-stable-self-alias"></a>先行する実装段階の記録：Taskのtry/catch/finally内で、自己参照を維持すると証明できるlocal aliasの呼出しを許可しました。初期化式はthisまたは証明済みaliasの読み込みに限り、その変数への関数内の後続代入がないことを確認します。型指定、括弧、alias連鎖に対応します。未証明または再代入される変数は引き続き拒否します。保守的な字句検査のため、後続代入や同名の変数がある安全なコードも拒否する場合があります。実行時の識別子による同期判定と寿命規則は変更せず、推移的effect検査と自己削除unwindは後続です。

> <a id="task-cleanup-descriptor"></a>先行する実装段階の記録：Taskを含むModuleでは、生成したfinallyの後始末を通常のcatchと区別し、単独のTRY_CATCHでOperand1=-1と表します。Task metadataと更新済みの対応VMが必要です。他の負の識別値や、後始末と通常catchの混在表は拒否します。通常catch-allは0、型付きcatchは従来どおり定数index+1です。Taskを含まないModuleのfinally表現は維持します。通常例外の伝播、return、入れ子finallyの動作を維持します。自己削除時の制御巻き戻しの準備であり、自己削除はまだ未対応です。opcodeの番号とsection構造は変更していません。

> <a id="task-self-delete-unwind"></a>TaskのdeleteはTaskDeleteAndUnwind62を出力します。自己削除は直ちに参照を無効化し、通常catchを通さず、同期自己呼出しを含むfinallyを実行してTask本体へ戻りません。finally内部の入れ子のエラー処理は利用でき、外へ出たfinallyの例外は以前の例外より優先され、外側の後始末も実行してからTickを失敗させます。例外伝播中のfinallyで自己削除しても、その未捕捉例外を保持します。捕捉済みcatchの例外を新たな失敗にはしません。事前にコピーしたObject localは利用でき、実行中slotは全entry終了まで再利用しません。constructorでの自己削除は後始末後に削除済みTask参照を返し、finallyの例外はnew自体を失敗させます。旧TaskDelete58は自己削除を無効化前に拒否する動作を維持し、62と後始末識別値の利用には再コンパイルが必要です。Taskを含むModuleの置換（`ReplaceModule`）は、今のModuleのTask型をすべて同じ形で含む時だけできます。生きているTaskはそのまま残り、新しいModuleの関数を呼びます（[決定0125](../decisions/0125-wasm-and-repl-parity-fixes.md)）。直接WASMは[決定0090](#wasm-tasks)で対応しました。

> <a id="task-entry-state-cache"></a>Task entryの実行では、VM内部の実行状態を最大16個まで再利用します。返却前に値/呼出スタック、context、実行フラグ、識別子、削除状態を消去し、削除/例外の結果は再利用前に取り出します。実行中の自己呼出しの親とは別の状態を使用します。公開CallFrameとlocal配列は再利用しません。割当を減らすためスタック容量を保持する場合があります。Object Pool化とは独立した内部実行バッファの最適化で、言語仕様とbytecodeは変更しません。割当量/時間の比較結果は別のベンチマーク記録によります。
