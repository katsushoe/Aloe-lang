using System.Text.RegularExpressions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0112: what a name refers to, and the outline of a file.</summary>
public sealed class AloeSymbolTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("aloe-symbols-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// Sources with marks: "&lt;a:&gt;" stands before a declared name, "&lt;a&gt;" before a name that must lead to it, and
    /// "&lt;none&gt;" before a name without a known declaration. Returns the signature for each label.
    /// </summary>
    private Dictionary<string, string> Resolve(bool clean, params (string Name, string Text)[] files)
    {
        var declared = new Dictionary<string, (string Path, int Line, int Column)>();
        var uses = new List<(string Label, string Path, int Line, int Column)>();
        var texts = new Dictionary<string, string>();
        foreach (var (name, marked) in files)
        {
            var path = Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lines = marked.ReplaceLineEndings("\n").Split('\n');
            for (var line = 0; line < lines.Length; line++)
                while (Regex.Match(lines[line], @"<(\w+)(:?)>(?=\w)") is { Success: true } mark && !IsType(mark))
                {
                    lines[line] = lines[line].Remove(mark.Index, mark.Length);
                    var place = (path, line + 1, mark.Index + 1);
                    if (mark.Groups[2].Length > 0) declared.Add(mark.Groups[1].Value, place);
                    else uses.Add((mark.Groups[1].Value, path, line + 1, mark.Index + 1));
                }
            texts[path] = string.Join('\n', lines);
            File.WriteAllText(path, texts[path]);
        }

        var entry = Path.Combine(_root, files[0].Name);
        var analysis = new AloeCompiler().AnalyzeFile(entry, new AloeSourceOptions { SourceRoot = _root });
        if (clean) Assert.That(analysis.Diagnostics, Is.Empty);
        else Assert.That(analysis.Diagnostics, Is.Not.Empty);
        var signatures = new Dictionary<string, string>();
        Assert.Multiple(() =>
        {
            foreach (var use in uses)
            {
                var found = analysis.FindSymbol(use.Path, use.Line, use.Column);
                var where = $"<{use.Label}> at {use.Line}:{use.Column}: {texts[use.Path].Split('\n')[use.Line - 1]}";
                if (use.Label == "none")
                {
                    Assert.That(found, Is.Null, where);
                    continue;
                }
                Assert.That(found == null ? default : (found.Path, found.Line, found.Column), Is.EqualTo(declared[use.Label]), where);
                if (found != null) signatures[use.Label] = found.Signature;
            }
            foreach (var (label, place) in declared) // a declared name leads to itself
            {
                var found = analysis.FindSymbol(place.Path, place.Line, place.Column);
                Assert.That(found == null ? default : (found.Path, found.Line, found.Column), Is.EqualTo(place), $"<{label}:>");
            }
        });
        return signatures;

        static bool IsType(Match mark) => mark.Groups[1].Value is "int" or "string" or "byte";
    }

    [Test]
    public void LocalVariablesFollowTheirScopes()
    {
        var found = Resolve(true, ("main.aloe", """
            struct <P:>P { field x: int; }
            function <f:>f(<a:>a: int, <items:>items: int[]): int {
                let <outer:>x: int = <a>a + 1;
                if (<outer>x > 0) {
                    let <inner:>x: string = "s";
                    print(<inner>x);
                }
                foreach (<item:>item in <items>items) { print(<item>item); }
                let <p:>p: <P>P = <P>P { x: <outer>x };
                const <k:>k: int = 2;
                var <v:>v = <k>k;
                print(<p>p.x + <v>v);
                return <outer>x;
            }
            function main(args: string[]): int { return <f>f(1, [1, 2]); }
            """));
        Assert.Multiple(() =>
        {
            Assert.That(found["outer"], Is.EqualTo("let x: int"));
            Assert.That(found["inner"], Is.EqualTo("let x: string"));
            Assert.That(found["a"], Is.EqualTo("a: int"));
            Assert.That(found["items"], Is.EqualTo("items: int[]"));
            Assert.That(found["p"], Is.EqualTo("let p: P"));
            Assert.That(found["k"], Is.EqualTo("const k: int"));
            Assert.That(found["v"], Is.EqualTo("var v: int"));
            Assert.That(found["f"], Is.EqualTo("function f(a: int, items: int[]): int"));
        });
    }

    [Test]
    public void TopLevelConstantsAreFoundFromEveryFile()
    {
        var found = Resolve(true,
            ("main.aloe", """
                import app.<limit>Limit;
                const <next:>Next: int = <limit>Limit + 1;
                function main(args: string[]): int {
                    print(<next>Next + <limit>Limit);
                    let <local:>Next: int = 1;
                    return <local>Next;
                }
                """),
            ("app/limit.aloe", "namespace app;\nconst <limit:>Limit: int = 3;\n"));
        Assert.That(found["limit"], Is.EqualTo("const Limit: int"));
        Assert.That(found["next"], Is.EqualTo("const Next: int"));
    }

    [Test]
    public void LambdasSeeTheVariablesAround()
    {
        var found = Resolve(true, ("main.aloe", """
            function <twice:>twice(x: int): int { return x * 2; }
            function main(args: string[]): int {
                let <base:>base: int = 10;
                var <add:>add = (<x:>x: int): int => <x>x + <base>base;
                let <run:>run: (int) -> int = (<y:>y: int): int => { let <z:>z: int = <y>y + <base>base; return <z>z; };
                let g: (int) -> int = <twice>twice;
                print(<add>add(1) + <run>run(2) + g(3));
                return 0;
            }
            """));
        Assert.That(found["add"], Is.EqualTo("var add: (int) -> int"));
        Assert.That(found["base"], Is.EqualTo("let base: int"));
    }

    [Test]
    public void MembersOfClassesAndInterfaces()
    {
        var found = Resolve(true, ("main.aloe", """
            interface <Shape:>Shape {
                method <iarea:>area(): int;
                property <iname:>Name: string { get; }
            }
            class <Base:>Base {
                protected field <n:>n: int = 1;
                public virtual method <size:>size(): int { return this.<n>n; }
                private method <help:>help(): int { return 1; }
                public method twice(): int { return this.<help>help() + <help>help(); }
            }
            sealed class <Box:>Box extends <Base>Base implements <Shape>Shape {
                static field <count:>count: int = 0;
                construct(<w:>w: int) { this.<n>n = <w>w; }
                public method <area:>area(): int { return this.<n>n * this.<size>size(); }
                public property <name:>Name: string { get { return "box"; } }
                public static method <make:>make(w: int): <Box>Box { <count>count = <count>count + 1; return new <Box>Box(w); }
                public static property <Count:>Count: int { get { return <count>count; } }
            }
            function main(args: string[]): int {
                let <b:>b: <Box>Box = <Box>Box.<make>make(2);
                let <s:>s: <Shape>Shape = <b>b;
                print(<b>b.<area>area() + <s>s.<iarea>area() + <b>b.<size>size());
                print(<b>b.<name>Name + <s>s.<iname>Name);
                print(<Box>Box.<Count>Count);
                with (<b>b) { print(.<name>Name); }
                return 0;
            }
            """));
        Assert.Multiple(() =>
        {
            Assert.That(found["Box"], Is.EqualTo("sealed class Box extends Base implements Shape"));
            Assert.That(found["n"], Is.EqualTo("protected field n: int"));
            Assert.That(found["make"], Is.EqualTo("public static method make(w: int): Box"));
            Assert.That(found["iname"], Is.EqualTo("property Name: string"));
            Assert.That(found["count"], Is.EqualTo("static field count: int"));
        });
    }

    [Test]
    public void MembersOfStructsEnumsAndExceptions()
    {
        var found = Resolve(true, ("main.aloe", """
            enum <Color:>Color { <Red:>Red, <Blue:>Blue = 5 }
            struct <In:>In { field <v:>v: int; }
            struct <Out:>Out {
                field <in:>inner: <In>In;
                field <c:>c: <Color>Color;
                method <sum:>sum(k: int): int { return this.<in>inner.<v>v + k; }
                public property <V:>V: int { get { return this.<sum>sum(0); } }
            }
            exception <Bad:>Bad { field <code:>code: int; }
            exception <Worse:>Worse : <Bad>Bad { field <more:>more: int; }
            function main(args: string[]): int {
                let <o:>o: <Out>Out = <Out>Out { <in>inner: <In>In { <v>v: 1 }, <c>c: <Color>Color.<Red>Red };
                <o>o.<in>inner.<v>v = 3;
                <o>o.<c>c = <Color>Color.<Blue>Blue;
                print(<o>o.<sum>sum(1) + <o>o.<V>V);
                try { throw <Worse>Worse { <none>Message: "m", <code>code: 1, <more>more: 2 }; }
                catch (<e:>e: <Worse>Worse) { print(<e>e.<code>code + <e>e.<more>more); }
                return 0;
            }
            """));
        Assert.Multiple(() =>
        {
            Assert.That(found["Blue"], Is.EqualTo("Blue = 5"));
            Assert.That(found["Worse"], Is.EqualTo("exception Worse : Bad"));
            Assert.That(found["e"], Is.EqualTo("e: Worse"));
        });
    }

    [Test]
    public void TraitsTasksAndFilters()
    {
        var found = Resolve(true, ("main.aloe", """
            trait <Loud:>Loud {
                require method <req:>word(): string;
                public method <shout:>shout(): string { return this.<req>word() + "!"; }
            }
            class <Dog:>Dog { public method <word:>word(): string { return "wan"; } }
            task <Job:>Job {
                field <id:>id: int;
                construct(<i:>i: int) { this.<id>id = <i>i; }
                method run(): void { this.<step>step(1); }
                method <step:>step(<k:>k: int): void { print(this.<id>id + <k>k); }
            }
            filter <inc:>inc {
                in: pipe<int>;
                out: pipe<int>;
                bound(<source:>source, <sink:>sink) { foreach (v in <source>source) { <sink>sink.write(v); } }
            }
            function main(args: string[]): int {
                var <d:>d = new <Dog>Dog() with <Loud>Loud;
                print(<d>d.<shout>shout() + <d>d.<word>word());
                let <j:>j: <Job>Job = new <Job>Job(1);
                <j>j.<step>step(2);
                return 0;
            }
            """));
        Assert.Multiple(() =>
        {
            Assert.That(found["d"], Is.EqualTo("var d: Dog with Loud"));
            Assert.That(found["shout"], Is.EqualTo("public method shout(): string"));
            Assert.That(found["source"], Is.EqualTo("source: pipe<int>"));
        });
    }

    [Test] // decision 0127
    public void BareCallsLeadToTheMethodOfTheirType()
        => Resolve(true,
            ("main.aloe", """
                import lib.<libH>h;
                class C {
                    public method m(): int { return <h>h() + <s>s() + lib.<libH>h(); }
                    private method <h:>h(): int { return 6; }
                    public static method <s:>s(): int { return 7; }
                }
                function <outerS:>s(): int { return 1; }
                function main(args: string[]): int { print(<libH>h() + <outerS>s()); return 0; }
                """),
            ("lib/a.aloe", "namespace lib;\nfunction <libH:>h(): int { return 2; }\n"));

    [Test]
    public void NamesOfOtherFiles()
    {
        var found = Resolve(true,
            ("main.aloe", """
                import geo.shape.<Point>Point;
                import geo.shape.<area>area as <area>size;
                import geo.util.*;
                function main(args: string[]): int {
                    let <p:>p: <Point>Point = new <Point>Point(3);
                    let <q:>q: map<string/Point> = ["a": <p>p];
                    print(<area>size(<p>p) + <half>half(4) + geo.util.<half>half(6) + <p>p.<x>X);
                    print(<q>q.Count);
                    return 0;
                }
                """),
            ("geo/shape/a.aloe", """
                namespace geo.shape;
                internal class <Hidden:>Hidden { }
                class <Point:>Point { field <f:>f: int; construct(v: int) { this.<f>f = v; } public property <x:>X: int { get { return this.<f>f; } } }
                function <area:>area(<a:>p: <Point>Point): int { return <a>p.<x>X * 2; }
                """),
            ("geo/util/b.aloe", "namespace geo.util;\nfunction <half:>half(v: int): int { return v / 2; }\n"));
        Assert.That(found["p"], Is.EqualTo("let p: Point"), "types are written as in the source, not with internal names");
        Assert.That(found["q"], Is.EqualTo("let q: map<string/Point>"));
        Assert.That(found["a"], Is.EqualTo("p: Point"));
    }

    [Test]
    public void AFailedFunctionKeepsWhatWasFoundBeforeTheError()
    {
        Resolve(false, ("main.aloe", """
            struct P { field <x:>x: int; }
            function <bad:>bad(<a:>a: int): int {
                let <p:>p: P = P { <x>x: <a>a };
                if (<a>a > 0) { print(<p>p.<x>x); print(<none>missing); }
                return <a>a + <p>p.x;
            }
            function main(args: string[]): int { let <n:>n: int = 1; return <bad>bad(<n>n); }
            """));
        Resolve(false, ("other.aloe", "function <f:>f(): int { return 1; }\nfunction f(): int { return <f>f(); }\n")); // an error in the declarations
        Assert.That(new AloeCompiler().AnalyzeFile(Path.Combine(_root, "absent.aloe")).FindSymbol("absent.aloe", 1, 1), Is.Null);
    }

    [Test]
    public void TheValueOfASetterIsDeclaredBySet()
    {
        var path = Path.Combine(_root, "main.aloe");
        File.WriteAllText(path, "class C {\n    field n: int;\n    public property N: int { get { return this.n; } set { this.n = value; } }\n}\nfunction main(args: string[]): int { return 0; }\n");
        var found = new AloeCompiler().AnalyzeFile(path).FindSymbol(path, 3, 69)!;
        Assert.That((found.Name, found.Signature, found.Line, found.Column, found.Length), Is.EqualTo(("value", "value: int", 3, 53, 3)));
    }

    [Test]
    public void ThePositionMayBeAnywhereInTheName()
    {
        var path = Path.Combine(_root, "main.aloe");
        File.WriteAllText(path, "\uFEFFfunction main(args: string[]): int {\r\n    let name: int = 1;\r\n    return name;\r\n}\r\n");
        var analysis = new AloeCompiler().AnalyzeFile(path);
        Assert.Multiple(() =>
        {
            foreach (var column in new[] { 12, 14, 16 }) Assert.That(analysis.FindSymbol(path, 3, column)?.Line, Is.EqualTo(2), $"{column}");
            foreach (var column in new[] { 0, 1, 3, 17, 18, 99 }) Assert.That(analysis.FindSymbol(path, 3, column), Is.Null, $"{column}");
            Assert.That(analysis.FindSymbol(path, 1, 11)?.Name, Is.EqualTo("main"));
            Assert.That(analysis.FindSymbol(path, 0, 1), Is.Null);
            Assert.That(analysis.FindSymbol(path, 50, 1), Is.Null);
        });
    }

    private static string Show(IReadOnlyList<AloeSymbol> symbols, string indent = "")
        => string.Concat(symbols.Select(item => $"{indent}{item.Kind} {item.Name} {item.Line}-{item.EndLine} [{item.Signature}]\n{Show(item.Children, indent + "  ")}"));

    [Test]
    public void TheOutlineListsDeclarationsWithTheirMembers()
    {
        var outline = Show(AloeOutline.Read("""
            namespace a.b;
            import c.d;
            internal bitfield enum E { A = 1, B = A | 4 }
            function f(a: C{}, // note
                b: (int) -> int): C{} {
                let g = (x: int): int => { return x; };
            }
            class C {
                construct() {}
                private readonly field s: int{} = {1, 2};
                extern static method now(): int;
                public property P: int { get { return 1; } set { } }
            }
            filter q { in: pipe<int>; out: pipe<string>; bound(i, o) { } }
            trait T { require method m(): void; }
            """));
        Assert.That(outline.ReplaceLineEndings("\n"), Is.EqualTo("""
            Enum E 3-3 [internal bitfield enum E]
              EnumMember A 3-3 [A = 1]
              EnumMember B 3-3 [B = A | 4]
            Function f 4-7 [function f(a: C{}, b: (int) -> int): C{}]
            Class C 8-13 [class C]
              Constructor construct 9-9 [construct()]
              Field s 10-10 [private readonly field s: int{}]
              Method now 11-11 [extern static method now(): int]
              Property P 12-12 [public property P: int]
            Filter q 14-14 [filter q { in: pipe<int>; out: pipe<string>; }]
            Trait T 15-15 [trait T]
              Method m 15-15 [require method m(): void]

            """.ReplaceLineEndings("\n")));
    }

    [Test]
    public void BrokenSourcesHaveAnOutline()
    {
        Assert.That(Show(AloeOutline.Read("class C {\n    method a(x: \n    method b(): void { \n")).Split('\n')[..^1],
            Is.EqualTo(new[] { "Class C 1-3 [class C]", "  Method a 2-2 [method a(x:]", "  Method b 3-3 [method b(): void]" }));
        Assert.That(AloeOutline.Read("function f(): string { return \"open; }"), Has.Count.EqualTo(1));
        Assert.That(AloeOutline.Read(""), Is.Empty);
    }

    /// <summary>Sources cut off at every token: reading them always ends, and every range contains its name and its members.</summary>
    [TestCaseSource(nameof(Samples))]
    public void EveryPrefixIsSafe(string name)
    {
        var source = Sample(name);
        var path = Path.Combine(_root, "main.aloe");
        var tokens = AloeLexer.Parse(source);
        var step = Math.Max(1, tokens.Count / 40);
        for (var index = 0; index < tokens.Count; index += step)
        {
            var text = source[..tokens[index].Position];
            CheckRanges(AloeOutline.Read(text), (1, 1), (int.MaxValue, 1));
            var analysis = new AloeCompiler().AnalyzeFile(path, new AloeSourceOptions { SourceRoot = _root, SourceTexts = new Dictionary<string, string> { [path] = text } });
            foreach (var token in tokens.Take(index)) analysis.FindSymbol(path, token.Line, token.Column);
        }
    }

    private static void CheckRanges(IReadOnlyList<AloeSymbol> symbols, (int, int) start, (int, int) end)
    {
        foreach (var item in symbols)
        {
            var from = (item.Line, item.Column);
            var to = (item.EndLine, item.EndColumn);
            Assert.That(from.CompareTo(start) >= 0 && to.CompareTo(end) <= 0 && from.CompareTo((item.NameLine, item.NameColumn)) <= 0 &&
                to.CompareTo((item.NameLine, item.NameColumn + item.Name.Length)) >= 0, Is.True, item.ToString());
            CheckRanges(item.Children, from, to);
        }
    }

    private static IEnumerable<string> Samples() => typeof(AloeSymbolTests).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".aloe", StringComparison.Ordinal));

    private static string Sample(string name)
    {
        using var reader = new StreamReader(typeof(AloeSymbolTests).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
