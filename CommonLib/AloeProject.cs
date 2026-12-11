using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Aloe.CommonLib;

/// <summary>The <c>aloe.config.json</c> project configuration (decision 0073).</summary>
public sealed class AloeProjectConfig
{
    /// <summary>The configuration file name at the project root.</summary>
    public const string FileName = "aloe.config.json";

    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public List<string> Sources { get; set; } = [];
    public List<AloePackageDependency> Dependencies { get; set; } = [];

    /// <summary>Reads and validates a configuration; unknown keys are errors.</summary>
    public static AloeProjectConfig Read(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("aloe.config.json must be a JSON object.");
            var known = new[] { "formatVersion", "name", "version", "sources", "dependencies" };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!seen.Add(property.Name) || !known.Contains(property.Name, StringComparer.Ordinal))
                    throw new InvalidDataException($"Unknown or duplicate key '{property.Name}' in aloe.config.json.");
            if (!root.TryGetProperty("formatVersion", out var format) || format.ValueKind != JsonValueKind.Number ||
                !format.TryGetInt32(out var formatVersion) || formatVersion != 1)
                throw new InvalidDataException("aloe.config.json requires formatVersion 1.");
            var config = new AloeProjectConfig { Name = Text(root, "name"), Version = Text(root, "version") };
            AloePackageArchive.RequireSafeIdentity(config.Name, config.Version);
            if (root.TryGetProperty("sources", out var sources))
            {
                if (sources.ValueKind != JsonValueKind.Array) throw new InvalidDataException("aloe.config.json sources must be an array.");
                foreach (var source in sources.EnumerateArray())
                {
                    if (source.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(source.GetString()))
                        throw new InvalidDataException("aloe.config.json sources must be nonempty strings.");
                    config.Sources.Add(source.GetString()!);
                }
            }
            if (root.TryGetProperty("dependencies", out var dependencies))
            {
                if (dependencies.ValueKind != JsonValueKind.Array) throw new InvalidDataException("aloe.config.json dependencies must be an array.");
                foreach (var item in dependencies.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Each dependency must be an object.");
                    foreach (var property in item.EnumerateObject())
                        if (property.Name is not ("name" or "versionRange"))
                            throw new InvalidDataException($"Unknown key '{property.Name}' in an aloe.config.json dependency.");
                    config.Dependencies.Add(new AloePackageDependency { Name = Text(item, "name"), VersionRange = Text(item, "versionRange") });
                }
            }
            config.Validate();
            return config;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"'{path}' contains invalid JSON.", exception);
        }
    }

    /// <summary>Validates names, ranges and duplicate dependencies.</summary>
    public void Validate()
    {
        AloePackageArchive.RequireSafeIdentity(Name, Version);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dependency in Dependencies)
        {
            AloePackageArchive.RequireSafeName(dependency.Name);
            AloePackageVersionRange.Parse(dependency.VersionRange);
            if (dependency.Name == Name) throw new InvalidDataException($"The project '{Name}' cannot depend on itself.");
            if (!names.Add(dependency.Name)) throw new InvalidDataException($"Dependency '{dependency.Name}' is listed more than once.");
        }
    }

    /// <summary>The configuration as UTF-8 JSON.</summary>
    public byte[] ToJson()
    {
        var document = new SortedJson(1, Name, Version, Sources, Dependencies);
        return [.. JsonSerializer.SerializeToUtf8Bytes(document, new JsonSerializerOptions { WriteIndented = true }), (byte)'\n'];
    }

    private sealed record SortedJson(
        [property: JsonPropertyName("formatVersion")] int FormatVersion,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("version")] string Version,
        [property: JsonPropertyName("sources")] List<string> Sources,
        [property: JsonPropertyName("dependencies")] List<AloePackageDependency> Dependencies);

    private static string Text(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            throw new InvalidDataException($"aloe.config.json property '{name}' must be a nonempty string.");
        return item.GetString()!;
    }
}

