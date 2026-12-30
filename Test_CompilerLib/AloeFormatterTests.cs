using System.Text.RegularExpressions;
using Aloe.CompilerLib.Lexer;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0110: the formatter changes white space only, and gives the same text when it runs again.</summary>
public sealed class AloeFormatterTests
{
    private static string Format(string source)
    {
        var formatted = AloeFormatter.Format(source);
        Assert.That(AloeFormatter.Format(formatted), Is.EqualTo(formatted), "The second run changed the text.");
        return formatted;
    }

    [TestCase("if(a==1&&b!=2){return -1;}", "if (a == 1 && b != 2) { return -1; }")]
    [TestCase("foreach(v in values){print (v);}", "foreach (v in values) { print(v); }")]
    [TestCase("while(not(i<3)or(j>4)){}", "while (not (i < 3) or (j > 4)) {}")]
    [TestCase("a=b-1;a=b - -1;a=- b;a=- 5;a=~ b;", "a = b - 1; a = b - -1; a = -b; a = - 5; a = ~b;")]
    [TestCase("hp-=1;x=1.5:d*2;", "hp -= 1; x = 1.5:d * 2;")]
    [TestCase("let f:(int,string)->bool=(x:int,s:string):bool=>x>1;", "let f: (int, string) -> bool = (x: int, s: string): bool => x > 1;")]
    [TestCase("let f: () -> guarded void=guarded(d:int)=>{this.hp=d;};", "let f: () -> guarded void = guarded (d: int) => { this.hp = d; };")]
    [TestCase("let p:pipe<Result<int>> =pipe<Result<int>> . create( );", "let p: pipe<Result<int>> = pipe<Result<int>>.create();")]
    [TestCase("let m:map<string / int> =[\"key\" :10];", "let m: map<string/int> = [\"key\": 10];")]
    [TestCase("let s:int{}={ 1,2 };let l:int()=(1,2);let a:int[]=[ 1 ];", "let s: int{} = {1, 2}; let l: int() = (1, 2); let a: int[] = [1];")]
    [TestCase("let p=Point{y:2,x:1};", "let p = Point { y: 2, x: 1 };")]
    [TestCase("class C{}class D extends C{}", "class C {} class D extends C {}")]
    [TestCase("function f(a:C{}):C{}{}", "function f(a: C{}): C{}{}")] // "C{}" is a set type: the spaces before "{}" stay as written
    [TestCase("internal const A:int=1;const B:int = -A+2 ;", "internal const A: int = 1; const B: int = -A + 2;")]
    [TestCase("function f(): void { var a=new  int [ 3 ] [ ];Array . fill(a,b) ; }", "function f(): void { var a = new int[3][]; Array.fill(a, b); }")]
    [TestCase("class C extends B {construct( n:int ){super (n,1) ;}}", "class C extends B { construct(n: int) { super(n, 1); } }")]
    [TestCase("class C {field n:int=1;construct( n:int ){this . n=n;}}", "class C { field n: int = 1; construct(n: int) { this.n = n; } }")]
    [TestCase("with(c){.x=.x+1;delete .y;let v:int=unbox .z;}", "with (c) { .x = .x + 1; delete .y; let v: int = unbox .z; }")]
    [TestCase("source|:(.>2)|:while(.<3)|:map(.)|filter( F )|out;", "source |: (. > 2) |: while (. < 3) |: map(.) | filter(F) | out;")]
    [TestCase("source|:switch(.kind):Kind.Raw or _=>drop|out;", "source |: switch (.kind) : Kind.Raw or _ => drop | out;")]
    [TestCase("print(3|>twice|>sub( 1 ));", "print(3 |> twice |> sub(1));")]
    [TestCase("import a.b . *;", "import a.b.*;")]
    [TestCase("var x=value as C ifnot throw;", "var x = value as C ifnot throw;")]
    [TestCase("{let x:int=1;{print(x);}} {}try{}catch(e){}", "{ let x: int = 1; { print(x); } } {} try {} catch (e) {}")]
    [TestCase("f(/* one */1,2/* two */);", "f(/* one */1, 2/* two */);")]
    public void SpacesInALine(string source, string expected) => Assert.That(Format(source), Is.EqualTo(expected + "\n"));

