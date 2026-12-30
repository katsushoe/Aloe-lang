# Aloe 標準ライブラリ仕様（フィルタ編）

edit-version: 50\
edit-date: 2026-11-03T20:11:19+09:00

Filters Library Spec (Draft, JA)

## Chapters

- [0. Overview（概要）](#ch0)
- [1. フィルタ共通ルール](#ch1)
- [2. テキスト / エンコーディング](#ch2)
- [3. JSON / データ変換](#ch3)
- [4. 条件分岐 / 並び替え](#ch4)
- [5. 暗号 / ハッシュ / バイナリ](#ch5)
- [6. 文字列ユーティリティ](#ch6)
- [7. アーカイブ / 圧縮 / CSV](#ch7)
- [8. HTML / サニタイズ](#ch8)
- [9. パース / フォーマット](#ch9)

Draft • Japanese • Filters Library • version 40\
この文書は Aloe 言語仕様書とは別個の「標準フィルタライブラリ仕様」です。

<a id="ch0"></a>

## 0. Overview（概要）

この文書では、Aloe 言語のうち「`pipe<T>` と `filter`」を前提とした 標準フィルタ群 を定義する。

言語仕様書本体は構文・型システム・`pipe` / `filter` 構文などを定義し、本書はそれとは独立して「標準的に提供されるフィルタの名前・振る舞い・型」を記述する。

実装は、ここに定義されたシグネチャと意味論に「できるだけ忠実」であることを目標とするが、性能・プラットフォーム差異などにより一部挙動が実装依存になる場合がある。

> **NOTE:** ここでのコード例はすべて Aloe の擬似コードであり、将来の言語仕様の変更に合わせて更新される可能性がある。

> <strong>実装状況：</strong>本書のフィルター一覧はドラフトです。現行コンパイラーはユーザー定義filterを `source | filter(name) | destination;`、pipeline専用短縮構文を `source |: name | destination;` で呼び出せます。引数付き標準フィルターは `source |: name: "argument" | destination;` を使います。 型付きJSONデコーダーには `source |: json: User | users;` を使います。標準フィルターでは `pipe<string>` 用の `tolower` と `toupper` を実装し、カルチャーに依存しない不変カルチャーの大小文字変換を行います。さらに `ltrim`、`rtrim`、`trim` は各文字列の先頭、末尾または両端にあるUnicode空白を除去し、`lineSplit` は文字列チャンクをLFで分割してチャンク間の未完了行を保持します。`camelcase`、`pascalcase`、`snakecase` はUnicode空白で区切った単語を不変カルチャーで大小文字正規化し、適切な形式で連結します。`startswith` と `contains` は序数比較で一致する文字列を通し、`strstr` は引数を含む文字列だけを通して最初の一致位置以降を出力します。`join` は入力文字列を指定区切りで連結し、1つの文字列を出力します。空入力の場合も空文字列を1つ出力します。`quote_meta` は正規表現メタ文字をリテラルパターン用にエスケープします。`utf8`はbyte列全体をチャンク境界を維持して厳密にUTF-8復号し、文字列を1つ出力します（空入力は空文字列、不正byte列はVM例外）。VMは`md4`、`sha1`、`sha256`をbyte列全体に対するハッシュfilterとして実装し、ハッシュ値の16、20、32byteを順番に出力します。MD4とSHA-1は旧式互換用途だけで使用し、セキュリティ用途には使用しないでください。`crc32`もbyte列全体に対するfilterとして実装し、CRC-32/ISO-HDLC値をbig-endianの4byteで出力します。CRC32は誤り検出用のチェックサムで、暗号学的ハッシュではありません。VMは `pipe<byte>` に対応し、`bin2hex` は全byteを消費して大文字の16進文字列を1つ出力します。空入力では空文字列を出力します。 さらに`base64encode`はbyte列全体を標準Base64形式（改行なし）へ変換します。空入力では空文字列を出力します。`base64decode`は入力文字列全体を連結して標準Base64を復号し、順番にbyteを出力します。空入力はbyteを出力せず、不正データはVM例外になります。 URL componentフィルターは以下のUTF-8 percent encode/decode規則を使用し、不正escapeまたは復号後の不正UTF-8はVM例外になります。`htmlspecialchars`と`htmlspecialchars_decode`は以下の固定entity表記を実装しています。`html_entity_decode`は認識できる名前付き・数値HTML文字参照を復号して未知の参照を保持し、生成文字列を再帰的に復号せず1回だけ処理します。markupのsanitizeは行いません。`strip_tags`は文字列ごとに完結したcommentとmarkup風の区間を除去し、通常のless-than文字と未完了候補は保持します。VMは`pipe<string[]>`用の`csvenode`を実装し、3.2.1のCSVレコード規則に従います。`csvdecode`も各入力文字列を独立したレコードとして解析し、不正レコードではVM例外になります。`parse_str`は各項目をフォーム形式でデコードして`map<string, string>`に変換し、`number_format(spec)`は`pipe<decimal>`を不変カルチャーの.NET decimal書式で整形します。このほか、限定サブセットとして `sort`、`shuffle`、`json` を実装しています。sortは`pipe<int>`および序数昇順の`pipe<string>`の引数なし形式と、宣言済みstructの直下のint keyを指定する`sort: .Field`をサポートします。条件・switch、他のsort key/要素型、archive、CRC32は未実装です。`AESencrypt` / `AESdecrypt` は `byte[]` の鍵変数を使うAES-256-GCMとして実装済みで（5.4節）、Blowfishは削除しました。strip_tagsはHTML sanitizerではありません。また、`uint32`を参照していますが、公開型としての契約は定義されていません。以下の例は概念例であり、現行コンパイラーでは実行できないものを含みます。

<a id="ch1"></a>

## 1. フィルタ共通ルール

### 1.1 呼び出し構文

本書に登場するフィルタは、すべて `pipe<T>` に対して `filter(NAME ...)` 形式で適用される。

```
// 完全形
stdin
    | filter(utf8)
    | filter(lineSplit)
    | filter(trim)
    | stdout;
```

ただし、**パイプライン文の中では** `filter` キーワードを省略し、 `|: NAME ...` という糖衣構文を用いることができる。

```
// 省略形（パイプライン専用構文）
stdin
    |: utf8
    |: lineSplit
    |: trim
    | stdout;
```

次の 2 つは等価である:

```
stdin
    | filter(utf8)
    | filter(json: User);

stdin
    |: utf8
    |: json: User;
```

型引数が必要なものは、**ラベル付き引数** として型を渡す:

```
stdin
    |: utf8
    |: json: User
    | users;
```

### 1.2 型記法

本書では型を簡略化して記述する。例:

- `pipe<string>` – 文字列のパイプ
- `pipe<byte>` – バイト列のパイプ
- `pipe<T>` – 型パラメータ付きのパイプ

### 1.3 副作用と例外

フィルタは次のような挙動を取ることがある:

- 入力パイプをすべて消費してから出力を流す（例: `sort`, `shuffle`, `zip`）
- 入力の一部だけを通す（例: `if`, `startswith`, `contains`）
- 文字列以外の引数を取る（例: `AESencrypt: key` の `byte[]` 鍵）

フィルタがエラーに遭遇した場合の扱い（例外 / `Result<T>` の返却など）は、各フィルタの説明で必要に応じて言及する。

### 1.4 名前空間（namespace）

標準ライブラリのルート名前空間は `aloe` とする。すべての標準フィルタは、このルート配下の名前空間に属する。

- 名前空間名は**すべて小文字**とし、区切りは `.` を用いる。
- 例: `aloe.text`, `aloe.encoding`, `aloe.crypto.hash` など。

本書では、それぞれのフィルタに対して「**正規の完全修飾名**」として `aloe.xxx.yyy` 形式の名前空間を付与する。実際のコード中でのインポートや省略形（短い名前のみでの利用）については、言語仕様側で定義される。

<a id="ch2"></a>

## 2. テキスト / エンコーディング

### 2.1 `utf8`

VM実装はbyte列全体を消費し、文字列を1つ出力します。入力チャンク境界をまたいでUTF-8を厳密に復号します。空入力では空文字列を出力し、不正なbyte列はVM例外になります。

**名前空間 / シグネチャ**

Namespace: `aloe.encoding`\
filter utf8 : pipe\<byte> -> pipe\<string>

入力のバイト列を UTF-8 としてデコードし、文字列ストリームに変換する。

```
stdin
    |: utf8
    |: lineSplit
    | stdout;
```

### 2.2 `lineSplit`

**名前空間 / シグネチャ**

Namespace: `aloe.text`\
filter lineSplit : pipe\<string> -> pipe\<string>

LF（`\n`）で分割し、直前のCR（`\r`）を取り除きます。空行は保持し、入力close時に残っている空でない行を出力します。末尾の改行の後に追加の空行は作りません。

```
stdin
    |: utf8
    |: lineSplit
    |: trim
    | stdout;
```

<a id="ch3"></a>

## 3. JSON / データ変換

### 3.1 `json`（デコード）

**名前空間 / シグネチャ**

Namespace: `aloe.json`\
filter json\<T> : pipe\<string> -> pipe\<T>

各入力文字列を1件のJSONオブジェクトとして、int / bool / string フィールドだけを持つ struct `T` にデコードする。JSON名とフィールド名は大文字小文字を区別して完全一致し、全フィールドを各1回必須とする。未知名、重複名、不足、型の不一致、不正JSONは入力番号と可能ならフィールド名を含むエラーでフィルターを失敗させる。intには小数・指数表記を許可しない。数値・文字列の型変換、null、配列、入れ子、enum、classは未対応。pipeline短縮構文で `source |: json: User | users;` のように型を渡す。

```
stdin
    |: utf8
    |: json: User
    | users;    // pipe<User>
```

### 3.2 CSV 系: `csvenode` / `csvdecode`

#### 3.2.1 `csvenode`

Namespace: `aloe.csv`\
filter csvenode : pipe\<string[]> -> pipe\<string>

各文字列配列を、末尾の改行を付けずに1つのCSVレコードへエンコードします。カンマ、二重引用符、CRまたはLFを含むフィールドは引用符で囲み、フィールド内の二重引用符は2つにします。それ以外の内容は保持します。空配列は空レコードになり、空文字列1つだけの配列は`""`と出力して区別します。

#### 3.2.2 `csvdecode`

Namespace: `aloe.csv`\
filter csvdecode : pipe\<string> -> pipe\<string[]>

入力文字列をそれぞれ1つのCSVレコードとして解析し、フィールドをstring配列で出力します。カンマでフィールドを分け、引用符付きフィールドではカンマ、CR、LF、二重化した引用符を使用できます。引用符なしフィールド内の引用符、閉じていない引用符付きフィールド、閉じ引用符と次のカンマの間にある文字は不正としてVM例外になります。空レコードは空配列に、 `""`は空フィールド1つに復号します。レコードはpipeの各値ごとに処理し、引用フィールドの状態を値の間で引き継ぎません。

```
stdin
    |: utf8
    |: lineSplit
    |: csvdecode
    | rows;   // pipe<string[]>
```

<a id="ch4"></a>

## 4. 条件分岐 / 並び替え

### 4.1 `if` / `elseif` / `else`

決定0055により、旧来の `if` / `elseif` / `else` フィルター名は、条件付きのパイプライン段に置き換えられました。`source |: (条件) => 動作 elseif (条件) => 動作 else => 動作 | result;` は各要素について上から条件を評価し、最初に一致した1つの動作だけを適用します。`else` がない場合、条件に合わない要素は加工せずにそのまま流れます。`source |: (条件) | result;` は条件に合う要素だけを残します。動作は `drop` か、`pipe<string>` に対する1件ずつ処理する文字列フィルター（tolower、toupper、ltrim、rtrim、trim、camelcase、pascalcase、snakecase、quote_meta、urlencode、urldecode、htmlspecialchars、htmlspecialchars_decode、html_entity_decode、strip_tags）で、出力は入力順を保ちます。条件には要素自身 `.`、構造体の直接のフィールド `.Field`、int・float・decimal・char・string・boolのリテラル、enumメンバー、`+ - * / %`（決定0077。`+` は数値の加算、または両辺がstringの連結）、`== != < <= > >=`、`and` / `or` / `not`、括弧を使え、関数呼び出しや副作用はありません。比較の両辺は同じ型とし、boolとenumは等値比較だけです。型の不一致、存在しないフィールド、未対応の動作、位置の誤った `else` はコンパイルエラーです。比較規則は決定0054に従います。

これらは「条件に応じて要素を通過させる」フィルタ群であり、1 つの複合フィルタとして解釈される。

**名前空間 / シグネチャ（概念的）**

Namespace: `aloe.filter`\
filter if : pipe\<T> -> pipe\<T>\
filter elseif : pipe\<T> -> pipe\<T>\
filter else : pipe\<T> -> pipe\<T>

```
users
    |: if:     .Age >= 20 and .Gender == Gender.Male
    |: elseif: .Age >= 13
    |: else
    | stdout;
```

- `if` は最初の条件ブランチ。
- `elseif` は追加の条件ブランチであり、直前が `if` または `elseif` の場合にのみ有効。
- `else` は「どの条件にも一致しなかった要素」を通す最終ブランチ。

#### 4.1.1 `while` / `map`（決定0077）

```
lines
    |: while (. != "")
    |: map ("LINE: " + .)
    | shown;
```

- `|: while (条件)`: 条件が真の間、要素をそのまま次の段へ流します。最初に偽になった要素は捨て、その時点で出力を閉じます。それ以降の入力は読み捨てるため、上流が書き続けてもデッドロックしません。入出力の型は同じです。
- `|: map (式)`: 各要素 `.` を式の値に置き換えます。出力の型は式の型（int、byte、bool、string、char、float、decimal）で、宛先のパイプ型が一致しなければコンパイルエラーです。構造体などの値をそのまま返す式は使えません。
- 条件と式は4.1の条件と同じ書き方です（`.`、`.Field`、リテラル、enumメンバー、`+ - * / %`、比較、`and` / `or` / `not`、括弧）。関数呼び出しは使えません。算術はVMの規則（int32の桁あふれ・ゼロ除算は実行時エラー、decimalとfloatの混在はコンパイルエラー）に従います。
- 文字列の `+` は両辺がstringの場合だけ連結します。片方だけがstringの場合はコンパイルエラーで、暗黙の文字列変換はしません。

### 4.2 `switch`

決定0056により、switchの段を定義します。`source |: switch (.Kind) : Kind.Note => trim, Kind.Raw or Kind.Bin => drop, default => tolower | result;`。キーは要素自身 `.` または構造体の直接のフィールド `.Field` です。値はキーと同じ型のリテラルまたはenumメンバーで、1つの分岐に `or` で複数並べられます。値の重複はコンパイルエラーです。キーと等しい値を持つ最初の分岐を適用します（等しさは決定0054に従います）。`default => 動作`（短縮形 `_ => 動作`）は末尾に置き、省略した場合は一致しない要素をそのまま流します。動作は決定0055と同じ（`drop` または1件ずつ処理する文字列フィルター）で、出力は入力順を保ちます。この段は決定0055の評価の仕組みで実行されます。単独の `_` は識別子にはなりません。

Namespace: `aloe.filter`\
filter switch : pipe\<T> -> pipe\<T>（詳細仕様は今後追加予定）

`switch` は、要素からキーを取り出し、その値に応じて複数の分岐に振り分けるフィルタである。現時点では名前と役割のみ予約し、具体的な構文（`case` の書き方など）は今後の言語仕様側で定義する。

### 4.3 `sort`

<a id="sort-bool-subset"></a>決定0036により、両方のパイプライン形式で引数なしの`sort : pipe<bool> -> pipe<bool>`を使用できます。入力終了後、falseからtrueの順に出力し、bool型・値・件数・重複を保持します。空入力は値を出さず、容量制限とバックプレッシャーに従って全要素を出力してから閉じます。引数、互換性のないpipe型、bool以外の不正バイトコード値は拒否し、intやbyteから変換しません。structのboolキーは決定0039の別の範囲です。

決定0033により、引数なしの `sort : pipe<byte> -> pipe<byte>` に対応します。入力終了まで保持した後、元のbyte値を符号なし数値の昇順に出力し、件数と重複を保持します。空入力では値を出さず出力を閉じ、出力の容量制限とバックプレッシャーに従います。この範囲では引数と他の入出力型は受け付けません。

採用済み決定0026により、引数なしの`sort : pipe<string> -> pipe<string>`も実装します。入力終了後、カルチャーに依存しないUTF-16コード単位の序数昇順で安定ソートします。元文字列・重複・正規化形式を保持し、空文字列は先頭に並びます。空入力は値を出力せず、出力は容量制限とバックプレッシャーに従います。key指定・大小文字の同一視・正規化は行いません。

VMは引数なしの`sort : pipe<int> -> pipe<int>`を実装し、符号付きint32範囲外の値を拒否します。決定0025、0030、0035、0039により、`sort: .Field`には宣言済みstruct直下のint、byte、boolまたはstringフィールドを指定できます。名前は大文字小文字を区別して完全一致します。入力終了まで全要素を保持し、intキーは符号付きint32、byteキーは符号なし0〜255、boolキーはfalseからtrue、stringキーはUTF-16コード単位の序数で安定昇順に並べます。元レコード・重複・同じキー内の入力順・文字列と正規化形式を保持し、大小文字の同一視や文化依存の比較は行いません。空入力は値を出さず出力を閉じます。出力は容量制限とバックプレッシャーに従い、バッファーメモリーは入力件数に比例します。他のキー型、入れ子のpath、式指定は拒否します。

決定0054により、sortは `pipe<decimal>`・`pipe<char>`・`pipe<float>` の要素と、構造体のchar・float・decimalキーにも対応します。降順は `source |: sort: desc | result;` と `source |: sort: .Field desc | result;` で、対応するすべての要素型とキー型に指定できます。比較規則は型ごとに固定です。intは符号付きint32、byteは0〜255、boolはfalseが先、stringはUTF-16の序数比較、charはUTF-16コード単位、floatは数値順（-0.0と0.0は等しい）、decimalは数値順（1.0と1.00は等しい）です。等しい要素は昇順・降順とも入力順を保ち、値の表現は変更しません。大文字小文字を無視する比較、カルチャー依存の比較、ユーザー定義の比較関数、複数キー、入れ子のキーパスは標準sortの契約に含めません。既存の昇順int・string・byte・boolは従来のバイトコードを維持し、新しい要素型と降順は引数付きの組み込みバインディングを使います。

キー指定のAloeBCスキーマは、intキー用の従来の3プロパティtypeName・fieldName・fieldIndexとの互換性を維持します。任意のfieldTypeはint、byte、boolまたはstringだけを受け付け、コンパイラーはbyte、boolまたはstringキーにそれぞれfieldType:byte、fieldType:boolまたはfieldType:stringを追加します。不正なスキーマとレコード・キーの型不一致は拒否します。

**名前空間 / シグネチャ**

Namespace: `aloe.collection`\
filter sort : pipe\<T> -> pipe\<T>\
filter sort(key) : pipe\<T> -> pipe\<T>

入力要素をソートして出力する。内部で全要素を一度バッファし、ソート後に順番に流す。

```
users
    |: sort: .Age   // 年齢で昇順ソート
    | stdout;
```

### 4.4 `shuffle`

<a id="shuffle-int-subset"></a>採用済み提案0023に基づき、VMは引数なしの`shuffle : pipe<int> -> pipe<int>`を実装しています。入力終了まで全要素を保持し、非暗号学的なSystem.Random.Sharedを使うFisher-Yatesで並べ替え、出力pipeの空きを待ちながら全要素を出力します。件数と重複を保持し、空入力は値を出さずに終了します。入力と同じ順序も正当な結果です。seed・決定的再現・乱数状態の永続化・暗号学的予測困難性は保証しません。採用済み提案0028により、同じ処理をpipe\<string>にも適用し、元文字列の内容・件数・重複を厳密に保持します。正規化と型変換は行いません。決定0034によりpipe\<byte>にも同じ処理を適用し、byte値・件数・重複を保持します。他の要素型と引数は拒否します。メモリは入力件数に比例し、完了時にバッファを解放します。交換操作ごとに協調スケジューラーへ制御を戻します。pipeの容量制限は全体のバッファ容量を制限しません。秘密情報の生成には使用しないでください。

<a id="shuffle-bool-subset"></a>決定0037により、両方のパイプライン形式で引数なしの`shuffle : pipe<bool> -> pipe<bool>`を使用できます。入力終了まで保持し、既存のFisher-Yatesと非暗号学的なSystem.Random.Sharedで並べ替えてから、容量制限とバックプレッシャーに従って出力します。bool型、falseとtrueの件数、重複を保持します。空入力は値を出さず閉じ、単一要素・全要素が同じ場合・元と同じ順序も有効です。引数、互換性のない型、bool以外の不正バイトコード値を変換せず拒否します。seed、再現性、暗号学的保証は提供しません。

Namespace: `aloe.collection`\
filter shuffle : pipe\<T> -> pipe\<T>

要素の順序をランダムに並び替える。内部で全件をバッファしてから乱択して出力する。

```
cards
    |: shuffle
    | gameDeck;
```

<a id="ch5"></a>

## 5. 暗号 / ハッシュ / バイナリ

### 5.1 ハッシュ: `md4` / `sha1` / `sha256`

VMは `pipe<byte>` 用の`md4`、`sha1`、`sha256`を実装しています。入力全体を蓄積せずに逐次処理し、入力pipeのclose後にdigest byteを順番に出力します（MD4は16個、SHA-1は20個、SHA-256は32個）。空入力では空メッセージの標準digestを出力します。MD4とSHA-1は旧式システムとの相互運用だけを目的とし、新しいセキュリティ用途には適しません。新規用途ではSHA-256を使用してください。

Namespace: `aloe.crypto.hash`\
filter md4 : pipe\<byte> -> pipe\<byte>\
filter sha1 : pipe\<byte> -> pipe\<byte>\
filter sha256 : pipe\<byte> -> pipe\<byte>

入力全体のハッシュ値を計算し、そのハッシュバイト列を出力する。新しいセキュリティ用途のhashには `sha256` または用途の基準で承認された現行アルゴリズムを使用してください。`md4` はlegacy用途に限られ、[RFC 6150](https://www.rfc-editor.org/rfc/rfc6150)でHistoric扱いとなりました。NISTは暗号保護用途のSHA-1を2030年12月31日までに移行する方針です。新規用途では `sha1` も互換性用に限ってください（[NISTの移行計画](https://www.nist.gov/news-events/news/2022/12/nist-transitioning-away-sha-1-all-applications)）。

```
stdin
    |: sha256
    |: bin2hex
    | stdout;
```

### 5.2 バイト列変換: `bin2hex` / `crc32`

#### 5.2.1 `bin2hex`

Namespace: `aloe.encoding`\
filter bin2hex : pipe\<byte> -> pipe\<string>

入力byte列全体を消費し、大文字の16進文字列を1つ出力します。空入力では空文字列を出力します。

#### 5.2.2 `crc32`

Namespace: `aloe.crypto.hash`\
filter crc32 : pipe\<byte> -> pipe\<byte>

入力byte列全体を消費し、CRC-32/ISO-HDLC（zlib・PNG・ZIPと同じCRC32。反転多項式 `0xEDB88320`、初期値と最終XORは `0xFFFFFFFF`）を計算します。入力のclose後に32bit値をbig-endianの4byteとして出力し、出力pipeをcloseします。空入力では `00 00 00 00` を出力します。一般的な16進表記には `bin2hex` を連結します。例えば `source |: crc32 |: bin2hex | text;` は `123456789` に対して `CBF43926` を出力します。byte以外の値はVMエラー、pipe型の不一致はコンパイルエラーです（決定0053。言語に `uint32` 型はありません）。

### 5.3 Base64 / URL

実装済みのURLフィルターはRFC 3986のURI component規則を使います。UTF-8 byte列のうち非予約文字 `A-Z a-z 0-9 - . _ ~` 以外を大文字の `%HH` で符号化します。空白は `%20`、プラス記号は文字として扱い、フォーム形式の空白には変換しません。不正なescapeと不正UTF-8は拒否します。

実装済みのencoderはbyte列全体を消費し、改行なしの標準Base64文字列を1つ出力します。decoderは文字列全体を連結して復号し、順番にbyteを出力します。空入力はencoderが空文字列を、decoderがbyteなしを返し、不正データはVM例外になります。

実装済みの`base64encode`はbyte列全体を消費し、改行なしの標準Base64文字列を1つ出力します。空入力では空文字列を出力します。

Namespace: `aloe.encoding`\
filter base64encode : pipe\<byte> -> pipe\<string>\
filter base64decode : pipe\<string> -> pipe\<byte>

Namespace: `aloe.net.http`\
filter urlencode : pipe\<string> -> pipe\<string>\
filter urldecode : pipe\<string> -> pipe\<string>

```
fileBytes
    |: base64encode
    | stdout;

// ...

stdin
    |: base64decode
    | fileBytes;
```

### 5.4 共通暗号: AES-256-GCM

#### 5.4.1 `AESencrypt` / `AESdecrypt`

Namespace: `aloe.crypto.cipher`\
filter AESencrypt: key : pipe\<byte> -> pipe\<byte>\
filter AESdecrypt: key : pipe\<byte> -> pipe\<byte>

- 方式はAES-256-GCMだけです。CBC、ECB、CTRなど他のモードと、鍵長128/192ビットは提供しません。`AESContext` 型はありません。
- 構文は `source |: AESencrypt: key | sealedBytes;` と `sealedBytes |: AESdecrypt: key | plain;` です。`key` は `byte[]` の変数（ローカル変数または引数）でなければならず、文字列リテラル、他の型、`filter(...)` 形式はコンパイルエラーです。鍵はパイプライン文の実行時に複製され、長さが32でない場合はVMエラーです。
- ノンス: 暗号化のたびに、暗号学的乱数で96ビットのノンスを新しく生成します。ノンスを指定する方法はありません。
- 出力形式: `0x01`（形式の版）+ ノンス12バイト + 暗号文 + タグ16バイト。追加認証データは使いません。出力は平文より29バイト長くなります。
- どちらも入力がcloseされるまでバッファし、変換後に出力してcloseします。`AESdecrypt` はタグの検証が成功した後にだけ平文を出力します。形式の版が違う、29バイトより短い、タグが一致しない（改ざん・鍵違い）場合は、平文を1バイトも出力せずにVMエラーとし、エラーメッセージに鍵・平文・暗号文の内容を含めません。
- 平文の最大長は64 MiBで、超えた場合はVMエラーです。
- 鍵の後始末: VMは使用後に内部の鍵コピーをゼロで上書きしますが、言語の `byte[]` 自体はGCで移動・複製され得るため、メモリから確実に消えることは保証しません。ソースに鍵を直接書くとAloeBCに残るため、鍵は実行時に読み込んでください。
- ブラウザー版（browser-wasm）ではAES-GCMが使えないため、実行時にVMエラーになります。WASM直接出力では使えません。
- 未提供: パスワードからの鍵生成（PBKDF2等）、追加認証データ、大きなデータ向けの分割形式、鍵専用の型。

```
function main(args: string[]): int {
    let key: byte[] = loadKey();          // 32バイト。ソースに直接書かず鍵の保管場所から読み込む
    let plain: pipe<byte> = pipe<byte>.create();
    let sealedBytes: pipe<byte> = pipe<byte>.create();
    plain |: AESencrypt: key | sealedBytes;
    // ...
    let opened: pipe<byte> = pipe<byte>.create();
    sealedBytes |: AESdecrypt: key | opened;
    return 0;
}
```

#### 5.4.2 Blowfish（削除）

`blowfishencrypt` / `blowfishdecrypt` と `BlowfishContext` は削除しました（決定0061）。 Blowfishは64ビットのブロック長で大量データに弱点（Sweet32）があり、.NETにも実装がないためです。これらの名前は未知のフィルターとしてコンパイルエラーになります。

<a id="ch6"></a>

## 6. 文字列ユーティリティ

### 6.1 大文字・小文字変換: `tolower` / `toupper`

Namespace: `aloe.text`\
filter tolower : pipe\<string> -> pipe\<string>\
filter toupper : pipe\<string> -> pipe\<string>

```
lines
    |: tolower
    | normalized;
```

### 6.2 ケース形式変換: `camelcase` / `pascalcase` / `snakecase`

Namespace: `aloe.text`\
filter camelcase : pipe\<string> -> pipe\<string>\
filter pascalcase : pipe\<string> -> pipe\<string>\
filter snakecase : pipe\<string> -> pipe\<string>

- **camelcase**: `"hello world"` → `"helloWorld"`
- **pascalcase**: `"hello world"` → `"HelloWorld"`
- **snakecase**: `"Hello World"` → `"hello_world"`

単語はUnicode空白で区切り、前後および連続する空白は無視します。各単語を不変カルチャーで大小文字正規化します。

### 6.3 部分一致フィルタ: `startswith` / `contains` / `strstr`

Namespace: `aloe.text`\
filter startswith(prefix: string) : pipe\<string> -> pipe\<string>\
filter contains(needle: string) : pipe\<string> -> pipe\<string>\
filter strstr(needle: string) : pipe\<string> -> pipe\<string>

- `startswith`: 序数比較で `prefix` から始まる行だけを通す。
- `contains`: 序数比較で `needle` を含む行だけを通す。
- `strstr`: 序数比較で `needle` を含む行だけを通し、最初に一致した位置以降のサブ文字列を返す（PHP の `strstr` に類似）。

```
lines
    |: startswith: "[ERROR]"
    |: strstr: "detail="
    | stdout;
```

### 6.4 トリム / 結合: `ltrim` / `rtrim` / `trim` / `join`

Namespace: `aloe.text`\
filter ltrim : pipe\<string> -> pipe\<string>\
filter rtrim : pipe\<string> -> pipe\<string>\
filter trim : pipe\<string> -> pipe\<string>\
filter join(sep: string) : pipe\<string> -> pipe\<string>

`ltrim`、`rtrim`、`trim`は各入力文字列の先頭、末尾または両端にあるUnicode空白を除去します。

`join` は、入力の全ての文字列を `sep` で結合し、1 つの文字列として出力します。入力が空の場合は空文字列を1つ出力します。

```
lines
    |: trim
    |: join: "\n"
    | text;
```

<a id="ch7"></a>

## 7. アーカイブ / 圧縮 / CSV

### 7.1 ZIP / TAR: `zip` / `unzip` / `tar`

決定0057により、1エントリのモデルで4つのフィルターを実装します。すべて `pipe<byte> -> pipe<byte>` です。`zip`（Deflateの1エントリ）、`unzip`、`tar`（POSIX ustarの1エントリ）、`untar`。エントリ名は `data`、日時は1980-01-01 00:00:00、TARの権限は0644・所有者0・名前は空で、同じ実行環境では同じ入力から同じアーカイブを作ります。`unzip` / `untar` は通常ファイルのエントリがちょうど1つのアーカイブだけを受け付け、エントリ数0または2以上、ディレクトリ、リンク、暗号化や破損したアーカイブはVMエラーです。エントリ名は解釈せず、ファイルシステムへの書き出しもしません。展開後の出力は64 MiBまでです。入力はcloseまでバッファし、空入力では `zip` / `tar` は空のエントリのアーカイブを、`unzip` / `untar` はVMエラーを返します。

Namespace: `aloe.archive`\
filter zip : pipe\<byte> -> pipe\<byte>\
filter unzip : pipe\<byte> -> pipe\<byte>\
filter tar : pipe\<byte> -> pipe\<byte>\
filter untar : pipe\<byte> -> pipe\<byte>

ここでは「ストリーム全体を 1 つのアーカイブとして扱う」単純なモデルを想定する。複数エントリの操作やファイル名などの詳細は、別途高レベル API として定義しうる。

```
stdin
    |: zip
    | stdout;

// ...

stdin
    |: unzip
    | stdout;
```

### 7.2 CSV: `csvenode` / `csvdecode`

（3.2 で説明済み。ここではカテゴリとして再掲のみ。）

<a id="ch8"></a>

## 8. HTML / サニタイズ

### 8.1 エスケープ / 逆変換

VMの`htmlspecialchars`は`&`、`<`、`>`、`"`、`'`を`&amp;`、`&lt;`、`&gt;`、`&quot;`、`&#39;`へ変換します。`htmlspecialchars_decode`はこのcanonical表記のみを戻し、入れ子entityを二重にdecodeしないよう`&amp;`を最後に処理します。これらは文字のescapeであり、HTML markupのsanitizeではありません。`html_entity_decode`は入力文字列ごとに認識できる名前付き・数値HTML文字参照を復号し、未知の参照をそのまま残し、生成文字列を再帰的に処理せず1回だけ復号します。markupのsanitizeではありません。`strip_tags`はASCII英字で始まるtag名のmarkup風区間とcommentを除去し、属性内の引用符付き`>`を終端扱いしません。`2 < 3`などの通常文字列と未完了候補は保持します。処理単位はpipeの各文字列で、chunkをまたいでtag stateを保持しません。script/style内部は周囲のtagのみ除去してテキストを残します。HTML sanitizerやセキュリティ境界ではありません。

Namespace: `aloe.html`\
filter htmlspecialchars : pipe\<string> -> pipe\<string>\
filter htmlspecialchars_decode : pipe\<string> -> pipe\<string>\
filter html_entity_decode : pipe\<string> -> pipe\<string>\
filter strip_tags : pipe\<string> -> pipe\<string>

- `htmlspecialchars`: `<`, `>`, `&`, `"` などを安全なエンティティに変換。
- `htmlspecialchars_decode`: 上記の逆変換。
- `html_entity_decode`: より広い HTML エンティティ（例: `&nbsp;` 等）を実体化。
- `strip_tags`: 各文字列の完結したcommentとmarkup風区間を除去します。残りの文字列をsanitizeしません。

```
htmlLines
    |: strip_tags
    |: trim
    | plainText;
```

<a id="ch9"></a>

## 9. パース / フォーマット

### 9.1 クエリ文字列: `parse_str`

Namespace: `aloe.net.http`\
filter parse_str : pipe\<string> -> pipe\<map\<string, string>>

入力1件ごとにクエリ文字列をパースしてマップを出力します。区切りは `&`、最初の `=` がキーと値を分け、 `=` のない項目の値は空文字です。空セグメントは無視し、空キーは許可します。同じキーが複数回現れた場合は最後の値を保持します。値はフォーム形式でデコードし、`+` は空白、`%HH` バイト列は厳密なUTF-8として扱います。不正なエスケープまたはUTF-8はVM例外になります。空入力は空マップを出力します。リテラルのプラス記号を保持するRFC 3986準拠の `urldecode` とは動作が異なります。

### 9.2 数値フォーマット: `number_format`

Namespace: `aloe.number`\
filter number_format(spec: string) : pipe\<decimal> -> pipe\<string>

各decimal値を文字列へ変換する。書式文字列 `spec` の形式は実装依存ですが、例として `"#,##0.00"` を使用できます。現在のVMは.NET decimalのカスタム数値書式を不変カルチャーで評価し、無効な書式ではVM例外を発生させます。パイプの順序を保ち、通常の有界出力バックプレッシャーに従います。

### 9.3 正規表現向けエスケープ: `quote_meta`

Namespace: `aloe.text`\
filter quote_meta : pipe\<string> -> pipe\<string>

正規表現エンジンのメタ文字をエスケープし、安全にリテラルとして扱えるようにします。このフィルターは `pipe<string>` 用に実装済みです。

```
patterns
    |: quote_meta
    | safePatterns;
```

---

本書に列挙されていないフィルタは、ユーザー定義フィルタまたは外部ライブラリとして自由に追加できる。ここで定義した名前は「Aloe 標準フィルタ」として予約され、互換実装間での共通 API として機能することを意図している。
