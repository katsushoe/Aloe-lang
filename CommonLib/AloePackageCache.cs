using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aloe.CommonLib;

/// <summary>
/// The decision 0072 machine-wide content-addressed package cache:
/// <c>&lt;root&gt;/sha256/&lt;sha256&gt;.aloepkg</c> plus the last source indexes in <c>&lt;root&gt;/indexes</c>.
/// The default root is <c>&lt;install root&gt;\data\package-cache</c>.
/// </summary>
public sealed class AloePackageCache
{
    private static readonly Regex ArchiveName = new(@"\A[0-9a-f]{64}\.aloepkg\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly Func<string, Stream> openSource;
    private readonly AloeHttpsReader? reader;

    /// <summary>Creates a cache at <paramref name="root"/>; <paramref name="openSource"/> replaces the reading of source archives, given their path or address (hosts and tests).</summary>
    public AloePackageCache(string root, Func<string, Stream>? openSource = null) : this(root, openSource, null) { }

    internal AloePackageCache(string root, Func<string, Stream>? openSource, AloeHttpsReader? reader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
        this.reader = reader;
        this.openSource = openSource ?? (location => AloePackageSource.OpenArchive(location, reader));
    }

    /// <summary>The cache under the effective install root.</summary>
    public static AloePackageCache Default => new(Path.Combine(AloePaths.DataDirectory, "package-cache"));

    /// <summary>The cache root folder.</summary>
    public string Root { get; }

    private string ArchiveDirectory => Path.Combine(Root, "sha256");
    private string IndexDirectory => Path.Combine(Root, "indexes");

    /// <summary>The cache path of an archive hash.</summary>
    public string ArchivePath(string sha256)
    {
        if (!ArchiveName.IsMatch(sha256 + ".aloepkg"))
            throw new ArgumentException("A lowercase SHA-256 hexadecimal string is required.", nameof(sha256));
        return Path.Combine(ArchiveDirectory, sha256 + ".aloepkg");
    }

    /// <summary>
    /// Acquires one resolved identity: the cached archive is reused when present, otherwise it is copied from the
    /// first source into a temporary file while hashing and published under its hash only when it matches the index.
    /// With <paramref name="offline"/>, only cached indexes and archives are used.
    /// </summary>
    public AloeCachedPackage Acquire(IReadOnlyList<string> sources, string name, string version, bool offline = false)
        => Acquire(Listings(sources, offline), name, version, offline);

    /// <summary>The listings of every source in order: source indexes (saving their copies) or, offline, the cached copies.</summary>
    internal IReadOnlyList<AloeRepositoryListing> Listings(IReadOnlyList<string> sources, bool offline)
    {
        var normalized = AloePackageRepository.RequireSources(sources);
        return (offline ? CachedListings(normalized) : SourceListings(normalized)).ToArray();
    }

    /// <summary>Acquires one identity from listings already read by <see cref="Listings"/>.</summary>
    internal AloeCachedPackage Acquire(IReadOnlyList<AloeRepositoryListing> listings, string name, string version, bool offline)
    {
        var listing = AloePackageRepository.FindIn(listings, name, version);
        var sha = listing.Package.Sha256;
        var path = ArchivePath(sha);
        var reused = File.Exists(path);
        if (!reused)
        {
            if (offline)
                throw new FileNotFoundException(
                    $"Package '{name}' version '{version}' is not in the package cache and --offline forbids reading the source.", path);
            Download(listing, path);
        }
        var bytes = Open(sha);
        return new AloeCachedPackage(listing.Source, listing.Package, path, reused, AloePackageRepository.VerifyContent(listing, bytes));
    }

    /// <summary>Reads a cached archive and re-verifies that its content still matches its file name.</summary>
    public byte[] Open(string sha256)
    {
        var path = ArchivePath(sha256);
        var bytes = ReadShared(path);
        var actual = AloePackageArchive.Sha256(bytes);
        if (actual != sha256)
            throw new InvalidDataException($"The cached archive '{path}' is corrupted or altered (SHA-256 {actual}); it is not used.");
        return bytes;
    }

    /// <summary>Lists cached archives with their size and, when readable, package identity.</summary>
    public IReadOnlyList<AloeCacheEntry> List()
    {
        if (!Directory.Exists(ArchiveDirectory)) return [];
        var result = new List<AloeCacheEntry>();
        foreach (var path in Directory.GetFiles(ArchiveDirectory).Order(StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(path);
            if (!ArchiveName.IsMatch(fileName)) continue;
            string? name = null, version = null;
            try
            {
                var content = AloePackageArchive.Read(File.ReadAllBytes(path));
                (name, version) = (content.Name, content.Version);
            }
            catch (InvalidDataException) { }
            result.Add(new AloeCacheEntry(fileName[..64], path, new FileInfo(path).Length, name, version));
        }
        return result;
    }

    /// <summary>Recomputes every cached archive hash and reports mismatches; nothing is deleted.</summary>
    public IReadOnlyList<AloeCacheVerification> Verify()
    {
        if (!Directory.Exists(ArchiveDirectory)) return [];
        var result = new List<AloeCacheVerification>();
        foreach (var path in Directory.GetFiles(ArchiveDirectory).Order(StringComparer.Ordinal))
        {
            var fileName = Path.GetFileName(path);
            if (fileName.EndsWith(".tmp", StringComparison.Ordinal)) continue;
            if (!ArchiveName.IsMatch(fileName))
            {
                result.Add(new AloeCacheVerification(path, null, null, false));
                continue;
            }
            using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            result.Add(new AloeCacheVerification(path, fileName[..64], actual, actual == fileName[..64]));
        }
        return result;
    }

    /// <summary>Deletes every cached archive and cached index; returns the number of archives removed.</summary>
    public int Clean()
    {
        var count = Directory.Exists(ArchiveDirectory) ? Directory.GetFiles(ArchiveDirectory, "*.aloepkg").Length : 0;
        if (Directory.Exists(ArchiveDirectory)) Directory.Delete(ArchiveDirectory, recursive: true);
        if (Directory.Exists(IndexDirectory)) Directory.Delete(IndexDirectory, recursive: true);
        return count;
    }

    /// <summary>
    /// Deletes cached archives that no given lock file (name, version, abc and meta hashes) and no given package
    /// index (name, version) refers to. Archives that cannot be read are kept for <see cref="Verify"/>.
    /// Returns the hashes removed.
    /// </summary>
    public IReadOnlyList<string> CleanUnused(IEnumerable<string> lockPaths, IEnumerable<string> packageDatabasePaths)
    {
        var locked = new HashSet<(string, string, string, string)>();
        foreach (var lockPath in lockPaths)
            foreach (var package in AloePackageDatabase.ReadLock(lockPath).Packages)
                locked.Add((package.Name, package.Version, package.AbcSha256, package.MetaSha256));
        var indexed = new HashSet<(string, string)>();
        foreach (var databasePath in packageDatabasePaths)
            foreach (var entry in AloePackageDatabase.List(databasePath))
                indexed.Add((entry.Name, entry.Version));

        var removed = new List<string>();
        foreach (var entry in List())
        {
            AloePackageArchiveContent content;
            try { content = AloePackageArchive.Read(Open(entry.Sha256)); }
            catch (InvalidDataException) { continue; }
            if (locked.Contains((content.Name, content.Version, AloePackageArchive.Sha256(content.Abc), AloePackageArchive.Sha256(content.Meta))) ||
                indexed.Contains((content.Name, content.Version)))
                continue;
            File.Delete(entry.Path);
            removed.Add(entry.Sha256);
        }
        return removed;
    }

    private IEnumerable<AloeRepositoryListing> SourceListings(IReadOnlyList<string> sources)
    {
        var result = new List<AloeRepositoryListing>();
        foreach (var source in sources)
        {
            var bytes = AloePackageSource.ReadIndex(source, reader, out var location);
            var index = ParseIndex(bytes, location);
            SaveIndex(source, bytes);
            result.AddRange(index.Packages.Select(package => new AloeRepositoryListing(source, package)));
        }
        return result;
    }

    private IEnumerable<AloeRepositoryListing> CachedListings(IReadOnlyList<string> sources)
    {
        var result = new List<AloeRepositoryListing>();
        foreach (var source in sources)
        {
            var cached = CachedIndexPath(source);
            if (!File.Exists(cached)) continue;
            result.AddRange(ParseIndex(ReadShared(cached), cached).Packages.Select(package => new AloeRepositoryListing(source, package)));
        }
        return result;
    }

    private static AloeRepositoryIndex ParseIndex(byte[] bytes, string path)
    {
        try { return AloePackageRepository.ParseIndex(bytes, path); }
        catch (JsonException exception) { throw new InvalidDataException($"The package repository index '{path}' contains invalid JSON.", exception); }
    }

    private string CachedIndexPath(string source) =>
        Path.Combine(IndexDirectory, AloePackageArchive.Sha256(Encoding.UTF8.GetBytes(source)) + ".aloe-repo.json");

    private void SaveIndex(string source, byte[] bytes)
    {
        Directory.CreateDirectory(IndexDirectory);
        var target = CachedIndexPath(source);
        // Another process may be replacing or reading the same copy; Windows then refuses the replacement briefly.
        for (var attempt = 0; ; attempt++)
        {
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) return;
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, target, overwrite: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 50)
            {
                Thread.Sleep(10 + attempt * 5);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    private static byte[] ReadShared(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return File.ReadAllBytes(path); }
            catch (Exception exception) when (exception is IOException and not FileNotFoundException and not DirectoryNotFoundException
                                              or UnauthorizedAccessException && attempt < 50)
            {
                Thread.Sleep(10 + attempt * 5);
            }
        }
    }

    private void Download(AloeRepositoryListing listing, string target)
    {
        Directory.CreateDirectory(ArchiveDirectory);
        var temporary = Path.Combine(ArchiveDirectory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            string actual;
            using (var input = openSource(AloePackageRepository.ArchivePath(listing)))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                }
                output.Flush(flushToDisk: true);
                actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
            if (actual != listing.Package.Sha256)
                throw new InvalidDataException(
                    $"The archive of '{listing.Package.Name}@{listing.Package.Version}' from '{listing.Source}' does not match the index SHA-256.");
            try { File.Move(temporary, target, overwrite: false); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && File.Exists(target)) { }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

/// <summary>An acquired package: its cache path, whether the cache already held it, and verified contents.</summary>
public sealed record AloeCachedPackage(string Source, AloeRepositoryPackage Package, string CachePath, bool Reused, AloePackageArchiveContent Content);

/// <summary>One cached archive.</summary>
public sealed record AloeCacheEntry(string Sha256, string Path, long Size, string? Name, string? Version);

/// <summary>The verification result of one file in the cache folder.</summary>
public sealed record AloeCacheVerification(string Path, string? ExpectedSha256, string? ActualSha256, bool Ok);