/// <summary>The project lock <c>aloe.lock.json</c>: the 0046 package entries for the project's dependency closure.</summary>
public sealed record AloeProjectLock(
    [property: JsonPropertyName("project")] AloePackageIdentity Project,
    [property: JsonPropertyName("dependencies")] IReadOnlyList<AloePackageIdentity> Dependencies,
    [property: JsonPropertyName("packages")] IReadOnlyList<AloeLockedPackage> Packages)
{
    /// <summary>The lock file name at the project root.</summary>
    public const string FileName = "aloe.lock.json";

    private static readonly Regex Hash = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    [JsonPropertyName("kind"), JsonPropertyOrder(-2)] public string Kind => "aloe-project-lock";
    [JsonPropertyName("formatVersion"), JsonPropertyOrder(-1)] public int FormatVersion => 1;

    /// <summary>Reads and fully validates a project lock.</summary>
    public static AloeProjectLock Read(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            Properties(root, "kind", "formatVersion", "project", "dependencies", "packages");
            if (Text(root, "kind") != "aloe-project-lock" || root.GetProperty("formatVersion").ValueKind != JsonValueKind.Number ||
                !root.GetProperty("formatVersion").TryGetInt32(out var format) || format != 1)
                throw new InvalidDataException("Unsupported project lock kind or formatVersion.");
            var packages = new List<AloeLockedPackage>();
            foreach (var node in Array(root, "packages"))
            {
                Properties(node, "name", "version", "abcSha256", "metaSha256", "dependencies");
                packages.Add(new AloeLockedPackage(Text(node, "name"), Text(node, "version"), Text(node, "abcSha256"),
                    Text(node, "metaSha256"), Array(node, "dependencies").Select(Identity).ToArray()));
            }
            var result = new AloeProjectLock(Identity(root.GetProperty("project")), Array(root, "dependencies").Select(Identity).ToArray(), packages);
            result.Validate();
            return result;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"'{path}' contains invalid JSON.", exception);
        }
    }

    /// <summary>Checks identities, hashes, canonical ordering and that the packages are exactly the closure.</summary>
    public void Validate()
    {
        AloePackageArchive.RequireSafeIdentity(Project.Name, Project.Version);
        var nodes = new Dictionary<string, (AloeLockedPackage Package, int Index)>(StringComparer.Ordinal);
        for (var i = 0; i < Packages.Count; i++)
        {
            var node = Packages[i];
            AloePackageArchive.RequireSafeIdentity(node.Name, node.Version);
            if (!Hash.IsMatch(node.AbcSha256) || !Hash.IsMatch(node.MetaSha256))
                throw new InvalidDataException("Lock hashes must be lowercase SHA-256 hexadecimal strings.");
            if (!nodes.TryAdd(node.Name, (node, i))) throw new InvalidDataException("A package name occurs more than once in the lock.");
            RequireCanonical(node.Dependencies);
        }
        RequireCanonical(Dependencies);
        foreach (var identity in Dependencies.Concat(Packages.SelectMany(p => p.Dependencies)))
            if (!nodes.TryGetValue(identity.Name, out var target) || target.Package.Version != identity.Version)
                throw new InvalidDataException($"The lock refers to '{identity.Name}@{identity.Version}', which it does not contain.");
        var order = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in Dependencies)
        {
            var work = new Stack<(string Name, bool Complete)>();
            work.Push((start.Name, false));
            while (work.TryPop(out var step))
            {
                if (step.Complete) { order.Add(step.Name); continue; }
                if (!visited.Add(step.Name)) continue;
                work.Push((step.Name, true));
                var dependencies = nodes[step.Name].Package.Dependencies;
                for (var i = dependencies.Count - 1; i >= 0; i--) work.Push((dependencies[i].Name, false));
            }
        }
        if (!order.SequenceEqual(Packages.Select(p => p.Name)))
            throw new InvalidDataException("The lock must contain exactly the dependency closure in canonical dependency-first order.");
        foreach (var node in nodes.Values)
            foreach (var dependency in node.Package.Dependencies)
                if (nodes[dependency.Name].Index >= node.Index)
                    throw new InvalidDataException("Lock dependencies must come before their dependents; cycles are forbidden.");
    }

    /// <summary>The lock as UTF-8 JSON.</summary>
    public byte[] ToJson() => [.. JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }), (byte)'\n'];

    /// <summary>Whether two locks describe the same project, direct dependencies, packages and content.</summary>
    public bool SameAs(AloeProjectLock other) =>
        Project == other.Project && Dependencies.SequenceEqual(other.Dependencies) && Packages.Count == other.Packages.Count &&
        Packages.Zip(other.Packages).All(pair => pair.First.Name == pair.Second.Name && pair.First.Version == pair.Second.Version &&
            pair.First.AbcSha256 == pair.Second.AbcSha256 && pair.First.MetaSha256 == pair.Second.MetaSha256 &&
            pair.First.Dependencies.SequenceEqual(pair.Second.Dependencies));

    private static void RequireCanonical(IReadOnlyList<AloePackageIdentity> identities)
    {
        foreach (var identity in identities) AloePackageArchive.RequireSafeIdentity(identity.Name, identity.Version);
        if (!identities.SequenceEqual(identities.DistinctBy(i => i.Name).OrderBy(i => i.Name, StringComparer.Ordinal)))
            throw new InvalidDataException("Lock dependency lists must be unique by name and ordinally sorted.");
    }

    private static void Properties(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A project lock object was expected.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Add(property.Name) || !expected.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"Unknown or duplicate project lock property '{property.Name}'.");
        if (names.Count != expected.Length) throw new InvalidDataException("A required project lock property is missing.");
    }

    private static IEnumerable<JsonElement> Array(JsonElement value, string name)
    {
        var item = value.GetProperty(name);
        if (item.ValueKind != JsonValueKind.Array) throw new InvalidDataException($"Project lock property '{name}' must be an array.");
        return item.EnumerateArray().ToArray();
    }

    private static AloePackageIdentity Identity(JsonElement value)
    {
        Properties(value, "name", "version");
        return new AloePackageIdentity(Text(value, "name"), Text(value, "version"));
    }

    private static string Text(JsonElement value, string name)
    {
        var item = value.GetProperty(name);
        if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            throw new InvalidDataException($"Project lock property '{name}' must be a nonempty string.");
        return item.GetString()!;
    }
}

