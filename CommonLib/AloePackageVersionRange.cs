using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Aloe.CommonLib;

/// <summary>
/// A decision 0070 package version range: exact <c>1.2.3</c>, lower bound <c>&gt;=1.2.3</c>,
/// interval <c>&gt;=1.2.3 &lt;2.0.0</c>, or wildcard <c>1.x</c> / <c>1.2.x</c>.
/// </summary>
public sealed class AloePackageVersionRange
{
    private static readonly Regex Part = new(@"\A(0|[1-9][0-9]*)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private AloePackageVersionRange(string text, string? exact, string? lower, string? upper)
    {
        Text = text;
        Exact = exact;
        Lower = lower;
        Upper = upper;
    }

    /// <summary>The range exactly as written.</summary>
    public string Text { get; }

    /// <summary>The only accepted version for an exact range; otherwise null.</summary>
    public string? Exact { get; }

    /// <summary>The inclusive lower bound, or null for an exact range.</summary>
    public string? Lower { get; }

    /// <summary>The exclusive upper bound, or null when unbounded.</summary>
    public string? Upper { get; }

    /// <summary>Parses one range; unsupported syntax is an <see cref="InvalidDataException"/>.</summary>
    public static AloePackageVersionRange Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (IsExactVersion(text)) return new AloePackageVersionRange(text, text, null, null);

        var bounds = text.Split(' ');
        if (bounds.Length == 1 && text.StartsWith(">=", StringComparison.Ordinal) && IsExactVersion(text[2..]))
            return new AloePackageVersionRange(text, null, text[2..], null);
        if (bounds.Length == 2 && bounds[0].StartsWith(">=", StringComparison.Ordinal) &&
            bounds[1].StartsWith('<') && !bounds[1].StartsWith("<=", StringComparison.Ordinal) &&
            IsExactVersion(bounds[0][2..]) && IsExactVersion(bounds[1][1..]))
        {
            var lower = bounds[0][2..];
            var upper = bounds[1][1..];
            if (Compare(lower, upper) >= 0)
                throw new InvalidDataException($"Version range '{text}' must have a lower bound below its upper bound.");
            return new AloePackageVersionRange(text, null, lower, upper);
        }

        var parts = text.Split('.');
        if (parts.Length == 2 && parts[1] == "x" && Part.IsMatch(parts[0]))
            return new AloePackageVersionRange(text, null, $"{parts[0]}.0.0", $"{Increment(parts[0])}.0.0");
        if (parts.Length == 3 && parts[2] == "x" && Part.IsMatch(parts[0]) && Part.IsMatch(parts[1]))
            return new AloePackageVersionRange(text, null, $"{parts[0]}.{parts[1]}.0", $"{parts[0]}.{Increment(parts[1])}.0");

        throw new InvalidDataException(
            $"Unsupported version range '{text}'; use 1.2.3, >=1.2.3, >=1.2.3 <2.0.0, 1.x or 1.2.x.");
    }

    /// <summary>Whether an exact three-part version lies in the range.</summary>
    public bool Contains(string version)
    {
        if (!IsExactVersion(version)) return false;
        if (Exact is not null) return string.Equals(version, Exact, StringComparison.Ordinal);
        return Compare(version, Lower!) >= 0 && (Upper is null || Compare(version, Upper) < 0);
    }

    /// <inheritdoc/>
    public override string ToString() => Text;

    internal static bool IsExactVersion(string version)
    {
        var parts = version.Split('.');
        return parts.Length == 3 && parts.All(part => Part.IsMatch(part));
    }

    /// <summary>Compares exact versions numerically without overflow (decision 0031 string identity).</summary>
    internal static int Compare(string left, string right)
    {
        var a = left.Split('.');
        var b = right.Split('.');
        for (var i = 0; i < a.Length; i++)
        {
            var order = a[i].Length.CompareTo(b[i].Length);
            if (order == 0) order = string.CompareOrdinal(a[i], b[i]);
            if (order != 0) return order;
        }
        return 0;
    }

    private static string Increment(string part) => (BigInteger.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture);
}
