# Aloe Build Tool Specification (Draft, English Version)

edit-version: 9\
edit-date: 2026-10-21T17:12:00+09:00

Draft • English • CLI / build flow specification\
(Package format specification is in a separate document)

## Chapters

- [0. Overview and Positioning](#ch0)
- [1. Basic Structure and Terminology](#ch1)
- [2. Global Options](#ch2)
- [3. `compile` Command](#ch3)
- [4. `build` Command](#ch4)
- [5. `run` Command](#ch5)
- [6. `pack` Command](#ch6)
- [7. Dependency Packages (`restore` / `install`)](#ch7)
- [8. `package-db` Subcommands](#ch8)
- [9. Static Checks (`check` / `lint` / `format` / `lsp`)](#ch9)
- [A. Editing Policy (for Generative AI)](#appendix)

> This document defines the specification of the **official command line tool `aloe`** for building and running projects using the Aloe language and AloeVM.\
> The structures of the package formats themselves (`.abc` / `.meta.json` / `package-db.json`) are defined in a separate document, the “Aloe Package Specification”. This document only refers to them.

---

<a id="ch0"></a>

## 0. Overview and Positioning

### 0.1 Purpose

- Define a standard CLI for building and running source code written in the Aloe language.
- Provide stable command names and option semantics that can be used in common by multiple IDEs, editors, and CI systems.
- Assuming `.meta.json` and `package-db.json` defined in the Package Specification, clarify the build tool’s responsibilities for generating and updating them.

### 0.2 Scope

This specification covers the following:

- Basic structure and global options of the `aloe` command
- Command specifications for `compile` / `build` / `run` / `pack`
- Specifications for obtaining dependency packages (`restore` / `install`)
- Specifications for operating on `package-db.json` via the `package-db` subcommands
- The command framework for static checks (`check` / `lint` / `format` / `lsp`)

The following are out of scope for this document:

- Syntax, type system, and execution semantics of the Aloe language
  - → See the “Aloe Language Specification”.
- AloeVM bytecode format (AloeBC) and opcode specification
  - → See the “AloeVM Specification”.
- JSON structures of `.meta.json` and `package-db.json`
  - → See the “Aloe Package Specification”.

### 0.3 Stability

This specification is a draft and may change based on implementation experience.\
However, for command names and options that are already widely used, care should be taken to preserve backward compatibility as much as possible.

---

<a id="ch1"></a>

## 1. Basic Structure and Terminology

### 1.1 Command Line Structure

```
aloe [global-options] <command> [command-options] [args...]
```

- `aloe`
  - The official build tool and launcher for Aloe.
- `<command>`
  - The subcommand to execute, e.g. `compile`, `build`, `run`, etc.
- Global options
  - Options that can be used with all commands.
  - They may be placed either before or after the command name (an implementation may restrict the order, but that is implementation-defined).

### 1.2 Typical Usage Scenarios

- Compile a single file directly:

  ```
  aloe compile main.aloe -o main.abc
  ```
- Build according to a project definition:

  ```
  aloe build
  ```
- Build and then run:

  ```
  aloe run src/Main.aloe --args "foo bar"
  ```
- Restore dependency packages:

  ```
  aloe restore
  ```

---

<a id="ch2"></a>

## 2. Global Options

Global options are options that can be used with all subcommands. Some subcommands may ignore particular options, but this should not be treated as an error.

### 2.1 List

- `-h`, `--help`
  - Display help and exit.
  - If specified after a subcommand, it may display help specific to that command.
- `--version`
  - Display the version of the Aloe CLI itself and exit.
  - The displayed value should preferably be consistent with `ALOE_VERSION`.
- `-v`, `--verbose`
  - Output detailed logs to standard error.
  - Whether specifying it multiple times (e.g. `-vv`) further increases verbosity is implementation-defined.
- `-q`, `--quiet`
  - Reduce output to the minimum.
  - If specified together with `--verbose`, which one takes precedence is implementation-defined, but the behavior must be consistent.
- `--no-color`
  - Disable colored output.
- `--package-db <path>`
  - Explicitly specify the path to the `package-db.json` to use.
  - If omitted, an implementation-defined search path is used (current directory, standard user paths, etc.).
- `--config <path>`
  - Path to the project configuration file (for example `aloe.config.json`).
  - Default values and the file format when omitted will be defined in future specifications.
- `--working-dir <path>`
  - Specify the working directory (workspace root).
  - If omitted, the process’s current directory is used.

---

<a id="ch3"></a>

## 3. `compile` Command

### 3.1 Overview

The `compile` command compiles one or more Aloe source files directly to `.abc` and `.meta.json`.\
It is primarily intended for small samples and simple compilation scenarios where no project file is prepared.

### 3.2 Syntax

```
aloe compile [options] <input-files...>
```

### 3.3 Options

- `-o`, `--out <path>`
  - Path to the output `.abc` file.
  - If omitted, it is automatically determined from the package name (for example `myapp.core.abc`).
- `--meta-out <path>`
  - Path to the output `.meta.json` file.
  - If omitted, `<package>.meta.json` is output in the same directory as the `.abc` file.
- `--package-name <name>`
  - Package name (for example `myapp.core`).
  - Stored in `package.name` inside `.meta.json`.
- `--package-version <version>`
  - Package version (for example `0.1.0`).
  - Stored in `package.version` inside `.meta.json`.
- `--configuration <config>`
  - Build configuration (for example `Debug`, `Release`).
  - Stored in `package.build.configuration` inside `.meta.json`.
- `--output-dir <dir>`
  - Specify the output directory for `.abc` and `.meta.json` in one go.
  - If `-o` / `--meta-out` are specified, they take precedence over `--output-dir`.
- `-I`, `--import-dir <dir>`
  - Add a directory to search for dependency packages. May be specified multiple times.
  - How `.abc`, `.meta.json`, and `package-db.json` are handled within those directories is implementation-defined, but must comply with the Package Specification.
- `--no-package-db`
  - Do not search or reference any `package-db.json`.
  - Dependency resolution uses only information explicitly specified by `--import-dir` and so on.
- `--emit-meta-only`
  - Generate only `.meta.json`, and do not output `.abc`.
- `--emit-abc-only`
  - Generate only `.abc`, and do not output `.meta.json`.
  - From the perspective of tool integration, outputting `.meta.json` is generally recommended.

---

<a id="ch4"></a>

## 4. `build` Command

### 4.1 Overview

The `build` command builds a set of Aloe source files according to project and workspace definitions.\
It is intended to build multiple packages while resolving their dependencies.

### 4.2 Syntax

```
aloe build [options] [path/to/project]
```

- If `path/to/project` is omitted, the project root is treated as the directory specified by `--working-dir` or the current directory.

### 4.3 Options

- `--configuration <config>`
  - Build configuration (`Debug` / `Release`, etc.).
  - Overrides the configuration defined in the project configuration file.
- `--no-deps`
  - Do not build dependency packages; only build the specified project.
- `--force`
  - Ignore incremental build and always perform a full build.
- `--out-dir <dir>`
  - Specify the output directory for build artifacts (`.abc`, `.meta.json`, etc.).
- `--update-package-db`
  - After the build completes, automatically register/update information about built packages in `package-db.json`.
  - If `--package-db` is specified, the file at that path is used as the update target.

---

<a id="ch5"></a>

## 5. `run` Command

### 5.1 Overview

The `run` command builds the specified source file or project and then runs it on AloeVM.\
Implementations that directly execute already built `.abc` files are also allowed.

### 5.2 Syntax

```
aloe run [options] <main-file.or.project>
```

### 5.3 Options

- `--args "<arg1 arg2 ...>"`
  - Specify arguments to pass to the main function (for example `function main(args: string[]): int`) separated by spaces.
  - Parsing and escaping of arguments depend on the execution platform (shell) of the implementation.
- `--no-build`
  - Do not rebuild; run using existing build artifacts (`.abc`, etc.).
  - Behavior when no build artifacts exist (e.g. treating this as an error) is defined by implementation.
- `--configuration <config>`
  - If building before execution, this specifies the build configuration (`Debug` / `Release`, etc.).

---

<a id="ch6"></a>

## 6. `pack` Command

### 6.1 Overview

The `pack` command creates a distributable package (archive) from built `.abc`, `.meta.json`, and related files.\
The package format itself (for example `.zip`) is outside the scope of this specification; only the minimal interface is defined here.

### 6.2 Syntax

```
aloe pack [options] [project-or-meta]
```

### 6.3 Options

- `--format <fmt>`
  - Package format, for example `zip`, `dir`.
  - The default is `zip`.
- `--output <path>`
  - Path to the generated package file.
- `--include-source`
  - Include the source code used for the build in the package.
- `--no-meta`
  - Do not include `.meta.json` in the package.
  - From the perspective of tool integration and IDE support, including `.meta.json` is generally recommended.

### 6.4 Implemented archive and folder repository (decision 0071)

```
aloec pack --meta pkg.meta.json [--abc pkg.abc] --output pkg.aloepkg [--readme README.md] [--format zip]
aloec repo add --repo <folder> <package.aloepkg>
aloec repo list --source <folder|https-url> [--source <folder|https-url>...] [--name <pattern>]
aloec repo verify --source <folder|https-url> [--source <folder|https-url>...] --name <name> --version <version>
```

- `pack` writes a `.aloepkg` ZIP with exactly `package.abc`, `package.meta.json` and an optional `README`/`README.md`/`README.txt`, in that order, with fixed timestamps (1980-01-01) and attributes, so the same inputs give the same archive. `--abc` defaults to the metadata path with `.meta.json` replaced by `.abc`. Only `--format zip` is supported; an existing output file is never overwritten.
- `repo add` copies the archive to `name/version/name-version.aloepkg` and rewrites `aloe-repo.json` atomically. The same name, version and SHA-256 is a no-op; a different SHA-256 is rejected.
- `--source` may be repeated; sources are searched in order and the first match is used. The same name and version with different SHA-256 values in two sources is an error. A source is a folder or an `https://` address that holds the same files in the same layout (decision 0114). Other kinds of addresses and sources that need authentication are not supported. `repo add` writes to folders only.
- `repo verify` reads the archive, checks its SHA-256 and that `package.meta.json` matches the index. Caching and installation are defined by decisions 0072 and 0073.

---

<a id="ch7"></a>

## 7. Dependency Packages (`restore` / `install`)

### 7.1 `restore` Command

The `restore` command retrieves dependency packages declared in a project configuration in bulk.\
The concrete way of declaring dependencies (configuration file format, etc.) will be defined in future specifications.

#### 7.1.1 Syntax

```
aloe restore [options] [project]
```

#### 7.1.2 Options

- `--source <url-or-path>`
  - Package repository or local path from which to retrieve packages.
  - Whether multiple sources may be specified is left to implementation.
- `--packages-dir <dir>`
  - Directory in which to install packages.
  - If omitted, an environment-specific default directory is used per user.
- `--no-package-db-update`
  - Do not automatically update `package-db.json` after installation.
  - In this case, the user or another tool must update `package-db.json` separately.

### 7.2 `install` Command

The `install` command installs a specific package individually.\
It is mainly intended for scenarios where a developer explicitly adds a package.

#### 7.2.1 Syntax

```
aloe install [options] <package>[@version]
```

#### 7.2.2 Options

- `--source <url-or-path>`
  - Package repository or local path from which to retrieve the package.
- `--packages-dir <dir>`
  - Directory in which to install the package.
- `--global`
  - Install into a user-wide global location.
  - The path of the global location is defined by the implementation.

### 7.3 Implemented package cache (decision 0072)

```
aloec repo fetch --source <folder|https-url> [--source <folder|https-url>...] --name <name> --version <version> [--offline] [--cache <dir>]
aloec cache list [--cache <dir>]
aloec cache verify [--cache <dir>]
aloec cache clean [--cache <dir>]
aloec cache clean --unused [--lock <aloe.lock.json>]... [--package-db <package-db.json>]... [--cache <dir>]
```

- The cache is shared by the whole machine: `<install root>\data\package-cache\sha256\<sha256>.aloepkg` (install root from `ALOE_INSTALL_ROOT`, default `E:\Aloe`; `--cache` overrides the folder). The file name is the archive SHA-256, so identical content is stored once.
- `repo fetch` reuses a cached archive with the indexed hash; otherwise it copies the archive into a uniquely named temporary file in the cache folder while hashing, and publishes it under its hash only when the hash matches the index. Mismatches, read failures and interruptions delete the temporary file. Concurrent fetches of the same package are safe.
- Every use recomputes the cached file hash; a file whose content no longer matches its name is not used. `cache verify` reports such files and exits with 1; nothing is deleted automatically.
- `--offline` reads no source: it uses the last fetched copy of each source index and the cached archives, and fails when a package is not cached.
- `cache clean` deletes all cached archives and indexes. `cache clean --unused` keeps archives referenced by the given lock files (name, version and content hashes) or package indexes (name and version) and deletes the rest; projects are given by these files (for a decision 0073 project, its `aloe.lock.json` and `.aloe/package-db.json`).

### 7.4 Implemented project restore / install / remove / update (decision 0073)

```
aloec restore [project] [--source <folder|https-url>]... [--packages-dir <dir>] [--no-package-db-update] [--offline] [--cache <dir>]
aloec install <name>[@<range>] [--project <dir>] [--source <folder|https-url>]... [--global] [restore options]
aloec remove <name> [--project <dir>] [restore options]
aloec update [name] [--project <dir>] [restore options]
```

- The project is the folder holding `aloe.config.json` (format in the Package Specification). `--source` replaces the configured `sources`; without either, restore fails.
- `restore` uses `aloe.lock.json` when present (its versions and hashes must still match; otherwise run `update`) and otherwise resolves with decision 0070 and creates the lock. Archives come through the decision 0072 cache and are extracted to `.aloe/packages/<name>/<version>/package.abc` and `package.meta.json`; `.aloe/package-db.json` is updated unless `--no-package-db-update`. Installed packages whose hashes match are kept; changed ones are extracted again.
- `install` adds the dependency or updates its range and re-resolves only what it affects; without `@range` it records `<major>.x` of the resolved version. `remove` drops the dependency and deletes packages no longer used. `update` resolves again ignoring the lock, for one package or all.
- Extraction happens in a temporary folder; the packages folder, `package-db.json`, the lock and the configuration are switched only when everything succeeded. A failure leaves the previous state.
- `aloec build` / `aloec run` find the nearest `aloe.config.json` above the source file and require the lock and unchanged installed packages (`--packages-dir` for another location); otherwise they fail with “run aloec restore”. A project without dependencies needs no lock.
- Packages contain only bytecode and metadata; installation runs no package scripts. `install --global` installs a tool and its dependencies into `<install root>\data\global-packages` and is not used for project resolution.

---

<a id="ch8"></a>

## 8. `package-db` Subcommands

### 8.1 Overview

The `package-db` subcommand group provides utilities to operate directly on `package-db.json`, which is defined in the Package Specification.\
Only the basic interface is defined here; more detailed operational rules are left to implementation.

All subcommands accept `--package-db <path>`. If omitted, the current directory's `package-db.json` is used. Updates validate the existing formatVersion 1 index and replace it atomically; invalid JSON or unsupported entries are errors and leave the index unchanged.

### 8.2 `list`

```
aloe package-db list [options]
```

- `--name <pattern>`
  - Filter by package name.
  - `*` matches zero or more characters and `?` matches one character; matching is ordinal and case-sensitive.
  - Results are sorted by package name and then version using ordinal order, and printed as tab-separated name, version, abcPath, and metaPath fields. A missing database is an empty index.

### 8.3 `add`

```
aloe package-db add [options]
```

- `--name <name>`
  - Package name.
- `--version <version>`
  - Package version.
- `--abc <path>`
  - Path to the corresponding `.abc` file.
- `--meta <path>`
  - Path to the corresponding `.meta.json` file.

All four values are required. The referenced files must exist and use the `.abc` and `.meta.json` extensions. Metadata must have formatVersion 1; its package name/version must exactly match the options, and its dependency array is copied into the index. A duplicate name/version identity is rejected. Paths are stored relative to the database directory with forward slashes when possible. Every existing index entry must contain a dependencies array. Updates change only the index, never the referenced package files.

### 8.4 `remove`

```
aloe package-db remove [options]
```

- `--name <name>`
  - Package name.
- `--version <version>`
  - Package version.

The exact name/version identity is required. Removing an entry changes only the JSON index; the referenced package files are retained.

### 8.5 Version ranges, `resolve-ranges` and `update-lock`

```
aloec package-db resolve-ranges --name <name> --version-range <range> [--max-attempts <n>] [--lock <lock>]
aloec package-db update-lock --name <name> --version-range <range> --out <lock> [--max-attempts <n>]
```

- Range syntax (root and `versionRange`): `1.2.3`, `>=1.2.3`, `>=1.2.3 <2.0.0` (one space), `1.x` = `>=1.0.0 <2.0.0`, `1.2.x` = `>=1.2.0 <1.3.0`. `^`, `~`, prerelease/build suffixes and combined ranges are errors.
- `resolve-ranges` selects one version per name, newest satisfying version first, with deterministic depth-first backtracking, and prints formatVersion 3 JSON. Unsatisfiable requirements print the conflicting chains.
- `--max-attempts` is a positive integer (default 10,000); exceeding it is a "search limit reached" error.
- `--lock` uses only the locked versions and verifies ranges, graph and hashes; mismatches are errors and are not re-resolved. `update-lock` re-resolves and creates or replaces the lock.
- The full rules are in the Package Specification (decision 0070).

---

<a id="ch9"></a>

## 9. Static Checks (`check` / `lint` / `format` / `lsp`)

### 9.1 Overview

This chapter defines the command framework for static analysis and API compatibility checking.\
Concrete check contents and warning kinds will be added in future specifications.

### 9.2 `check`

```
aloe check [options] [project]
```

- Check for analysis errors based on the project definition and dependency packages.
- The process’s return value (exit code) indicates whether errors occurred.

### 9.3 `lint`

```
aloe lint [options] [paths...]
```

- Check specified files for syntactic and stylistic problems.
- At present, the specification for warning levels and rule sets is left undefined and may be extended in the future.

### 9.4 API Difference Check (proposal)

```
aloe check --api-diff <old-meta> <new-meta>
```

- Intended for checking whether there are breaking changes by comparing two `.meta.json` files.
- Rules for judging what constitutes a breaking change will be defined and tuned together with the Package Specification.

<a id="format"></a>

### 9.5 `format` (decision 0110)

```
aloec format <source.aloe|folder>... [--check]
```

- Formats Aloe source files in place. For a folder, every `.aloe` file below it is formatted; links and folders whose name starts with `.` (such as `.aloe`, which holds installed packages) are skipped.
- It sets the indentation to 4 spaces per level, sets the spaces between tokens, removes trailing spaces, keeps at most one blank line in a row, and ends the file with a line break. There are no style options.
- It never joins or splits lines, and never changes tokens or comments. The spaces before a `//` comment stay, so aligned comments stay aligned. The byte order mark and the kind of line break (LF or CRLF) stay.
- `--check` changes no file; it lists the files that need formatting.
- A file with unmatched brackets, an unclosed string, character or block comment, a character that Aloe does not have, or invalid UTF-8 is reported on standard error and is not changed; the other files are still formatted.
- The exit code is 1 when a file failed, or when `--check` found a file that needs formatting; otherwise 0.

<a id="lsp"></a>

### 9.6 `lsp` (decisions 0111 to 0113)

```
aloec lsp
```

- Runs a Language Server Protocol server for editors on standard input and output. The VS Code extension in `Editors/VSCode` starts it.
- It reports the errors and warnings of the open files and of the files they import, using the text in the editor, saved or not. A function reports its first error only; an error in a declaration, an import, a bracket or a string is reported alone. `main` is not required.
- It formats a whole document with the rules of 9.5.
- For a name, it shows its declaration (hover) and returns the place of the declaration (definition). This covers the functions, types, members, variables and parameters declared in source files, and the last name of an import or of a qualified name. It does not cover built-in names and the names of the standard library.
- It lists the declarations of a file (documentSymbol) as a tree of types and members, also when the file has errors.
- It returns the names that can be written at the cursor (completion). After `.` these are the members of the type of the expression that can be used there. Elsewhere they are the variables in scope, the declarations visible in the file, the built-in names and the keywords, as far as they fit the place. It returns nothing where a new name is declared, in comments and strings, and on `import` and `namespace` lines. While an earlier part of the function or a declaration has an error, members and variables may be missing.
- `initializationOptions` may hold `sourceRoot` (a folder) and `packageRoots` (a list of folders); they mean the same as `--source-root` and `--package-root`. Without `sourceRoot`, the source root of a file is its folder without the folders of its namespace.
- Positions are UTF-16. Documents are synchronized as a whole.

---

<a id="appendix"></a>

## Appendix: Editing Policy for Generative AI (Specific to This Specification)

> This section is an internal guideline for editing the Aloe Build Tool Specification with a generative AI. It is not part of the normative specification itself.

> - Treat this document as the canonical “Aloe Build Tool Specification”.
> - If an English or other language version is created in the future, its chapter structure and semantics must match this version.
> - `edit-version` is a counter dedicated to this specification, and is managed separately from the Aloe Language Specification, AloeVM Specification, and Aloe Package Specification.
> - Only increment `edit-version` when making changes that alter the meaning of the specification text (including command descriptions, options, and examples).
> - Always treat the latest text provided by the user as the canonical version, and apply only the minimal diff necessary to that version.
> - The JSON structure of the package formats (`.meta.json` / `package-db.json`) must always be defined in the “Aloe Package Specification” and must not be redundantly defined here.
> - Do not add options related to target switching (such as `--target`) to this specification for now. If such options are to be added, do so only after agreeing with the user and revising the specification.
