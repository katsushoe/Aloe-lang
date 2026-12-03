using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aloe.CommonLib;

public static partial class AloePackageDatabase
{
    /// <summary>The default number of candidate versions tried before resolution gives up (decision 0070).</summary>
    public const int DefaultResolutionAttemptLimit = 10_000;

    /// <summary>
    /// Resolves version ranges through the whole local dependency graph (decision 0070): one version per name,
    /// newest satisfying version first, deterministic depth-first backtracking, read-only.
    /// When <paramref name="lockPath"/> is given, the locked versions are the only candidates and their content must match.
    /// </summary>
    public static AloePackageTransitiveResolution ResolveTransitive(string path, string name, string versionRange,
        int attemptLimit = DefaultResolutionAttemptLimit, string? lockPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var range = AloePackageVersionRange.Parse(versionRange);
        if (attemptLimit < 1) throw new ArgumentOutOfRangeException(nameof(attemptLimit), "The attempt limit must be positive.");
        var locked = lockPath is null ? null : ReadLock(lockPath);
        if (locked is not null && (locked.Root.Name != name || !range.Contains(locked.Root.Version)))
            throw new InvalidDataException(
                $"The lock root '{locked.Root.Name}@{locked.Root.Version}' does not satisfy '{name} {range.Text}'; run update-lock to resolve again.");

        var fullPath = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(fullPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var database = ReadSnapshot(stream, fullPath);
        var solver = new TransitiveSolver(Path.GetDirectoryName(fullPath)!, database, attemptLimit,
            locked?.Packages.ToDictionary(package => package.Name, package => package.Version, StringComparer.Ordinal));
        var resolution = solver.Run(name, range);
        var result = new AloePackageTransitiveResolution(name, range.Text,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), solver.Attempts, locked is not null,
            resolution.Root, resolution.Packages);
        if (locked is not null) CompareWithLock(locked, LockPlan(result.ToPlan()));
        return result;
    }

