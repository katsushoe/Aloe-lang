using Aloe.CommonLib;
using Aloe.CompilerLib;
using Aloe.CompilerLib.Lexer;
using Aloe.RuntimeLib;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;


namespace Aloe.Repl;


public sealed record AloeReplResult(
    bool Success,
    string Output,
    string? Error = null,
    bool ExitRequested = false)
{
    /// <summary>The output is the text of a tutorial lesson. Hosts show it in another color (decision 0134).</summary>
    public bool IsLesson { get; init; }
}


/// <summary>
/// Incremental Aloe REPL session. The current module is recompiled as a whole,
/// while completed main instructions are skipped and the entry locals and VM heap
/// are retained between successful submissions.
/// </summary>
public sealed partial class AloeReplSession
{
    private readonly List<string> _history = new();
    private readonly AloeVmSettings? _vmSettingsOverride;
    private AloeVm? _vm;
    private AloeValue[] _locals = Array.Empty<AloeValue>();
    private int _executedInstructionCount;
    private bool _faulted;

    // One key for each function of the VM's current module; see FunctionKeys.
    private string[] _functionKeys = Array.Empty<string>();
    private int _transientCount;

    // Decision 0126: the history snippets that declare top-level constants. The same text cannot be entered twice.
    private readonly HashSet<string> _topLevelConstants = new(StringComparer.Ordinal);


    public AloeReplSession(AloeVmSettings? vmSettings = null, string? guideLanguage = null)
    {
        _vmSettingsOverride = vmSettings;
        _guide = AloeReplGuide.For(guideLanguage ?? AloeReplGuide.DefaultLanguage);
    }


    public IReadOnlyList<string> History => _history;


    public string CurrentProgramSource => BuildProgram(_history, null);


    public AloeReplResult Submit(string input)
    {
        var source = input?.Trim() ?? string.Empty;
        if (source.Length == 0)
            return new AloeReplResult(true, string.Empty);


        if (source.StartsWith(':'))
            return ExecuteCommand(source);

        if (_faulted)
            return new AloeReplResult(false, string.Empty, "REPL session is faulted after a runtime error; use :reset to start a new session.");


        // A complete program that declares main is executed exactly as entered.
        // It is not added to the interactive snippet history and no synthetic main
        // is wrapped around it. This makes pasted .aloe programs behave naturally
        // in the REPL while preserving the existing interactive session.
        if (ContainsMainFunctionDeclaration(source))
            return SubmitStandaloneProgram(source);


        // The previous input is complete and has run, so nothing can continue it. The compiler would join them.
        var start = AloeReplInput.SkipTrivia(source, 0);
        foreach (var keyword in new[] { "else", "catch", "finally" })
            if (AloeReplInput.WordAt(source, start) == keyword)
                return new AloeReplResult(false, string.Empty,
                    $"{keyword} must be entered together with the statement it belongs to.");


        // Decision 0058: REPL inputs belong to the default namespace; imports are module declarations.
        if (StartsWithKeyword(source, "namespace"))
            return new AloeReplResult(false, string.Empty,
                "REPL inputs belong to the default namespace; a namespace declaration is not allowed here.");


        if (StartsWithKeyword(source, "return"))
        {
            return new AloeReplResult(
                false,
                string.Empty,
                "return is managed by the REPL. Enter an expression or statement instead.");
        }


        return LooksLikeStatement(source)
            ? SubmitStatement(source)
            : SubmitExpression(source);
    }


    public void Reset()
    {
        _history.Clear();
        _topLevelConstants.Clear();
        _vm = null;
        _locals = Array.Empty<AloeValue>();
        _executedInstructionCount = 0;
        _functionKeys = Array.Empty<string>();
        _faulted = false;
    }


    private AloeReplResult SubmitStandaloneProgram(string source)
    {
        try
        {
            // Reuse module-level declarations already entered in this REPL session.
            // This lets a pasted main() call functions or instantiate classes that
            // were defined interactively before the complete program was submitted.
            // Imports go first, the program's own header next, other declarations after it (decision 0058).
            // A program that declares its own namespace runs exactly as entered.
            var separator = Environment.NewLine + Environment.NewLine;
            var moduleDeclarations = StartsWithKeyword(source, "namespace")
                ? Array.Empty<string>()
                : _history.Where(IsAtModuleScope).ToArray();
            var imports = moduleDeclarations.Where(IsImport).ToArray();
            var others = moduleDeclarations.Where(declaration => !IsImport(declaration)).ToArray();
            var program = string.Join(separator, imports.Append(source).Concat(others));

            return new AloeReplResult(true, Run(program));
        }
        catch (Exception ex)
        {
            return new AloeReplResult(false, TakeFailureOutput(), ex.Message);
        }
    }


