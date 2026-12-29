using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0113: the names that fit at the cursor, which is written as "§".</summary>
public sealed class AloeCompletionTests
{
    private const string Types = """
        enum Color { Red, Green }
        interface Named { property Name: string { get; } }
        class Animal implements Named {
            private field secret: int = 1;
            protected field age: int = 2;
            field weight: int = 3;
            static field count: int = 0;
            public property Name: string { get { return "a"; } }
            public method speak(): void { }
            protected method grow(): void { }
            private method hide(): void { }
            public static method create(): Animal { return new Animal(); }
        }
        class Dog extends Animal {
            private method fetch(): int { return 1; }
            public method run(): void { §1 }
        }
        struct Point {
            field x: int;
            field y: int;
            method sum(): int { return this.x + this.y; }
        }
        """;

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("aloe-completion-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private IReadOnlyList<AloeCompletion> Complete(string source)
    {
        source = source.ReplaceLineEndings("\n");
        var cursor = source.IndexOf('§');
        var before = source[..cursor];
        var path = Path.Combine(_root, "main.aloe");
        File.WriteAllText(path, before + source[(cursor + 1)..]);
        return new AloeCompiler().Complete(path, before.Count(c => c == '\n') + 1, cursor - before.LastIndexOf('\n'), new AloeSourceOptions { SourceRoot = _root });
    }

    private string Names(string source) => string.Join(' ', Complete(source).Select(item => item.Name).Order(StringComparer.Ordinal));

    private string InMain(string code) => Names(Types.Replace("§1", "") + "\nfunction main(args: string[]): int {\n" + code + "\n    return 0;\n}\n");

    [Test]
    public void TopLevelConstants_AreOfferedAlsoInAnotherInitializer()
    {
        var item = Complete("const Limit: int = 3;\nconst Broken: int = Limit +;\nfunction main(args: string[]): int { let near: int = 1; print(§); return 0; }")
            .ToLookup(item => item.Name);
        Assert.That(item["Limit"].Single(), Is.EqualTo(new AloeCompletion(AloeCompletionGroup.Declaration, AloeSymbolKind.Constant, "Limit", "const Limit: int")));
        Assert.That(item["near"].Count(), Is.EqualTo(1));
        Assert.That(Names("const Limit: int = 3;\nconst Next: int = §;\n").Split(' '), Does.Contain("Limit"));
        Assert.That(Names("§").Split(' '), Does.Contain("const"));
    }

    [TestCase("let d: Dog = new Dog(); d.§", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); d.§\n    let next: int = 1;", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); d.sp§eak();", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); print(d.§);", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); print(d.§", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); if (d.§) { }", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); if (true) { while (d.§", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); print((d as Animal).§);", "Name speak")]
    [TestCase("let d: Dog = new Dog(); own (d) { d.§ }", "Name run speak weight")]
    [TestCase("let n: Named = new Dog(); print(n.§);", "Name")]
    [TestCase("let d: Dog = new Dog(); with (d) { print(.§); }", "Name run speak")]
    [TestCase("let d: Dog = new Dog(); own (d) { delete .§ }", "Name run speak weight")]
    [TestCase("print(Animal.§);", "create")]
    [TestCase("Animal.create().§", "Name speak")]
    [TestCase("let d: Dog() = (new Dog(), new Dog()); d[0].§", "Name run speak")]
    [TestCase("let c: Color = Color.§;", "Green Red")]
    [TestCase("let p: Point = Point { x: 1, y: 2 }; print(p.§);", "sum x y")]
    [TestCase("let p: Point = Point { §", "x y")]
    [TestCase("let p: Point = Point { x: 1, § };", "x y")]
    [TestCase("let p: Point[] = [Point { x: 1, y: 2 }]; print(p[0].§);", "sum x y")]
    [TestCase("let p: Point[] = [Point { x: 1, y: 2 }]; print(p.§);", "Length")]
    [TestCase("let l: int() = (1, 2); l.§", "Add Length RemoveAt")]
    [TestCase("let s: int{} = {1, 2}; s.§", "Add Clear Contains Count ExceptWith IntersectWith Remove UnionWith")]
    [TestCase("let m: map<string/int> = [\"a\": 1]; m.§", "ContainsKey Count Remove Set")]
    [TestCase("let p = pipe<int>.§", "create")]
    [TestCase("let p: pipe<int> = pipe<int>.create(); p.§", "close write")]
    [TestCase("let b: Integer = new Integer(1); print(b.§);", "ToInt")]
    [TestCase("print(Integer.§);", "Parse")]
    [TestCase("print(Decimal.§(\"1\"));", "Parse")]
    [TestCase("print(String.§);", "")]
    [TestCase("try { print(1); } catch (e: Exception) { print(e.§); }", "Message TypeName")]
    [TestCase("GC.§", "debug finish require")]
    [TestCase("Array.§", "fill")]
    [TestCase("let s: string = \"a\"; print(s.§);", "")]
    [TestCase("print(missing.§);", "")]
    [TestCase("// d.§", "")]
    [TestCase("print(\"d.§\");", "")]
    [TestCase("let §", "")]
    [TestCase("foreach (§", "")]
    [TestCase("print(1§);", "")]
    public void MembersFollowTheRulesOfTheCompiler(string code, string expected)
        => Assert.That(InMain(code), Is.EqualTo(expected));

    [Test]
    public void ThisHasTheMembersOfTheObject()
    {
        Assert.That(Names(Types.Replace("§1", "this.§")), Is.EqualTo("Name age fetch grow run speak weight"));
        Assert.That(Names(Types.Replace("§1", "").Replace("return this.x", "return this.§x")), Is.EqualTo("sum x y"));
        Assert.That(Names("struct P { field a: int; construct(v: int) { this.§ } }"), Is.EqualTo("a"));
        Assert.That(Names("class C { field a: int = 1; construct() { this.§a = 2; } }"), Is.EqualTo("a"));
    }

    [Test]
    public void NamesAreThoseInScope()
    {
        const string source = """
            function helper(v: int): int { let inner: int = v; return inner; }
            function main(args: string[]): int {
                let first: int = 1;
                if (true) { let hidden: int = 2; print(hidden); }
                foreach (item in [1, 2]) { §print(item); }
                let later: int = 3;
                return later;
            }
            """;
        var found = Complete(source).ToDictionary(item => item.Name);
        Assert.That(found.Keys, Is.SupersetOf(new[] { "first", "item", "helper", "print", "int", "while", "readLine", "ALOE_VERSION", "ArgumentException" }));
        Assert.That(found.Keys.Intersect(["hidden", "later", "inner", "v", "main", "class"]), Is.Empty);
        Assert.That(found["first"], Is.EqualTo(new AloeCompletion(AloeCompletionGroup.Local, AloeSymbolKind.Variable, "first", "first: int")));
        Assert.That(found["helper"].Signature, Is.EqualTo("function helper(v: int): int"));
        Assert.That(found["while"].Group, Is.EqualTo(AloeCompletionGroup.Keyword));
    }

    [Test]
    public void CodeOfATypeOffersItsOwnMembers()
    {
        var names = Complete(Types.Replace("§1", "§")).Select(item => item.Name).ToList();
        Assert.That(names, Is.SupersetOf(new[] { "fetch", "grow", "speak", "this", "Dog", "Color" }));
        Assert.That(names.Intersect(["hide", "count", "secret", "weight", "create"]), Is.Empty);
        names = Complete(Types.Replace("§1", "").Replace("return new Animal()", "return §new Animal()")).Select(item => item.Name).ToList();
        Assert.That(names, Does.Contain("count"));
        Assert.That(names, Does.Not.Contain("speak"));
    }

    [TestCase("§", "function", "while")]
    [TestCase("class A { § }", "method", "while")]
    [TestCase("class A { public § }", "property", "while")]
    [TestCase("class A { } class B extends § { }", "A", "helper")]
    [TestCase("class A { } function f(a: §): void { }", "A", "while")]
    [TestCase("class A { } function f(): § { }", "A", "while")]
    [TestCase("class A { } function f(): void { let a: A = new § }", "A", "f")]
    [TestCase("function f(p: pipe<int>, q: pipe<int>): void { p |: §", "sort", "class")]
    [TestCase("enum E { A, B = § }", "A", "while")]
    public void ThePlaceDecidesWhatIsOffered(string source, string offered, string other)
    {
        var names = Complete(source).Select(item => item.Name).ToList();
        Assert.That(names, Does.Contain(offered));
        Assert.That(names, Does.Not.Contain(other));
    }

    [TestCase("function §")]
    [TestCase("function f(§")]
    [TestCase("function f(a: int, §")]
    [TestCase("class A { construct(§")]
    [TestCase("enum E { A, § }")]
    [TestCase("import app.§")]
    public void NewNamesAreNotCompleted(string source) => Assert.That(Names(source), Is.Empty);

    [Test]
    public void ImportedNamesAreOffered()
    {
        Directory.CreateDirectory(Path.Combine(_root, "app", "util"));
        File.WriteAllText(Path.Combine(_root, "app", "util", "a.aloe"),
            "namespace app.util;\nclass Tool { public method use(): void { } }\nfunction assist(): void { }\nfunction unused(): void { }\n");
        const string source = "import app.util.Tool;\nimport app.util.assist as help;\nfunction main(args: string[]): int { let t: Tool = new Tool(); §return 0; }\n";
        var found = Complete(source).ToDictionary(item => item.Name);
        Assert.That(found.Keys, Is.SupersetOf(new[] { "Tool", "help", "t" }));
        Assert.That(found.Keys.Intersect(["unused", "assist", "app_util_Tool"]), Is.Empty);
        Assert.That(found["Tool"], Is.EqualTo(new AloeCompletion(AloeCompletionGroup.Declaration, AloeSymbolKind.Class, "Tool", "class Tool", "app.util")));
        Assert.That(Names(source.Replace("§", "t.§;")), Is.EqualTo("use"));
        Assert.That(Complete(source.Replace("util.Tool;", "util.*;")).Select(item => item.Name), Does.Contain("unused"));
        Assert.That(Names("import aloe.log.*;\nfunction main(args: string[]): int { print(LogLevel.§); return 0; }"), Is.EqualTo("All Debug Error Fatal Info None Trace Warn"));
    }

    [Test]
    public void ErrorsElsewhereDoNotMatter()
    {
        const string source = "function bad(): int { return missing; }\nfunction main(args: string[]): int { let p: int[] = [1]; print(p.§); return other; }\n";
        Assert.That(Names(source), Is.EqualTo("Length"));
        // An error in a declaration: the names of the file remain.
        var names = Complete("class A extends Missing { }\nfunction f(): void { § }").Select(item => item.Name).ToList();
        Assert.That(names, Is.SupersetOf(new[] { "A", "f", "let" }));
    }

    /// <summary>Every member of the samples is offered where it is used, and no position of a cut source fails.</summary>
    [Test]
    public void SamplesOfferTheMembersThatTheyUse()
    {
        var folder = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (folder != null && !Directory.Exists(Path.Combine(folder.FullName, "AloeSample"))) folder = folder.Parent;
        if (folder == null) folder = SourceFolder();
        var files = Directory.GetFiles(Path.Combine(folder.FullName, "AloeSample"), "*.aloe");
        Assert.That(files, Is.Not.Empty);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var tokens = AloeLexer.Parse(text);
            for (var index = 1; index < tokens.Count; index++)
            {
                if (tokens[index].Kind != TokenKind.Identifier || tokens[index - 1].Kind != TokenKind.Dot) continue;
                Assert.That(new AloeCompiler().Complete(file, tokens[index].Line, tokens[index].Column).Select(item => item.Name),
                    Does.Contain(tokens[index].Lexeme), $"{file}:{tokens[index].Line}");
            }
            for (var length = 0; length < text.Length; length += 37)
            {
                var cut = text[..length];
                var options = new AloeSourceOptions { SourceTexts = new Dictionary<string, string> { [file] = cut } };
                Assert.DoesNotThrow(() => new AloeCompiler().Complete(file, cut.Count(c => c == '\n') + 1, cut.Length - cut.LastIndexOf('\n'), options), $"{file}: {length}");
            }
        }
    }

    private static DirectoryInfo SourceFolder([System.Runtime.CompilerServices.CallerFilePath] string path = "") => new FileInfo(path).Directory!.Parent!;
}
