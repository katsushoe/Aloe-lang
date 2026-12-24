using System.Text;
using Aloe.CompilerLib;

namespace Aloe.Cli;

/// <summary>Decision 0110: <c>aloec format</c> rewrites source files in place; <c>--check</c> only reports them.</summary>
internal static class FormatCommand
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static int Run(string[] args)
    {
        var check = false;
        var paths = new List<string>();
        foreach (var argument in args.Skip(1))
        {
            if (argument == "--check") check = true;
            else if (argument.StartsWith('-')) throw new ArgumentException($"Unknown option: {argument}");
            else paths.Add(argument);
        }
        if (paths.Count == 0) throw new ArgumentException("Usage: aloec format <source.aloe|folder>... [--check]");

        int changed = 0, failed = 0;
        var files = paths.SelectMany(SourceFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var file in files)
        {
            try
            {
                var source = StrictUtf8.GetString(File.ReadAllBytes(file)); // keeps the BOM as a character
                var formatted = AloeFormatter.Format(source);
                if (formatted == source) continue;
                if (!check) File.WriteAllBytes(file, StrictUtf8.GetBytes(formatted));
                changed++;
                Console.WriteLine(file);
            }
            catch (Exception ex) when (ex is AloeFormatException or DecoderFallbackException or IOException or UnauthorizedAccessException)
            {
                failed++;
                Console.Error.WriteLine($"{file}: {(ex is DecoderFallbackException ? "The file is not valid UTF-8." : ex.Message)}");
            }
        }
        Console.WriteLine($"{files.Count} file(s), {changed} {(check ? "need formatting" : "formatted")}, {failed} failed.");
        return failed > 0 || check && changed > 0 ? 1 : 0;
    }

    private static IEnumerable<string> SourceFiles(string input)
    {
        var path = Path.GetFullPath(input);
        if (Directory.Exists(path)) return FolderFiles(new DirectoryInfo(path));
        if (!File.Exists(path)) throw new FileNotFoundException($"Input not found: {path}", path);
        return string.Equals(Path.GetExtension(path), ".aloe", StringComparison.OrdinalIgnoreCase)
            ? [path]
            : throw new ArgumentException($"aloec expects a .aloe source file: {path}");
    }

    // Folders such as .git and .aloe (installed packages, which must stay unchanged) and links are skipped.
    private static IEnumerable<string> FolderFiles(DirectoryInfo folder)
        => folder.EnumerateFiles("*.aloe").Select(file => file.FullName).Order(StringComparer.Ordinal)
            .Concat(folder.EnumerateDirectories()
                .Where(child => !child.Name.StartsWith('.') && !child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .OrderBy(child => child.Name, StringComparer.Ordinal)
                .SelectMany(FolderFiles));
}
