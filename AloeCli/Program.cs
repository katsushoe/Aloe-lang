using Aloe.CommonLib;
using Aloe.CompilerLib;
using Aloe.RuntimeLib;

namespace Aloe.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        var settings = AloeCompilerSettings.Load();
        var logger = new AloeLogger(settings.Logging, settings.ConfigDirectory);

        try
        {
            if (args.Length == 0 || IsHelp(args[0]))
            {
                PrintUsage();
                return args.Length == 0 ? 1 : 0;
            }

            return args[0].ToLowerInvariant() switch
            {
                "build" => Build(args, logger),
                "run" => Run(args, logger),
                "format" => FormatCommand.Run(args),
                "lsp" => Lsp(args),
                "package-db" => PackageDb(args),
                "pack" => Pack(args),
                "repo" => Repo(args),
                "cache" => Cache(args),
                "restore" => ProjectCommand(args),
                "install" => ProjectCommand(args),
                "remove" => ProjectCommand(args),
                "update" => ProjectCommand(args),
                _ => UnknownCommand(args[0])
            };
        }
        catch (Exception ex)
        {
            logger.Error(ex.ToString());
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    // Decision 0111: standard output carries only protocol messages.
    private static int Lsp(string[] args)
    {
        if (args.Length > 1) throw new ArgumentException($"Unknown option: {args[1]}");
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);
        return new LanguageServer(input, output).Run();
    }

    private static int Build(string[] args, AloeLogger logger)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: aloec build <source.aloe> [-o output.aloebc] [--source-root dir] [--package-root dir]... [--packages-dir dir]");
            return 1;
        }

        var sourcePath = RequireSourceFile(args[1]);
        var options = ParseSourceOptions(args, allowOutput: true, out var output, out var packagesDir);
        RevalidateProject(sourcePath, packagesDir);
        var outputPath = output ?? Path.ChangeExtension(sourcePath, ".aloebc");
        logger.Info($"Compile: {sourcePath} -> {outputPath}");

        var bytes = CompileWithWarnings(sourcePath, options);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllBytes(outputPath, bytes);

        Console.WriteLine(outputPath);
        logger.Info($"Compile completed: {bytes.Length} bytes.");
        return 0;
    }

    private static int Run(string[] args, AloeLogger logger)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: aloec run <source.aloe> [--source-root dir] [--package-root dir]... [--packages-dir dir]");
            return 1;
        }

        var sourcePath = RequireSourceFile(args[1]);
        var options = ParseSourceOptions(args, allowOutput: false, out _, out var packagesDir);
        RevalidateProject(sourcePath, packagesDir);
        logger.Info($"Compile and run: {sourcePath}");
        var bytes = CompileWithWarnings(sourcePath, options);
        var vm = AloeVmLoader.FromAloeBc(bytes);
        vm.RunFromEntryPoint();
        // Decision 0076: the exit() code, otherwise main's return value.
        return vm.ProcessExitCode;
    }

    // Decision 0084 step 3b: compiler warnings go to stderr; they do not stop the build.
    private static byte[] CompileWithWarnings(string sourcePath, AloeSourceOptions options)
    {
        var compiler = new AloeCompiler();
        var bytes = compiler.CompileFilesToAloeBc(sourcePath, options);
        foreach (var warning in compiler.Warnings)
            Console.Error.WriteLine(warning);
        return bytes;
    }

    // Decision 0058 phase 2: --source-root (default: the entry file's folder) and repeatable --package-root.
    private static AloeSourceOptions ParseSourceOptions(string[] args, bool allowOutput, out string? outputPath, out string? packagesDir)
    {
        outputPath = null;
        packagesDir = null;
        string? sourceRoot = null;
        var packageRoots = new List<string>();
        for (var i = 2; i < args.Length; i++)
        {
            var name = args[i];
            if (!(allowOutput && name is "-o" or "--output") && name is not ("--source-root" or "--package-root" or "--packages-dir"))
                throw new ArgumentException($"Unknown option: {name}");
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Option {name} requires a value.");
            var value = args[++i];
            switch (name)
            {
                case "--source-root":
                    if (sourceRoot != null) throw new ArgumentException("Option --source-root is given more than once.");
                    sourceRoot = Path.GetFullPath(value);
                    break;
                case "--package-root":
                    packageRoots.Add(Path.GetFullPath(value));
                    break;
                case "--packages-dir":
                    if (packagesDir != null) throw new ArgumentException("Option --packages-dir is given more than once.");
                    packagesDir = Path.GetFullPath(value);
                    break;
                default:
                    if (outputPath != null) throw new ArgumentException($"Option {name} is given more than once.");
                    outputPath = Path.GetFullPath(value);
                    break;
            }
        }
        return new AloeSourceOptions { SourceRoot = sourceRoot, PackageRoots = packageRoots };
    }

    // Decision 0073 item 8: a project with dependencies must have its locked packages installed unchanged.
    private static void RevalidateProject(string sourcePath, string? packagesDir)
    {
        var project = AloeProject.FindProjectDirectory(Path.GetDirectoryName(sourcePath)!);
        if (project != null) AloeProject.Verify(project, packagesDir);
    }

    private static int ProjectCommand(string[] args)
    {
        var command = args[0].ToLowerInvariant();
        var sources = new List<string>();
        string? project = null, packagesDir = null, cacheRoot = null, target = null;
        bool noDbUpdate = false, offline = false, global = false;
        var attempts = AloePackageDatabase.DefaultResolutionAttemptLimit;
        for (var i = 1; i < args.Length; i++)
        {
            var name = args[i];
            switch (name)
            {
                case "--no-package-db-update" when !noDbUpdate: noDbUpdate = true; continue;
                case "--offline" when !offline: offline = true; continue;
                case "--global" when command == "install" && !global: global = true; continue;
            }
            if (!name.StartsWith("--", StringComparison.Ordinal))
            {
                if (target != null) throw new ArgumentException($"aloec {command} takes at most one positional argument.");
                target = name;
                continue;
            }
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Option {name} requires a value.");
            var value = args[++i];
            switch (name)
            {
                case "--source": sources.Add(value); break;
                case "--project" when project == null: project = value; break;
                case "--packages-dir" when packagesDir == null: packagesDir = value; break;
                case "--cache" when cacheRoot == null: cacheRoot = value; break;
                case "--max-attempts":
                    if (!int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out attempts) || attempts < 1)
                        throw new ArgumentException("Option --max-attempts requires a positive integer.");
                    break;
                default: throw new ArgumentException($"Unknown or repeated {command} option: {name}");
            }
        }
        if (command == "restore" && target != null)
        {
            if (project != null) throw new ArgumentException("Give the project either as the argument or with --project.");
            project = target;
            target = null;
        }
        var options = new AloeProjectOptions
        {
            Sources = sources,
            PackagesDirectory = packagesDir == null ? null : Path.GetFullPath(packagesDir),
            NoPackageDbUpdate = noDbUpdate,
            Offline = offline,
            Cache = cacheRoot == null ? null : new AloePackageCache(cacheRoot),
            AttemptLimit = attempts
        };
        var projectDir = Path.GetFullPath(project ?? Environment.CurrentDirectory);
        string? packageName = null, range = null;
        if (target != null)
        {
            var at = target.IndexOf('@');
            packageName = at < 0 ? target : target[..at];
            range = at < 0 ? null : target[(at + 1)..];
        }
        if (global)
        {
            if (project != null || packagesDir != null || noDbUpdate) throw new ArgumentException("--global cannot be combined with project options.");
            if (packageName == null) throw new ArgumentException("Usage: aloec install --global <name>[@range] --source <folder|https-url>");
            var installed = AloeProject.InstallGlobal(packageName, range ?? ">=0.0.0", options);
            Console.WriteLine($"Installed globally: {string.Join(", ", installed.Select(i => $"{i.Name}@{i.Version}"))}");
            return 0;
        }
        AloeProjectResult result = command switch
        {
            "restore" => AloeProject.Restore(projectDir, options),
            "install" => AloeProject.Install(projectDir, packageName ?? throw new ArgumentException("Usage: aloec install <name>[@range]"), range, options),
            "remove" => range == null
                ? AloeProject.Remove(projectDir, packageName ?? throw new ArgumentException("Usage: aloec remove <name>"), options)
                : throw new ArgumentException("aloec remove takes a package name without a range."),
            _ => range == null ? AloeProject.Update(projectDir, packageName, options) : throw new ArgumentException("aloec update takes a package name without a range.")
        };
        Console.WriteLine($"{command}: {result.Lock.Packages.Count} package(s); extracted {result.Extracted.Count}, kept {result.Kept.Count}, removed {result.Removed.Count}" +
                          (result.LockCreated ? "; created aloe.lock.json" : ""));
        return 0;
    }

    private static int PackageDb(string[] args)
    {
        if (args.Length < 2)
            throw new ArgumentException("Usage: aloec package-db <list|add|remove|resolve|resolve-ranges|lock|update-lock|verify-lock> [options]");

        var operation = args[1].ToLowerInvariant();
        var allowed = operation switch
        {
            "list" => new HashSet<string>(["--name", "--package-db"], StringComparer.Ordinal),
            "add" => new HashSet<string>(["--name", "--version", "--abc", "--meta", "--package-db"], StringComparer.Ordinal),
            "remove" => new HashSet<string>(["--name", "--version", "--package-db"], StringComparer.Ordinal),
            "lock" => new HashSet<string>(["--name", "--version", "--version-range", "--out", "--package-db"], StringComparer.Ordinal),
            "verify-lock" => new HashSet<string>(["--lock", "--package-db"], StringComparer.Ordinal),
            "resolve" => new HashSet<string>(["--name", "--version", "--version-range", "--package-db"], StringComparer.Ordinal),
            "resolve-ranges" => new HashSet<string>(["--name", "--version-range", "--max-attempts", "--lock", "--package-db"], StringComparer.Ordinal),
            "update-lock" => new HashSet<string>(["--name", "--version-range", "--max-attempts", "--out", "--package-db"], StringComparer.Ordinal),
            _ => throw new ArgumentException($"Unknown package-db operation: {operation}")
        };
        var options = ParsePackageDbOptions(args, allowed);
        var databasePath = options.TryGetValue("--package-db", out var explicitPath)
            ? Path.GetFullPath(explicitPath)
            : Path.Combine(Environment.CurrentDirectory, "package-db.json");

        switch (operation)
        {
            case "resolve":
                if (options.ContainsKey("--version") && options.ContainsKey("--version-range"))
                    throw new ArgumentException("Options --version and --version-range are mutually exclusive.");
                var name = RequirePackageDbOption(options, "--name");
                var jsonOptions = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                var json = options.TryGetValue("--version-range", out var range)
                    ? System.Text.Json.JsonSerializer.Serialize(AloePackageDatabase.ResolveRange(databasePath, name, range), jsonOptions)
                    : System.Text.Json.JsonSerializer.Serialize(AloePackageDatabase.Resolve(databasePath, name,
                        RequirePackageDbOption(options, "--version")), jsonOptions);
                Console.WriteLine(json);
                break;
            case "lock":
                if(options.ContainsKey("--version") && options.ContainsKey("--version-range"))
                    throw new ArgumentException("Options --version and --version-range are mutually exclusive.");
                var lockName=RequirePackageDbOption(options,"--name");
                var lockPath=RequirePackageDbOption(options,"--out");
                var lockDocument=options.TryGetValue("--version-range",out var lockRange)
                    ? AloePackageDatabase.CreateRangeLock(databasePath,lockName,lockRange)
                    : AloePackageDatabase.CreateLock(databasePath,lockName,RequirePackageDbOption(options,"--version"));
                AloePackageDatabase.WriteLock(lockPath,lockDocument);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(lockDocument,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
                break;
            case "resolve-ranges":
                var transitive = AloePackageDatabase.ResolveTransitive(databasePath, RequirePackageDbOption(options, "--name"),
                    RequirePackageDbOption(options, "--version-range"), PackageDbAttemptLimit(options),
                    options.TryGetValue("--lock", out var preferredLock) ? Path.GetFullPath(preferredLock) : null);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(transitive, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                break;
            case "update-lock":
                var updated = AloePackageDatabase.UpdateLock(databasePath, RequirePackageDbOption(options, "--name"),
                    RequirePackageDbOption(options, "--version-range"), RequirePackageDbOption(options, "--out"), PackageDbAttemptLimit(options));
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(updated, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                break;
            case "verify-lock":
                var verifiedPlan=AloePackageDatabase.VerifyLock(databasePath,RequirePackageDbOption(options,"--lock"));
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(verifiedPlan,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
                break;
            case "list":
                foreach (var package in AloePackageDatabase.List(databasePath, options.GetValueOrDefault("--name"))
                             .OrderBy(package => package.Name, StringComparer.Ordinal)
                             .ThenBy(package => package.Version, StringComparer.Ordinal))
                    Console.WriteLine($"{package.Name}\t{package.Version}\t{package.AbcPath}\t{package.MetaPath}");
                break;
            case "add":
                AloePackageDatabase.Add(databasePath,
                    RequirePackageDbOption(options, "--name"), RequirePackageDbOption(options, "--version"),
                    RequirePackageDbOption(options, "--abc"), RequirePackageDbOption(options, "--meta"));
                Console.WriteLine($"Added {options["--name"]}@{options["--version"]}");
                break;
            case "remove":
                AloePackageDatabase.Remove(databasePath,
                    RequirePackageDbOption(options, "--name"), RequirePackageDbOption(options, "--version"));
                Console.WriteLine($"Removed {options["--name"]}@{options["--version"]}");
                break;
        }
        return 0;
    }

    private static int Pack(string[] args)
    {
        var options = ParsePackageDbOptions(args[1..].Prepend("pack").Prepend("aloec").ToArray(),
            new HashSet<string>(["--meta", "--abc", "--output", "--readme", "--format"], StringComparer.Ordinal));
        if (options.TryGetValue("--format", out var format) && format != "zip")
            throw new ArgumentException("Only --format zip (.aloepkg) is supported.");
        var meta = RequirePackageDbOption(options, "--meta");
        if (!meta.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The --meta path must end in .meta.json.");
        var abc = options.GetValueOrDefault("--abc") ?? meta[..^".meta.json".Length] + ".abc";
        var content = AloePackageArchive.Pack(abc, meta, RequirePackageDbOption(options, "--output"), options.GetValueOrDefault("--readme"));
        Console.WriteLine($"Packed {content.Name}@{content.Version} sha256 {content.Sha256}");
        return 0;
    }

    private static int Repo(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Usage: aloec repo <add|list|verify|fetch> [options]");
        var operation = args[1].ToLowerInvariant();
        switch (operation)
        {
            case "add":
            {
                string? repository = null, archive = null;
                for (var i = 2; i < args.Length; i++)
                {
                    if (args[i] == "--repo")
                    {
                        if (repository is not null || i + 1 >= args.Length) throw new ArgumentException("Option --repo requires one value.");
                        repository = args[++i];
                    }
                    else if (args[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unknown repo option: {args[i]}");
                    else if (archive is null) archive = args[i];
                    else throw new ArgumentException("repo add takes exactly one package archive.");
                }
                if (repository is null || archive is null)
                    throw new ArgumentException("Usage: aloec repo add --repo <folder> <package.aloepkg>");
                Console.WriteLine(AloePackageRepository.Add(repository, archive) ? $"Added {archive}" : "Already registered with the same SHA-256.");
                return 0;
            }
            case "list":
            case "verify":
            case "fetch":
            {
                var sources = new List<string>();
                var single = new Dictionary<string, string>(StringComparer.Ordinal);
                var offline = false;
                var allowed = operation switch
                {
                    "list" => new[] { "--name" },
                    "verify" => ["--name", "--version"],
                    _ => ["--name", "--version", "--cache"]
                };
                for (var i = 2; i < args.Length; i++)
                {
                    if (operation == "fetch" && args[i] == "--offline" && !offline) { offline = true; continue; }
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException($"Option {args[i]} requires a value.");
                    if (args[i] == "--source") sources.Add(args[++i]);
                    else if (allowed.Contains(args[i]) && single.TryAdd(args[i], args[i + 1])) i++;
                    else throw new ArgumentException($"Unknown or repeated repo option: {args[i]}");
                }
                if (sources.Count == 0) throw new ArgumentException("At least one --source <folder|https-url> is required.");
                if (operation == "list")
                {
                    var pattern = single.GetValueOrDefault("--name");
                    var matcher = pattern is null ? null : new System.Text.RegularExpressions.Regex(
                        "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                        System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                    foreach (var listing in AloePackageRepository.List(sources).Where(l => matcher is null || matcher.IsMatch(l.Package.Name)))
                        Console.WriteLine($"{listing.Package.Name}\t{listing.Package.Version}\t{listing.Package.Sha256}\t{listing.Source}");
                    return 0;
                }
                if (operation == "fetch")
                {
                    var cache = single.TryGetValue("--cache", out var cacheRoot) ? new AloePackageCache(cacheRoot) : AloePackageCache.Default;
                    var acquired = cache.Acquire(sources, RequirePackageDbOption(single, "--name"), RequirePackageDbOption(single, "--version"), offline);
                    Console.WriteLine($"{(acquired.Reused ? "Cached" : "Acquired")} {acquired.Package.Name}@{acquired.Package.Version} sha256 {acquired.Package.Sha256} at {acquired.CachePath}");
                    return 0;
                }
                var fetched = AloePackageRepository.Fetch(sources, RequirePackageDbOption(single, "--name"), RequirePackageDbOption(single, "--version"));
                Console.WriteLine($"Verified {fetched.Package.Name}@{fetched.Package.Version} sha256 {fetched.Package.Sha256} from {fetched.Source}");
                return 0;
            }
            default:
                throw new ArgumentException($"Unknown repo operation: {operation}");
        }
    }

    private static int Cache(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Usage: aloec cache <list|verify|clean> [options]");
        var operation = args[1].ToLowerInvariant();
        string? root = null;
        var unused = false;
        var locks = new List<string>();
        var databases = new List<string>();
        for (var i = 2; i < args.Length; i++)
        {
            if (operation == "clean" && args[i] == "--unused" && !unused) { unused = true; continue; }
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Option {args[i]} requires a value.");
            if (args[i] == "--cache" && root is null) root = args[++i];
            else if (operation == "clean" && args[i] == "--lock") locks.Add(args[++i]);
            else if (operation == "clean" && args[i] == "--package-db") databases.Add(args[++i]);
            else throw new ArgumentException($"Unknown or repeated cache option: {args[i]}");
        }
        if (!unused && (locks.Count > 0 || databases.Count > 0))
            throw new ArgumentException("Options --lock and --package-db require --unused.");
        if (unused && locks.Count == 0 && databases.Count == 0)
            throw new ArgumentException("cache clean --unused requires at least one --lock or --package-db of the project.");
        var cache = root is null ? AloePackageCache.Default : new AloePackageCache(root);
        switch (operation)
        {
            case "list":
                foreach (var entry in cache.List())
                    Console.WriteLine($"{entry.Sha256}\t{entry.Size}\t{entry.Name ?? "?"}\t{entry.Version ?? "?"}");
                return 0;
            case "verify":
                var bad = 0;
                foreach (var result in cache.Verify().Where(result => !result.Ok))
                {
                    bad++;
                    Console.WriteLine($"MISMATCH\t{result.Path}\t{result.ActualSha256 ?? "invalid file name"}");
                }
                Console.WriteLine(bad == 0 ? "All cached archives match their SHA-256 names." : $"{bad} cached file(s) failed verification (not deleted).");
                return bad == 0 ? 0 : 1;
            case "clean":
                if (unused)
                {
                    var removed = cache.CleanUnused(locks, databases);
                    Console.WriteLine($"Removed {removed.Count} unused cached archive(s).");
                }
                else
                {
                    Console.WriteLine($"Removed {cache.Clean()} cached archive(s).");
                }
                return 0;
            default:
                throw new ArgumentException($"Unknown cache operation: {operation}");
        }
    }

    private static Dictionary<string, string> ParsePackageDbOptions(string[] args, HashSet<string> allowed)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 2; index < args.Length; index++)
        {
            var name = args[index];
            if (!allowed.Contains(name)) throw new ArgumentException($"Unknown package-db option: {name}");
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Option {name} requires a value.");
            if (!result.TryAdd(name, args[++index])) throw new ArgumentException($"Option {name} was specified more than once.");
        }
        return result;
    }

    private static int PackageDbAttemptLimit(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--max-attempts", out var text)) return AloePackageDatabase.DefaultResolutionAttemptLimit;
        return int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var limit) && limit > 0
            ? limit
            : throw new ArgumentException("Option --max-attempts requires a positive integer.");
    }

    private static string RequirePackageDbOption(Dictionary<string, string> options, string name)
        => options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new ArgumentException($"Required package-db option is missing: {name}");

    private static string RequireSourceFile(string input)
    {
        var path = Path.GetFullPath(input);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Input file not found: {path}", path);
        if (!string.Equals(Path.GetExtension(path), ".aloe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"aloec expects a .aloe source file: {path}");
        return path;
    }

    private static bool IsHelp(string value) => value is "-h" or "--help" or "help";

    private static int UnknownCommand(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintUsage();
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("Aloe Compiler CLI");
        Console.WriteLine("  aloec build <source.aloe> [-o output.aloebc] [--source-root dir] [--package-root dir]... [--packages-dir dir]");
        Console.WriteLine("  aloec run <source.aloe> [--source-root dir] [--package-root dir]... [--packages-dir dir]");
        Console.WriteLine("  aloec format <source.aloe|folder>... [--check]");
        Console.WriteLine("  aloec lsp   (language server for editors, on standard input and output)");
        Console.WriteLine("  aloec package-db <list|add|remove|resolve|lock|verify-lock> [--package-db path]");
        Console.WriteLine("  aloec package-db lock --name name (--version 1.2.3 | --version-range range) --out aloe.lock.json [--package-db path]");
        Console.WriteLine("  aloec package-db verify-lock --lock aloe.lock.json [--package-db path]");
        Console.WriteLine("  aloec pack --meta pkg.meta.json [--abc pkg.abc] --output pkg.aloepkg [--readme README.md] [--format zip]");
        Console.WriteLine("  aloec repo add --repo <folder> <package.aloepkg>");
        Console.WriteLine("  aloec repo list --source <folder|https-url> [--source <folder|https-url>...] [--name pattern]");
        Console.WriteLine("  aloec repo verify --source <folder|https-url> [--source <folder|https-url>...] --name name --version 1.2.3");
        Console.WriteLine("  aloec repo fetch --source <folder|https-url> [--source <folder|https-url>...] --name name --version 1.2.3 [--offline] [--cache dir]");
        Console.WriteLine("  aloec cache <list|verify|clean> [--cache dir]");
        Console.WriteLine("  aloec restore [project] [--source folder|https-url]... [--packages-dir dir] [--no-package-db-update] [--offline] [--cache dir]");
        Console.WriteLine("  aloec install <name>[@range] [--project dir] [--source folder|https-url]... [--global] [...restore options]");
        Console.WriteLine("  aloec remove <name> [--project dir] [...restore options]");
        Console.WriteLine("  aloec update [name] [--project dir] [...restore options]");
        Console.WriteLine("  aloec cache clean --unused [--lock aloe.lock.json]... [--package-db package-db.json]... [--cache dir]");
        Console.WriteLine("  aloec package-db resolve-ranges --name name --version-range \"1.x\" [--max-attempts 10000] [--lock aloe.lock.json] [--package-db path]");
        Console.WriteLine("  aloec package-db update-lock --name name --version-range \">=1.2.0 <2.0.0\" --out aloe.lock.json [--max-attempts 10000] [--package-db path]");
        Console.WriteLine("  aloec package-db resolve --name name --version 1.2.3 [--package-db path]");
        Console.WriteLine("  aloec package-db resolve --name name --version-range \">=1.2.0 <2.0.0\" [--package-db path]");
    }
}