/// <summary>Options shared by restore, install, remove and update.</summary>
public sealed class AloeProjectOptions
{
    /// <summary>Sources that replace the configured ones when nonempty.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];
    /// <summary>The install folder; default <c>&lt;project&gt;/.aloe/packages</c>.</summary>
    public string? PackagesDirectory { get; init; }
    /// <summary>Leave <c>.aloe/package-db.json</c> unchanged.</summary>
    public bool NoPackageDbUpdate { get; init; }
    /// <summary>Use only the package cache.</summary>
    public bool Offline { get; init; }
    /// <summary>The package cache; default <see cref="AloePackageCache.Default"/>.</summary>
    public AloePackageCache? Cache { get; init; }
    /// <summary>The resolution attempt limit.</summary>
    public int AttemptLimit { get; init; } = AloePackageDatabase.DefaultResolutionAttemptLimit;
}

/// <summary>What one project operation did.</summary>
public sealed record AloeProjectResult(
    AloeProjectLock Lock,
    IReadOnlyList<AloePackageIdentity> Extracted,
    IReadOnlyList<AloePackageIdentity> Kept,
    IReadOnlyList<AloePackageIdentity> Removed,
    bool LockCreated);

/// <summary>
/// Decision 0073: project restore / install / remove / update into <c>.aloe/packages</c> and <c>.aloe/package-db.json</c>,
/// build-time revalidation, and global installation. Packages are bytecode and metadata only; nothing is executed.
/// </summary>
public static class AloeProject
{
    /// <summary>Restores the project: the lock (if any) is verified and used, otherwise the ranges are resolved and a lock is created.</summary>
    public static AloeProjectResult Restore(string projectDirectory, AloeProjectOptions? options = null)
    {
        var project = Path.GetFullPath(projectDirectory);
        var config = AloeProjectConfig.Read(Path.Combine(project, AloeProjectConfig.FileName));
        var lockPath = Path.Combine(project, AloeProjectLock.FileName);
        var existing = File.Exists(lockPath) ? AloeProjectLock.Read(lockPath) : null;
        if (existing is not null)
        {
            if (existing.Project != new AloePackageIdentity(config.Name, config.Version))
                throw new InvalidDataException("aloe.lock.json belongs to another project name or version; run aloec update.");
            if (!existing.Dependencies.Select(d => d.Name).SequenceEqual(config.Dependencies.Select(d => d.Name).Order(StringComparer.Ordinal)))
                throw new InvalidDataException("aloe.config.json dependencies differ from aloe.lock.json; run aloec install, remove or update.");
        }
        return Apply(project, config, existing, options ?? new AloeProjectOptions(), hardLock: existing is not null,
            preferred: null, writeConfig: false);
    }