    // Output written before a runtime error (for example by a decision 0066 error handler) is kept in the failed result.
    private string _failureOutput = string.Empty;

    // Set by RunIncremental when exit() reset the session, so the submitted statement is not added to the history.
    private bool _sessionResetByExit;

    private string TakeFailureOutput()
    {
        var output = _failureOutput;
        _failureOutput = string.Empty;
        return output;
    }


    private AloeReplResult SubmitStatement(string statement)
    {
        try
        {
            var candidateHistory = _history.Concat(new[] { statement }).ToArray();
            if (AloeReplInput.WordAt(statement, AloeReplInput.SkipTrivia(statement, 0)) == "const")
                PlaceConstant(statement, candidateHistory);
            var managedStartBytes = System.GC.GetTotalMemory(false);
            var allocationStart = System.GC.GetTotalAllocatedBytes(false);
            var compileStarted = Stopwatch.GetTimestamp();
            var module = Compile(BuildProgram(candidateHistory, null, out var snippetLines, out var staticPlaces), staticPlaces);
            var compileMs = Stopwatch.GetElapsedTime(compileStarted).TotalMilliseconds;
            var allocationAfterCompile = System.GC.GetTotalAllocatedBytes(false);
            var bodyInstructionCount = GetMainBodyInstructionCount(module);
            var visible = RunIncremental(module, FunctionKeys(module, snippetLines), _executedInstructionCount, saveLocals: true,
                compileMs, allocationStart, allocationAfterCompile, managedStartBytes);
            if (_sessionResetByExit)
            {
                _sessionResetByExit = false;
                return new AloeReplResult(true, visible);
            }
            _history.Add(statement);
            _executedInstructionCount = bodyInstructionCount;


            return new AloeReplResult(true, visible);
        }
        catch (Exception ex)
        {
            return new AloeReplResult(false, TakeFailureOutput(), ex.Message);
        }
    }


    /// <summary>
    /// Decision 0126: a constant that can be declared at the top level is declared there, so that functions, classes and
    /// stage expressions can use it. Any other constant stays a local of main.
    /// </summary>
    private void PlaceConstant(string statement, string[] candidateHistory)
    {
        // It must also be valid among the variables entered so far: the name of a variable cannot be used again.
        CheckCompiles(candidateHistory);
        _topLevelConstants.Add(statement);
        try
        {
            CheckCompiles(candidateHistory);
        }
        catch (Exception)
        {
            _topLevelConstants.Remove(statement);
            // A local constant would hide the top-level constant of the same name from main only.
            var names = ConstantNames(statement);
            if (_topLevelConstants.SelectMany(ConstantNames).Any(names.Contains))
                throw;
        }
    }


    private void CheckCompiles(IEnumerable<string> history, string? transientStatement = null)
        => Compile(BuildProgram(history, transientStatement, out _, out var staticPlaces), staticPlaces);


    private static string[] ConstantNames(string source)
    {
        var tokens = AloeLexer.Parse(source);
        return tokens.Zip(tokens.Skip(1))
            .Where(pair => pair.First is { Kind: TokenKind.Keyword, Lexeme: "const" })
            .Select(pair => pair.Second.Lexeme).ToArray();
    }


    // The line end closes a comment at the end of the expression.
    private static string PrintStatement(string expression) => $"print({expression}\n);";


