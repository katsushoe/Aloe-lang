using Aloe.Repl;
using System.Text;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0134: the help and the tutorial of the REPL.</summary>
public sealed class AloeReplGuideTests
{
    private static readonly string[] Languages = [AloeReplGuide.English, AloeReplGuide.Japanese];

    private static readonly string Separator = new('=', 60);

    private static IEnumerable<TestCaseData> Sections()
        => from language in Languages
           let guide = AloeReplGuide.For(language)
           from section in guide.Lessons.Concat(guide.Topics)
           select new TestCaseData(section).SetArgDisplayNames(language, section.Name);

    private static AloeReplSession Session(string language = AloeReplGuide.English) => new(null, language);

    private static string Show(AloeReplSession repl, string command)
    {
        var result = repl.Submit(command);
        Assert.That(result.Success, Is.True, result.Error);
        return result.Output;
    }

    [TestCaseSource(nameof(Sections))]
    public void Examples_GiveTheOutputOfTheDocument(AloeGuideSection section)
    {
        var repl = Session();
        foreach (var example in section.Examples)
        {
            var output = new StringBuilder();
            foreach (var input in AloeReplInput.Split(example.Code))
                output.Append(Show(repl, input));
            Assert.That(output.ToString(), Is.EqualTo(example.Output), example.Code);
        }
    }

    [Test]
    public void BothLanguages_HaveTheSameSectionsAndExamples()
    {
        var english = AloeReplGuide.For(AloeReplGuide.English);
        var japanese = AloeReplGuide.For(AloeReplGuide.Japanese);

        Assert.That(english.Lessons, Is.Not.Empty);
        Assert.That(english.Lessons.Select(lesson => lesson.Name), Is.EqualTo(Enumerable.Range(1, english.Lessons.Count).Select(n => $"{n}")));
        Assert.That(english.Topics.Select(topic => topic.Name), Is.Unique);
        Assert.That(english.Lessons.Select(lesson => lesson.Examples), Has.All.Not.Empty);
        foreach (var (first, second) in new[] { (english.Lessons, japanese.Lessons), (english.Topics, japanese.Topics) })
        {
            Assert.That(second.Select(section => section.Name), Is.EqualTo(first.Select(section => section.Name)));
            Assert.That(second.SelectMany(section => section.Examples), Is.EqualTo(first.SelectMany(section => section.Examples)));
        }
    }

    [TestCase("en", "Aloe REPL commands:")]
    [TestCase("ja", "Aloe REPLのコマンド:")]
    public void Help_ListsCommandsAndTopics(string language, string title)
    {
        var output = Show(Session(language), ":help");

        Assert.That(output, Does.StartWith(title));
        foreach (var command in new[] { ":tutorial", ":next", ":try", ":lang", ":history", ":source", ":reset", ":hostgc", ":quit" })
            Assert.That(output, Does.Contain(command));
        foreach (var topic in AloeReplGuide.For(language).Topics)
            Assert.That(output, Does.Contain("  " + topic.Name.PadRight(18) + topic.Title + "\n"));
    }

    [Test]
    public void HelpTopic_ShowsCodeAndOutputWithoutMarkdown()
    {
        var output = Show(Session(), ":help  Strings");

        Assert.That(output, Does.StartWith("Strings and characters\n\n"));
        Assert.That(output, Does.Contain("    \"a\" + \"b\"\n"));
        Assert.That(output, Does.Contain("    -> ab\n"));
        Assert.That(output, Does.Not.Contain("```"));
        Assert.That(Show(Session(), ":help filters"), Does.Not.Contain("]("));
    }

    [Test]
    public void HelpForAnotherWord_NamesTheTopicsThatHaveIt()
    {
        Assert.That(Show(Session(), ":help foreach"), Does.StartWith("'foreach' is explained in: ").And.Contain("loops"));

        var unknown = Session().Submit(":help nosuchword");
        Assert.That(unknown.Success, Is.False);
        Assert.That(unknown.Error, Does.Contain("nosuchword"));
    }

    [Test]
    public void Tutorial_MovesThroughTheLessons()
    {
        var repl = Session();
        var count = AloeReplGuide.For("en").Lessons.Count;

        Assert.That(Show(repl, ":tutorial"), Does.StartWith($"{Separator}\nLesson 1 of {count}: "));
        Assert.That(Show(repl, ":back"), Does.StartWith($"{Separator}\nLesson 1 of"));
        Assert.That(Show(repl, ":next"), Does.StartWith($"{Separator}\nLesson 2 of"));
        Assert.That(Show(repl, ":tutorial"), Does.StartWith($"{Separator}\nLesson 2 of"));
        Assert.That(Show(repl, ":tutorial list"), Does.Contain("*  2. "));
        Assert.That(Show(repl, $":tutorial {count}"), Does.StartWith($"{Separator}\nLesson {count} of"));
        Assert.That(Show(repl, ":next"), Does.StartWith("That was the last lesson."));
        Assert.That(Show(repl, ":back"), Does.StartWith($"{Separator}\nLesson {count - 1} of"));
    }

