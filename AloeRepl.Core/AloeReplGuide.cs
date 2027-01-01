using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;


namespace Aloe.Repl;


/// <summary>One code example of a guide section and the output that it must give.</summary>
public sealed record AloeGuideExample(string Code, string Output);


/// <summary>One lesson or help topic: the text shown in the REPL and its examples.</summary>
public sealed record AloeGuideSection(string Name, string Title, string Text, IReadOnlyList<AloeGuideExample> Examples);


/// <summary>
/// Decision 0134: the tutorial and the help topics of the REPL. Both are Markdown documents in Documents/en and
/// Documents/ja, embedded here, so the documents, the REPL and the tests use the same text.
/// </summary>
public sealed partial class AloeReplGuide
{
    public const string English = "en";
    public const string Japanese = "ja";

    private static readonly Lazy<AloeReplGuide> _english = new(() => new AloeReplGuide(English));
    private static readonly Lazy<AloeReplGuide> _japanese = new(() => new AloeReplGuide(Japanese));


    private AloeReplGuide(string language)
    {
        Language = language;
        Lessons = Parse(Read("tutorial", language), LessonHeading());
        Topics = Parse(Read("help", language), TopicHeading());
    }


    public string Language { get; }

    public IReadOnlyList<AloeGuideSection> Lessons { get; }

    public IReadOnlyList<AloeGuideSection> Topics { get; }


    /// <summary>The language of the user interface of the host: Japanese, or English for every other language.</summary>
    public static string DefaultLanguage
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == Japanese ? Japanese : English;


    public static AloeReplGuide For(string language) => language switch
    {
        English => _english.Value,
        Japanese => _japanese.Value,
        _ => throw new ArgumentException($"Unknown guide language '{language}'.", nameof(language))
    };


    public AloeGuideSection? FindTopic(string name)
        => Topics.FirstOrDefault(topic => topic.Name.Equals(name, StringComparison.OrdinalIgnoreCase));


    /// <summary>The names of the topics whose title or text has the word.</summary>
    public IReadOnlyList<string> TopicsWith(string word)
    {
        var pattern = new Regex($@"(?<!\w){Regex.Escape(word)}(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Topics.Where(topic => pattern.IsMatch(topic.Title) || pattern.IsMatch(topic.Text)).Select(topic => topic.Name).ToList();
    }


    private static string Read(string document, string language)
    {
        var name = $"Guide/{document}.{language}.md";
        using var stream = typeof(AloeReplGuide).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The guide document '{name}' is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }


    // A section starts at a heading of level 2. Text before the first one is for readers of the document only.
    private static List<AloeGuideSection> Parse(string markdown, Regex heading)
    {
        var sections = new List<AloeGuideSection>();
        Match? current = null;
        var body = new List<string>();
        string? fence = null;

        foreach (var line in markdown.Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
                fence = fence == null ? line[3..] : null;
            if (fence == null && line.StartsWith("## ", StringComparison.Ordinal))
            {
                AddSection();
                current = heading.Match(line);
                if (!current.Success)
                    throw new InvalidOperationException($"Unexpected guide heading: {line}");
                body.Clear();
                continue;
            }
            body.Add(line);
        }
        AddSection();
        return sections;

        void AddSection()
        {
            if (current != null)
                sections.Add(ParseSection(current.Groups["name"].Value, current.Groups["title"].Value, body));
        }
    }


    // Code is indented, output lines start with "->", and the emphasis marks of Markdown are left out.
    private static AloeGuideSection ParseSection(string name, string title, IEnumerable<string> body)
    {
        var text = new StringBuilder();
        var examples = new List<AloeGuideExample>();
        var block = new StringBuilder();
        string? fence = null;

        foreach (var line in body)
        {
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (fence == "aloe")
                    examples.Add(new AloeGuideExample(block.ToString(), string.Empty));
                else if (fence == "text" && examples.Count > 0)
                    examples[^1] = examples[^1] with { Output = block.ToString() };
                fence = fence == null ? line[3..] : null;
                block.Clear();
                continue;
            }
            if (fence == null)
            {
                text.Append(MarkdownLink().Replace(line, "$1").Replace("**", string.Empty)).Append('\n');
                continue;
            }
            block.Append(line).Append('\n');
            if (line.Length > 0)
                text.Append(fence == "text" ? "    -> " : "    ").Append(line);
            text.Append('\n');
        }
        return new AloeGuideSection(name, title, BlankLines().Replace(text.ToString(), "\n\n").Trim('\n') + "\n", examples);
    }


    [GeneratedRegex(@"^## (?<name>\d+)\. (?<title>.+)$")]
    private static partial Regex LessonHeading();

    [GeneratedRegex(@"^## (?<name>[a-z]+): (?<title>.+)$")]
    private static partial Regex TopicHeading();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