    private AloeReplResult SubmitExpression(string expression)
    {
        try
        {
            var statement = PrintStatement(expression);
            var managedStartBytes = System.GC.GetTotalMemory(false);
            var allocationStart = System.GC.GetTotalAllocatedBytes(false);
            var compileStarted = Stopwatch.GetTimestamp();
            var module = Compile(BuildProgram(_history, statement, out var snippetLines, out var staticPlaces), staticPlaces);
            var compileMs = Stopwatch.GetElapsedTime(compileStarted).TotalMilliseconds;
            var allocationAfterCompile = System.GC.GetTotalAllocatedBytes(false);
            var fullOutput = RunIncremental(module, FunctionKeys(module, snippetLines), _executedInstructionCount, saveLocals: false,
                compileMs, allocationStart, allocationAfterCompile, managedStartBytes);
            _sessionResetByExit = false;
            return new AloeReplResult(
                true,
                fullOutput);
        }
        catch (Exception ex)
        {
            return new AloeReplResult(false, TakeFailureOutput(), ex.Message);
        }
    }


    private AloeReplResult ExecuteCommand(string command)
    {
        if (ExecuteGuideCommand(command) is { } guideResult)
            return guideResult;

        switch (command)
        {
            case ":reset":
                Reset();
                return new AloeReplResult(true, "Session reset.\n");


            case ":history":
                if (_history.Count == 0)
                    return new AloeReplResult(true, "(empty)\n");


                var history = new StringBuilder();
                for (var i = 0; i < _history.Count; i++)
                    history.Append(i + 1).Append(": ").AppendLine(_history[i]);
                return new AloeReplResult(true, history.ToString());


            case ":source":
                return new AloeReplResult(true, CurrentProgramSource + Environment.NewLine);


            case ":hostgc":
                return RunHostGcDiagnostic();


            case ":quit":
            case ":exit":
                return new AloeReplResult(true, string.Empty, ExitRequested: true);


            default:
                return new AloeReplResult(
                    false,
                    string.Empty,
                    $"Unknown REPL command '{command}'. Type :help for help.");
        }
    }


    private string Run(string source)
    {
        var managedStartBytes = System.GC.GetTotalMemory(false);
        var allocationStart = System.GC.GetTotalAllocatedBytes(false);

        var compileStarted = Stopwatch.GetTimestamp();
        var module = new AloeCompiler().Compile(source);
        var compileMs = Stopwatch.GetElapsedTime(compileStarted).TotalMilliseconds;
        var allocationAfterCompile = System.GC.GetTotalAllocatedBytes(false);

        var vmCreateStarted = Stopwatch.GetTimestamp();
        var output = new StringBuilder();
        var vm = new AloeVm(module)
        {
            // REPL output always uses LF so results are identical on every host OS.
            OutputWriter = line => output.Append(line).Append('\n'),
            // GC.debug uses TraceWriter independently of VM instruction tracing.
            TraceWriter = line => output.Append(line).Append('\n')
        };
        var vmCreateMs = Stopwatch.GetElapsedTime(vmCreateStarted).TotalMilliseconds;
        var allocationAfterVmCreate = System.GC.GetTotalAllocatedBytes(false);

        var runStarted = Stopwatch.GetTimestamp();
        try
        {
            vm.RunFromEntryPoint();
        }
        catch
        {
            _failureOutput = output.ToString();
            throw;
        }
        var runMs = Stopwatch.GetElapsedTime(runStarted).TotalMilliseconds;
        var allocationAfterRun = System.GC.GetTotalAllocatedBytes(false);
        var managedEndBytes = System.GC.GetTotalMemory(false);

        // Decision 0076: the REPL itself keeps running and reports the exit code.
        if (vm.ExitCode is int standaloneExitCode)
            return output.Append($"exit code {standaloneExitCode}").Append('\n').ToString();

        if (vm.ValueStack.Count != 1)
            throw new InvalidOperationException(
                $"REPL main left {vm.ValueStack.Count} values on the VM stack; expected 1 exit code.");

        var exitCode = vm.Pop();
        if (!exitCode.IsInt)
            throw new InvalidOperationException(
                $"REPL main returned {exitCode.Kind}; expected int.");

        // Emit REPL/host allocation diagnostics only when the program itself requested
        // GC diagnostics. This keeps normal interactive output unchanged.
        if (output.ToString().Contains("[PERF] Program end:", StringComparison.Ordinal))
        {
            var compileAllocated = allocationAfterCompile - allocationStart;
            var vmCreateAllocated = allocationAfterVmCreate - allocationAfterCompile;
            var runAllocated = allocationAfterRun - allocationAfterVmCreate;
            var totalAllocated = allocationAfterRun - allocationStart;
            output.Append(
                $"[REPL-PERF] compileMs={compileMs:F3}, vmCreateMs={vmCreateMs:F3}, runMs={runMs:F3}, " +
                $"compileAllocatedBytes={compileAllocated}, vmCreateAllocatedBytes={vmCreateAllocated}, " +
                $"runAllocatedBytes={runAllocated}, totalAllocatedBytes={totalAllocated}, " +
                $"managedStartBytes={managedStartBytes}, managedEndBytes={managedEndBytes}, " +
                $"managedDeltaBytes={managedEndBytes - managedStartBytes}.").Append('\n');
        }

        return output.ToString();
    }


