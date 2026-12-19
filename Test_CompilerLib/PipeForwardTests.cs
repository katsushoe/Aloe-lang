using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0095: x |> f(a) means f(x, a) and x |> f means f(x).
public sealed class PipeForwardTests
{
    private const string Functions = """
function twice(x: int): int { return x * 2; }
function add(a: int, b: int): int { return a + b; }
function sub(a: int, b: int): int { return a - b; }
function label(n: int, prefix: string, suffix: string): string { if (n == 5) { return prefix + "five" + suffix; } return prefix + "other" + suffix; }
function seen(n: int): int { print("seen"); print(n); return n; }
function size(s: string): int { if (s == "hello") { return 5; } return 0; }
function none(): int { return 1; }
function shout(s: string): void { print(s + "!"); }
struct P { field x: int; field y: int; }
function sumP(p: P): int { return p.x + p.y; }
class Acc {
    field total: int = 0;
    public method addAll(n: int): int { this.total = n |> plus(1) |> plus(2); return this.total; }
    private method plus(n: int, k: int): int { return n + k; }
}
""";

    private static List<string> Run(string body)
    {
        var source = Functions + "\nfunction main(args: string[]): int {\n" + body + "\n    return 0;\n}\n";
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile(source)) { OutputWriter = output.Add };
        vm.RunFromEntryPoint();
        Assert.That(vm.Pop().AsInt, Is.Zero);
        return output;
    }

    [TestCase("print(21 |> twice);", "42", TestName = "PipeForward_WithoutParentheses")]
    [TestCase("print(21 |> twice());", "42", TestName = "PipeForward_EmptyParentheses")]
    [TestCase("print(10 |> sub(3));", "7", TestName = "PipeForward_ValueIsTheFirstArgument")]
    [TestCase("print(5 |> label(\"<\", \">\"));", "<five>", TestName = "PipeForward_SeveralArguments")]
    [TestCase("print(3 |> twice |> add(1) |> twice);", "14", TestName = "PipeForward_ChainIsLeftAssociative")]
    [TestCase("print(1 + 2 * 3 |> twice);", "14", TestName = "PipeForward_LowestPrecedence")]
    [TestCase("print(2 > 1 and true |> not_used_bool);", "yes", TestName = "PipeForward_AfterLogicalOperators")]
    [TestCase("let f: (int) -> int = (x: int) => x + 100; print(1 |> f); let g: (int, int) -> int = sub; print(9 |> g(4));", "101|5", TestName = "PipeForward_FunctionValues")]
    [TestCase("print(\"hello\" |> size |> twice);", "10", TestName = "PipeForward_ChangesTheType")]
    [TestCase("print(P { x: 2, y: 5 } |> sumP);", "7", TestName = "PipeForward_StructValue")]
    [TestCase("let a: Acc = new Acc(); print(a.addAll(10));", "13", TestName = "PipeForward_SameClassMethod")]
    [TestCase("let r: int = 4 |> twice; print(r); var v = 4 |> add(1); print(v);", "8|5", TestName = "PipeForward_InitializerAndInference")]
    [TestCase("print(add(1, 2 |> twice) |> twice);", "10", TestName = "PipeForward_InsideArguments")]
    public void PipeForwardMatchesTheRewrittenCall(string body, string expected)
    {
        var source = body.Replace("not_used_bool", "yesNo");
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile(Functions + "function yesNo(b: bool): string { if (b) { return \"yes\"; } return \"no\"; }\nfunction main(args: string[]): int {\n" + source + "\n    return 0;\n}\n")) { OutputWriter = output.Add };
        vm.RunFromEntryPoint();
        Assert.That(string.Join("|", output), Is.EqualTo(expected));
    }

    [Test]
    public void TheLeftSideIsEvaluatedOnceAndFirst()
        => Assert.That(Run("print(seen(1) |> add(seen(2)) |> sub(seen(3)));"),
            Is.EqualTo(new[] { "seen", "1", "seen", "2", "seen", "3", "0" }));

    [Test]
    public void TheSameAsTheWrittenOutCall()
        => Assert.That(Run("print(seen(5) |> label(\"[\", \"]\")); print(label(seen(5), \"[\", \"]\"));"),
            Is.EqualTo(new[] { "seen", "5", "[five]", "seen", "5", "[five]" }));

    [TestCase("print(1 |> none);", "takes no arguments", TestName = "PipeForward_NoParameters")]
    [TestCase("print(1 |> add(2, 3));", "received too many arguments", TestName = "PipeForward_TooManyArguments")]
    [TestCase("print(1 |> label(\"a\"));", "expects 3 arguments", TestName = "PipeForward_TooFewArguments")]
    [TestCase("print(\"x\" |> twice);", "", TestName = "PipeForward_WrongType")]
    [TestCase("print(1 |> missing);", "Unknown function", TestName = "PipeForward_UnknownFunction")]
    [TestCase("print(1 |> print);", "", TestName = "PipeForward_BuiltinIsRejected")]
    [TestCase("let a: Acc = new Acc(); print(1 |> a.addAll);", "must be a function name", TestName = "PipeForward_MemberIsRejected")]
    [TestCase("print(1 |> (x: int) => x);", "must be a function name", TestName = "PipeForward_LambdaIsRejected")]
    [TestCase("let n: int = 1; print(2 |> n);", "", TestName = "PipeForward_NonFunctionLocal")]
    [TestCase("print(\"s\" |> shout);", "cannot be used as a value", TestName = "PipeForward_VoidFunctionAsValue")]
    public void RejectedPipeForward(string body, string message)
    {
        var source = Functions + "\nfunction main(args: string[]): int {\n" + body + "\n    return 0;\n}\n";
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!;
        Assert.That(error.Message, Does.Contain(message));
    }

    [Test]
    public void ExistingBitwiseOrAndPipesAreUnchanged()
        => Assert.That(Run("print(5 | 2); print((5 | 2) > 6);"), Is.EqualTo(new[] { "7", "true" }));
}
