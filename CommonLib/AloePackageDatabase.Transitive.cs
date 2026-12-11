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

    private sealed record CandidateMetadata(string AbcPath, string MetaPath, byte[] MetaBytes,
        IReadOnlyList<(string Name, AloePackageVersionRange Range)> Dependencies);

    /// <summary>The decision 0070 solver over a local package index whose dependencies come from each .meta.json.</summary>
    private sealed class TransitiveSolver
    {
        private readonly string directory;
        private readonly AloeDependencySolver solver;
        private readonly Dictionary<AloePackageIdentity, CandidateMetadata> metadata = new();
        private readonly Dictionary<string, string[]> versions;
        private readonly Dictionary<AloePackageIdentity, AloePackageEntry> entries;

        public TransitiveSolver(string directory, AloePackageDatabaseDocument database, int attemptLimit,
            IReadOnlyDictionary<string, string>? locked)
        {
            this.directory = directory;
            versions = database.Packages
                .Where(entry => AloePackageVersionRange.IsExactVersion(entry.Version))
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key,
                    group => group.Select(entry => entry.Version)
                        .OrderByDescending(version => version, Comparer<string>.Create(AloePackageVersionRange.Compare)).ToArray(),
                    StringComparer.Ordinal);
            entries = database.Packages.ToDictionary(entry => new AloePackageIdentity(entry.Name, entry.Version));
            solver = new AloeDependencySolver(
                name => versions.TryGetValue(name, out var all) ? all : [],
                identity => Load(identity).Dependencies,
                attemptLimit, locked, lockedExists: entries.ContainsKey);
        }

        public int Attempts => solver.Attempts;

        public (AloePackageIdentity Root, IReadOnlyList<AloeTransitivePackage> Packages) Run(string name, AloePackageVersionRange range)
        {
            solver.Solve(null, [(name, range)]);
            var root = new AloePackageIdentity(name, solver.Selected[name]);
            var packages = solver.Order([name]).Select(node =>
            {
                var candidate = metadata[node.Identity];
                using var abc = File.OpenRead(candidate.AbcPath);
                return new AloeTransitivePackage(node.Identity.Name, node.Identity.Version, candidate.AbcPath, candidate.MetaPath,
                    Convert.ToHexString(SHA256.HashData(abc)).ToLowerInvariant(),
                    Convert.ToHexString(SHA256.HashData(candidate.MetaBytes)).ToLowerInvariant(),
                    solver.RequirementsOf(node.Identity.Name)
                        .Select(requirement => new AloeSatisfiedRequirement(requirement.RequiredBy, requirement.Range.Text))
                        .OrderBy(requirement => requirement.RequiredBy?.Name ?? "", StringComparer.Ordinal)
                        .ThenBy(requirement => requirement.Range, StringComparer.Ordinal).ToArray(),
                    node.Dependencies);
            }).ToArray();
            return (root, packages);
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
