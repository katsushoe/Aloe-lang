using Aloe.Repl;
using System.Text;

Console.WriteLine("Aloe REPL (native)");
Console.WriteLine("Type :help for help, :tutorial for the tutorial. Ctrl+D/Ctrl+Z or :quit exits.");
Console.WriteLine();

// Decision 0134: a console whose encoding has no Japanese starts in English.
const string JapaneseSample = "日本語";
var showsJapanese = Console.OutputEncoding.GetString(Console.OutputEncoding.GetBytes(JapaneseSample)) == JapaneseSample;
var session = new AloeReplSession(guideLanguage: showsJapanese ? null : AloeReplGuide.English);
var pending = new StringBuilder();

while (true)
{
    Console.Write(pending.Length == 0 ? "aloe> " : " ...> ");
    var line = Console.ReadLine();
    if (line == null)
        break;

    if (pending.Length == 0 && line.TrimStart().StartsWith(':'))
    {
        var commandResult = session.Submit(line.Trim());
        WriteResult(commandResult);
        if (commandResult.ExitRequested)
            break;
        continue;
    }

    if (pending.Length > 0)
        pending.AppendLine();
    pending.Append(line);

    if (!AloeReplInput.IsComplete(pending.ToString()))
        continue;

    var input = pending.ToString();
    pending.Clear();

    var result = session.Submit(input);
    WriteResult(result);
    if (result.ExitRequested)
        break;
}

static void WriteResult(AloeReplResult result)
{
    // DarkCyan is readable on a dark and on a light background.
    if (result.IsLesson)
        Console.ForegroundColor = ConsoleColor.DarkCyan;
    if (!string.IsNullOrEmpty(result.Output))
        Console.Write(result.Output);
    if (result.IsLesson)
        Console.ResetColor();

    if (!result.Success && !string.IsNullOrEmpty(result.Error))
        Console.Error.WriteLine("error: " + result.Error);
}