    [Test]
    public void IndentationBlankLinesAndComments()
        => Assert.That(Format("""


            // the player
            class Player
            extends Body
            {

            guarded field hp:int=10;   // points
            field name:string="a  b";  /* kept
               as written */



              public method hit(
            damage:int,
            by:string
            ):void {
            if(damage>0)
            this.hp=this.hp-damage;
            else {
            // nothing
            }
            let total:int=damage
            +1
            +2;
            run((x:int)=>{
            print(x);
            },[
            1,
            2
            ]);

            }
            }
            enum Color {
            Red,
            Green=2
            }
            """.Replace("\r\n", "\n")), Is.EqualTo("""
            // the player
            class Player
                extends Body
            {
                guarded field hp: int = 10;   // points
                field name: string = "a  b"; /* kept
               as written */

                public method hit(
                    damage: int,
                    by: string
                ): void {
                    if (damage > 0)
                        this.hp = this.hp - damage;
                    else {
                        // nothing
                    }
                    let total: int = damage
                        + 1
                        + 2;
                    run((x: int) => {
                        print(x);
                    }, [
                        1,
                        2
                    ]);
                }
            }
            enum Color {
                Red,
                Green = 2
            }

            """.Replace("\r\n", "\n")));

    [Test]
    public void ContinuedStatements()
        => Assert.That(Format("""
            class A extends B
            implements C {
            field n: int;
            }
            function main(args: string[]): int {
            source
            |: (. > 1)
            | out;
            let p: Point = Point {
            x: 1,
            y: 2
            };
            if (a
            and b) {
            print(1);
            }
            return 0;
            }
            """.Replace("\r\n", "\n")), Is.EqualTo("""
            class A extends B
                implements C {
                field n: int;
            }
            function main(args: string[]): int {
                source
                    |: (. > 1)
                    | out;
                let p: Point = Point {
                    x: 1,
                    y: 2
                };
                if (a
                    and b) {
                    print(1);
                }
                return 0;
            }

            """.Replace("\r\n", "\n")));

    [Test]
    public void BomAndLineEndingsStay()
    {
        Assert.That(AloeFormatter.Format("\uFEFFlet a=1;\r\nlet b=2;"), Is.EqualTo("\uFEFFlet a = 1;\r\nlet b = 2;\r\n"));
        Assert.That(AloeFormatter.Format("let a=1; \t\n"), Is.EqualTo("let a = 1;\n"));
        Assert.That(AloeFormatter.Format(" \n\n"), Is.Empty);
        Assert.That(AloeFormatter.Format("// only\r\n/* a\r\nb */"), Is.EqualTo("// only\r\n/* a\r\nb */\r\n"));
    }

    [TestCase("function f(): void {", "line 1, col 20")]
    [TestCase("print(1];", "line 1, col 8")]
    [TestCase("}", "no matching opening bracket")]
    [TestCase("let s = \"a\nb\";", "not closed")]
    [TestCase("let s = \"a\\\"", "not closed")]
    [TestCase("let c = 'ab';", "not closed")]
    [TestCase("let a = 1; /* b", "block comment is not closed")]
    [TestCase("let 名 = 1;", "Unexpected character '名'")]
    public void BrokenSourcesAreRejected(string source, string message)
        => Assert.That(() => AloeFormatter.Format(source), Throws.TypeOf<AloeFormatException>().With.Message.Contains(message));

    /// <summary>The samples and the examples of the language specification.</summary>
    private static IEnumerable<TestCaseData> Sources()
    {
        var assembly = typeof(AloeFormatterTests).Assembly;
        string Read(string name)
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            return reader.ReadToEnd().Replace("\r\n", "\n");
        }
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.EndsWith(".aloe", StringComparison.Ordinal)))
            yield return new TestCaseData(Read(name)).SetName($"Formatter_{name}");
        var index = 0;
        foreach (Match block in Regex.Matches(Read("Documents/Aloe-lang-spec.md"), @"^([ >]*)```\w*\n(.*?)^\1```$", RegexOptions.Singleline | RegexOptions.Multiline))
        {
            var source = Regex.Replace(block.Groups[2].Value, "^" + Regex.Escape(block.Groups[1].Value), "", RegexOptions.Multiline);
            if (!source.Any(c => c is '│' or '↓')) yield return new TestCaseData(source).SetName($"Formatter_SpecExample{index}");
            index++;
        }
    }

    [TestCaseSource(nameof(Sources))]
    public void RealSourcesKeepTheirTokens(string source)
        => Assert.That(Tokens(Format(source)), Is.EqualTo(Tokens(source)));

    private static IEnumerable<(TokenKind, string)> Tokens(string source)
        => AloeLexer.Parse(source).Select(token => (token.Kind, token.Lexeme)).ToArray();
}