    private string RunIncremental(
        Module module,
        string[] functionKeys,
        int instructionOffset,
        bool saveLocals,
        double compileMs,
        long allocationStart,
        long allocationAfterCompile,
        long managedStartBytes)
    {
        var function = module.Functions[module.EntryPointIndex];
        var bodyLength = GetMainBodyInstructionCount(module);
        if (instructionOffset < 0 || instructionOffset > bodyLength)
            throw new InvalidOperationException("REPL instruction boundary is outside the synthesized main body.");

        var vmCreateStarted = Stopwatch.GetTimestamp();
        if (_vm == null)
            _vm = _vmSettingsOverride == null
                ? new AloeVm(module)
                : new AloeVm(module, _vmSettingsOverride);
        else
            _vm.ReplaceModule(module, _functionKeys.Select(key => Array.IndexOf(functionKeys, key)).ToArray());
        _functionKeys = functionKeys;
        var vmCreateMs = Stopwatch.GetElapsedTime(vmCreateStarted).TotalMilliseconds;

        var locals = new AloeValue[function.LocalCount];
        Array.Copy(_locals, locals, Math.Min(_locals.Length, locals.Length));
        var output = new StringBuilder();
        _vm.OutputWriter = line => output.Append(line).Append('\n');
        _vm.TraceWriter = line => output.Append(line).Append('\n');
        var allocationAfterVmCreate = System.GC.GetTotalAllocatedBytes(false);
        var runStarted = Stopwatch.GetTimestamp();
        try
        {
            _vm.RunFromEntryPoint(function.EntryIp + instructionOffset, locals, preserveRuntimeState: true);

            // Decision 0076: exit() ends this input, reports the code and resets the session like :reset.
            if (_vm.ExitCode is int exitRequested)
            {
                Reset();
                _sessionResetByExit = true;
                return output.Append($"exit code {exitRequested}").Append('\n').Append("Session reset.").Append('\n').ToString();
            }

            if (_vm.ValueStack.Count != 1)
                throw new InvalidOperationException($"REPL main left {_vm.ValueStack.Count} values on the VM stack; expected 1 exit code.");
            var exitCode = _vm.Pop();
            if (!exitCode.IsInt)
                throw new InvalidOperationException($"REPL main returned {exitCode.Kind}; expected int.");
        }
        catch
        {
            _failureOutput = output.ToString();
            _faulted = true;
            _vm = null;
            _locals = Array.Empty<AloeValue>();
            _executedInstructionCount = 0;
            throw;
        }
        var runMs = Stopwatch.GetElapsedTime(runStarted).TotalMilliseconds;
        var allocationAfterRun = System.GC.GetTotalAllocatedBytes(false);
        var managedEndBytes = System.GC.GetTotalMemory(false);

        if (saveLocals)
            _locals = locals;

        if (output.ToString().Contains("[PERF] Program end:", StringComparison.Ordinal))
        {
            var compileAllocated = allocationAfterCompile - allocationStart;
            var vmCreateAllocated = allocationAfterVmCreate - allocationAfterCompile;
            var runAllocated = allocationAfterRun - allocationAfterVmCreate;
            var totalAllocated = allocationAfterRun - allocationStart;
            output.Append(
                $"[REPL-PERF] compileMs={compileMs:F3}, vmCreateMs={vmCreateMs:F3}, runMs={runMs:F3}, " +
                $"compileAllocatedBytes={compileAllocated}, vmCreateAllocatedBytes={vmCreateAllocated}, " +
                $"runAllocatedBytes={runAllocated}, totalAllocatedBytes={totalAllocated}, " +
                $"managedStartBytes={managedStartBytes}, managedEndBytes={managedEndBytes}, " +
                $"managedDeltaBytes={managedEndBytes - managedStartBytes}.").Append('\n');
        }

        return output.ToString();
    }