    /// <summary>Resolves the ranges again and writes the lock, replacing an existing one only through this explicit command.</summary>
    public static AloePackageLockDocument UpdateLock(string indexPath, string name, string versionRange, string lockPath,
        int attemptLimit = DefaultResolutionAttemptLimit)
    {
        var document = LockPlan(ResolveTransitive(indexPath, name, versionRange, attemptLimit).ToPlan());
        ValidateLock(document);
        var fullPath = Path.GetFullPath(lockPath);
        var directory = Path.GetDirectoryName(fullPath)!;
        var temporary = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions));
                output.WriteByte((byte)'\n');
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return document;
    }

    private static void CompareWithLock(AloePackageLockDocument expected, AloePackageLockDocument actual)
    {
        if (expected.Packages.Count != actual.Packages.Count)
            throw new InvalidDataException("The locked package graph changed; run update-lock to resolve again.");
        for (var i = 0; i < expected.Packages.Count; i++)
        {
            var a = expected.Packages[i];
            var b = actual.Packages[i];
            if (a.Name != b.Name || a.Version != b.Version || a.AbcSha256 != b.AbcSha256 ||
                a.MetaSha256 != b.MetaSha256 || !a.Dependencies.SequenceEqual(b.Dependencies))
                throw new InvalidDataException(
                    $"Locked package content or dependencies changed: '{a.Name}@{a.Version}'; run update-lock to resolve again.");
        }
    }

    private sealed record Requirement(AloePackageIdentity? RequiredBy, string Target, AloePackageVersionRange Range);

    private sealed record CandidateMetadata(string AbcPath, string MetaPath, byte[] MetaBytes,
        IReadOnlyList<(string Name, AloePackageVersionRange Range)> Dependencies);

    private sealed class TransitiveSolver(string directory, AloePackageDatabaseDocument database, int attemptLimit,
        IReadOnlyDictionary<string, string>? locked)
    {
        private readonly Dictionary<string, List<Requirement>> requirements = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> selected = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> chains = new(StringComparer.Ordinal);
        private readonly Dictionary<AloePackageIdentity, CandidateMetadata> metadata = new();
        private readonly Dictionary<string, string[]> versions = database.Packages
            .Where(entry => AloePackageVersionRange.IsExactVersion(entry.Version))
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.Select(entry => entry.Version)
                    .OrderByDescending(version => version, Comparer<string>.Create(AloePackageVersionRange.Compare)).ToArray(),
                StringComparer.Ordinal);
        private readonly Dictionary<AloePackageIdentity, AloePackageEntry> entries = database.Packages
            .ToDictionary(entry => new AloePackageIdentity(entry.Name, entry.Version));
        private AloePackageResolutionConflict? firstConflict;

        public int Attempts { get; private set; }

        public (AloePackageIdentity Root, IReadOnlyList<AloeTransitivePackage> Packages) Run(string name, AloePackageVersionRange range)
        {
            Require(new Requirement(null, name, range));
            if (!Solve())
                throw new AloePackageResolutionException(firstConflict ??
                    new AloePackageResolutionConflict(name, [$"request requires {name} {range.Text}"]));
            var root = new AloePackageIdentity(name, selected[name]);
            return (root, Order(root));
        }

        private bool Solve()
        {
            var next = requirements.Keys.Where(target => !selected.ContainsKey(target))
                .OrderBy(target => target, StringComparer.Ordinal).FirstOrDefault();
            if (next is null) return true;
            var wanted = requirements[next];
            var candidates = Candidates(next, wanted);
            if (candidates.Length == 0)
            {
                firstConflict ??= Conflict(next);
                return false;
            }
            foreach (var version in candidates)
            {
                if (++Attempts > attemptLimit)
                    throw new AloePackageResolutionException(
                        $"Package resolution search limit reached after {attemptLimit} attempts; raise the limit with --max-attempts.");
                var identity = new AloePackageIdentity(next, version);
                var candidate = Load(identity);
                selected[next] = version;
                chains[next] = [.. ChainOf(wanted[0].RequiredBy), $"{next} {version}"];
                var added = new List<Requirement>();
                var consistent = true;
                foreach (var dependency in candidate.Dependencies)
                {
                    var requirement = new Requirement(identity, dependency.Name, dependency.Range);
                    Require(requirement);
                    added.Add(requirement);
                    if (selected.TryGetValue(dependency.Name, out var chosen) && !dependency.Range.Contains(chosen))
                    {
                        firstConflict ??= Conflict(dependency.Name);
                        consistent = false;
                        break;
                    }
                }
                if (consistent && Solve()) return true;
                for (var i = added.Count - 1; i >= 0; i--)
                {
                    var list = requirements[added[i].Target];
                    list.RemoveAt(list.Count - 1);
                    if (list.Count == 0) requirements.Remove(added[i].Target);
                }
                selected.Remove(next);
                chains.Remove(next);
            }
            return false;
        }

        private string[] Candidates(string name, List<Requirement> wanted)
        {
            if (locked is not null)
            {
                if (!locked.TryGetValue(name, out var version))
                    throw new InvalidDataException($"The lock does not contain required package '{name}'; run update-lock to resolve again.");
                var violated = wanted.FirstOrDefault(requirement => !requirement.Range.Contains(version));
                if (violated is not null)
                    throw new InvalidDataException(
                        $"Locked version '{name}@{version}' does not satisfy '{violated.Range.Text}' required by " +
                        $"{Describe(violated.RequiredBy)}; run update-lock to resolve again.");
                if (!entries.ContainsKey(new AloePackageIdentity(name, version)))
                    throw new KeyNotFoundException($"Locked package '{name}' version '{version}' was not found.");
                return [version];
            }
            return versions.TryGetValue(name, out var all)
                ? all.Where(version => wanted.All(requirement => requirement.Range.Contains(version))).ToArray()
                : [];
        }

        private void Require(Requirement requirement)
        {
            if (!requirements.TryGetValue(requirement.Target, out var list))
                requirements[requirement.Target] = list = [];
            list.Add(requirement);
        }

        private IEnumerable<string> ChainOf(AloePackageIdentity? identity) =>
            identity is null ? [] : chains[identity.Name];

        private string Describe(AloePackageIdentity? identity) =>
            identity is null ? "the request" : string.Join(" → ", chains[identity.Name]);

        private AloePackageResolutionConflict Conflict(string name)
        {
            var lines = requirements[name].Select(requirement => requirement.RequiredBy is null
                ? $"request requires {name} {requirement.Range.Text}"
                : $"{string.Join(" → ", chains[requirement.RequiredBy.Name])} requires {name} {requirement.Range.Text}").ToList();
            if (selected.TryGetValue(name, out var chosen))
                lines.Add($"{string.Join(" → ", chains[name])} was selected");
            else if (!versions.ContainsKey(name))
                lines.Add($"no indexed version of {name}");
            return new AloePackageResolutionConflict(name, lines);
        }

        private CandidateMetadata Load(AloePackageIdentity identity)
        {
            if (metadata.TryGetValue(identity, out var cached)) return cached;
            var entry = entries[identity];
            var abcPath = Path.GetFullPath(entry.AbcPath, directory);
            var metaPath = Path.GetFullPath(entry.MetaPath, directory);
            var metaBytes = File.ReadAllBytes(metaPath);
            var document = ReadMetadata(metaPath, metaBytes);
            if (document.Name != identity.Name || document.Version != identity.Version)
                throw new InvalidDataException($"Indexed identity '{identity.Name}@{identity.Version}' does not match metadata '{metaPath}'.");
            var dependencies = document.Dependencies
                .Select(dependency => (dependency.Name, Range: AloePackageVersionRange.Parse(dependency.VersionRange)))
                .OrderBy(dependency => dependency.Name, StringComparer.Ordinal)
                .ThenBy(dependency => dependency.Range.Text, StringComparer.Ordinal).ToArray();
            return metadata[identity] = new CandidateMetadata(abcPath, metaPath, metaBytes, dependencies);
        }

        private IReadOnlyList<AloeTransitivePackage> Order(AloePackageIdentity root)
        {
            var result = new List<AloeTransitivePackage>();
            var states = new Dictionary<string, byte>(StringComparer.Ordinal);
            var path = new List<AloePackageIdentity>();
            var work = new Stack<(AloePackageIdentity Identity, bool Complete)>();
            work.Push((root, false));
            while (work.TryPop(out var item))
            {
                var identity = item.Identity;
                var candidate = metadata[identity];
                var dependencies = candidate.Dependencies.Select(dependency => dependency.Name).Distinct(StringComparer.Ordinal)
                    .Select(dependency => new AloePackageIdentity(dependency, selected[dependency])).ToArray();
                if (item.Complete)
                {
                    path.RemoveAt(path.Count - 1);
                    states[identity.Name] = 2;
                    using var abc = File.OpenRead(candidate.AbcPath);
                    result.Add(new AloeTransitivePackage(identity.Name, identity.Version, candidate.AbcPath, candidate.MetaPath,
                        Convert.ToHexString(SHA256.HashData(abc)).ToLowerInvariant(),
                        Convert.ToHexString(SHA256.HashData(candidate.MetaBytes)).ToLowerInvariant(),
                        requirements[identity.Name]
                            .Select(requirement => new AloeSatisfiedRequirement(requirement.RequiredBy, requirement.Range.Text))
                            .OrderBy(requirement => requirement.RequiredBy?.Name ?? "", StringComparer.Ordinal)
                            .ThenBy(requirement => requirement.Range, StringComparer.Ordinal).ToArray(),
                        dependencies));
                    continue;
                }
                if (states.TryGetValue(identity.Name, out var state))
                {
                    if (state == 2) continue;
                    var cycle = string.Join(" -> ", path.Append(identity).Select(node => $"{node.Name}@{node.Version}"));
                    throw new InvalidDataException($"Package dependency cycle: {cycle}");
                }
                states[identity.Name] = 1;
                path.Add(identity);
                work.Push((identity, true));
                for (var i = dependencies.Length - 1; i >= 0; i--) work.Push((dependencies[i], false));
            }
            return result;
        }
    }
}

