# Aloe Package Specification (Draft, English Version)

edit-version: 10\
edit-date: 2026-12-27T21:39:36+09:00

Draft • English • Package format specification\
(Build tool specification is in a separate document)

## Chapters

- [0. Overview and scope](#ch0)
- [1. Basic concepts](#ch1)
- [2. Package layout](#ch2)
- [3. `<package>.meta.json`](#ch3)
- [4. Package DB `package-db.json`](#ch4)
- [5. Versioning and compatibility](#ch5)
- [6. Relation to compilers / tools](#ch6)
- [A. Editing policy (for generative AI)](#appendix)

> This document defines the **“package” level specification** surrounding the Aloe language and AloeVM.\
> Here, a “package” refers to a pair consisting of a compiled Aloe module group in a `.abc` file and its metadata (`.meta.json`).\
> The command-line specification and project file format for build tools (for example `aloec`) are defined separately in a **“Build Tool Specification”**.

> <a id="implemented-local-resolution"></a>**Implemented local subset (decision0031):** `aloec package-db resolve --name NAME --version VERSION [--package-db PATH]` reads the existing version1 JSON location index and fresh metadata to produce a deterministic, dependency-first JSON plan with absolute file paths and SHA256 hashes. Names are ordinal and case-sensitive; versions must be exact three-part numeric strings without leading zeroes except zero. Repeated identical edges are collapsed. Missing or unreadable files, invalid metadata or identity, unsupported versions, cycles and same-name version conflicts fail with no partial plan or input writes. No download, installation, code execution or trust decision is performed. This is a snapshot of bytes read, not a permanent lock or a guarantee against later changes. Other package features below remain a draft. See [CLI usage](../../ReadMe.md#local-package-index-and-dependency-plans) and [decision0031](../decisions/0031-local-exact-package-resolution-plan.md).

---

<a id="ch0"></a>

## 0. Overview and scope

### 0.1 Purpose of this specification

- To unify the package format for Aloe so that multiple compilers / build tools / IDEs can handle it in a common way.
- To provide, in addition to binary code (`.abc`), type information, signature information, dependencies, and so on in JSON format.
- To enable a minimum level of completion and static checking using only `.meta.json`, even in the absence of source code.

### 0.2 Out of scope (what this document does not cover)

- Syntax, type system, and runtime semantics of the Aloe language
  - → See the “Aloe Language Specification”.
- The instruction set of AloeVM, stack structure, and the binary layout of `.abc` files
  - → See the “AloeVM Specification”.
- Command-line options and behavior of build tools (such as `aloec`)
  - → These will be defined in the “Aloe Build Tool Specification” (planned).

### 0.3 Stability and versioning

This document is a draft and may change based on implementation experience.\
However, the policy is that **once adopted, the structures of `.meta.json` and `package-db.json` should not be changed in a breaking way lightly**.

---

<a id="ch1"></a>

## 1. Basic concepts

### 1.1 Package

In Aloe, a “package” mainly consists of the following pair of files:

- `<package>.abc`
  - A bytecode file (Aloe ByteCode) that AloeVM executes directly.
  - Its concrete binary structure is defined in the AloeVM Specification.
- `<package>.meta.json`
  - Metadata describing public symbols in the package (classes, structs, enums, functions, methods, filters, annotations, etc.).
  - This specification defines the JSON schema.

### 1.2 Package name and version

- Package names are recommended to use **lowercase, dot-separated namespaces** such as `aloe.system`.
- By convention, versions follow the `MAJOR.MINOR.PATCH` format (for example `1.2.0`).
- The notation for version ranges (such as `>=1.0.0 <2.0.0`) is defined in detail by the tool-side specification (build tool specification).

### 1.3 Package DB

The “package database” used at build time and runtime is represented by a single JSON file named `package-db.json`.\
It is an index that aggregates, for multiple packages, “where the corresponding `.abc` and `.meta.json` files are located”.

---

<a id="ch2"></a>

## 2. Package layout

### 2.1 Example file layout

```
myapp.core.abc           // Bytecode executed by AloeVM
myapp.core.meta.json     // Package metadata (defined in this spec)
myapp.util.abc
myapp.util.meta.json
package-db.json          // Package database (see chapter 4)
```

### 2.2 Relationship between .abc and .meta.json

- `.abc` … Actual code and data (defined in the AloeVM Specification).
- `.meta.json` … “Declaration information” such as types, function signatures, and dependencies.
  - Tools (compilers, IDEs, static analyzers, etc.) are, in principle, expected to treat `.meta.json` as the primary source and not interpret `.abc` directly.
  - Logically, `.abc` and `.meta.json` form a single unit, but they are separate files.

---

<a id="ch3"></a>

## 3. `<package>.meta.json` specification

### 3.1 Top-level structure

```
{
  "formatVersion": 1,
  "package": { ... },
  "source": { ... },
  "dependencies": [ ... ],
  "exports": {
    "types":       [ ... ],
    "functions":   [ ... ],
    "methods":     [ ... ],
    "filters":     [ ... ],
    "annotations": [ ... ]
  }
}
```

- `formatVersion`
  - An integer indicating the version of this JSON format itself.
  - It is incremented only when there are breaking changes.

### 3.2 `package` section

```
"package": {
  "name": "myapp.core",
  "version": "0.1.0",
  "build": {
    "configuration": "Debug",          // "Debug" / "Release", etc.
    "compiler": "aloec",               // Name of the compiler used
    "compilerVersion": "0.1.0",        // Compiler version
    "buildTime": "2025-12-04T09:30:00Z"
  }
}
```

- `name` … Package name.
- `version` … Package version.
- `build` … Build-related metadata.
  - The compiler name and build time are primarily useful for tool debugging and do not have language-spec-level meaning.

### 3.3 `source` section

```
"source": {
  "files": [
    "src/Main.as",
    "src/App.as"
  ]
}
```

- A list of relative paths to Aloe source files that were compiled into this package.
- In environments where users cannot access the source, this may be an empty array.

### 3.4 `dependencies` section

```
"dependencies": [
  {
    "name": "aloe.system",
    "versionRange": ">=0.1.0"
  },
  {
    "name": "myapp.util",
    "versionRange": "0.2.x"
  }
]
```

- `name` … Name of the dependent package.
- `versionRange` … Required version range (syntax: [decision 0070 ranges](#transitive-version-ranges), also in the build tool specification).
- Dependency resolution is primarily the responsibility of build tools, but `.meta.json` is used as the source of this information.

---

### 3.5 `exports.types`: type information

```
"exports": {
  "types": [
    {
      "kind": "class",
      "namespace": "MyApp",
      "name": "App",
      "visibility": "public"
    },
    {
      "kind": "enum",
      "namespace": "MyApp.Logging",
      "name": "LogLevel",
      "visibility": "public",
      "underlyingType": "int",
      "members": [
        {
          "name": "Debug",
          "value": 1,
          "bitIndex": null,
          "isAlias": false,
          "documentation": "Debug level"
        },
        {
          "name": "Info",
          "value": 2,
          "bitIndex": null,
          "isAlias": false,
          "documentation": "Information level"
        }
      ]
    },
    {
      "kind": "bitfield-enum",
      "namespace": "MyApp.Logging",
      "name": "LogFlags",
      "visibility": "public",
      "underlyingType": "int",
      "members": [
        {
          "name": "None",
          "value": 1,
          "bitIndex": 0,
          "isAlias": false,
          "documentation": null
        },
        {
          "name": "Info",
          "value": 8,
          "bitIndex": 3,
          "isAlias": false,
          "documentation": null
        }
      ]
    }
  ],
  ...
}
```

#### 3.5.1 Common fields

- `kind`
  - One of `"class"`, `"struct"`, `"interface"`, `"trait"`, `"enum"`, `"bitfield-enum"`, `"annotation"`.
- `namespace` … Namespace part of the fully qualified name (for example `"MyApp.Logging"`).
- `name` … Type name (for example `"App"`).
- `visibility` … Currently `"public"` or `"internal"`.

#### 3.5.2 Additional fields for enum / bitfield enum

- `underlyingType`
  - Under the current Aloe language specification, this is always `"int"`.
- `members` (array)
  - `name` … Enumerator name.
  - `value` … Actual `int` value of the enumerator (with implicit sequences and `b(n)` already expanded).
  - `bitIndex`
    - For `kind: "bitfield-enum"` only, the bit position in the range 0–31.
    - For normal enums, this is `null` or omitted.
  - `isAlias` … `true` if this is an alias sharing the same `value` as another enumerator.
  - `documentation` … A string for future doc comment use (optional).

---

### 3.6 `exports.functions`: top-level functions

```
"functions": [
  {
    "namespace": "MyApp",
    "name": "MainHelper",
    "visibility": "internal",
    "parameters": [
      { "name": "x", "type": "int" },
      { "name": "y", "type": "int" }
    ],
    "returnType": "int",
    "isAsync": false,
    "attributes": []
  }
]
```

- `namespace`, `name`, `visibility` are the same as for types.
- `parameters`
  - `name` … Parameter name.
  - `type` … String representation of the Aloe type (for example `"int"`, `"string[]"`, `"MyApp.User"`).
- `returnType` … Return type (including `"void"`).
- `isAsync` … `true` if this is an `async` function.
- `attributes` … Metadata for future extensions (for now it can be an empty array).

---

### 3.7 `exports.methods`: methods

```
"methods": [
  {
    "ownerType": "MyApp.App",           // Fully qualified type name
    "name": "Run",
    "visibility": "public",
    "isStatic": false,
    "isAsync": false,
    "parameters": [
      { "name": "args", "type": "string[]" }
    ],
    "returnType": "void",
    "attributes": []
  }
]
```

- `ownerType` … Fully qualified name in the form `namespace.name`.
- `name`, `visibility`, `parameters`, `returnType`, `isAsync` are as for functions.
- `isStatic` … `true` if this is a `static` method.
- `extern` … `true` for an `extern static method` (decision 0085); omitted or `false` otherwise. The package carries only the declaration: the source, `package.abc` and the metadata compile and pack with the Aloe tools alone. The .NET implementation is not part of the package; the embedding host ships it with the application and registers it by the qualified name `ownerType.name`.

---

### 3.8 `exports.filters`: filters

```
"filters": [
  {
    "name": "json<T>",
    "namespace": "aloe.json",
    "visibility": "public",
    "inputType": "pipe<byte>",
    "outputType": "pipe<T>",
    "optionsType": "aloe.json.JsonOptions",
    "attributes": []
  }
]
```

- `name` … Filter name (it may include a generic representation if applicable).
- `namespace`, `visibility` … Same as above.
- `inputType`, `outputType` … String representations of the input and output Aloe types.
- `optionsType` … If the filter has an options type (such as a bitfield enum), this is its fully qualified name; otherwise `null`.

---

### 3.9 `exports.annotations`: annotations

```
"annotations": []
```

The language has no annotations at present, so this is always an empty array (decision 0118). The items below are the form for annotations added later.

- `name`, `namespace`, `visibility` … Same as above.
- `targetKinds` … The kinds of targets to which this annotation can be applied (for example `"struct"`, `"class"`, `"method"`, etc.).
- `description` … Short description (optional).

---

<a id="ch4"></a>

## 4. Package DB `package-db.json`

### 4.1 Top-level structure

```
{
  "formatVersion": 1,
  "packages": [
    {
      "name": "myapp.core",
      "version": "0.1.0",
      "abcPath": "packages/myapp.core.abc",
      "metaPath": "packages/myapp.core.meta.json",
      "dependencies": [
        { "name": "aloe.system", "versionRange": ">=0.1.0" }
      ]
    }
  ]
}
```

- `formatVersion` … Version of this file format.
- `packages` … List of available packages.

### 4.2 Individual package entry

- `name` … Package name.
- `version` … Package version.
- `abcPath` … Path to the `.abc` file (a path relative to `package-db.json` or an absolute path).
- `metaPath` … Path to the corresponding `.meta.json` file.
- `dependencies` … Dependencies on other packages required by this package.
  - The structure is the same as the `dependencies` in `.meta.json`, but it is duplicated here to make resolution at build and runtime easier.

Build tools typically read `dependencies` from `.meta.json`, while obtaining the physical paths of packages from `package-db.json`.

---

<a id="ch5"></a>

## 5. Versioning and compatibility

### 5.1 Handling of `formatVersion`

- Both `.meta.json` and `package-db.json` have a `formatVersion` field.
- These are the versions of the “JSON formats themselves” and are independent of the Aloe language version.
- For backward-compatible changes such as adding fields, `formatVersion` is generally kept as-is, and incremented only when a breaking change is introduced.

### 5.2 Package version compatibility

- The `version` field of a package can be used to indicate the level of API compatibility.
- Changes such as adding, removing, or changing the values of enum members can be detected mechanically from the differences between `.meta.json` files, and we anticipate future “compatibility checker” tools that perform automatic checks.

---

<a id="ch6"></a>

## 6. Relation to compilers / tools

### 6.1 Responsibilities of compilers

- When compiling source code, an Aloe compiler:
  - Outputs `<package>.abc` (bytecode).
  - Outputs `<package>.meta.json` (metadata conforming to this specification) at the same time.
- It is recommended that the metadata contain at least information about public symbols (`public`).

### 6.2 Typical usage patterns for tools

- Build tools:
  - Read `dependencies` from `.meta.json` to resolve dependencies.
  - Use `package-db.json` to locate and resolve packages.
- IDEs / LSP:
  - Refer to `exports.types`, `exports.functions`, `exports.methods`, `exports.filters`, and `exports.annotations` for completion and signature help.
  - Use the `members` array to show the list of enum / bitfield enum members and their values.
- Static analysis tools:
  - Use differences between `.meta.json` files to detect breaking changes and check API compatibility.

---

<a id="appendix"></a>

## Appendix: Editing policy for generative AI (specific to this specification)

> This section is an internal rule for editing the Aloe Package Specification with generative AI and is not part of the specification body.

> - This document is treated as the canonical “Aloe Package Specification”.
> - If an English version is created in the future, its chapter structure and meaning must match the Japanese version.
> - `edit-version` is a counter specific to this specification and is managed separately from the Aloe Language Specification and AloeVM Specification.
> - Only when a change is made that affects the meaning of the specification body (including sample JSON) is `edit-version` incremented by +1.
> - Always treat the latest text presented by the user as authoritative and apply only the minimal diffs relative to it.
> - Do not arbitrarily add build tool specifications (such as arguments for `aloec`) to this document. Those are to be defined separately in the “Build Tool Specification”.

<a id="persistent-local-lock"></a>

### Reproducible local lock (decision0046)

```
aloec package-db lock --name NAME --version 1.2.3 --out aloe.lock.json [--package-db INDEX]
aloec package-db lock --name NAME --version-range ">=1.0.0 <2.0.0" --out aloe.lock.json [--package-db INDEX]
aloec package-db verify-lock --lock aloe.lock.json [--package-db INDEX]
```

Lock creation requires exactly one version option. The selected root is pinned exactly; later higher versions and unrelated index changes do not update it. The new UTF-8 JSON file is atomically created without overwriting an existing destination; its parent directory must exist. Successful lock output is the lock JSON. Verification returns the current exact plan as JSON; mismatches/missing content/malformed input fail with nonzero exit status and do not modify index, lock or packages.

Schema: kind=aloe-package-lock, formatVersion=1, exact root{name,version}, packages in canonical dependency-first DFS order. Each package has name, version, abcSha256, metaSha256 and sorted exact dependencies{name,version}. Hashes are lowercase64-character SHA256 hex. No paths/URLs are stored. Unknown/duplicate/missing fields, invalid identities/hashes, duplicate names, cycles, incomplete/unreachable graphs and noncanonical order are errors. Verification resolves only the exact locked root through the current local index, then compares all identities, dependencies and raw-content hashes. Byte-identical relocation is allowed; metadata whitespace changes invalidate its hash. Transitive ranges/backtracking ([decision 0070](#transitive-version-ranges)), acquisition and installation remain separate (decisions 0071-0073); packages are not signed (decision 0078). Library APIs are CreateLock, CreateRangeLock, WriteLock, ReadLock and VerifyLock. See [decision0046](../decisions/0046-reproducible-local-package-lock.md).

<a id="transitive-version-ranges"></a>

### Transitive version ranges (decision 0070)

```
aloec package-db resolve-ranges --name NAME --version-range RANGE [--max-attempts 10000] [--lock aloe.lock.json] [--package-db INDEX]
aloec package-db update-lock --name NAME --version-range RANGE --out aloe.lock.json [--max-attempts 10000] [--package-db INDEX]
```

The root range and every metadata `versionRange` use one syntax: exact `1.2.3`, lower bound `>=1.2.3`, interval `>=1.2.3 <2.0.0` (one ASCII space, lower inclusive, upper exclusive), and wildcards `1.x` (= `>=1.0.0 <2.0.0`) and `1.2.x` (= `>=1.2.0 <1.3.0`). Version parts follow decision 0031. `^`, `~`, prerelease/build suffixes and combined ranges are syntax errors.

One version is selected per package name across the whole graph. The resolver takes the unselected required name that is first in ordinal order and tries its versions that satisfy every current requirement, newest first; when a selection contradicts another requirement it backtracks depth first to the previous choice. The same index always gives the same result. Each tried version counts as one attempt; past the limit (default 10,000, `--max-attempts`) resolution fails with "search limit reached". Cycles are errors. An unsatisfiable graph reports the first contradiction as requirement chains, for example `app 1.0.0 → a 1.4.0 requires c >=2.0.0` and `app 1.0.0 → b 0.3.0 requires c >=1.0.0 <2.0.0`.

The result is formatVersion 3: requestedName, requestedRange, indexSha256, attempts, lockUsed, root, and packages in canonical dependency-first order, each with name, version, abcPath, metaPath, abcSha256, metaSha256, the satisfied requirements (requiredBy, range; requiredBy is null for the request) and its selected dependencies. It has no timestamps. With `--lock`, the locked versions are the only candidates: each must satisfy every range, the locked graph and hashes must match, and any mismatch is an error without silent re-resolution. `update-lock` is the explicit command that resolves again and writes the lock (decision 0046 format), replacing an existing file atomically. formatVersion 1 (`resolve --version`), formatVersion 2 (`resolve --version-range`), `lock` and `verify-lock` keep their exact-only meaning. Resolution reads only the local index and never modifies it. Library APIs are AloePackageVersionRange.Parse, ResolveTransitive and UpdateLock. See [decision 0070](../decisions/0070-transitive-version-ranges.md).

<a id="static-folder-repository"></a>

### Static folder package repository (decision 0071)

A repository is a folder (local or file share) holding `aloe-repo.json` and archives at `<name>/<version>/<name>-<version>.aloepkg`. The index has formatVersion 1 and a packages array; each item has exactly name, version, file (the canonical relative path with `/`), sha256 (lowercase SHA-256 of the archive) and dependencies (name and versionRange, copied from `package.meta.json`). Versions follow decision 0031 and ranges decision 0070. Repository package names use ASCII letters, digits, `_`, `-` and `.` without `..`. Name/version pairs are unique; unknown, duplicate or missing properties are errors.

The `.aloepkg` archive is a ZIP containing exactly `package.abc`, `package.meta.json` and optionally one of `README`, `README.md`, `README.txt`; any other entry is an error. Entry timestamps and attributes are fixed, so packing is deterministic on one runtime (compressed bytes may differ between .NET versions). The total extracted size is limited to 64 MiB. Trust in this first phase is trust in whoever manages the folder: the archive SHA-256 must match the index and the archive metadata name, version and dependencies must match the index entry, otherwise the package is rejected. Packages and indexes are not signed: trust belongs to the administrator of the chosen source, and hashes only check content identity (decision 0078). Several sources are searched in the given order and the first match is used; differing SHA-256 values for one identity across sources are an error. A source may also be an `https://` address that holds the same files in the same layout ([decision 0114](../decisions/0114-https-package-sources.md)). The certificate is checked by the rules of the operating system, and redirections are followed only to `https` addresses. Addresses other than `https`, and addresses with a user name, a password, `?` or `#`, are errors. Publishing (`aloec repo add`) copies the archive, never overwrites an identity with a different hash, and replaces the index atomically. Library APIs are AloePackageArchive (Create, Pack, Read) and AloePackageRepository (Add, ReadIndex, List, Find, Fetch). See [decision 0071](../decisions/0071-static-folder-package-repository.md).

<a id="package-cache"></a>

### Content-addressed package cache (decision 0072)

Acquired archives are kept in one machine-wide cache, `<install root>\data\package-cache\sha256\<sha256>.aloepkg`, named by their SHA-256. An archive is copied from its source into a temporary file while hashing and is published under its hash only when the hash equals the repository index value; a matching cached file is reused without copying. Each use recomputes the hash and refuses a file that no longer matches its name. The last fetched index of each source is kept so that `--offline` works without the source; a package missing from the cache is then an error. Listing, verification (report only), full cleaning and cleaning of archives not referenced by given lock files or package indexes are explicit commands; nothing is deleted automatically. Installation into packages-dir and package-db.json belongs to decision 0073. Library API: AloePackageCache (Acquire, Open, List, Verify, Clean, CleanUnused). See [decision 0072](../decisions/0072-content-addressed-package-cache.md).

<a id="project-configuration"></a>

### Project configuration and installation (decision 0073)

`aloe.config.json` at the project root has exactly the keys `formatVersion` (1), `name` and `version` (decision 0031 rules), optional `sources` (package sources in decision 0071 order: folders or `https://` addresses) and optional `dependencies` (objects with exactly `name` and `versionRange` in decision 0070 syntax). Unknown or duplicate keys, invalid values, duplicate dependencies and self-dependencies are errors. Restored packages are installed to `.aloe/packages/<name>/<version>/` with `.aloe/package-db.json`; the project lock is `aloe.lock.json`. Commands and failure behavior are in the Build Tools Specification 7.4.

<a id="root-range-selection"></a>

### Local root interval selection (decision 0038)

`aloec package-db resolve --name NAME --version-range ">=1.2.0 <2.0.0" [--package-db PATH]` selects the highest indexed root in the interval. Exactly one ASCII space separates the inclusive lower and exclusive upper bounds; both are required and lower must be less than upper. Three-part ASCII numeric versions have no leading zeros except zero; components have no fixed integer size limit. Names are ordinal and case sensitive. Other range syntax is rejected.

`--version` and `--version-range` are mutually exclusive. Exact resolution keeps formatVersion 1. Range resolution returns formatVersion 2 with requestedName, requestedRange, selectedRoot, indexSha256, ordinal-sorted excludedVersions (nonconforming versions of the requested name), and the unchanged formatVersion 1 plan. Selection and closure use one index byte snapshot, whose raw bytes are hashed. Selected metadata is read afresh and identity checked; all transitive dependencies remain exact-only. A selected root failure is an error, with no fallback to a lower root and no partial successful JSON. No matching version is also an error. There is no solver, timestamp, external retrieval, installation, index mutation, code execution or implicit lock file; explicit lock export is described in decision0046. Hashes identify bytes, not publisher trust.
