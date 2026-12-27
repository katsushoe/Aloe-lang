using Aloe.CommonLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0121: top-level const, in the VM and direct WASM.</summary>
public sealed partial class WasmPrintTests
{
    private const string TopLevelConstants = """
const Last: int = First * 2 + 1;
const First: int = 10;
const Ratio: float = 1.5;
const Price: decimal = 2.50:d;
const Greeting: string = "a" + Suffix;
const Suffix: string = "!";
const Letter: char = 'c';
const Small: byte = 200;
const Sum: byte = First + 5;
const Enabled: bool = not false and (Last > First or 1 / 0 == 1);
enum Kind { A, B }
interface Shape { method area(): int; }
class Square implements Shape { public method area(): int { return First; } }
class Counter {
    field First: int = First + 1;
    static field total: int = First * 3;
    public property Value: int { get { return this.First; } }
    public static property Total: int { get { return total + First; } }
}
struct Point { field First: int; field y: int; }
function shadow(First: int): int { return First; }

""";

    [TestCase("print(First); print(Last); print(Small); print(Sum); print(Enabled);", "10|21|200|15|true", TestName = "TopConst_IntByteBool")]
    [TestCase("print(Ratio); print(Price); print(Greeting); print(Letter);", "1.5|2.50|a!|c", TestName = "TopConst_OtherTypes")]
    [TestCase("let b: byte = First; print(b); var x = First; x = x + 1; print(x);", "10|11", TestName = "TopConst_InitializesVariables")]
    [TestCase("print(shadow(5)); let First: int = First + 1; print(First); { let First: int = 9; print(First); }", "5|11|9", TestName = "TopConst_LocalHides")]
    [TestCase("print(new Counter().Value); print(Counter.Total);", "11|40", TestName = "TopConst_FieldInitializers")]
    [TestCase("let p: Point = Point { First: First, y: Last }; print(p.First + p.y);", "31", TestName = "TopConst_StructLiteral")]
    [TestCase("let m: map<int/int> = [First: Last]; print(m[10]);", "21", TestName = "TopConst_MapKey")]
    [TestCase("let f: (int) -> int = (x: int) => x * First; print(f(4));", "40", TestName = "TopConst_Lambda")]
    [TestCase("let i: int = 0; while (Enabled) { i = i + 1; if (i == First) { break; } } print(i);", "10", TestName = "TopConst_LoopCondition")]
    [TestCase("let o: object = new Square(); if (First < 0 or o is Shape) { print(1); }", "1", TestName = "TopConst_InterfaceTest")]
    public void TopLevelConstantsMatchVm(string body, string expected)
        => AssertVmAndWasm(TopLevelConstants + "function main(args: string[]): int { " + body + " return 0; }", expected);