    private static int GetMainBodyInstructionCount(Module module)
    {
        if ((uint)module.EntryPointIndex >= (uint)module.Functions.Count)
            throw new InvalidOperationException("REPL compiler returned an invalid entry point.");
        var function = module.Functions[module.EntryPointIndex];
        // Lambdas and struct comparisons are compiled after main, so main ends where the next function starts.
        var next = module.EntryPointIndex + 1;
        var end = next < module.Functions.Count ? module.Functions[next].EntryIp : module.Code.Count;
        if (function.EntryIp > end - 2 ||
            module.Code[end - 2].Opcode != Aloe.CommonLib.Constants.EnumOpcode.PushConst ||
            module.Code[end - 1].Opcode != Aloe.CommonLib.Constants.EnumOpcode.Return)
            throw new InvalidOperationException("REPL main does not have the expected synthesized return sequence.");
        return end - function.EntryIp - 2;
    }


    /// <summary>
    /// Names each function so that it can be found again after the program is recompiled with more snippets, which can
    /// change its index. A lambda is named by its position in the snippet that contains it, because its line in the whole
    /// program moves too. Functions with the same name are numbered in source order.
    /// </summary>
    private static string[] FunctionKeys(Module module, IReadOnlyList<(int Line, string Snippet)> snippetLines)
    {
        var seen = new Dictionary<string, int>();
        return module.Functions.Select(function =>
        {
            var name = function.Name;
            if (Regex.Match(name, @"^<lambda (\d+):(\d+)>$") is { Success: true } lambda)
            {
                var line = int.Parse(lambda.Groups[1].Value);
                var start = snippetLines.Last(snippet => snippet.Line <= line);
                name = $"<lambda {start.Snippet}:{line - start.Line}:{lambda.Groups[2].Value}>";
            }
            var number = seen[name] = seen.GetValueOrDefault(name) + 1;
            return $"{name}#{number}";
        }).ToArray();
    }


    private static AloeReplResult RunHostGcDiagnostic()
    {
        var beforeBytes = System.GC.GetTotalMemory(false);
        var gen0Before = System.GC.CollectionCount(0);
        var gen1Before = System.GC.CollectionCount(1);
        var gen2Before = System.GC.CollectionCount(2);
        var started = Stopwatch.GetTimestamp();

        System.GC.Collect();
        System.GC.WaitForPendingFinalizers();
        System.GC.Collect();

        var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var afterBytes = System.GC.GetTotalMemory(false);
        var reclaimedBytes = beforeBytes - afterBytes;
        var output =
            $"[HOST-GC] elapsedMs={elapsedMs:F3}, beforeBytes={beforeBytes}, afterBytes={afterBytes}, " +
            $"reclaimedBytes={reclaimedBytes}, gen0={System.GC.CollectionCount(0) - gen0Before}, " +
            $"gen1={System.GC.CollectionCount(1) - gen1Before}, gen2={System.GC.CollectionCount(2) - gen2Before}.\n";

        return new AloeReplResult(true, output);
    }


    private static Module Compile(string program, IReadOnlyList<(int DeclarationLine, int MainLine)> staticPlaces)
        => new AloeCompiler { StaticInitializationPlaces = staticPlaces }.Compile(program);


    private string BuildProgram(IEnumerable<string> history, string? transientStatement)
        => BuildProgram(history, transientStatement, out _, out _);


