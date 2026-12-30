# Aloe Standard Library Specification (Filters)

edit-version: 50\
edit-date: 2026-11-03T20:11:19+09:00

Filters Library Spec (Draft, EN)

## Chapters

- [0. Overview](#ch0)
- [1. Common Rules for Filters](#ch1)
- [2. Text / Encoding](#ch2)
- [3. JSON / Data Transformation](#ch3)
- [4. Conditional / Ordering](#ch4)
- [5. Crypto / Hash / Binary](#ch5)
- [6. String Utilities](#ch6)
- [7. Archive / Compression / CSV](#ch7)
- [8. HTML / Sanitization](#ch8)
- [9. Parsing / Formatting](#ch9)

Draft • English • Filters Library • version 40\
This document is a separate “standard filters library specification” independent from the Aloe language specification.

<a id="ch0"></a>

## 0. Overview

This document defines a set of standard filters in Aloe, based on the concepts of `pipe<T>` and `filter`.

The core language specification defines syntax, the type system, and the `pipe` / `filter` constructs. This document is independent of that and describes the names, behavior, and types of the filters that are provided by default.

Implementations should aim to be “as faithful as possible” to the signatures and semantics defined here, but some behavior may depend on the implementation due to performance or platform differences.

> **NOTE:** All code examples in this document are Aloe pseudo code and may be updated in the future as the language specification evolves.

> **Implementation status:** This catalog remains a draft. The current compiler supports user-declared filters as `source | filter(name) | destination;` and the pipeline-only shorthand `source |: name | destination;`; documented parameterized standard filters use `source |: name: "argument" | destination;`. The standard `tolower` and `toupper` filters are implemented for `pipe<string>`, using culture-independent invariant case mapping. The `ltrim`, `rtrim`, and `trim` filters remove leading, trailing, or both-side Unicode whitespace, and `lineSplit` splits string chunks at LF boundaries while preserving partial lines across chunks. The `camelcase`, `pascalcase`, and `snakecase` filters split input into whitespace-separated words, normalize casing invariantly, and join words without separators or with underscores as appropriate. The `startswith` and `contains` filters pass matching strings using ordinal comparison; `strstr` passes only strings containing the argument and outputs the suffix beginning at its first occurrence. The `join` filter concatenates its input with the specified separator and emits one string, including an empty string for empty input. The `quote_meta` filter escapes regular-expression metacharacters for use in a literal pattern. The `utf8` filter consumes all bytes, strictly decodes UTF-8 across chunk boundaries, and emits one string (empty input emits an empty string; invalid sequences raise a VM exception). The VM implements `md4` as a full-stream byte filter that emits 16 digest bytes in order for legacy interoperability only, and implements `sha1` and `sha256` as full-stream byte filters that emit 20 and 32 digest bytes in order, respectively; MD4 and SHA-1 are not suitable for security-sensitive use. It also implements `crc32` as a full-stream byte filter that emits the CRC-32/ISO-HDLC value as four big-endian bytes; CRC32 is an integrity checksum, not a cryptographic hash. The VM also supports `pipe<byte>` and implements `bin2hex`, which consumes the byte stream and emits one uppercase hexadecimal string; empty input emits an empty string. It also implements `base64encode` over the complete byte stream using the standard Base64 alphabet without line breaks; empty input emits an empty string. The `base64decode` filter concatenates the complete input string stream, decodes standard Base64, and emits bytes in order; empty input emits no bytes, and invalid data raises a VM exception. URL component filters apply UTF-8 percent encoding/decoding as described below; malformed escapes or decoded UTF-8 raise a VM exception. The `htmlspecialchars` and `htmlspecialchars_decode` text filters implement the fixed canonical entity mapping described below. The `html_entity_decode` filter decodes recognized named and numeric HTML character references per input string and preserves unrecognized references and decodes only once rather than recursively processing newly produced text; it does not sanitize markup. `strip_tags` removes complete comments and markup-like spans whose tag names begin with an ASCII letter; quotes protect embedded `>` in attributes. It preserves ordinary text such as `2 < 3` and unterminated candidates. Each pipe string value is processed independently, so markup is not carried across chunks. Script/style contents remain as text after surrounding tags are removed. This filter is not an HTML sanitizer or a security boundary. The VM also implements `csvenode` for `pipe<string[]>`, with the CSV record and escaping rules in section 3.2.1. The VM implements `csvdecode` per input string using the strict record grammar in section 3.2.2; malformed records raise a VM exception. The VM also implements `parse_str` per item with form-style decoding into `map<string, string>`, and `number_format(spec)` for `pipe<decimal>` using invariant-culture .NET decimal formatting. Other listed standard filters remain unimplemented. The VM implements `AESencrypt` / `AESdecrypt` as AES-256-GCM with a `byte[]` key variable (section 5.4); Blowfish is removed. This draft also references `uint32` without defining its public type contract. The examples below are conceptual and are not all executable with the current compiler.

<a id="ch1"></a>

## 1. Common Rules for Filters

### 1.1 Invocation syntax

All filters in this document are applied to a `pipe<T>` using the `filter(NAME ...)` form.

```
// Full form
stdin
    | filter(utf8)
    | filter(lineSplit)
    | filter(trim)
    | stdout;
```

However, **within a pipeline statement** the keyword `filter` may be omitted, and the sugar syntax `|: NAME ...` can be used instead.

```
// Short form (pipeline-only sugar)
stdin
    |: utf8
    |: lineSplit
    |: trim
    | stdout;
```

The following two snippets are equivalent:

```
stdin
    | filter(utf8)
    | filter(json: User);

stdin
    |: utf8
    |: json: User;
```

Filters that require type parameters receive the type as a **labeled argument**:

```
stdin
    |: utf8
    |: json: User
    | users;
```

### 1.2 Type notation

For simplicity, types are written in a compact form in this document. Examples:

- `pipe<string>` – a pipe of strings
- `pipe<byte>` – a pipe of bytes
- `pipe<T>` – a pipe parameterized by type `T`

### 1.3 Side effects and exceptions

Filters may exhibit the following behaviors:

- Consume the entire input pipe before producing output (e.g. `sort`, `shuffle`, `zip`)
- Pass through only a subset of the input (e.g. `if`, `startswith`, `contains`)
- Take a non-string argument (e.g. the `byte[]` key of `AESencrypt: key`)

How errors are handled (exceptions vs returning `Result<T>`, etc.) may be described individually for each filter when relevant.

### 1.4 Namespaces

The root namespace of the standard library is `aloe`. Every standard filter belongs to a namespace under this root.

- Namespace names are **all lowercase**, and segments are separated by `.`.
- Examples: `aloe.text`, `aloe.encoding`, `aloe.crypto.hash`, etc.

This document assigns each filter a “**canonical fully-qualified name**” of the form `aloe.xxx.yyy`. How imports work or how these names can be shortened in actual code is defined in the language specification.

<a id="ch2"></a>

## 2. Text / Encoding

### 2.1 `utf8`

The VM implementation consumes the complete byte stream and emits one string. UTF-8 is decoded strictly across input chunk boundaries; empty input emits an empty string, and invalid byte sequences raise a VM exception.

**Namespace / Signature**

Namespace: `aloe.encoding`\
filter utf8 : pipe\<byte> -> pipe\<string>

Decodes the input byte stream as UTF-8 and produces a stream of strings.

```
stdin
    |: utf8
    |: lineSplit
    | stdout;
```

### 2.2 `lineSplit`

**Namespace / Signature**

Namespace: `aloe.text`\
filter lineSplit : pipe\<string> -> pipe\<string>

Splits string chunks at `\n` and emits one line per element. A preceding `\r` is removed, empty lines are preserved, and a non-empty final partial line is emitted when the input closes. A trailing line separator does not create an additional final empty line.

```
stdin
    |: utf8
    |: lineSplit
    |: trim
    | stdout;
```

<a id="ch3"></a>

## 3. JSON / Data Transformation

### 3.1 `json` (decode)

**Namespace / Signature**

Namespace: `aloe.json`\
filter json\<T> : pipe\<string> -> pipe\<T>

Decodes each input string as one JSON object into a `struct T` whose fields are only int, bool, or string. JSON and field names match exactly with case sensitivity, and every field is required exactly once. Unknown, duplicate, or missing names, type mismatches, and malformed JSON fail the filter with the input item and, when available, member name in the error. Coercion and null are unsupported. Int fields accept neither fraction nor exponent notation. Arrays, nesting, enums, and classes are unsupported. At the call site, the type is passed as in `source |: json: User | users;`.

```
stdin
    |: utf8
    |: json: User
    | users;    // pipe<User>
```

### 3.2 CSV: `csvenode` / `csvdecode`

#### 3.2.1 `csvenode`

Namespace: `aloe.csv`\
filter csvenode : pipe\<string[]> -> pipe\<string>

Encodes each string array as one CSV record without a trailing line terminator. Fields containing comma, double quote, CR, or LF are quoted, and embedded double quotes are doubled. Other field contents are preserved. An empty array produces an empty record, while a one-element array containing an empty string is emitted as `""` so the two cases remain distinguishable.

#### 3.2.2 `csvdecode`

Namespace: `aloe.csv`\
filter csvdecode : pipe\<string> -> pipe\<string[]>

Parses each input string as one CSV record and emits its fields as a string array. Commas separate fields; a quoted field may contain commas, CR, LF, and escaped double quotes. A quote inside an unquoted field, an unterminated quoted field, or characters between a closing quote and the next comma are invalid and raise a VM exception. An empty input record decodes to an empty array; `""` decodes to one empty field. Records are processed per pipe value and quoted fields do not span values.

```
stdin
    |: utf8
    |: lineSplit
    |: csvdecode
    | rows;   // pipe<string[]>
```

<a id="ch4"></a>

## 4. Conditional / Ordering

### 4.1 `if` / `elseif` / `else`

Decision 0055 replaces the former `if` / `elseif` / `else` filter names with a conditional pipeline stage. `source |: (condition) => action elseif (condition) => action else => action | result;` evaluates the branches from the top for each element and applies only the first matching action. Without `else`, non-matching elements pass through unchanged; `source |: (condition) | result;` keeps only matching elements. Actions are `drop` or one element-wise string filter (tolower, toupper, ltrim, rtrim, trim, camelcase, pascalcase, snakecase, quote_meta, urlencode, urldecode, htmlspecialchars, htmlspecialchars_decode, html_entity_decode, strip_tags) on `pipe<string>`, so output keeps input order. Conditions use the element itself `.`, a direct struct field `.Field`, int/float/decimal/char/string/bool literals, enum members, `+ - * / %` (decision 0077; `+` adds numbers or concatenates two strings), `== != < <= > >=`, `and` / `or` / `not` and parentheses; they have no calls or side effects. Both operands of a comparison must have the same type; bool and enum allow only equality. Type errors, unknown fields, unsupported actions and misplaced `else` are compile errors. Comparisons follow decision 0054.

These filters form a group that controls which elements pass through based on conditions. They are interpreted as a single composite filter.

**Namespace / Signatures (conceptual)**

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

- `if` is the first conditional branch.
- `elseif` is an additional branch that is valid only when it directly follows an `if` or another `elseif`.
- `else` passes elements that did not match any previous condition.

#### 4.1.1 `while` / `map` (decision 0077)

```
lines
    |: while (. != "")
    |: map ("LINE: " + .)
    | shown;
```

- `|: while (condition)`: passes elements unchanged while the condition is true. The first element for which it is false is dropped and the output is closed at that point. Later input is read and discarded, so upstream writers never deadlock. Input and output types are the same.
- `|: map (expression)`: replaces each element `.` with the value of the expression. The output type is the expression type (int, byte, bool, string, char, float or decimal); a destination pipe of another type is a compile error. Expressions that return a struct or other value as is are not allowed.
- Conditions and expressions use the syntax of 4.1 (`.`, `.Field`, literals, enum members, `+ - * / %`, comparisons, `and` / `or` / `not`, parentheses). Function calls are not allowed. Arithmetic follows the VM rules (int32 overflow and division by zero are runtime errors; mixing decimal and float is a compile error).
- String `+` concatenates only when both operands are strings. If only one operand is a string it is a compile error; there is no implicit string conversion.

### 4.2 `switch`

Decision 0056 defines the switch stage: `source |: switch (.Kind) : Kind.Note => trim, Kind.Raw or Kind.Bin => drop, default => tolower | result;`. The key is the element itself `.` or a direct struct field `.Field`. Values are literals or enum members of the key type, separated by `or` within a branch; duplicate values are compile errors. The first branch whose value equals the key applies (equality follows decision 0054). `default => action` (or its alias `_ => action`) must be last; without it, non-matching elements pass through unchanged. Actions are the same as decision 0055 (`drop` or an element-wise string filter), so output keeps input order. The stage runs on the decision 0055 evaluator. A standalone `_` is never an identifier.

Namespace: `aloe.filter`\
filter switch : pipe\<T> -> pipe\<T> (detailed specification to be added)

`switch` retrieves a key from each element and routes it to one of multiple branches based on that key. For now, only the name and rough role are reserved; the exact syntax (how to write `case` clauses, etc.) will be defined in the language specification.

### 4.3 `sort`

<a id="sort-bool-subset"></a>Decision 0036 adds argument-free `sort : pipe<bool> -> pipe<bool>` in both pipeline filter forms. After input closes, it emits false before true, preserving boolean kinds, values, counts and duplicates. Empty input emits no values; bounded output respects backpressure and closes after draining. Arguments, incompatible pipe types and nonboolean bytecode payloads are rejected without integer/byte coercion. Boolean struct keys are covered separately by decision 0039.

Decision 0033 adds argument-free `sort : pipe<byte> -> pipe<byte>`: it buffers until input closes, then emits the original byte values in unsigned numeric ascending order, preserving count and duplicates. Empty input closes the output without values; output respects bounded backpressure. Arguments and other input/output types are not accepted by this subset.

Accepted decision 0026 also implements argument-free `sort : pipe<string> -> pipe<string>`. It buffers through input closure and emits the original strings in stable ascending ordinal UTF-16 code-unit order, independent of culture. Duplicate values, exact contents and normalization forms are preserved; the empty string sorts first. Empty input emits no values and output observes bounded backpressure. No key argument, case folding or normalization is applied.

The VM implements argument-free `sort : pipe<int> -> pipe<int>`, rejecting values outside signed int32. Under decisions 0025, 0030, 0035 and 0039, `sort: .Field` accepts an exact, direct, case-sensitive int, byte, bool or string field of a declared struct. It buffers the complete input until closure and emits original records in stable ascending order: signed int32 for int keys, unsigned 0–255 for byte keys, false before true for bool keys, ordinal UTF-16 code units for string keys. Duplicate records and source order among ties are retained. String contents and normalization forms are preserved without case folding or culture settings. Empty input closes the output without values. Bounded output respects backpressure; buffer memory grows with input count. Other key types, nested paths and key expressions are rejected.

Decision 0054 extends sort to `pipe<decimal>`, `pipe<char>` and `pipe<float>` elements and to char, float and decimal struct keys, and adds descending order with `source |: sort: desc | result;` and `source |: sort: .Field desc | result;` for every supported element and key kind. Comparison is fixed per kind: signed int32, unsigned byte, false before true, ordinal UTF-16 strings, UTF-16 code units for char, numeric order for float (-0.0 equals 0.0) and decimal (1.0 equals 1.00). Ties keep input order in both directions, and value representations are preserved. Case-insensitive or culture-aware comparison, user-defined comparator functions, multiple keys and nested key paths are not part of the standard sort contract. Existing ascending int/string/byte/bool sorts keep their original bytecode; new kinds and descending order use an argument-carrying built-in binding.

Keyed AloeBC schemas retain the legacy three properties typeName, fieldName and fieldIndex for int keys. Optional fieldType accepts exactly int, byte, bool or string; the compiler adds fieldType:byte, fieldType:bool or fieldType:string for the corresponding keys. Invalid schemas and mismatched record/key values are rejected.

**Namespace / Signature**

Namespace: `aloe.collection`\
filter sort : pipe\<T> -> pipe\<T>\
filter sort(key) : pipe\<T> -> pipe\<T>

Sorts the input elements and emits them in sorted order. Internally, the filter buffers all elements, sorts them, and then outputs them.

```
users
    |: sort: .Age   // sort by Age ascending
    | stdout;
```

### 4.4 `shuffle`

<a id="shuffle-int-subset"></a>The current VM implements argument-free `shuffle : pipe<int> -> pipe<int>` under accepted decision 0023. It buffers the complete input until closure, applies Fisher-Yates using the noncryptographic System.Random.Shared source, and emits the full permutation under output backpressure. Counts and duplicates are preserved; empty input closes without values. Unchanged order is valid. No seed, deterministic replay, random-state persistence, or cryptographic unpredictability is promised. Accepted decision 0028 extends the same algorithm to pipe\<string>, preserving exact original string contents, counts and duplicates without normalization or conversion. Decision 0034 extends the same behavior to pipe\<byte>, preserving byte values, counts and duplicates. Other element types and arguments are rejected. Memory grows with input count and the buffer is released on completion. Each shuffle swap yields to the cooperative scheduler; bounded pipes do not bound the aggregate buffer. Do not use this filter to generate secrets.

<a id="shuffle-bool-subset"></a>Decision 0037 adds argument-free `shuffle : pipe<bool> -> pipe<bool>` in both pipeline forms. It buffers until input closure, uses the same Fisher-Yates algorithm and noncryptographic System.Random.Shared source, then drains under bounded backpressure. Exact bool kinds, false/true counts and duplicates are preserved. Empty input closes without values; singleton, all-equal and unchanged-order results are valid. Arguments, incompatible bindings and nonboolean bytecode payloads are rejected without coercion. No seed, replay or cryptographic guarantee is provided.

Namespace: `aloe.collection`\
filter shuffle : pipe\<T> -> pipe\<T>

Randomly permutes the order of elements. Internally, it buffers all elements and then outputs them in randomized order.

```
cards
    |: shuffle
    | gameDeck;
```

<a id="ch5"></a>

## 5. Crypto / Hash / Binary

### 5.1 Hash: `md4` / `sha1` / `sha256`

The VM implements `md4`, `sha1`, and `sha256` for `pipe<byte>`. Each filter consumes input incrementally without retaining the complete stream, waits for input closure before emitting the digest, then emits digest bytes in order (16 bytes for MD4, 20 for SHA-1, and 32 for SHA-256). Empty input emits the standard digest of an empty message. MD4 and SHA-1 are provided only for legacy interoperability and are unsuitable for new security-sensitive applications; prefer SHA-256 for new uses.

Namespace: `aloe.crypto.hash`\
filter md4 : pipe\<byte> -> pipe\<byte>\
filter sha1 : pipe\<byte> -> pipe\<byte>\
filter sha256 : pipe\<byte> -> pipe\<byte>

Computes a hash value for the entire input and outputs the hash as a byte stream. For new security-sensitive hash applications, prefer `sha256` or another profile-approved modern algorithm. `md4` is a legacy-only option and was moved to Historic status by [RFC 6150](https://www.rfc-editor.org/rfc/rfc6150). NIST is transitioning away from SHA-1 for cryptographic protection by December 31, 2030; treat `sha1` as a legacy/compatibility option for new applications ([NIST transition plan](https://www.nist.gov/news-events/news/2022/12/nist-transitioning-away-sha-1-all-applications)).

```
stdin
    |: sha256
    |: bin2hex
    | stdout;
```

### 5.2 Byte-level conversion: `bin2hex` / `crc32`

#### 5.2.1 `bin2hex`

Namespace: `aloe.encoding`\
filter bin2hex : pipe\<byte> -> pipe\<string>

Consumes the byte stream and emits one uppercase hexadecimal string. Empty input emits an empty string.

#### 5.2.2 `crc32`

Namespace: `aloe.crypto.hash`\
filter crc32 : pipe\<byte> -> pipe\<byte>

Consumes the entire byte stream and computes CRC-32/ISO-HDLC (the zlib/PNG/ZIP CRC32: reflected polynomial `0xEDB88320`, initial value and final XOR `0xFFFFFFFF`). After the input closes it emits the 32-bit value as four big-endian bytes and closes the output; empty input emits `00 00 00 00`. Combine with `bin2hex` for the conventional hexadecimal form, for example `source |: crc32 |: bin2hex | text;` yields `CBF43926` for `123456789`. Non-byte values are VM errors and mismatched pipe types are compile errors (decision 0053; the language has no `uint32` type).

### 5.3 Base64 / URL

The implemented URL filters use RFC 3986 URI-component rules: UTF-8 bytes outside the unreserved set `A-Z a-z 0-9 - . _ ~` are encoded as uppercase `%HH` escapes. Spaces encode as `%20`; plus signs are literal and are not form-urlencoded spaces. Decoding rejects malformed escapes and invalid UTF-8.

The implemented encoder consumes the complete byte stream and emits one standard Base64 string without line breaks. The decoder concatenates the complete string stream, decodes it, and emits bytes in order. Empty input encodes as an empty string and decodes to no bytes; invalid encoded data raises a VM exception.

The implemented `base64encode` filter consumes the complete byte stream and emits one standard Base64 string without line breaks. Empty input emits an empty string.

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

### 5.4 Symmetric cryptography: AES-256-GCM

#### 5.4.1 `AESencrypt` / `AESdecrypt`

Namespace: `aloe.crypto.cipher`\
filter AESencrypt: key : pipe\<byte> -> pipe\<byte>\
filter AESdecrypt: key : pipe\<byte> -> pipe\<byte>

- The only mode is AES-256-GCM. CBC, ECB, CTR and other modes, and 128/192-bit keys, are not provided. There is no `AESContext` type.
- Syntax: `source |: AESencrypt: key | sealedBytes;` and `sealedBytes |: AESdecrypt: key | plain;`. `key` must be a `byte[]` variable (a local or a parameter); a string literal, another type or the `filter(...)` form is a compile error. The key is copied when the pipeline statement runs, and a key whose length is not 32 is a VM error.
- Nonce: each encryption draws a new 96-bit nonce from a cryptographic random number generator. There is no way to supply a nonce.
- Output format: `0x01` (format version) + 12-byte nonce + ciphertext + 16-byte tag. No additional authenticated data is used. The output is 29 bytes longer than the plaintext.
- Both filters buffer their input until it is closed, then write the result and close the output. `AESdecrypt` writes plaintext only after the tag verifies. A different format version, input shorter than 29 bytes, or a tag mismatch (modified data or a wrong key) is a VM error with no plaintext written; error messages never contain the key, plaintext or ciphertext.
- The plaintext limit is 64 MiB; longer input is a VM error.
- Key hygiene: the VM overwrites its internal key copy with zeros after use, but the language `byte[]` itself may be moved or copied by the GC, so erasure from memory is not guaranteed. A key written directly in the source remains in the AloeBC file; load keys at run time instead.
- Browser (browser-wasm) runs raise a VM error because AES-GCM is unavailable there. Direct WASM output does not support these filters.
- Not provided yet: key derivation from passwords (PBKDF2 and so on), additional authenticated data, a chunked format for large data, a dedicated key type.

```
function main(args: string[]): int {
    let key: byte[] = loadKey();          // 32 bytes from a key store, not from the source
    let plain: pipe<byte> = pipe<byte>.create();
    let sealedBytes: pipe<byte> = pipe<byte>.create();
    plain |: AESencrypt: key | sealedBytes;
    // ...
    let opened: pipe<byte> = pipe<byte>.create();
    sealedBytes |: AESdecrypt: key | opened;
    return 0;
}
```

#### 5.4.2 Blowfish (removed)

`blowfishencrypt` / `blowfishdecrypt` and `BlowfishContext` are removed (decision 0061): Blowfish's 64-bit block is weak for large data (Sweet32) and .NET has no implementation. These names are unknown filters and are compile errors.

<a id="ch6"></a>

## 6. String Utilities

### 6.1 Case conversion: `tolower` / `toupper`

Namespace: `aloe.text`\
filter tolower : pipe\<string> -> pipe\<string>\
filter toupper : pipe\<string> -> pipe\<string>

```
lines
    |: tolower
    | normalized;
```

### 6.2 Case styles: `camelcase` / `pascalcase` / `snakecase`

Namespace: `aloe.text`\
filter camelcase : pipe\<string> -> pipe\<string>\
filter pascalcase : pipe\<string> -> pipe\<string>\
filter snakecase : pipe\<string> -> pipe\<string>

- **camelcase**: `"hello world"` → `"helloWorld"`
- **pascalcase**: `"hello world"` → `"HelloWorld"`
- **snakecase**: `"Hello World"` → `"hello_world"`

Words are separated by Unicode whitespace; repeated or leading/trailing whitespace is ignored. Each word is normalized with invariant casing.

### 6.3 Substring filters: `startswith` / `contains` / `strstr`

Namespace: `aloe.text`\
filter startswith(prefix: string) : pipe\<string> -> pipe\<string>\
filter contains(needle: string) : pipe\<string> -> pipe\<string>\
filter strstr(needle: string) : pipe\<string> -> pipe\<string>

- `startswith`: passes only lines that start with `prefix`, compared ordinally.
- `contains`: passes only lines that contain `needle`, compared ordinally.
- `strstr`: passes only lines containing `needle` and returns the substring from its first occurrence to the end (similar to PHP’s `strstr`); matching is ordinal.

```
lines
    |: startswith: "[ERROR]"
    |: strstr: "detail="
    | stdout;
```

### 6.4 Trimming / Joining: `ltrim` / `rtrim` / `trim` / `join`

Namespace: `aloe.text`\
filter ltrim : pipe\<string> -> pipe\<string>\
filter rtrim : pipe\<string> -> pipe\<string>\
filter trim : pipe\<string> -> pipe\<string>\
filter join(sep: string) : pipe\<string> -> pipe\<string>

`ltrim`, `rtrim`, and `trim` remove Unicode whitespace from the beginning, end, or both ends of each input string.

`join` concatenates all input strings using `sep` and outputs a single string. Empty input produces one empty string.

```
lines
    |: trim
    |: join: "\n"
    | text;
```

<a id="ch7"></a>

## 7. Archive / Compression / CSV

### 7.1 ZIP / TAR: `zip` / `unzip` / `tar`

Decision 0057 implements a single-entry model with four filters, all `pipe<byte> -> pipe<byte>`: `zip` (one Deflate entry), `unzip`, `tar` (one POSIX ustar entry) and `untar`. The entry name is `data`, the timestamp 1980-01-01 00:00:00, the TAR mode 0644 with owner 0 and empty names, so the same input produces the same archive on the same runtime. `unzip` / `untar` accept exactly one regular-file entry; zero or several entries, directories, links, encrypted or corrupt archives are VM errors. Entry names are not interpreted and nothing is written to the file system. Extracted output is limited to 64 MiB. Input is buffered until close; empty input yields an archive with an empty entry for `zip` / `tar` and a VM error for `unzip` / `untar`.

Namespace: `aloe.archive`\
filter zip : pipe\<byte> -> pipe\<byte>\
filter unzip : pipe\<byte> -> pipe\<byte>\
filter tar : pipe\<byte> -> pipe\<byte>\
filter untar : pipe\<byte> -> pipe\<byte>

A simple model where the entire stream is treated as a single archive. Operations for multiple entries, filenames, etc. can be defined separately as higher-level APIs.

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

(Already described in section 3.2; re-listed here for categorization.)

<a id="ch8"></a>

## 8. HTML / Sanitization

### 8.1 Escaping / Unescaping

The VM implements `htmlspecialchars` by escaping `&`, `<`, `>`, `"`, and `'` as `&amp;`, `&lt;`, `&gt;`, `&quot;`, and `&#39;`. `htmlspecialchars_decode` reverses only those canonical spellings, replacing `&amp;` last so nested text is not decoded twice. These filters escape text characters; they do not sanitize HTML markup. The `html_entity_decode` filter decodes recognized named and numeric HTML character references per input string and preserves unrecognized references and decodes only once rather than recursively processing newly produced text; it does not sanitize markup. `strip_tags` removes complete comments and markup-like spans whose tag names begin with an ASCII letter; quotes protect embedded `>` in attributes. It preserves ordinary text such as `2 < 3` and unterminated candidates. Each pipe string value is processed independently, so markup is not carried across chunks. Script/style contents remain as text after surrounding tags are removed. This filter is not an HTML sanitizer or a security boundary.

Namespace: `aloe.html`\
filter htmlspecialchars : pipe\<string> -> pipe\<string>\
filter htmlspecialchars_decode : pipe\<string> -> pipe\<string>\
filter html_entity_decode : pipe\<string> -> pipe\<string>\
filter strip_tags : pipe\<string> -> pipe\<string>

- `htmlspecialchars`: converts characters like `<`, `>`, `&`, `"` to HTML-safe entities.
- `htmlspecialchars_decode`: inverse of the above.
- `html_entity_decode`: decodes a wider range of HTML entities (e.g. `&nbsp;`).
- `strip_tags`: removes complete comment and markup-like spans from each string value; it does not sanitize the remaining text.

```
htmlLines
    |: strip_tags
    |: trim
    | plainText;
```

<a id="ch9"></a>

## 9. Parsing / Formatting

### 9.1 Query strings: `parse_str`

Namespace: `aloe.net.http`\
filter parse_str : pipe\<string> -> pipe\<map\<string, string>>

Parses one query string per input item and emits a map. Pairs are separated by `&`; the first `=` separates key and value, and a pair without `=` has an empty value. Empty segments are ignored; empty keys are allowed; duplicate keys keep their last value. Components use form-style decoding (`+` is a space and `%HH` bytes decode as strict UTF-8). Malformed escapes or invalid UTF-8 raise a VM exception. Empty input emits an empty map. This behavior is distinct from the RFC 3986 `urldecode` filter, which preserves literal plus signs.

### 9.2 Number formatting: `number_format`

Namespace: `aloe.number`\
filter number_format(spec: string) : pipe\<decimal> -> pipe\<string>

Formats each decimal value as a string. The format string `spec` is implementation-dependent; for example, `"#,##0.00"` can be used. The current VM uses .NET decimal custom numeric format strings with invariant culture; an invalid format raises a VM exception. The pipeline preserves item order and applies normal bounded-output backpressure.

### 9.3 Regex escaping: `quote_meta`

Namespace: `aloe.text`\
filter quote_meta : pipe\<string> -> pipe\<string>

Escapes regular-expression meta characters so that the string can be safely used as a literal pattern. This filter is implemented for `pipe<string>`.

```
patterns
    |: quote_meta
    | safePatterns;
```

---

Filters not listed in this document can be freely added by users or external libraries. The names defined here are reserved as “Aloe standard filters” and are intended to serve as a common API across compatible implementations.
