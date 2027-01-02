using System.Globalization;
using System.Text;


namespace Aloe.Repl;


// Decision 0134: the commands :help, :tutorial, :next, :back, :try and :lang.
public sealed partial class AloeReplSession
{
    private static readonly string LessonSeparator = new string('=', 60) + "\n";

    private AloeReplGuide _guide;
    private int _lesson = -1;


    /// <summary>The language of the help and the tutorial: "en" or "ja".</summary>
    public string GuideLanguage => _guide.Language;


    private string Say(string english, string japanese) => _guide.Language == AloeReplGuide.Japanese ? japanese : english;


    // Null when the command is not one of the guide.
    private AloeReplResult? ExecuteGuideCommand(string command)
    {
        var words = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 2)
            return null;
        var argument = words.Length == 2 ? words[1] : null;
        return (words[0], argument) switch
        {
            (":help", null) => new AloeReplResult(true, HelpOverview()),
            (":help", _) => ShowTopic(argument!),
            (":tutorial", null) => ShowLesson(Math.Max(_lesson, 0)),
            (":tutorial", "list") => new AloeReplResult(true, LessonList()),
            (":tutorial", _) => ShowLesson(argument!),
            (":next", null) => ShowLesson(_lesson + 1),
            (":back", null) => ShowLesson(Math.Max(_lesson - 1, 0)),
            (":try", null) => TryLesson(),
            (":lang", _) => SetLanguage(argument),
            _ => null
        };
    }


    private string HelpOverview()
    {
        var text = new StringBuilder();
        text.Append(Say("Aloe REPL commands:\n", "Aloe REPLのコマンド:\n"));
        foreach (var (name, english, japanese) in Commands)
            text.Append("  ").Append(name.PadRight(18)).Append(Say(english, japanese)).Append('\n');

        text.Append(Say("\nHelp topics (:help <topic>):\n", "\nヘルプの項目（:help <項目>）:\n"));
        foreach (var topic in _guide.Topics)
            text.Append("  ").Append(topic.Name.PadRight(18)).Append(topic.Title).Append('\n');

        return text.Append(Say(
            "\nPaste a complete program with function main(...) to run it as it is.\n",
            "\nfunction main(...) を持つプログラム全体を貼り付けると、そのまま実行します。\n")).ToString();
    }


    private static readonly (string Name, string English, string Japanese)[] Commands =
    [
        (":help [topic]", "show this help or one topic", "このヘルプ、または項目の説明を表示"),
        (":tutorial", "start or show the tutorial", "チュートリアルを開始、または今の課を表示"),
        (":tutorial list", "list the lessons", "課の一覧を表示"),
        (":tutorial <n>", "go to lesson n", "第n課へ移動"),
        (":next, :back", "go to the next or the previous lesson", "次の課、前の課へ移動"),
        (":try", "run the examples of the lesson; your session does not change", "課の例を実行（入力中のセッションは変わりません）"),
        (":lang <en|ja>", "set the language of the help and the tutorial", "ヘルプとチュートリアルの言語を変更"),
        (":history", "show the inputs that the session keeps", "セッションに残っている入力を表示"),
        (":source", "show the program made from the inputs", "入力から作られたプログラムを表示"),
        (":reset", "clear the session", "セッションを初期化"),
        (":hostgc", "run the .NET GC and show managed memory", ".NETのGCを実行し、メモリ量を表示"),
        (":quit, :exit", "exit the console REPL", "コンソール版のREPLを終了")
    ];


    private AloeReplResult ShowTopic(string name)
    {
        if (_guide.FindTopic(name) is { } topic)
            return new AloeReplResult(true, $"{topic.Title}\n\n{topic.Text}");

        var found = _guide.TopicsWith(name);
        return found.Count > 0
            ? new AloeReplResult(true, Say($"'{name}' is explained in: ", $"「{name}」の説明がある項目: ") + string.Join(", ", found) + "\n")
            : new AloeReplResult(false, string.Empty,
                Say($"No help for '{name}'. Type :help for the topics.", $"「{name}」のヘルプはありません。:help で項目を確認してください。"));
    }


    private string LessonList()
    {
        var text = new StringBuilder();
        for (var i = 0; i < _guide.Lessons.Count; i++)
            text.Append(i == _lesson ? "* " : "  ").Append(_guide.Lessons[i].Name.PadLeft(2)).Append(". ").Append(_guide.Lessons[i].Title).Append('\n');
        return text.Append(Say("\n:tutorial <n> goes to a lesson.\n", "\n:tutorial <番号> でその課へ移動します。\n")).ToString();
    }


    private AloeReplResult ShowLesson(string number)
        => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= _guide.Lessons.Count
            ? ShowLesson(value - 1)
            : new AloeReplResult(false, string.Empty, Say(
                $"The lessons are 1 to {_guide.Lessons.Count}. Type :tutorial list for the list.",
                $"課は1から{_guide.Lessons.Count}までです。:tutorial list で一覧を表示します。"));


    private AloeReplResult ShowLesson(int index)
    {
        if (index >= _guide.Lessons.Count)
            return new AloeReplResult(true, Say(
                "That was the last lesson. :help <topic> explains each feature.\n",
                "最後の課まで終わりました。各機能の説明は :help <項目> で読めます。\n"));

        _lesson = index;
        var lesson = _guide.Lessons[index];
        return new AloeReplResult(true,
            LessonSeparator +
            Say($"Lesson {lesson.Name} of {_guide.Lessons.Count}: ", $"第{lesson.Name}課（全{_guide.Lessons.Count}課）: ") +
            $"{lesson.Title}\n\n{lesson.Text}\n" +
            Say("Lines with -> are the output. :try runs the examples, :next goes on, :back goes back.\n",
                "-> の行は出力です。:try で例を実行、:next で次の課、:back で前の課へ進みます。\n") +
            LessonSeparator)
        {
            IsLesson = true
        };
    }


    // The examples run in a session of their own, line by line as in the console.
    private AloeReplResult TryLesson()
    {
        if (_lesson < 0)
            return new AloeReplResult(false, string.Empty, Say("Start the tutorial with :tutorial first.", "先に :tutorial でチュートリアルを開始してください。"));

        var session = new AloeReplSession(_vmSettingsOverride, _guide.Language);
        var text = new StringBuilder();
        foreach (var example in _guide.Lessons[_lesson].Examples)
        {
            foreach (var input in AloeReplInput.Split(example.Code))
            {
                text.Append("aloe> ").Append(input.Replace("\n", "\n ...> ")).Append('\n');
                var result = session.Submit(input);
                text.Append(result.Output);
                if (!result.Success)
                    return new AloeReplResult(false, text.ToString(), result.Error);
            }
        }
        return new AloeReplResult(true, text.ToString());
    }


    private AloeReplResult SetLanguage(string? language)
    {
        if (language is not (AloeReplGuide.English or AloeReplGuide.Japanese))
            return new AloeReplResult(false, string.Empty, Say("Type :lang en or :lang ja.", ":lang en または :lang ja と入力してください。"));
        _guide = AloeReplGuide.For(language);
        return new AloeReplResult(true, Say("The help and the tutorial are in English.\n", "ヘルプとチュートリアルを日本語で表示します。\n"));
    }
}