    /// <param name="snippetLines">The first line of each snippet in the program, in program order. A snippet of the
    /// history is identified by its number, a transient statement by a name that is never used again.</param>
    /// <param name="staticPlaces">Where main initializes the static state of the classes of each declaration: before the
    /// statements submitted after it, so that main only grows at its end.</param>
    private string BuildProgram(
        IEnumerable<string> history,
        string? transientStatement,
        out List<(int Line, string Snippet)> snippetLines,
        out List<(int DeclarationLine, int MainLine)> staticPlaces)
    {
        var snippets = history.Select((Text, Index) => (Text, Index)).ToArray();
        var sb = new StringBuilder();
        var lines = snippetLines = new List<(int Line, string Snippet)>();

        int NextLine()
        {
            var line = 1;
            for (var i = 0; i < sb.Length; i++)
                if (sb[i] == '\n') line++;
            return line;
        }


        void StartSnippet(string name) => lines.Add((NextLine(), name));


        // Module declarations live at module scope even when they were entered
        // after ordinary REPL statements. Statements remain inside synthesized main.
        // Imports must precede every other declaration (decision 0058).
        var declarations = new List<(int Line, int Index)>();
        foreach (var declaration in snippets.Where(s => IsAtModuleScope(s.Text)).OrderBy(s => IsImport(s.Text) ? 0 : 1))
        {
            declarations.Add((NextLine(), declaration.Index));
            StartSnippet($"{declaration.Index}");
            sb.AppendLine(declaration.Text);
            sb.AppendLine();
        }


        sb.AppendLine("function main(args: string[]): int {");


        var statements = new List<(int Line, int Index)>();
        foreach (var statement in snippets.Where(s => !IsAtModuleScope(s.Text)))
        {
            statements.Add((NextLine(), statement.Index));
            StartSnippet($"{statement.Index}");
            AppendIndented(sb, statement.Text);
        }


        var end = NextLine();
        staticPlaces = declarations.Select(declaration => (declaration.Line, statements
            .Where(statement => statement.Index > declaration.Index)
            .Select(statement => statement.Line)
            .DefaultIfEmpty(end)
            .First())).ToList();


        if (!string.IsNullOrWhiteSpace(transientStatement))
        {
            StartSnippet($"transient {++_transientCount}");
            AppendIndented(sb, transientStatement);
        }


        sb.AppendLine("    return 0;");
        sb.AppendLine("}");
        return sb.ToString();
    }


    private bool IsAtModuleScope(string source) => IsModuleDeclaration(source) || _topLevelConstants.Contains(source);


    private static bool IsModuleDeclaration(string source)
    {
        var start = AloeReplInput.SkipTrivia(source, 0);
        var word = AloeReplInput.WordAt(source, start);
        if (word == "import")
            return true;
        var next = AloeReplInput.SkipTrivia(source, start + word.Length);
        return word switch
        {
            // task, filter and the others are also valid variable names, so a declaration needs its name here.
            "function" or "class" or "struct" or "enum" or "interface" or "trait" or "task" or "exception" or "filter"
                => AloeReplInput.WordAt(source, next).Length > 0,
            "sealed" => AloeReplInput.WordAt(source, next) is "class" or "struct",
            "bitfield" => AloeReplInput.WordAt(source, next) == "enum",
            "internal" => IsModuleDeclaration(source[next..]),
            _ => false
        };
    }


    private static bool IsImport(string source)
        => AloeReplInput.WordAt(source, AloeReplInput.SkipTrivia(source, 0)) == "import";


    private static bool ContainsMainFunctionDeclaration(string source)
    {
        // Keep this lexical check deliberately small: the compiler remains the
        // authority for whether the submitted complete program is valid Aloe.
        for (var i = 0; i < source.Length;)
        {
            if (!char.IsLetter(source[i]) && source[i] != '_')
            {
                i++;
                continue;
            }

            var start = i++;
            while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                i++;

            if (!source.AsSpan(start, i - start).SequenceEqual("function".AsSpan()))
                continue;

            while (i < source.Length && char.IsWhiteSpace(source[i]))
                i++;

            var nameStart = i;
            while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                i++;

            if (source.AsSpan(nameStart, i - nameStart).SequenceEqual("main".AsSpan()))
            {
                while (i < source.Length && char.IsWhiteSpace(source[i]))
                    i++;
                if (i < source.Length && source[i] == '(')
                    return true;
            }
        }

        return false;
    }


    private static void AppendIndented(StringBuilder sb, string text)
    {
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
            sb.Append("    ").AppendLine(line);
    }