    /// <summary>Adds or updates one dependency, re-resolves it (other locked versions are kept when possible) and restores.</summary>
    public static AloeProjectResult Install(string projectDirectory, string name, string? versionRange, AloeProjectOptions? options = null)
    {
        var project = Path.GetFullPath(projectDirectory);
        var config = AloeProjectConfig.Read(Path.Combine(project, AloeProjectConfig.FileName));
        AloePackageArchive.RequireSafeName(name);
        if (versionRange is not null) AloePackageVersionRange.Parse(versionRange);
        var existing = ReadLockIfAny(project);
        var preferred = existing?.Packages.Where(p => p.Name != name).ToDictionary(p => p.Name, p => p.Version, StringComparer.Ordinal);
        var dependency = config.Dependencies.FirstOrDefault(d => d.Name == name);
        if (dependency is null) config.Dependencies.Add(dependency = new AloePackageDependency { Name = name });
        dependency.VersionRange = versionRange ?? ">=0.0.0";
        config.Validate();
        return Apply(project, config, existing, options ?? new AloeProjectOptions(), hardLock: false, preferred, writeConfig: true,
            recordMajorFor: versionRange is null ? name : null);
    }

    /// <summary>Removes one dependency, re-resolves (keeping other locked versions when possible) and deletes packages no longer used.</summary>
    public static AloeProjectResult Remove(string projectDirectory, string name, AloeProjectOptions? options = null)
    {
        var project = Path.GetFullPath(projectDirectory);
        var config = AloeProjectConfig.Read(Path.Combine(project, AloeProjectConfig.FileName));
        if (config.Dependencies.RemoveAll(d => d.Name == name) == 0)
            throw new KeyNotFoundException($"'{name}' is not a dependency of the project.");
        var existing = ReadLockIfAny(project);
        var preferred = existing?.Packages.ToDictionary(p => p.Name, p => p.Version, StringComparer.Ordinal);
        return Apply(project, config, existing, options ?? new AloeProjectOptions(), hardLock: false, preferred, writeConfig: true);
    }

    /// <summary>Resolves again ignoring the lock (for one package or all) and updates the lock and installed packages.</summary>
    public static AloeProjectResult Update(string projectDirectory, string? name = null, AloeProjectOptions? options = null)
    {
        var project = Path.GetFullPath(projectDirectory);
        var config = AloeProjectConfig.Read(Path.Combine(project, AloeProjectConfig.FileName));
        var existing = ReadLockIfAny(project);
        if (name is not null && existing?.Packages.All(p => p.Name != name) != false && config.Dependencies.All(d => d.Name != name))
            throw new KeyNotFoundException($"'{name}' is not used by the project.");
        var preferred = name is null ? null : existing?.Packages.Where(p => p.Name != name).ToDictionary(p => p.Name, p => p.Version, StringComparer.Ordinal);
        return Apply(project, config, existing, options ?? new AloeProjectOptions(), hardLock: false, preferred, writeConfig: false);
    }

    /// <summary>
    /// Build/run revalidation: when the project has dependencies, the lock must exist and every locked package must be
    /// installed with matching hashes. Throws with "run aloec restore" otherwise.
    /// </summary>
    public static void Verify(string projectDirectory, string? packagesDirectory = null)
    {
        var project = Path.GetFullPath(projectDirectory);
        var config = AloeProjectConfig.Read(Path.Combine(project, AloeProjectConfig.FileName));
        var lockPath = Path.Combine(project, AloeProjectLock.FileName);
        if (!File.Exists(lockPath))
        {
            if (config.Dependencies.Count == 0) return;
            throw new InvalidDataException("aloe.lock.json is missing; run aloec restore.");
        }
        var locked = AloeProjectLock.Read(lockPath);
        if (locked.Project != new AloePackageIdentity(config.Name, config.Version) ||
            !locked.Dependencies.Select(d => d.Name).SequenceEqual(config.Dependencies.Select(d => d.Name).Order(StringComparer.Ordinal)))
            throw new InvalidDataException("aloe.lock.json does not match aloe.config.json; run aloec restore.");
        var packages = PackagesDirectory(project, packagesDirectory);
        foreach (var package in locked.Packages)
            if (!Installed(packages, package))
                throw new InvalidDataException($"Installed package '{package.Name}@{package.Version}' is missing or changed; run aloec restore.");
    }

