# AloeVM 命令セットリファレンス

（現時点のドラフト。AloeVM 仕様書本体の第 7 章と整合するように運用する。）

## Categories

- [0x01 Stack / Const](#cat-01)
- [0x02 Load / Store](#cat-02)
- [0x03 Arithmetic / Bit](#cat-03)
- [0x04 Compare](#cat-04)
- [0x05 Control Flow](#cat-05)
- [0x06 Call / Return](#cat-06)
- [0x07 Object / Array](#cat-07)
- [0x08 Pipe I/O](#cat-08)
- [0x09 Pipe / Filter / Producer / Consumer](#cat-09)
- [0x0A Exception](#cat-0a)
- [0x0F Misc / System](#cat-0f)

## AloeVM 命令セット（完全表 v0.3）

> - 命令 ID は 2 バイト長。1 バイト目が**カテゴリ**、2 バイト目が**カテゴリ内連番**（オペコード表の順番）。
> - 本ファイルに列挙されていないカテゴリ＋インデックスの組み合わせは、現バージョンでは**未使用／予約**とみなす。
> - 複数バイトの即値オペランドは、AloeVM 本体仕様と同様に**リトルエンディアン**で格納する。
> - 命令の意味や VM 全体の振る舞いは、AloeVM 仕様書本体（特に第 1〜8 章）を優先する。method / function の呼び出しはすべて呼んだ場所で即時実行する（決定0088）。

<a id="cat-01"></a>

### カテゴリ 0x01: Stack / Const

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x01 | 0x00 | PUSH_I32_0 | なし | スタックトップに int32 値 0 を積む。 |
| 0x01 | 0x01 | PUSH_I32_1 | なし | スタックトップに int32 値 1 を積む。 |
| 0x01 | 0x02 | PUSH_I32_M1 | なし | スタックトップに int32 値 -1 を積む。 |
| 0x01 | 0x03 | PUSH_I32 | int32 即値（4 byte） | スタックトップに指定した int32 即値を積む。 |
| 0x01 | 0x04 | PUSH_F32 | float32 即値（4 byte） | スタックトップに float32 即値を積む。 |
| 0x01 | 0x05 | PUSH_DECIMAL | decimal 即値（16 byte, 実装依存） | スタックトップに decimal 即値を積む。 |
| 0x01 | 0x06 | PUSH_BOOL_FALSE | なし | スタックトップに bool 値 false を積む。 |
| 0x01 | 0x07 | PUSH_BOOL_TRUE | なし | スタックトップに bool 値 true を積む。 |
| 0x01 | 0x08 | PUSH_NULL | なし | スタックトップに null 参照を積む（参照型専用）。 |
| 0x01 | 0x09 | PUSH_CONST | 定数プール index（uint16） | 定数プールから指定 index の値を読み出し、スタックに積む。 |
| 0x01 | 0x0A | DUP | なし | スタックトップの値を複製して 2 個にする。 |
| 0x01 | 0x0B | POP | なし | スタックトップの値を 1 個捨てる。 |
| 0x01 | 0x0C | SWAP | なし | スタックトップ 2 要素の順序を入れ替える。 |

<a id="cat-02"></a>

### カテゴリ 0x02: Load / Store（ローカル・引数・フィールド）

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x02 | 0x00 | LD_LOCAL | ローカル index（uint16） | 指定ローカル変数の値をスタックトップに積む。 |
| 0x02 | 0x01 | ST_LOCAL | ローカル index（uint16） | スタックトップの値を指定ローカル変数に書き込み、スタックからは取り除く。 |
| 0x02 | 0x02 | LD_ARG | 引数 index（uint16） | 指定引数の値をスタックトップに積む。 |
| 0x02 | 0x03 | ST_ARG | 引数 index（uint16） | スタックトップの値を指定引数スロットに書き込む（特殊なケースで使用）。 |
| 0x02 | 0x04 | LD_FIELD | フィールド ID（uint16） | スタックトップのオブジェクト参照から指定フィールドを読み、値をスタックに積み直す。 |
| 0x02 | 0x05 | ST_FIELD | フィールド ID（uint16） | スタックトップの値を、その下のオブジェクト参照の指定フィールドに書き込む。 |
| 0x02 | 0x06 | LD_STATIC_FIELD | フィールド ID（uint16） | 静的フィールドの値を読み、スタックトップに積む。 |
| 0x02 | 0x07 | ST_STATIC_FIELD | フィールド ID（uint16） | スタックトップの値を静的フィールドに書き込む。 |
| 0x02 | 0x08 | LD_THIS | なし | 現在のインスタンスメソッドの this 参照をスタックトップに積む。 |
| 0x02 | 0x09 | LD_ELEM | なし | スタックトップの index と、その下の配列参照から要素を読み出し、要素値をスタックに積み直す。 |
| 0x02 | 0x0A | ST_ELEM | なし | スタックトップの値を、その下の index・その下の配列参照に対応する要素へ書き込む。 |
| 0x02 | 0x0B | LD_LOCAL_0 | なし | ローカル変数 0 をスタックトップに積む（ショートフォーム）。 |
| 0x02 | 0x0C | LD_LOCAL_1 | なし | ローカル変数 1 をスタックトップに積む（ショートフォーム）。 |
| 0x02 | 0x0D | ST_LOCAL_0 | なし | スタックトップの値をローカル変数 0 に書き込む（ショートフォーム）。 |
| 0x02 | 0x0E | ST_LOCAL_1 | なし | スタックトップの値をローカル変数 1 に書き込む（ショートフォーム）。 |

<a id="cat-03"></a>

### カテゴリ 0x03: Arithmetic / Bit（算術・ビット演算）

> 2026-10-11: 整数の加算・減算・乗算・除算・剰余は、オペランドと結果を符号付きint32の範囲で検査します。byteはintへ昇格します。整数除算は0方向へ端数を切り捨て（7 / 2 = 3、-7 / 2 = -3）、剰余の符号は被除数に従います。-2147483648 / -1は桁あふれ、-2147483648 % -1は0です。VMでは範囲外にOverflowException、ゼロ除算にZeroDivisionException、直接WASMではいずれもtrapとなります。整数定数の保存形式とWASM ABIのi64表現は維持します。float・decimal混合演算の規則は変更しません。 決定0082（W15）により、直接WASMでも同じ例外型とメッセージで例外を送出し、try/catchで捕捉できます。捕捉されない場合だけtrapになります。

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x03 | 0x00 | ADD_I32 | なし | int32 を 2 つ取り出し、加算結果をスタックに積む。 |
| 0x03 | 0x01 | SUB_I32 | なし | int32 を 2 つ取り出し、2 番目 − 1 番目の結果を積む。 |
| 0x03 | 0x02 | MUL_I32 | なし | int32 を 2 つ取り出し、乗算結果を積む。 |
| 0x03 | 0x03 | DIV_I32 | なし | int32 を 2 つ取り出し、2 番目 ÷ 1 番目の結果を積む（ゼロ除算は例外）。 |
| 0x03 | 0x04 | MOD_I32 | なし | int32 を 2 つ取り出し、2 番目 % 1 番目の結果を積む。 |
| 0x03 | 0x05 | NEG_I32 | なし | スタックトップの int32 を符号反転し、結果を積み直す。 |
| 0x03 | 0x06 | ADD_F32 | なし | float32 を 2 つ取り出し、加算結果を積む。 |
| 0x03 | 0x07 | SUB_F32 | なし | float32 を 2 つ取り出し、2 番目 − 1 番目の結果を積む。 |
| 0x03 | 0x08 | MUL_F32 | なし | float32 を 2 つ取り出し、乗算結果を積む。 |
| 0x03 | 0x09 | DIV_F32 | なし | float32 を 2 つ取り出し、2 番目 ÷ 1 番目の結果を積む。 |
| 0x03 | 0x0A | NEG_F32 | なし | スタックトップの float32 を符号反転し、結果を積み直す。 |
| 0x03 | 0x0B | ADD_DECIMAL | なし | decimal を 2 つ取り出し、加算結果を積む。 |
| 0x03 | 0x0C | SUB_DECIMAL | なし | decimal を 2 つ取り出し、2 番目 − 1 番目の結果を積む。 |
| 0x03 | 0x0D | MUL_DECIMAL | なし | decimal を 2 つ取り出し、乗算結果を積む。 |
| 0x03 | 0x0E | DIV_DECIMAL | なし | decimal を 2 つ取り出し、2 番目 ÷ 1 番目の結果を積む。 |
| 0x03 | 0x0F | AND_I32 | なし | int32 を 2 つ取り出し、ビット単位 AND をとった結果を積む。 |
| 0x03 | 0x10 | OR_I32 | なし | int32 を 2 つ取り出し、ビット単位 OR をとった結果を積む。 |
| 0x03 | 0x11 | XOR_I32 | なし | int32 を 2 つ取り出し、ビット単位 XOR をとった結果を積む。 |
| 0x03 | 0x12 | NOT_I32 | なし | スタックトップの int32 にビット反転を適用し、結果を積み直す。 |
| 0x03 | 0x13 | SHL_I32 | なし | int32 を 2 つ取り出し、2 番目を 1 番目ビット左シフトした結果を積む。 |
| 0x03 | 0x14 | SHR_I32 | なし | int32 を 2 つ取り出し、2 番目を 1 番目ビット右シフトした結果を積む。 |

<a id="cat-04"></a>

### カテゴリ 0x04: Compare（比較）

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x04 | 0x00 | CMP_EQ | なし | スタックから 2 値を取り出し、等しければ bool true、そうでなければ false を積む。 |
| 0x04 | 0x01 | CMP_NE | なし | スタックから 2 値を取り出し、異なれば bool true を積む。 |
| 0x04 | 0x02 | CMP_LT | なし | 2 番目 < 1 番目 であれば bool true を積む。 |
| 0x04 | 0x03 | CMP_LE | なし | 2 番目 ≦ 1 番目 であれば bool true を積む。 |
| 0x04 | 0x04 | CMP_GT | なし | 2 番目 > 1 番目 であれば bool true を積む。 |
| 0x04 | 0x05 | CMP_GE | なし | 2 番目 ≧ 1 番目 であれば bool true を積む。 |
| 0x04 | 0x06 | CMP_NULL | なし | スタックトップの参照値が null なら bool true、そうでなければ false を積む。 |
| 0x04 | 0x07 | CMP_NOT_NULL | なし | スタックトップの参照値が null でない場合に bool true を積む。 |

<a id="cat-05"></a>

### カテゴリ 0x05: Control Flow（structured control flow）

> AloeBC v0.1 は任意 byte offset への JMP を採用せず、WebAssembly と同系統の structured control flow を使用する。`BR` / `BR_IF` の depth は最内側の control label を 0 とする。

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x05 | 0x00 | BLOCK | なし（v0.1） | 分岐脱出先となる structured block を開始する。v0.1 では block result を持たない。 |
| 0x05 | 0x01 | LOOP | なし（v0.1） | structured loop を開始する。この label への BR は loop body 先頭へ戻る。 |
| 0x05 | 0x02 | IF | なし | bool を pop し、true の場合に then body を実行する。false の場合は ELSE または END へ進む。 |
| 0x05 | 0x03 | ELSE | なし | 直前の未完了 IF の else body を開始する。 |
| 0x05 | 0x04 | END | なし | 最内側の BLOCK / LOOP / IF（または function body）を閉じる。 |
| 0x05 | 0x05 | BR | label depth (uint16) | 指定 depth の control label へ無条件分岐する。LOOP なら先頭、BLOCK / IF なら END の直後が対象。 |
| 0x05 | 0x06 | BR_IF | label depth (uint16) | bool を pop し、true の場合のみ指定 depth の control label へ分岐する。 |
| 0x05 | 0x07 | BR_TABLE | branch table | 整数 selector に基づく structured multi-way branch。詳細 encoding は予約扱いで、v0.1 core 実装では未必須。 |

<a id="cat-06"></a>

### カテゴリ 0x06: Call / Return（呼び出し・復帰）

> public async method の enqueue / self call の同期実行は VM 実行意味論で決まる。`tick()` のバイトコード表現は本バージョンでは固定せず、Runtime intrinsic または将来の専用命令として扱う。

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x06 | 0x00 | CALL | 関数 ID（uint16） | 指定された関数 ID を呼び出す。function / method は現在 VMThread 上でフレームを作成して実行する（決定0088）。 |
| 0x06 | 0x01 | CALL_VIRT | スロット ID（uint16） | スタック上の this 参照から実際の型を解決する。解決したメソッドは現在 VMThread 上で即時実行する（決定0088）。 |
| 0x06 | 0x02 | CALL_INTERFACE | スロット ID（uint16） | インターフェース経由で call target を動的解決する。解決したメソッドは CALL_VIRT と同じく即時実行する。 |
| 0x06 | 0x03 | CALL_INDIRECT | シグネチャ ID（uint16） | スタックトップの関数ハンドルを使い、間接呼び出しを行う。 |
| 0x06 | 0x04 | RET | なし | 現在のフレームから復帰し、戻り値 1 個を呼び出し元スタックに残す。 |
| 0x06 | 0x05 | RET_VOID | なし | 戻り値を持たずにフレームから復帰する。 |
| 0x06 | 0x06 | TAILCALL | 関数 ID（uint16） | 現在のフレームを再利用して末尾再帰呼び出しを行うことを示す（最適化ヒント）。 |

<a id="cat-07"></a>

### カテゴリ 0x07: Object / Array（オブジェクト・配列）

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x07 | 0x00 | NEWOBJ | 型 ID（uint16） | 指定クラスのインスタンスをヒープに確保し、その参照をスタックに積む。 |
| 0x07 | 0x01 | NEWSTRUCT | 型 ID（uint16） | 指定構造体のインスタンスを作成し、ヒープ上またはスタック上に配置する（実装依存）。 |
| 0x07 | 0x02 | NEW_ARRAY | 要素型 ID（uint16） | スタックトップの長さを読み取り、その長さの配列を確保して参照を積む。 |
| 0x07 | 0x03 | NEW_ZEROARRAY | 要素型 ID（uint16） | 長さと要素をゼロ初期化した配列を確保する（NEW_ARRAY と同じだがゼロクリアを強調）。 |
| 0x07 | 0x04 | BOX | 型 ID（uint16） | スタックトップの値型を参照型としてヒープにボックス化する。 |
| 0x07 | 0x05 | UNBOX | 型 ID（uint16） | スタックトップの参照を指定値型としてアンボックスし、値型を積む。 |
| 0x07 | 0x06 | CAST_CLASS | 型 ID（uint16） | スタックトップの参照を指定クラスにキャストし、失敗時は例外。 |
| 0x07 | 0x07 | IS_INSTANCE | 型 ID（uint16） | スタックトップの参照が指定型のインスタンスであれば bool true を積む。 |
| 0x07 | 0x08 | CLONE_OBJ | なし | スタックトップのオブジェクト参照をディープコピーまたはシャローコピーし、新しい参照を積む（実装依存）。 |

<a id="cat-08"></a>

### カテゴリ 0x08: Pipe I/O（パイプの基本入出力）

> AloeVM 仕様書本体の「5. パイプ / フィルタの VM 表現」「5.4 パイプのライフサイクルと VM 命令」に対応する基礎 I/O 命令。ライフサイクル系の命令（生成・接続・切断・削除）はカテゴリ 0x09 にまとめる。

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x08 | 0x00 | PIPE_READ | なし | スタックトップの pipe\<T> から 1 要素を読み出し、要素値をスタックに積む（ブロッキング）。 |
| 0x08 | 0x01 | PIPE_WRITE | なし | スタックトップの値を、その下の pipe\<T> に書き込む（必要に応じてブロッキング）。 |
| 0x08 | 0x02 | PIPE_TRY_READ | なし | pipe から非ブロッキングで読み出しを試み、成功時は値と bool 成功フラグ、失敗時は bool false のみを積む。 |
| 0x08 | 0x03 | PIPE_TRY_WRITE | なし | pipe への非ブロッキング書き込みを試み、成功フラグ bool をスタックに積む。 |
| 0x08 | 0x04 | PIPE_CLOSE_READ | なし | スタックトップの pipe の読み取り側をクローズする。 |
| 0x08 | 0x05 | PIPE_CLOSE_WRITE | なし | スタックトップの pipe の書き込み側をクローズする。 |
| 0x08 | 0x06 | PIPE_GET_STATE | なし | pipe の状態（オープン／クローズ／エラーなど）を表す整数または enum をスタックに積む。 |

<a id="cat-09"></a>

### カテゴリ 0x09: Pipe / Filter / Producer / Consumer（ライフサイクル・パイプライン構築）

> AloeVM 仕様書本体の「5.4 パイプのライフサイクルと VM 命令」に対応。\
> パイプの生成・接続・切断・削除、および filter / producer / consumer タスクの開始／停止などを扱う。

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x09 | 0x00 | PIPE_NEW | 要素型 ID（uint16） | 新しい pipe\<T> を生成し、その参照をスタックに積む（ライフサイクル「生成」）。 |
| 0x09 | 0x01 | PIPE_FROM_HANDLE | ホストハンドル ID（uint16 など、実装依存） | ホスト環境のパイプリソースから AloeVM pipe 値を生成する。 |
| 0x09 | 0x02 | PIPE_CONNECT | なし | スタックトップ 2 つの pipe を「上流→下流」として接続する（ライフサイクル「接続」）。 |
| 0x09 | 0x03 | PIPE_DISCONNECT | なし | スタックトップ 2 つの pipe 間の接続を解除する（ライフサイクル「切断」）。 |
| 0x09 | 0x04 | PIPE_DELETE | なし | スタックトップの pipe をパイプラインから論理的に削除し、内部リソース解放の候補とする（ライフサイクル「削除」）。 |
| 0x09 | 0x05 | FILTER_NEW | filter 定義 ID（uint16） | 指定された filter 定義から filter インスタンスを生成し、スタックに積む。 |
| 0x09 | 0x06 | FILTER_BIND | なし | スタック上の input pipe / output pipe / filter を取り、filter にパイプを結び付ける。 |
| 0x09 | 0x07 | FILTER_START | なし | スタックトップの filter を新しいタスクまたはスレッドとして起動する。 |
| 0x09 | 0x08 | FILTER_STOP | なし | 実行中の filter を停止する（穏やかなキャンセルを意図）。 |
| 0x09 | 0x09 | PRODUCER_START | なし | スタックトップの producer を起動し、関連する pipe への書き込みを開始する。 |
| 0x09 | 0x0A | PRODUCER_STOP | なし | producer を停止し、必要に応じて書き込み pipe をクローズする。 |
| 0x09 | 0x0B | CONSUMER_START | なし | スタックトップの consumer を起動し、pipe からの読み取りを開始する。 |
| 0x09 | 0x0C | CONSUMER_STOP | なし | consumer を停止し、必要に応じて読み取り側をクローズする。 |
| 0x09 | 0x0D | PIPE_AWAIT_COMPLETION | なし | スタックトップの pipe またはパイプライン全体の完了を待機する（同期ポイント）。 |
| 0x09 | 0x0E | PIPE_CANCEL | なし | スタックトップの pipe / パイプラインにキャンセル要求を送る。 |
| 0x09 | 0x0F | PIPE_FLUSH | なし | pipe のバッファをフラッシュし、下流に可能な限りデータを押し流す。 |

<a id="cat-0a"></a>

### カテゴリ 0x0A: Exception（例外処理）

> 現行C# prototypeの部分実装：TRY_BEGIN、TRY_END、CATCH_END、TRY_CATCH、RETHROWを0x00A4～0x00A7、0x00A2で符号化します。既存例外型を対象に、catch-all／型指定clauseの順序付き同期処理と同期call frameをまたぐ再throwに対応します。TRY_CATCH table descriptorはcatch本文の絶対IPと例外名constant index + 1（0はcatch-all）を持ち、通常制御では読み飛ばされます。例外値、finally、async伝播は未対応です。その他の例外opcodeは提案段階です。

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x0A | 0x00 | THROW | なし | スタックトップの例外オブジェクトをスローする。 |
| 0x0A | 0x01 | THROW_NEW | 例外型 ID（uint16） | 指定例外型のインスタンスを生成して即座にスローする（メッセージ等は実装依存）。 |
| 0x0A | 0x02 | RETHROW | なし | catch ブロック内部から、捕捉した例外を再スローする。 |
| 0x0A | 0x03 | LEAVE | 相対オフセット int32 | try/finally ブロックから脱出し、finally 実行後に指定オフセットに制御を移す。 |
| 0x0A | 0x04 | TRY_BEGIN | catch命令位置（絶対int32） | 現在のcall frameで後続try領域に対するcatch-all handlerを登録する。 |
| 0x0A | 0x05 | TRY_END | なし | try領域の正常終了後にhandlerを解除する。 |
| 0x0A | 0x06 | CATCH_END | なし | 現在のcatch contextを終了する。 |
| 0x0A | 0x07 | TRY_CATCH | catch本文の絶対IP（int32）、例外名constant index + 1（int32、0はcatch-all） | 順序付きcatch table descriptor。通常フローでは読み飛ばされ、実行時に最初に割当て可能なclauseを選択する。 |

<a id="cat-0f"></a>

### カテゴリ 0x0F: Misc / System（その他・デバッグ・ホスト連携）

| カテゴリ | インデックス | Mnemonic | オペランド | 概要 |
| --- | --- | --- | --- | --- |
| 0x0F | 0x00 | NOP | なし | 何もしない命令。アラインメントやパッチ用の隙間として使用。 |
| 0x0F | 0x01 | BREAK | なし | デバッガが接続されている場合にブレークポイントを通知する（実装依存）。 |
| 0x0F | 0x02 | DEBUG_TRACE | トレース ID（uint16） | 実装依存のトレースフックを呼び出す。ログなどに利用。 |
| 0x0F | 0x03 | HALT | 終了コード（int32） | VM の実行を即座に停止し、ホストに終了コードを返す。 |
| 0x0F | 0x04 | ENTER_UNMANAGED | チャネル ID 等（実装依存） | ホスト環境のネイティブコード領域に入る前処理。WASM や FFI のセッション開始など。 |
| 0x0F | 0x05 | LEAVE_UNMANAGED | なし | ENTER_UNMANAGED とのペアで使用し、ネイティブセッションを終了する。 |