    /// <summary>An expression can end with '}' too: P { x: 1 } == P { x: 2 }.</summary>
    private bool IsExpression(string source)
    {
        try
        {
            CheckCompiles(_history, PrintStatement(source));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }


    private bool LooksLikeStatement(string source)
    {
        if (IsModuleDeclaration(source) ||
            StartsWithKeyword(source, "var") ||
            StartsWithKeyword(source, "let") ||
            StartsWithKeyword(source, "if") ||
            StartsWithKeyword(source, "while") ||
            StartsWithKeyword(source, "print"))
            return true;


        List<AloeToken> tokens;
        try
        {
            tokens = AloeLexer.Parse(source);
        }
        catch (AloeLexerException)
        {
            return source.EndsWith(';'); // the compiler reports the error
        }


        // Aloe statements end with ';' or '}'. Comparisons such as x == 1 stay expressions when entered without a
        // trailing semicolon. Braces in a string or inside an expression do not make a statement (decision 0126).
        return tokens.Count < 2 || tokens[^2].Kind switch
        {
            TokenKind.Semicolon => true,
            TokenKind.RBrace => !IsExpression(source),
            _ => false
        };
    }


    private static bool StartsWithKeyword(string source, string keyword)
    {
        if (!source.StartsWith(keyword, StringComparison.Ordinal))
            return false;


        return source.Length == keyword.Length ||
               char.IsWhiteSpace(source[keyword.Length]) ||
               source[keyword.Length] == '(';
    }
}


public static class AloeReplInput
{
    /// <summary>The first position from start that is not white space or a comment.</summary>
    internal static int SkipTrivia(string source, int start)
    {
        while (start < source.Length)
        {
            if (char.IsWhiteSpace(source[start]))
            {
                start++;
                continue;
            }
            var rest = source.AsSpan(start);
            var line = rest.StartsWith("//");
            if (!line && !rest.StartsWith("/*"))
                break;
            var end = line ? source.IndexOf('\n', start) : source.IndexOf("*/", start + 2, StringComparison.Ordinal);
            start = end < 0 ? source.Length : end + (line ? 1 : 2);
        }
        return start;
    }


    /// <summary>The identifier or keyword at the position, or an empty string.</summary>
    internal static string WordAt(string source, int start)
    {
        var end = start;
        while (end < source.Length && (char.IsLetter(source[end]) || source[end] == '_' || end > start && char.IsDigit(source[end])))
            end++;
        return source[start..end];
    }


    /// <summary>Splits lines into inputs as the console does: an input ends with the line that completes it.</summary>
    public static IEnumerable<string> Split(string lines)
    {
        var pending = string.Empty;
        foreach (var line in lines.TrimEnd('\n').Split('\n'))
        {
            pending = pending.Length == 0 ? line : pending + "\n" + line;
            if (!IsComplete(pending))
                continue;
            if (pending.Trim().Length > 0)
                yield return pending;
            pending = string.Empty;
        }
        if (pending.Length > 0)
            yield return pending;
    }


    /// <summary>
    /// Returns false while braces/parentheses/brackets remain open.
    /// String literals, character literals and comments are ignored for balancing purposes.
    /// </summary>
    public static bool IsComplete(string source)
    {
        var braces = 0;
        var parens = 0;
        var brackets = 0;
        var inString = false;
        var escape = false;
        var lineComment = false;
        var inChar = false;


        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];


            if (lineComment)
            {
                if (c == '\n') lineComment = false;
                continue;
            }


            if (inChar)
            {
                // A character literal cannot continue on the next line, so the compiler reports a missing quote.
                if (c == '\\') i++;
                else if (c is '\'' or '\n') inChar = false;
                continue;
            }


            if (inString)
            {
                if (escape)
                {
                    escape = false;
                    continue;
                }


                if (c == '\\')
                {
                    escape = true;
                    continue;
                }


                if (c == '"')
                    inString = false;


                continue;
            }


            if (c == '"')
            {
                inString = true;
                continue;
            }


            if (c == '\'')
            {
                inChar = true;
                continue;
            }


            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) return false;
                i = end + 1;
                continue;
            }


            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                lineComment = true;
                i++;
                continue;
            }


            switch (c)
            {
                case '{': braces++; break;
                case '}': braces--; break;
                case '(': parens++; break;
                case ')': parens--; break;
                case '[': brackets++; break;
                case ']': brackets--; break;
            }
        }


        return !inString && braces <= 0 && parens <= 0 && brackets <= 0;
    }
}