/// <summary>One unsatisfiable package and the requirement chains that contradict each other.</summary>
public sealed record AloePackageResolutionConflict(string Package, IReadOnlyList<string> Chains);

/// <summary>Range resolution failed: unsatisfiable requirements or the search limit (decision 0070).</summary>
public sealed class AloePackageResolutionException : Exception
{
    public AloePackageResolutionException(AloePackageResolutionConflict conflict)
        : base($"Package requirements for '{conflict.Package}' cannot be satisfied:{Environment.NewLine}  " +
               string.Join(Environment.NewLine + "  ", conflict.Chains)) => Conflict = conflict;

    public AloePackageResolutionException(string message) : base(message) { }

    /// <summary>The first contradiction found, or null when the search limit was reached.</summary>
    public AloePackageResolutionConflict? Conflict { get; }
}

/// <summary>A range one package satisfied, and who required it (null for the request itself).</summary>
public sealed record AloeSatisfiedRequirement(
    [property: JsonPropertyName("requiredBy")] AloePackageIdentity? RequiredBy,
    [property: JsonPropertyName("range")] string Range);

/// <summary>A selected package, its content hashes, the ranges it satisfied and its selected dependencies.</summary>
public sealed record AloeTransitivePackage(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("abcPath")] string AbcPath,
    [property: JsonPropertyName("metaPath")] string MetaPath,
    [property: JsonPropertyName("abcSha256")] string AbcSha256,
    [property: JsonPropertyName("metaSha256")] string MetaSha256,
    [property: JsonPropertyName("requirements")] IReadOnlyList<AloeSatisfiedRequirement> Requirements,
    [property: JsonPropertyName("dependencies")] IReadOnlyList<AloePackageIdentity> Dependencies);

/// <summary>The formatVersion 3 transitive range resolution (decision 0070); it contains no timestamps.</summary>
public sealed record AloePackageTransitiveResolution(
    [property: JsonPropertyName("requestedName")] string RequestedName,
    [property: JsonPropertyName("requestedRange")] string RequestedRange,
    [property: JsonPropertyName("indexSha256")] string IndexSha256,
    [property: JsonPropertyName("attempts")] int Attempts,
    [property: JsonPropertyName("lockUsed")] bool LockUsed,
    [property: JsonPropertyName("root")] AloePackageIdentity Root,
    [property: JsonPropertyName("packages")] IReadOnlyList<AloeTransitivePackage> Packages)
{
    /// <summary>The transitive resolution schema version.</summary>
    [JsonPropertyName("formatVersion"), JsonPropertyOrder(-1)]
    public int FormatVersion => 3;

    /// <summary>The selected graph as an exact dependency-first plan (the shape locks are made from).</summary>
    public AloePackageResolutionPlan ToPlan() => new(Root, Packages.Select(package =>
        new AloeResolvedPackage(package.Name, package.Version, package.AbcPath, package.MetaPath,
            package.AbcSha256, package.MetaSha256, package.Dependencies)).ToArray());
}