    // The compiler computes the same value as the VM does for the same expression.
    [TestCase("int", "-7 / 2")]
    [TestCase("int", "-7 % 3")]
    [TestCase("int", "- 2147483648 % -1")]
    [TestCase("int", "(5 & 6 | 8 ^ 1) + (1 << 4) - (-9 >> 1) + ~2")]
    [TestCase("float", "1.0 / 3.0 * 3 - 0.1")]
    [TestCase("float", "-7.5 % 2")]
    [TestCase("float", "-0.0")]
    [TestCase("decimal", "1:d / 3 + 0.10:d")]
    [TestCase("decimal", "7.5:d % 2")]
    [TestCase("string", "\"a\" + \"\\n\" + \"b\"")]
    [TestCase("bool", "1.5 < 2 and 2:d >= 2 and 'a' < 'b' and \"x\" != \"y\"")]
    [TestCase("bool", "true and false or not (1 == 2 and true)")]
    [TestCase("bool", "0.0 == -0.0")]
    public void TopLevelConstant_EqualsTheRunTimeValue(string type, string expression)
    {
        var body = $"const C: {type} = {expression}; function main(args: string[]): int {{ let v: {type} = {expression}; print(C); print(v); print(C == v); return 0; }}";
        var vm = QuietVm(new AloeCompiler().Compile(body));
        var output = new List<string>();
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output[0], Is.EqualTo(output[1]));
        Assert.That(output[2], Is.EqualTo("true"));
    }

    // Stages take a constant as the literal of its value, so the compiled programs are equal.
    [TestCase("int", "1 + 2", "3", "|: (. >= X) |: map (. * X + 1)")]
    [TestCase("int", "2", "2", "|: switch (.) : X => drop, 5 => drop")]
    [TestCase("int", "-4", "-4", "|: while (. != X)")]
    [TestCase("float", "1.0 / 4", "0.25", "|: (. < X)")]
    [TestCase("decimal", "2.50:d", "2.50:d", "|: map (. - X)")]
    [TestCase("string", "\"a\" + \"b\"", "\"ab\"", "|: map (. + X)")]
    [TestCase("char", "'c'", "'c'", "|: (. == X)")]
    [TestCase("bool", "not true", "false", "|: (. == X)")]
    public void TopLevelConstant_InAStageIsItsLiteral(string type, string value, string literal, string stages)
    {
        string Source(string declaration, string stage) => $"{declaration} function main(args: string[]): int {{ let a: pipe<{type}> = pipe<{type}>.create(); " +
            $"let b: pipe<{type}> = pipe<{type}>.create(); a {stage} | b; return 0; }}";
        var constant = AloeBcCodec.Write(new AloeCompiler().Compile(Source($"const X: {type} = {value};", stages)));
        Assert.That(constant, Is.EqualTo(AloeBcCodec.Write(new AloeCompiler().Compile(Source("", stages.Replace("X", literal))))));
    }

    // A stage has no byte literals: a byte const is an int there.
    [Test]
    public void TopLevelByteConstant_ComparesWithIntElements()
    {
        static string Source(string declaration, string value) => $"{declaration} function main(args: string[]): int {{ let a: pipe<int> = pipe<int>.create(); " +
            $"let b: pipe<int> = pipe<int>.create(); a |: (. < {value}) | b; return 0; }}";
        Assert.That(AloeBcCodec.Write(new AloeCompiler().Compile(Source("const X: byte = 7;", "X"))),
            Is.EqualTo(AloeBcCodec.Write(new AloeCompiler().Compile(Source("", "7")))));
    }

    [TestCase("const A: int = B; const B: int = A + 1;", "", "depends on the const itself")]
    [TestCase("const A: int = 1 / 0;", "", "fails: Division by zero")]
    [TestCase("const A: int = 2147483647 + 1;", "", "initializer of const 'A' fails")]
    [TestCase("const A: int = 1 << 32;", "", "Shift count")]
    [TestCase("const A: byte = 256;", "", "between 0 and 255")]
    [TestCase("function f(): int { return 1; } const A: int = f();", "", "must be known at compile time")]
    [TestCase("const A: string = ALOE_OS;", "", "known only when the program runs")]
    [TestCase("const A: int = 1.5;", "", "Type mismatch")]
    [TestCase("const A: int[] = [1];", "", "A top-level const supports")]
    [TestCase("const A = 1;", "", "Expected Colon")]
    [TestCase("const A: int;", "", "needs an initializer")]
    [TestCase("const A: int = 1", "", "Expected ';'")]
    [TestCase("const A: int = 1; const A: int = 2;", "", "already declared")]
    [TestCase("const A: int = 1; function A(): void { }", "", "already declared")]
    [TestCase("class A { } const A: int = 1;", "", "already declared")]
    [TestCase("const ALOE_X: int = 1;", "", "reserved for standard constants")]
    [TestCase("const A: int = 1;", "A = 2;", "top-level const")]
    [TestCase("const A: int = 1;", "var b = 2; swap(A, b);", "top-level const")]
    [TestCase("let a: int = 1;", "", "Only top-level")]
    public void TopLevelConstants_Reject(string declarations, string body, string message)
    {
        var source = declarations + "\nfunction main(args: string[]): int { " + body + " return 0; }";
        Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!.Message, Does.Contain(message));
        Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileForWasm(source));
    }
}