    /// <summary>Finds the project folder of a source file: the nearest folder upward holding aloe.config.json, or null.</summary>
    public static string? FindProjectDirectory(string startDirectory)
    {
        for (var directory = new DirectoryInfo(Path.GetFullPath(startDirectory)); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, AloeProjectConfig.FileName))) return directory.FullName;
        return null;
    }

    /// <summary>
    /// Installs a tool package and its dependencies into a shared folder (default <c>&lt;install root&gt;\data\global-packages</c>)
    /// and its package-db.json. Not used to resolve project dependencies.
    /// </summary>
    public static IReadOnlyList<AloePackageIdentity> InstallGlobal(string name, string versionRange, AloeProjectOptions options, string? globalDirectory = null)
    {
        AloePackageArchive.RequireSafeName(name);
        var range = AloePackageVersionRange.Parse(versionRange);
        if (options.Sources.Count == 0) throw new ArgumentException("A global install needs at least one --source.");
        var root = Path.GetFullPath(globalDirectory ?? Path.Combine(AloePaths.DataDirectory, "global-packages"));
        var cache = options.Cache ?? AloePackageCache.Default;
        var listings = cache.Listings(options.Sources, options.Offline);
        var solver = Solver(listings, options.AttemptLimit, null, null, "");
        solver.Solve(null, [(name, range)]);
        var closure = solver.Order([name]);
        var contents = closure.ToDictionary(n => n.Identity, n => cache.Acquire(listings, n.Identity.Name, n.Identity.Version, options.Offline).Content);
        var databasePath = Path.Combine(root, "package-db.json");
        var database = File.Exists(databasePath) ? AloePackageDatabase.List(databasePath).ToList() : [];
        var entries = closure.Select(n => n.Identity).ToArray();
        var merged = database.Where(e => !entries.Any(i => i.Name == e.Name && i.Version == e.Version)).ToList();
        Commit(root, root, contents, [], merged, databasePath, updateDatabase: true, files: [], out var extracted, out _);
        return extracted;
    }

    private static AloeProjectLock? ReadLockIfAny(string project)
    {
        var path = Path.Combine(project, AloeProjectLock.FileName);
        return File.Exists(path) ? AloeProjectLock.Read(path) : null;
    }

    private static string PackagesDirectory(string project, string? packagesDirectory) =>
        Path.GetFullPath(packagesDirectory ?? Path.Combine(project, ".aloe", "packages"));

    private static bool Installed(string packages, AloeLockedPackage package)
    {
        var directory = Path.Combine(packages, package.Name, package.Version);
        var abc = Path.Combine(directory, AloePackageArchive.AbcEntry);
        var meta = Path.Combine(directory, AloePackageArchive.MetaEntry);
        return File.Exists(abc) && File.Exists(meta) &&
               AloePackageArchive.Sha256(File.ReadAllBytes(abc)) == package.AbcSha256 &&
               AloePackageArchive.Sha256(File.ReadAllBytes(meta)) == package.MetaSha256;
    }

    private static AloeDependencySolver Solver(IReadOnlyList<AloeRepositoryListing> listings, int attemptLimit,
        IReadOnlyDictionary<string, string>? locked, IReadOnlyDictionary<string, string>? preferred, string hint)
    {
        var versions = listings.GroupBy(l => l.Package.Name, StringComparer.Ordinal).ToDictionary(g => g.Key,
            g => (IReadOnlyList<string>)g.Select(l => l.Package.Version).Distinct(StringComparer.Ordinal)
                .OrderByDescending(v => v, Comparer<string>.Create(AloePackageVersionRange.Compare)).ToArray(), StringComparer.Ordinal);
        var dependencies = new Dictionary<AloePackageIdentity, IReadOnlyList<(string, AloePackageVersionRange)>>();
        foreach (var listing in listings)
            dependencies.TryAdd(new AloePackageIdentity(listing.Package.Name, listing.Package.Version),
                listing.Package.Dependencies.Select(d => (d.Name, AloePackageVersionRange.Parse(d.VersionRange)))
                    .OrderBy(d => d.Name, StringComparer.Ordinal).ThenBy(d => d.Item2.Text, StringComparer.Ordinal).ToArray());
        return new AloeDependencySolver(
            name => versions.TryGetValue(name, out var all) ? all : [],
            identity => dependencies[identity], attemptLimit, locked, hint, preferred, dependencies.ContainsKey);
    }

    private static AloeProjectResult Apply(string project, AloeProjectConfig config, AloeProjectLock? existing, AloeProjectOptions options,
        bool hardLock, IReadOnlyDictionary<string, string>? preferred, bool writeConfig, string? recordMajorFor = null)
    {
        if (options.AttemptLimit < 1) throw new ArgumentOutOfRangeException(nameof(options), "The attempt limit must be positive.");
        var sources = options.Sources.Count > 0 ? options.Sources : config.Sources;
        var identity = new AloePackageIdentity(config.Name, config.Version);
        var cache = options.Cache ?? AloePackageCache.Default;
        var direct = config.Dependencies.Select(d => (d.Name, AloePackageVersionRange.Parse(d.VersionRange))).ToArray();

        var contents = new Dictionary<AloePackageIdentity, AloePackageArchiveContent>();
        IReadOnlyList<(AloePackageIdentity Identity, AloePackageIdentity[] Dependencies)> closure = [];
        IReadOnlyDictionary<string, string> selected = new Dictionary<string, string>();
        if (direct.Length > 0)
        {
            if (sources.Count == 0) throw new InvalidDataException("No package source: add sources to aloe.config.json or pass --source.");
            var listings = cache.Listings(sources, options.Offline);
            var locked = hardLock ? existing!.Packages.ToDictionary(p => p.Name, p => p.Version, StringComparer.Ordinal) : null;
            var solver = Solver(listings, options.AttemptLimit, locked, preferred, "run aloec update to resolve again");
            solver.Solve(identity, direct);
            closure = solver.Order(direct.Select(d => d.Name));
            selected = solver.Selected;
            foreach (var node in closure)
                contents[node.Identity] = cache.Acquire(listings, node.Identity.Name, node.Identity.Version, options.Offline).Content;
        }
        if (recordMajorFor is not null)
            config.Dependencies.Single(d => d.Name == recordMajorFor).VersionRange = selected[recordMajorFor].Split('.')[0] + ".x";

        var newLock = new AloeProjectLock(identity,
            config.Dependencies.Select(d => new AloePackageIdentity(d.Name, selected[d.Name])).OrderBy(d => d.Name, StringComparer.Ordinal).ToArray(),
            closure.Select(node => new AloeLockedPackage(node.Identity.Name, node.Identity.Version,
                AloePackageArchive.Sha256(contents[node.Identity].Abc), AloePackageArchive.Sha256(contents[node.Identity].Meta),
                node.Dependencies)).ToArray());
        newLock.Validate();
        if (hardLock && !existing!.SameAs(newLock))
            throw new InvalidDataException("Locked package content or graph changed; run aloec update to resolve again.");

        var packages = PackagesDirectory(project, options.PackagesDirectory);
        var databasePath = Path.Combine(project, ".aloe", "package-db.json");
        var removed = existing?.Packages.Select(p => new AloePackageIdentity(p.Name, p.Version))
            .Where(old => !contents.ContainsKey(old)).ToArray() ?? [];
        var files = new List<(string Path, byte[] Content)>();
        var lockPath = Path.Combine(project, AloeProjectLock.FileName);
        if (existing is null || !existing.SameAs(newLock)) files.Add((lockPath, newLock.ToJson()));
        if (writeConfig) files.Add((Path.Combine(project, AloeProjectConfig.FileName), config.ToJson()));
        Commit(Path.Combine(project, ".aloe"), packages, contents, removed, [], databasePath, !options.NoPackageDbUpdate, files,
            out var extracted, out var kept);
        return new AloeProjectResult(newLock, extracted, kept, removed, existing is null);
    }

    /// <summary>
    /// Extracts into a staging folder, then switches packages, package-db.json and the given files only after everything
    /// succeeded. The switch consists of renames and atomic file replacements; a failure undoes the renames done so far.
    /// </summary>
    private static void Commit(string workRoot, string packages, IReadOnlyDictionary<AloePackageIdentity, AloePackageArchiveContent> contents,
        IReadOnlyList<AloePackageIdentity> removed, List<AloePackageEntry> otherEntries, string databasePath, bool updateDatabase,
        List<(string Path, byte[] Content)> files, out IReadOnlyList<AloePackageIdentity> extracted, out IReadOnlyList<AloePackageIdentity> kept)
    {
        Directory.CreateDirectory(workRoot);
        var staging = Path.Combine(workRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        var trash = Path.Combine(workRoot, ".trash-" + Guid.NewGuid().ToString("N"));
        var toExtract = new List<AloePackageIdentity>();
        var toKeep = new List<AloePackageIdentity>();
        try
        {
            foreach (var (identity, content) in contents.OrderBy(c => c.Key.Name, StringComparer.Ordinal))
            {
                var locked = new AloeLockedPackage(identity.Name, identity.Version, AloePackageArchive.Sha256(content.Abc),
                    AloePackageArchive.Sha256(content.Meta), []);
                if (Installed(packages, locked)) { toKeep.Add(identity); continue; }
                var target = Path.Combine(staging, identity.Name, identity.Version);
                Directory.CreateDirectory(target);
                File.WriteAllBytes(Path.Combine(target, AloePackageArchive.AbcEntry), content.Abc);
                File.WriteAllBytes(Path.Combine(target, AloePackageArchive.MetaEntry), content.Meta);
                toExtract.Add(identity);
            }

            if (updateDatabase)
            {
                var databaseDirectory = Path.GetDirectoryName(databasePath)!;
                var entries = otherEntries.Concat(contents.Select(pair =>
                {
                    var directory = Path.Combine(packages, pair.Key.Name, pair.Key.Version);
                    return new AloePackageEntry
                    {
                        Name = pair.Key.Name,
                        Version = pair.Key.Version,
                        AbcPath = Path.GetRelativePath(databaseDirectory, Path.Combine(directory, AloePackageArchive.AbcEntry)).Replace(Path.DirectorySeparatorChar, '/'),
                        MetaPath = Path.GetRelativePath(databaseDirectory, Path.Combine(directory, AloePackageArchive.MetaEntry)).Replace(Path.DirectorySeparatorChar, '/'),
                        Dependencies = pair.Value.Dependencies.Select(d => new AloePackageDependency { Name = d.Name, VersionRange = d.VersionRange }).ToList()
                    };
                })).OrderBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Version, Comparer<string>.Create(AloePackageVersionRange.Compare)).ToList();
                files.Add((databasePath, JsonSerializer.SerializeToUtf8Bytes(new AloePackageDatabaseDocument { Packages = entries },
                    new JsonSerializerOptions { WriteIndented = true })));
            }

            // Everything that can fail on content is done; prepare the file replacements next to their targets.
            var prepared = new List<(string Target, string Temporary, byte[]? Original)>();
            try
            {
                foreach (var (path, content) in files)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllBytes(temporary, content);
                    prepared.Add((path, temporary, File.Exists(path) ? File.ReadAllBytes(path) : null));
                }

                var moved = new List<(string From, string To)>();
                try
                {
                    foreach (var identity in toExtract)
                    {
                        var target = Path.Combine(packages, identity.Name, identity.Version);
                        if (Directory.Exists(target))
                        {
                            var aside = Path.Combine(trash, identity.Name, identity.Version);
                            Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                            Directory.Move(target, aside);
                            moved.Add((target, aside));
                        }
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        Directory.Move(Path.Combine(staging, identity.Name, identity.Version), target);
                        moved.Add((Path.Combine(staging, identity.Name, identity.Version), target));
                    }
                    foreach (var identity in removed)
                    {
                        var target = Path.Combine(packages, identity.Name, identity.Version);
                        if (!Directory.Exists(target)) continue;
                        var aside = Path.Combine(trash, "removed", identity.Name, identity.Version);
                        Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                        Directory.Move(target, aside);
                        moved.Add((target, aside));
                    }
                    var replaced = new List<(string Target, byte[]? Original)>();
                    try
                    {
                        foreach (var (target, temporary, original) in prepared)
                        {
                            File.Move(temporary, target, overwrite: true);
                            replaced.Add((target, original));
                        }
                    }
                    catch
                    {
                        foreach (var (target, original) in Enumerable.Reverse(replaced))
                            if (original is null) File.Delete(target); else File.WriteAllBytes(target, original);
                        throw;
                    }
                }
                catch
                {
                    foreach (var (from, to) in Enumerable.Reverse(moved)) Directory.Move(to, from);
                    throw;
                }
            }
            finally
            {
                foreach (var item in prepared) if (File.Exists(item.Temporary)) File.Delete(item.Temporary);
            }

            foreach (var identity in removed)
            {
                var nameDirectory = Path.Combine(packages, identity.Name);
                if (Directory.Exists(nameDirectory) && !Directory.EnumerateFileSystemEntries(nameDirectory).Any()) Directory.Delete(nameDirectory);
            }
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            if (Directory.Exists(trash)) Directory.Delete(trash, recursive: true);
        }
        extracted = toExtract;
        kept = toKeep;
    }
}
