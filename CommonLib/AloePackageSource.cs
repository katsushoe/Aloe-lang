namespace Aloe.CommonLib;

/// <summary>
/// The place a package source names: a folder (decision 0071) or an HTTPS address holding the same files (decision 0114).
/// </summary>
internal static class AloePackageSource
{
    /// <summary>The largest index read from an address.</summary>
    internal const long IndexLimit = 16L * 1024 * 1024;

    /// <summary>The largest archive read from an address: the content limit plus room for the ZIP structure.</summary>
    internal const long ArchiveLimit = AloePackageArchive.DefaultExtractLimit + 1024 * 1024;

    internal static bool IsAddress(string source) => source.Contains("://", StringComparison.Ordinal);

    /// <summary>
    /// The full path of a folder, or the address without a slash at its end. The messages do not repeat an address
    /// that may hold a password or a token.
    /// </summary>
    internal static string Normalize(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("A package source must not be empty.", nameof(source));
        if (!IsAddress(source)) return Path.GetFullPath(source);
        if (!Uri.TryCreate(source, UriKind.Absolute, out var address)) throw new ArgumentException("A package source is not a valid address.", nameof(source));
        if (address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0)
            throw new NotSupportedException("A package source address must not contain a user name, a password, '?' or '#'; sources that need authentication are not supported.");
        if (address.Scheme != Uri.UriSchemeHttps)
            throw new NotSupportedException($"The package source '{source}' is not supported. Use a folder or an https:// address.");
        return address.AbsoluteUri.TrimEnd('/');
    }

    /// <summary>The path or address of a file of a normalized source; <paramref name="file"/> is separated with '/'.</summary>
    internal static string Locate(string source, string file) =>
        IsAddress(source) ? source + "/" + file : Path.Combine(source, file.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Reads the index of a normalized source.</summary>
    internal static byte[] ReadIndex(string source, AloeHttpsReader? reader, out string location)
    {
        location = Locate(source, AloePackageRepository.IndexFileName);
        if (IsAddress(source)) return (reader ?? AloeHttpsReader.Shared).Read(location, IndexLimit);
        if (!File.Exists(location)) throw new FileNotFoundException("The package repository index was not found.", location);
        return File.ReadAllBytes(location);
    }

    /// <summary>Opens an archive by the path or address made by <see cref="Locate"/>.</summary>
    internal static Stream OpenArchive(string location, AloeHttpsReader? reader) => IsAddress(location)
        ? new MemoryStream((reader ?? AloeHttpsReader.Shared).Read(location, ArchiveLimit), writable: false)
        : new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.Read);
}
