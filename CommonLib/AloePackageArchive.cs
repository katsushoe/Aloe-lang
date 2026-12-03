using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Aloe.CommonLib;

/// <summary>
/// The decision 0071 package archive (<c>.aloepkg</c>): a ZIP holding <c>package.abc</c>, <c>package.meta.json</c>
/// and optionally one README document, written with fixed entry order, timestamps and attributes.
/// </summary>
public static class AloePackageArchive
{
    /// <summary>The archive bytecode entry name.</summary>
    public const string AbcEntry = "package.abc";

    /// <summary>The archive metadata entry name.</summary>
    public const string MetaEntry = "package.meta.json";

    /// <summary>The default limit for the total extracted size (64 MiB, as in decision 0057).</summary>
    public const long DefaultExtractLimit = 64L * 1024 * 1024;

    private static readonly string[] ReadmeEntries = ["README", "README.md", "README.txt"];
    private static readonly DateTimeOffset EntryTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Regex NamePattern = new(@"\A[A-Za-z0-9_][A-Za-z0-9_.\-]*\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>Builds the archive bytes; the same inputs always give the same bytes on one runtime.</summary>
    public static byte[] Create(byte[] abc, byte[] meta, string? readmeName = null, byte[]? readme = null)
    {
        ArgumentNullException.ThrowIfNull(abc);
        ArgumentNullException.ThrowIfNull(meta);
        if ((readmeName is null) != (readme is null))
            throw new ArgumentException("A README needs both a name and content.");
        if (readmeName is not null && !ReadmeEntries.Contains(readmeName, StringComparer.Ordinal))
            throw new ArgumentException("The README entry must be named README, README.md or README.txt.", nameof(readmeName));
        var metadata = AloePackageDatabase.ReadMetadata(MetaEntry, meta);
        RequireSafeIdentity(metadata.Name, metadata.Version);
        foreach (var dependency in metadata.Dependencies)
        {
            RequireSafeName(dependency.Name);
            AloePackageVersionRange.Parse(dependency.VersionRange);
        }
        if ((long)abc.Length + meta.Length + (readme?.Length ?? 0) > DefaultExtractLimit)
            throw new InvalidDataException("The package contents exceed the 64 MiB limit.");

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(archive, AbcEntry, abc);
            Write(archive, MetaEntry, meta);
            if (readmeName is not null) Write(archive, readmeName, readme!);
        }
        return stream.ToArray();
    }

    /// <summary>Packs a built <c>.abc</c> and its <c>.meta.json</c> into a new archive file (never overwritten).</summary>
    public static AloePackageArchiveContent Pack(string abcPath, string metaPath, string outputPath, string? readmePath = null)
    {
        var bytes = Create(File.ReadAllBytes(abcPath), File.ReadAllBytes(metaPath),
            readmePath is null ? null : ReadmeName(readmePath), readmePath is null ? null : File.ReadAllBytes(readmePath));
        WriteNewFile(outputPath, bytes);
        return Read(bytes);
    }

    /// <summary>Reads and validates an archive: exact entry set, size limit and metadata.</summary>
    public static AloePackageArchiveContent Read(byte[] archiveBytes, long extractLimit = DefaultExtractLimit)
    {
        ArgumentNullException.ThrowIfNull(archiveBytes);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(archiveBytes, writable: false), ZipArchiveMode.Read);
            var names = new HashSet<string>(StringComparer.Ordinal);
            byte[]? abc = null, meta = null, readme = null;
            string? readmeName = null;
            long total = 0;
            foreach (var entry in archive.Entries)
            {
                if (!names.Add(entry.FullName))
                    throw new InvalidDataException($"The package archive contains duplicate entry '{entry.FullName}'.");
                var isReadme = ReadmeEntries.Contains(entry.FullName, StringComparer.Ordinal);
                if (entry.FullName != AbcEntry && entry.FullName != MetaEntry && !isReadme)
                    throw new InvalidDataException($"The package archive contains unexpected entry '{entry.FullName}'.");
                if (isReadme && readmeName is not null)
                    throw new InvalidDataException("The package archive contains more than one README entry.");
                total += entry.Length;
                if (entry.Length < 0 || total > extractLimit)
                    throw new InvalidDataException("The package archive contents exceed the extraction limit.");
                using var input = entry.Open();
                var content = ReadLimited(input, extractLimit - (total - entry.Length));
                if (content.LongLength != entry.Length)
                    throw new InvalidDataException($"The package archive entry '{entry.FullName}' has an inconsistent size.");
                if (entry.FullName == AbcEntry) abc = content;
                else if (entry.FullName == MetaEntry) meta = content;
                else { readme = content; readmeName = entry.FullName; }
            }
            if (abc is null || meta is null)
                throw new InvalidDataException("The package archive must contain package.abc and package.meta.json.");
            var metadata = AloePackageDatabase.ReadMetadata(MetaEntry, meta);
            RequireSafeIdentity(metadata.Name, metadata.Version);
            foreach (var dependency in metadata.Dependencies)
            {
                RequireSafeName(dependency.Name);
                AloePackageVersionRange.Parse(dependency.VersionRange);
            }
            return new AloePackageArchiveContent(metadata.Name, metadata.Version,
                metadata.Dependencies.Select(d => new AloePackageDependency { Name = d.Name, VersionRange = d.VersionRange }).ToArray(),
                Sha256(archiveBytes), abc, meta, readmeName, readme);
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException and not FileNotFoundException)
        {
            throw new InvalidDataException($"The package archive is not a valid ZIP archive: {exception.Message}", exception);
        }
    }

    /// <summary>The canonical repository path of a package archive: <c>name/version/name-version.aloepkg</c>.</summary>
    public static string RepositoryPath(string name, string version)
    {
        RequireSafeIdentity(name, version);
        return $"{name}/{version}/{name}-{version}.aloepkg";
    }

    internal static void RequireSafeIdentity(string name, string version)
    {
        RequireSafeName(name);
        if (!AloePackageVersionRange.IsExactVersion(version))
            throw new InvalidDataException($"Package version '{version}' must be an exact three-part numeric version.");
    }

    internal static void RequireSafeName(string name)
    {
        if (string.IsNullOrEmpty(name) || !NamePattern.IsMatch(name) || name.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException(
                $"Package name '{name}' is not usable in a repository; use ASCII letters, digits, '_', '-' and '.' (no '..').");
    }

    internal static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    internal static void WriteNewFile(string path, byte[] bytes)
    {
        var fullPath = Path.GetFullPath(path);
        if (File.Exists(fullPath)) throw new IOException($"The file '{fullPath}' already exists.");
        var directory = Path.GetDirectoryName(fullPath)!;
        var temporary = Path.Combine(directory, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, fullPath, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string ReadmeName(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var candidate in ReadmeEntries)
            if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)) return candidate;
        throw new ArgumentException("The README file must be named README, README.md or README.txt.", nameof(path));
    }

    private static void Write(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = EntryTimestamp;
        entry.ExternalAttributes = 0;
        using var output = entry.Open();
        output.Write(content);
    }

    private static byte[] ReadLimited(Stream input, long limit)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > limit)
                throw new InvalidDataException("The package archive contents exceed the extraction limit.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}

/// <summary>The validated contents of one package archive.</summary>
public sealed record AloePackageArchiveContent(
    string Name,
    string Version,
    IReadOnlyList<AloePackageDependency> Dependencies,
    string Sha256,
    byte[] Abc,
    byte[] Meta,
    string? ReadmeName,
    byte[]? Readme);
