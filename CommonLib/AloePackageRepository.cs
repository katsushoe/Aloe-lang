using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Aloe.CommonLib;

/// <summary>
/// The decision 0071 static package repository: <c>aloe-repo.json</c> plus
/// <c>name/version/name-version.aloepkg</c> archives in a folder. The same files are also read from an HTTPS address (decision 0114).
/// </summary>
public static class AloePackageRepository
{
    /// <summary>The repository index file name.</summary>
    public const string IndexFileName = "aloe-repo.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly Regex HashPattern = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// Copies a package archive into the repository and rewrites the index atomically.
    /// Returns false when the same name, version and hash are already registered.
    /// </summary>
    public static bool Add(string repositoryFolder, string archivePath)
    {
        if (AloePackageSource.IsAddress(repositoryFolder))
            throw new NotSupportedException("A package is added to a repository folder; adding to an address is not supported.");
        var bytes = File.ReadAllBytes(archivePath);
        var content = AloePackageArchive.Read(bytes);
        var root = Path.GetFullPath(repositoryFolder);
        Directory.CreateDirectory(root);
        var index = ReadIndex(root, missingIsEmpty: true);
        var existing = index.Packages.FirstOrDefault(p => p.Name == content.Name && p.Version == content.Version);
        if (existing is not null)
        {
            if (existing.Sha256 == content.Sha256) return false;
            throw new InvalidOperationException(
                $"Package '{content.Name}' version '{content.Version}' is already in the repository with a different SHA-256; it is never overwritten.");
        }

        var relative = AloePackageArchive.RepositoryPath(content.Name, content.Version);
        var target = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target))
        {
            if (AloePackageArchive.Sha256(File.ReadAllBytes(target)) != content.Sha256)
                throw new InvalidOperationException($"An unregistered file with different content already exists at '{relative}'.");
        }
        else
        {
            AloePackageArchive.WriteNewFile(target, bytes);
        }

        index.Packages.Add(new AloeRepositoryPackage
        {
            Name = content.Name,
            Version = content.Version,
            File = relative,
            Sha256 = content.Sha256,
            Dependencies = content.Dependencies.Select(d => new AloePackageDependency { Name = d.Name, VersionRange = d.VersionRange }).ToList()
        });
        index.Packages = index.Packages
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Version, Comparer<string>.Create(AloePackageVersionRange.Compare)).ToList();
        WriteIndex(root, index);
        return true;
    }

    /// <summary>Reads and validates one folder repository index.</summary>
    public static AloeRepositoryIndex ReadIndex(string repositoryFolder) => ReadIndex(Path.GetFullPath(repositoryFolder), missingIsEmpty: false);

    /// <summary>Lists every package of every source in source order (duplicates included, each with its source).</summary>
    public static IReadOnlyList<AloeRepositoryListing> List(IReadOnlyList<string> sources) => List(sources, null);

    internal static IReadOnlyList<AloeRepositoryListing> List(IReadOnlyList<string> sources, AloeHttpsReader? reader)
    {
        var result = new List<AloeRepositoryListing>();
        foreach (var source in RequireSources(sources))
        {
            var bytes = AloePackageSource.ReadIndex(source, reader, out var location);
            result.AddRange(ParseIndex(bytes, location).Packages.Select(package => new AloeRepositoryListing(source, package)));
        }
        return result;
    }

    /// <summary>
    /// Finds one package identity: sources are searched in order and the first match is used;
    /// the same identity with a different SHA-256 in another source is an error.
    /// </summary>
    public static AloeRepositoryListing Find(IReadOnlyList<string> sources, string name, string version)
        => FindIn(List(sources), name, version);

    internal static AloeRepositoryListing FindIn(IEnumerable<AloeRepositoryListing> listings, string name, string version)
    {
        AloePackageArchive.RequireSafeIdentity(name, version);
        AloeRepositoryListing? found = null;
        foreach (var listing in listings.Where(l => l.Package.Name == name && l.Package.Version == version))
        {
            if (found is null) found = listing;
            else if (found.Package.Sha256 != listing.Package.Sha256)
                throw new InvalidDataException(
                    $"Package '{name}' version '{version}' has different SHA-256 values in '{found.Source}' and '{listing.Source}'.");
        }
        return found ?? throw new KeyNotFoundException($"Package '{name}' version '{version}' was not found in any source.");
    }

    /// <summary>Reads the archive of one identity, then verifies its SHA-256 and metadata against the index.</summary>
    public static AloeFetchedPackage Fetch(IReadOnlyList<string> sources, string name, string version) => Fetch(sources, name, version, null);

    internal static AloeFetchedPackage Fetch(IReadOnlyList<string> sources, string name, string version, AloeHttpsReader? reader)
    {
        var listing = FindIn(List(sources, reader), name, version);
        using var input = AloePackageSource.OpenArchive(ArchivePath(listing), reader);
        using var archive = new MemoryStream();
        input.CopyTo(archive);
        var bytes = archive.ToArray();
        if (AloePackageArchive.Sha256(bytes) != listing.Package.Sha256)
            throw new InvalidDataException($"The archive of '{name}@{version}' does not match the SHA-256 in '{listing.Source}'.");
        return new AloeFetchedPackage(listing.Source, listing.Package, bytes, VerifyContent(listing, bytes));
    }

    /// <summary>Reads an archive whose SHA-256 is already checked and verifies its metadata against the index entry.</summary>
    internal static AloePackageArchiveContent VerifyContent(AloeRepositoryListing listing, byte[] bytes)
    {
        var package = listing.Package;
        var content = AloePackageArchive.Read(bytes);
        if (content.Name != package.Name || content.Version != package.Version || !SameDependencies(content.Dependencies, package.Dependencies))
            throw new InvalidDataException($"The package.meta.json of '{package.Name}@{package.Version}' does not match the repository index.");
        return content;
    }

    /// <summary>The path or address of the archive of a listing.</summary>
    internal static string ArchivePath(AloeRepositoryListing listing) => AloePackageSource.Locate(listing.Source, listing.Package.File);

    private static bool SameDependencies(IReadOnlyList<AloePackageDependency> left, IReadOnlyList<AloePackageDependency> right) =>
        left.Count == right.Count && left.Zip(right).All(pair => pair.First.Name == pair.Second.Name && pair.First.VersionRange == pair.Second.VersionRange);

    internal static IReadOnlyList<string> RequireSources(IReadOnlyList<string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0) throw new ArgumentException("At least one package source is required.", nameof(sources));
        return sources.Select(AloePackageSource.Normalize).ToArray();
    }

    private static AloeRepositoryIndex ReadIndex(string root, bool missingIsEmpty)
    {
        var path = Path.Combine(root, IndexFileName);
        if (!File.Exists(path))
        {
            if (missingIsEmpty) return new AloeRepositoryIndex();
            throw new FileNotFoundException("The package repository index was not found.", path);
        }
        try
        {
            return ParseIndex(File.ReadAllBytes(path), path);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The package repository index '{path}' contains invalid JSON.", exception);
        }
    }

    /// <summary>Parses and validates index bytes (also used for the cached copy of a source index).</summary>
    internal static AloeRepositoryIndex ParseIndex(byte[] bytes, string path)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var rootElement = document.RootElement;
            Properties(rootElement, "formatVersion", "packages");
            if (rootElement.GetProperty("formatVersion").ValueKind != JsonValueKind.Number ||
                !rootElement.GetProperty("formatVersion").TryGetInt32(out var format) || format != 1)
                throw new InvalidDataException("Unsupported package repository formatVersion.");
            var packages = rootElement.GetProperty("packages");
            if (packages.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Repository packages must be an array.");
            var index = new AloeRepositoryIndex();
            var identities = new HashSet<(string, string)>();
            foreach (var item in packages.EnumerateArray())
            {
                Properties(item, "name", "version", "file", "sha256", "dependencies");
                var package = new AloeRepositoryPackage
                {
                    Name = Text(item, "name"),
                    Version = Text(item, "version"),
                    File = Text(item, "file"),
                    Sha256 = Text(item, "sha256")
                };
                AloePackageArchive.RequireSafeIdentity(package.Name, package.Version);
                if (package.File != AloePackageArchive.RepositoryPath(package.Name, package.Version))
                    throw new InvalidDataException($"Repository file for '{package.Name}@{package.Version}' must be '{AloePackageArchive.RepositoryPath(package.Name, package.Version)}'.");
                if (!HashPattern.IsMatch(package.Sha256))
                    throw new InvalidDataException("Repository sha256 values must be lowercase SHA-256 hexadecimal strings.");
                var dependencies = item.GetProperty("dependencies");
                if (dependencies.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Repository dependencies must be an array.");
                foreach (var dependency in dependencies.EnumerateArray())
                {
                    Properties(dependency, "name", "versionRange");
                    var entry = new AloePackageDependency { Name = Text(dependency, "name"), VersionRange = Text(dependency, "versionRange") };
                    AloePackageArchive.RequireSafeName(entry.Name);
                    AloePackageVersionRange.Parse(entry.VersionRange);
                    package.Dependencies.Add(entry);
                }
                if (!identities.Add((package.Name, package.Version)))
                    throw new InvalidDataException($"The repository index contains '{package.Name}@{package.Version}' more than once.");
                index.Packages.Add(package);
            }
            return index;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The package repository index '{path}' contains invalid JSON.", exception);
        }
    }

    private static void WriteIndex(string root, AloeRepositoryIndex index)
    {
        var path = Path.Combine(root, IndexFileName);
        var temporary = Path.Combine(root, "." + IndexFileName + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(JsonSerializer.SerializeToUtf8Bytes(index, JsonOptions));
                output.WriteByte((byte)'\n');
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void Properties(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A repository index object was expected.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
            if (!names.Add(property.Name) || !expected.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"Unknown or duplicate repository index property '{property.Name}'.");
        if (names.Count != expected.Length) throw new InvalidDataException("A required repository index property is missing.");
    }

    private static string Text(JsonElement value, string name)
    {
        var item = value.GetProperty(name);
        if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            throw new InvalidDataException($"Repository index property '{name}' must be a nonempty string.");
        return item.GetString()!;
    }
}

/// <summary>The <c>aloe-repo.json</c> document.</summary>
public sealed class AloeRepositoryIndex
{
    [JsonPropertyName("formatVersion")]
    public int FormatVersion { get; set; } = 1;

    [JsonPropertyName("packages")]
    public List<AloeRepositoryPackage> Packages { get; set; } = [];
}

/// <summary>One archive listed by a repository index.</summary>
public sealed class AloeRepositoryPackage
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("file")]
    public string File { get; set; } = "";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";

    [JsonPropertyName("dependencies")]
    public List<AloePackageDependency> Dependencies { get; set; } = [];
}

/// <summary>A package listed by one source: the full path of a folder, or an address.</summary>
public sealed record AloeRepositoryListing(string Source, AloeRepositoryPackage Package);

/// <summary>A verified archive read from a source.</summary>
public sealed record AloeFetchedPackage(string Source, AloeRepositoryPackage Package, byte[] Archive, AloePackageArchiveContent Content);
