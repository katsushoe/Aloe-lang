using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0111: checking a file for the editor.</summary>
public sealed class AloeCheckTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("aloe-check-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string[] Check(string path, Dictionary<string, string>? texts = null)
        => new AloeCompiler().CheckFile(path, new AloeSourceOptions { SourceRoot = _root, SourceTexts = texts })
            .Select(item => $"{Path.GetRelativePath(_root, item.Path).Replace('\\', '/')}:{item.Line}:{item.Column} {(item.IsWarning ? item.Code + ": " : "")}{item.Message}")
            .ToArray();

    [Test]
    public void EveryFunctionReportsItsFirstError()
    {
        var path = Write("main.aloe", """
            class C {
                public method m(): int { return "x"; }
                public method ok(): int { return 1; }
            }
            function f(): int { let a: int = "x"; let b: int = missing; return a; }
            function g(): void { print(missing); }
            function main(args: string[]): int { let c: C = new C(); return h(); }
            """);
        var found = Check(path);
        Assert.That(found, Has.Length.EqualTo(4), string.Join('\n', found));
        Assert.Multiple(() =>
        {
            Assert.That(found.Select(item => item.Split(' ')[0].Split(':')[1]).Order(), Is.EqualTo(new[] { "2", "5", "6", "7" }));
            Assert.That(found, Has.Some.EqualTo("main.aloe:5:25 Type mismatch: expected Int, found String."));
        });
    }

    [Test]
    public void AFileWithoutMainIsChecked()
    {
        var path = Write("util/a.aloe", "namespace util;\nfunction twice(x: int): int { return x * 2; }\n");
        Assert.That(Check(path), Is.Empty);
        Write("util/a.aloe", "namespace util;\nfunction twice(x: int): int { return \"s\"; }\n");
        Assert.That(Check(path), Has.Length.EqualTo(1).And.Some.StartsWith("util/a.aloe:2:"));
    }

    [Test]
    public void AFileNextToTheMainFileIsChecked()
    {
        var helper = Write("app/helper.aloe", "namespace app;\nfunction twice(x: int): int { return x * 2; }\n");
        var main = Write("app/main.aloe", "namespace app;\nfunction main(args: string[]): int { return twice(1); }\n");
        Assert.That(Check(helper), Is.Empty);
        Assert.That(Check(main), Is.Empty);
        // A build still needs main in its entry file.
        Assert.That(() => new AloeCompiler().CompileFiles(helper, new AloeSourceOptions { SourceRoot = _root }),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains("Only the entry file can declare main."));
    }

    [Test]
    public void UnsavedTextsReplaceFiles()
    {
        var library = Write("util/a.aloe", "namespace util;\nfunction twice(x: int): int { return x * 2; }\n");
        var main = Write("main.aloe", "import util.twice;\nfunction main(args: string[]): int { return twice(1); }\n");
        Assert.That(Check(main), Is.Empty);
        var found = Check(main, new() { [library] = "namespace util;\n\nfunction twice(x: int): int { return \"s\"; }\n" });
        Assert.That(found, Has.Length.EqualTo(1).And.Some.StartsWith("util/a.aloe:3:"));
        Assert.That(Check(main, new() { [main] = "function main(args: string[]): int { return 0; }\n" }), Is.Empty);
    }

    [TestCase("function main(args: string[]): int {\n    if (true) {\n    return 0;\n}\n", "main.aloe:1:36 '{' is not closed.")]
    [TestCase("function main(args: string[]): int {\n    print(\"a);\n    return 0;\n}\n", "main.aloe:2:11 A string or character literal is not closed.")]
    [TestCase("function main(args: string[]): int { return 0; }\n}\n", "main.aloe:2:1 '}' has no matching opening bracket.")]
    [TestCase("import util.nothing;\nfunction main(args: string[]): int { return 0; }\n", "main.aloe:1:8 Namespace 'util' does not exist")]
    public void ErrorsThatStopTheCheck(string source, string expected)
        => Assert.That(Check(Write("main.aloe", source)), Has.Length.EqualTo(1).And.Some.StartsWith(expected));

    [Test]
    public void WarningsHaveAPlace()
    {
        const string source = LockOrderSource;
        var compiler = new AloeCompiler();
        compiler.Compile(source);
        Assert.That(compiler.Warnings, Is.Not.Empty);
        var warning = compiler.Warnings[0];
        var found = new AloeCompiler().CheckFile(Write("main.aloe", source)).Where(item => item.IsWarning).ToArray();
        Assert.That(found, Has.Length.EqualTo(compiler.Warnings.Count));
        Assert.That($"line {found[0].Line}, col {found[0].Column}", Is.EqualTo(warning.Location));
        Assert.That(found[0].Code, Is.EqualTo(warning.Code));
    }

    [Test]
    public void TheSourceRootComesFromTheNamespace()
    {
        string Root(string name, string text) => Path.GetRelativePath(_root, AloeSourceOptions.FindSourceRoot(Path.Combine(_root, name), text));
        Assert.Multiple(() =>
        {
            Assert.That(Root("src/app/util/a.aloe", "// c\nnamespace app.util;"), Is.EqualTo("src"));
            Assert.That(Root("src/a.aloe", "function f(): void {}"), Is.EqualTo("src"));
            Assert.That(Root("src/a.aloe", "namespace app.util;"), Is.EqualTo("src"));
            Assert.That(Root("src/a.aloe", "namespace"), Is.EqualTo("src"));
        });
    }

    private static IEnumerable<TestCaseData> Samples()
        => typeof(AloeCheckTests).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".aloe", StringComparison.Ordinal))
            .Append("(declarations)").Select(name => new TestCaseData(name).SetName($"Check_{name}"));

    private static string Sample(string name)
    {
        if (name == "(declarations)") return Declarations;
        using var reader = new StreamReader(typeof(AloeCheckTests).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    // While the user types, the source is almost always broken. The check must end, and must not fail inside the compiler.
    [TestCaseSource(nameof(Samples))]
    [CancelAfter(900_000)]
    public void UnfinishedSourcesAreChecked(string name, CancellationToken cancellation)
    {
        var source = Sample(name);
        var path = Path.Combine(_root, "main.aloe");
        var internalErrors = new List<string>();
        AloeDiagnostic[] CheckText(string text)
        {
            var check = Task.Run(() => new AloeCompiler().CheckFile(path, new AloeSourceOptions { SourceTexts = new Dictionary<string, string> { [path] = text } }).ToArray(), cancellation);
            Assert.That(check.Wait(TimeSpan.FromSeconds(120)), Is.True, "The check does not end:\n" + text);
            internalErrors.AddRange(check.Result.Where(item => item.Message.StartsWith("Internal", StringComparison.Ordinal)).Select(item => $"{item.Message}\n{text}"));
            return check.Result;
        }
        Assert.That(CheckText(source).Where(item => !item.IsWarning), Is.Empty);
        foreach (var token in AloeLexer.Parse(source).Where(token => token.Kind != TokenKind.EndOfFile))
        {
            CheckText(source[..token.Position]);                                               // typed up to here
            CheckText(source.Remove(token.Position, token.Lexeme.Length));                     // a missing token
        }
        Assert.That(internalErrors, Is.Empty, internalErrors.Count + "\n" + string.Join("\n----\n", internalErrors.Take(5)));
    }

    private const string Declarations = """
        bitfield enum Flags { A, B, High = 1 << 3 }
        struct Point { field x: int; field y: int; }
        interface Named { method name(): string; }
        trait Loud { public method shout(): string { return "!"; } }
        class Base implements Named {
            field n: int = 1;
            construct(n: int) { this.n = n; }
            public method name(): string { return "base"; }
            public property N: int { get { return this.n; } }
        }
        class Item with Loud { static field count: int = 0; }
        filter Invert {
            in: pipe<int>;
            out: pipe<Result<int>>;
            bound(input, output) {
                foreach (value in input) { output.write(100 / value); }
                output.close();
            }
            on error (e: Exception): Error { return Error { code: "x", message: e.Message, cause: e }; }
        }
        task Worker { method run(): void { print("run"); } }
        function pick(flag: bool): int {
            if (flag) { return 1; } else { return 2; }
        }
        function main(args: string[]): int {
            let list: int[] = [1, 2, 3];
            foreach (v in list) { print(v); }
            let f: (int) -> int = (x: int) => x + 1;
            try { print(f(pick(true))); } catch (e: Exception) { print("x"); } finally { print("y"); }
            let p: Point = Point { x: 1, y: 2 };
            let m: map<string/int> = ["a": 1];
            let source: pipe<int> = pipe<int>.create();
            source |: (. > 2) |: map(. * 2) | source;
            while (p.x > 1) { break; }
            return 0;
        }
        """;

    private const string LockOrderSource = """
        class A { field n: int = 0; }
        class B { field n: int = 0; }
        function first(a: A, b: B): void { lock (a) { lock (b) { } } }
        function second(a: A, b: B): void { lock (b) { lock (a) { } } }
        function main(args: string[]): int { return 0; }
        """;
}
