using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aloe.CompilerLib.Tests;

/// <summary>
/// Runs the parts of a TextMate grammar that Editors/VSCode uses: match and begin/end rules, captures and includes.
/// The earliest match wins and the first rule wins a tie, as in VS Code. Every pattern works in .NET and in Oniguruma.
/// </summary>
internal sealed class TextMateTokenizer
{
    private sealed record Rule(string? Name, Regex? Match, Regex? Begin, Regex? End, Dictionary<int, string> Captures, List<Rule> Children);

    private readonly List<Rule> _root;
    private readonly JsonElement _repository;

    public TextMateTokenizer(string grammarJson)
    {
        var grammar = JsonDocument.Parse(grammarJson).RootElement;
        _repository = grammar.GetProperty("repository");
        _root = ReadRules(grammar.GetProperty("patterns"));
    }

    /// <summary>The innermost scope of every character, or an empty string. Lines end with '\n'.</summary>
    public string[] Tokenize(string source)
    {
        var scopes = new string[source.Length];
        Array.Fill(scopes, "");
        Rule? open = null; // the grammar never nests one begin/end rule in another
        for (var lineStart = 0; lineStart < source.Length;)
        {
            var newline = source.IndexOf('\n', lineStart);
            var lineEnd = newline < 0 ? source.Length : newline;
            var line = source[lineStart..lineEnd] + "\n";
            for (var position = 0; position < line.Length;)
            {
                var (rule, match) = FindNext(open?.Children ?? _root, line, position);
                var end = open?.End!.Match(line, position);
                if (end is { Success: true } && (match == null || end.Index <= match.Index))
                {
                    Fill(position, end.Index + end.Length, open!.Name);
                    position = end.Index + end.Length;
                    open = null;
                    continue;
                }
                if (match == null)
                {
                    Fill(position, line.Length, open?.Name);
                    break;
                }
                Fill(position, match.Index, open?.Name);
                Fill(match.Index, match.Index + match.Length, rule!.Name ?? open?.Name);
                foreach (var (group, name) in rule.Captures)
                    if (match.Groups[group].Success)
                        Fill(match.Groups[group].Index, match.Groups[group].Index + match.Groups[group].Length, name);
                if (rule.Begin != null) open = rule;
                position = match.Index + match.Length;
            }
            lineStart = lineEnd + 1;

            void Fill(int from, int to, string? name)
            {
                for (var i = from; i < to && lineStart + i < lineEnd; i++) scopes[lineStart + i] = name ?? "";
            }
        }
        return scopes;
    }

    private static (Rule? Rule, Match? Match) FindNext(List<Rule> rules, string line, int position)
    {
        Rule? bestRule = null;
        Match? best = null;
        foreach (var rule in rules)
        {
            var match = (rule.Match ?? rule.Begin!).Match(line, position);
            if (match is { Success: true, Length: > 0 } && (best == null || match.Index < best.Index))
                (bestRule, best) = (rule, match);
        }
        return (bestRule, best);
    }

    private List<Rule> ReadRules(JsonElement patterns)
    {
        var rules = new List<Rule>();
        foreach (var pattern in patterns.EnumerateArray())
        {
            if (pattern.TryGetProperty("include", out var include))
            {
                rules.AddRange(ReadRules(_repository.GetProperty(include.GetString()![1..]).GetProperty("patterns")));
                continue;
            }
            var captures = new Dictionary<int, string>();
            if (pattern.TryGetProperty("captures", out var captureList))
                foreach (var capture in captureList.EnumerateObject())
                    captures.Add(int.Parse(capture.Name), capture.Value.GetProperty("name").GetString()!);
            rules.Add(new Rule(
                pattern.TryGetProperty("name", out var name) ? name.GetString() : null,
                ReadRegex(pattern, "match"), ReadRegex(pattern, "begin"), ReadRegex(pattern, "end"), captures,
                pattern.TryGetProperty("patterns", out var children) ? ReadRules(children) : []));
        }
        return rules;
    }

    private static Regex? ReadRegex(JsonElement pattern, string property)
        => pattern.TryGetProperty(property, out var value) ? new Regex(value.GetString()!, RegexOptions.CultureInvariant) : null;
}