    [TestCase(":tutorial 0")]
    [TestCase(":tutorial 99")]
    [TestCase(":tutorial x")]
    [TestCase(":try")]
    [TestCase(":lang")]
    [TestCase(":lang fr")]
    [TestCase(":next 2")]
    [TestCase(":help a b")]
    public void InvalidCommand_IsAnErrorAndKeepsTheSession(string command)
    {
        var repl = Session();
        Assert.That(repl.Submit("var x = 1;").Success, Is.True);

        var result = repl.Submit(command);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Is.Not.Empty);
        Assert.That(Show(repl, "x"), Is.EqualTo("1\n"));
    }

    [TestCase("en", "Lesson 1 of ", ":back goes back.")]
    [TestCase("ja", "第1課", ":back で前の課へ進みます。")]
    public void Lesson_IsMarkedAndStandsBetweenSeparators(string language, string first, string last)
    {
        var repl = Session(language);
        foreach (var command in new[] { ":tutorial", ":next", ":back", ":tutorial 1" })
            Assert.That(repl.Submit(command).IsLesson, Is.True, command);

        Assert.That(Show(repl, ":tutorial"), Does.StartWith($"{Separator}\n{first}").And.EndWith($"{last}\n{Separator}\n"));
        foreach (var command in new[] { ":tutorial list", ":try", ":help", ":help loops", ":lang en", "1 + 2" })
        {
            var other = repl.Submit(command);
            Assert.That(other.IsLesson, Is.False, command);
            Assert.That(other.Output, Does.Not.Contain(Separator), command);
        }
    }

    [Test]
    public void Try_RunsTheExamplesWithoutChangingTheSession()
    {
        var repl = Session();
        Assert.That(repl.Submit("var count = 1;").Success, Is.True);
        Show(repl, ":tutorial 2");

        var output = Show(repl, ":try");

        Assert.That(output, Does.StartWith("aloe> var count = 10;\n"));
        Assert.That(output, Does.Contain("aloe> count\n15\n"));
        Assert.That(Show(repl, ":try"), Is.EqualTo(output));
        Assert.That(Show(repl, "count"), Is.EqualTo("1\n"));
        Assert.That(repl.History, Has.Count.EqualTo(1));
    }

    [Test]
    public void Try_WorksWithoutHostCapabilitiesInEveryLesson()
    {
        var repl = new AloeReplSession(new Aloe.RuntimeLib.AloeVmSettings { AllowedHostCapabilities = Aloe.RuntimeLib.AloeHostCapability.None }, "ja");
        foreach (var lesson in AloeReplGuide.For("ja").Lessons)
        {
            Show(repl, ":tutorial " + lesson.Name);
            Show(repl, ":try");
        }
    }

    [Test]
    public void Lang_ChangesTheLanguageAndKeepsTheLesson()
    {
        var repl = Session();
        Show(repl, ":tutorial 3");

        Assert.That(Show(repl, ":lang ja"), Does.Contain("日本語"));
        Assert.That(repl.GuideLanguage, Is.EqualTo("ja"));
        Assert.That(Show(repl, ":tutorial"), Does.StartWith($"{Separator}\n第3課"));
        Show(repl, ":reset");
        Assert.That(repl.GuideLanguage, Is.EqualTo("ja"));
    }

    [Test]
    [SetUICulture("ja-JP")]
    public void DefaultLanguage_FollowsAJapaneseHost() => Assert.That(new AloeReplSession().GuideLanguage, Is.EqualTo("ja"));

    [Test]
    [SetUICulture("fr-FR")]
    public void DefaultLanguage_IsEnglishForOtherHosts() => Assert.That(new AloeReplSession().GuideLanguage, Is.EqualTo("en"));

    [Test]
    public void GuideCommands_WorkInAFaultedSession()
    {
        var repl = Session();
        Assert.That(repl.Submit("print(1 / 0);").Success, Is.False);

        Assert.That(Show(repl, ":help exceptions"), Does.Contain("catch"));
        Show(repl, ":tutorial");
        Show(repl, ":try");
    }
}
