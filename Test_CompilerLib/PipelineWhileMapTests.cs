using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0077: `|: while (condition)`, `|: map (expression)` and string + string concatenation.
public sealed class PipelineWhileMapTests
{
    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var output = new System.Text.StringBuilder();
        var vm = new AloeVm(module) { OutputWriter = line => output.Append(line).Append('\n') };
        vm.RunFromEntryPoint();
        return output.ToString();
    }

    private static string Pipeline(string inputType, string outputType, string stages, params string[] values)
    {
        var writes = string.Join(" ", values.Select(v => $"source.write({v});"));
        return $$"""
function main(args: string[]): int {
    let source: pipe<{{inputType}}> = pipe<{{inputType}}>.create();
    let result: pipe<{{outputType}}> = pipe<{{outputType}}>.create();
    source {{stages}} | result;
    {{writes}}
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""";
    }

    // ---- string concatenation ----

    [Test]
    public void StringConcatenation_JoinsTwoStrings()
        => Assert.That(Run("""
function label(name: string): string { return "[" + name + "]"; }
function main(args: string[]): int {
    let a: string = "LINE: ";
    print(a + "x");
    print(label("y") + "" + label("z"));
    return 0;
}
"""), Is.EqualTo("LINE: x\n[y][z]\n"));

    [Test]
    public void StringConcatenation_FollowsAdditivePrecedence()
        => Assert.That(Run("""
function main(args: string[]): int {
    print("a" + "b" == "ab");
    print(("x" + "y") + ("z"));
    return 0;
}
"""), Is.EqualTo("true\nxyz\n"));

    [TestCase("\"n=\" + 3")]
    [TestCase("3 + \"n\"")]
    [TestCase("\"c\" + 'd'")]
    [TestCase("\"t\" + true")]
    public void StringPlusOtherType_IsACompileError(string expression)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function main(args: string[]): int {\n    print(" + expression + ");\n    return 0;\n}\n"));
        Assert.That(error!.Message, Does.Contain("concatenates only two string operands"));
    }

    [Test]
    public void StringMinus_IsStillACompileError()
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function main(args: string[]): int {\n    print(\"a\" - \"b\");\n    return 0;\n}\n"));

    // ---- while ----

    [Test]
    public void While_StopsAtTheFirstFalseElementAndDrainsTheRest()
        => Assert.That(Run(Pipeline("string", "string", "|: while (. != \"\")", "\"a\"", "\"b\"", "\"\"", "\"c\"", "\"\"")),
            Is.EqualTo("a\nb\n"));

    [Test]
    public void While_FirstElementFalse_ProducesNothing()
        => Assert.That(Run(Pipeline("int", "int", "|: while (. > 0)", "0", "1", "2")), Is.Empty);

    [Test]
    public void While_AlwaysTrue_PassesEverything()
        => Assert.That(Run(Pipeline("int", "int", "|: while (. < 100)", "1", "2", "3")), Is.EqualTo("1\n2\n3\n"));

    [Test]
    public void While_EmptyInput_ClosesTheOutput()
        => Assert.That(Run(Pipeline("int", "int", "|: while (. > 0)")), Is.Empty);

    [Test]
    public void While_UpstreamWritesAfterTheStopDoNotDeadlock()
    {
        // A bounded source keeps being consumed after the stop.
        var output = Run("""
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create(2);
    let result: pipe<int> = pipe<int>.create();
    source |: while (. < 3) | result;
    var i = 0;
    while (i < 10) { source.write(i); i = i + 1; }
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("0\n1\n2\n"));
    }

    [Test]
    public void While_SupportsArithmeticAndStructFields()
    {
        var output = Run("""
struct Item { field size: int; field name: string; }
function main(args: string[]): int {
    let source: pipe<Item> = pipe<Item>.create();
    let result: pipe<Item> = pipe<Item>.create();
    source |: while (.size * 2 + 1 < 10 and .name != "stop") | result;
    source.write(Item { size: 1, name: "a" });
    source.write(Item { size: 4, name: "b" });
    source.write(Item { size: 5, name: "c" });
    source.write(Item { size: 1, name: "d" });
    source.close();
    foreach (item in result) { print(item.name); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("a\nb\n"));
    }

    [Test]
    public void While_NonBoolCondition_IsACompileError()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Pipeline("int", "int", "|: while (. + 1)")));
        Assert.That(error!.Message, Does.Contain("while stage condition must be bool"));
    }

    // ---- map ----

    [Test]
    public void Map_PrefixesStrings()
        => Assert.That(Run(Pipeline("string", "string", "|: map (\"LINE: \" + .)", "\"a\"", "\"b\"")), Is.EqualTo("LINE: a\nLINE: b\n"));

    [Test]
    public void Map_ChangesTheElementType()
    {
        Assert.That(Run(Pipeline("int", "bool", "|: map (. % 2 == 0)", "1", "2", "3")), Is.EqualTo("false\ntrue\nfalse\n"));
        Assert.That(Run(Pipeline("int", "decimal", "|: map (. * 1.5:d)", "2", "3")), Is.EqualTo("3.0\n4.5\n"));
    }

    [Test]
    public void Map_ArithmeticFollowsTheVmRules()
        => Assert.That(Run(Pipeline("int", "int", "|: map (-(. - 10) / 3 + . % 4)", "1", "7", "-5")),
            Is.EqualTo("4\n4\n4\n"));

    [Test]
    public void Map_UnaryPlusKeepsTheValue()
        => Assert.That(Run(Pipeline("byte", "int", "|: map (+. - -.)", "to_byte(200)", "to_byte(1)")), Is.EqualTo("400\n2\n"));

    [Test]
    public void Map_IntegerOverflowAndZeroDivision_AreRuntimeErrors()
    {
        Assert.Throws<OverflowException>(() => Run(Pipeline("int", "int", "|: map (. * 2)", "2147483647")));
        Assert.Throws<ZeroDivisionException>(() => Run(Pipeline("int", "int", "|: map (10 / .)", "0")));
    }

    [Test]
    public void Map_ReadsStructFields()
    {
        var output = Run("""
struct User { field name: string; field age: int; }
function main(args: string[]): int {
    let source: pipe<User> = pipe<User>.create();
    let names: pipe<string> = pipe<string>.create();
    source |: (.age >= 20) |: map (.name + "!") | names;
    source.write(User { name: "ann", age: 30 });
    source.write(User { name: "bob", age: 10 });
    source.close();
    foreach (name in names) { print(name); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("ann!\n"));
    }

    [Test]
    public void StagesChainWithFiltersAndOtherStages()
        => Assert.That(Run(Pipeline("string", "string",
                "|: while (. != \"end\") |: trim |: (. != \"\") |: map (\"<\" + . + \">\") |: switch (.) : \"<b>\" => drop, default => toupper",
                "\" a \"", "\"\"", "\"b\"", "\"c\"", "\"end\"", "\"d\"")),
            Is.EqualTo("<A>\n<C>\n"));

    [Test]
    public void Map_DestinationTypeMismatch_IsACompileError()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Pipeline("int", "int", "|: map (. == 1)")));
        Assert.That(error!.Message, Does.Contain("expects pipe<bool>"));
    }

    [TestCase("|: map (f(.))", "string")]
    [TestCase("|: map (. + \"x\")", "string")]
    public void Map_UnsupportedExpressions_AreCompileErrors(string stage, string outputType)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function f(v: int): string { return \"\"; }\n" + Pipeline("int", outputType, stage)));

    [Test]
    public void Map_StructResult_IsACompileError()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile("""
struct P { field x: int; }
function main(args: string[]): int {
    let source: pipe<P> = pipe<P>.create();
    let result: pipe<P> = pipe<P>.create();
    source |: map (.) | result;
    return 0;
}
"""));
        Assert.That(error!.Message, Does.Contain("cannot be used directly"));
    }

    [Test]
    public void ReadmeSample_WorksOnAStringPipe()
    {
        var output = Run("""
function main(args: string[]): int {
    let lines: pipe<string> = pipe<string>.create();
    let shown: pipe<string> = pipe<string>.create();
    lines
        |: while (. != "")
        |: map ("LINE: " + .)
        | shown;
    lines.write("first"); lines.write("second"); lines.write(""); lines.write("ignored");
    lines.close();
    foreach (line in shown) { print(line); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("LINE: first\nLINE: second\n"));
    }

    [Test]
    public void ConditionalStage_AcceptsArithmeticConditions()
        => Assert.That(Run(Pipeline("int", "int", "|: (. * 3 > 5)", "1", "2", "3")), Is.EqualTo("2\n3\n"));

    [Test]
    public void DirectWasm_AcceptsStringConcatenation()
        => Assert.DoesNotThrow(() => new AloeCompiler().CompileForWasm(
            "function main(args: string[]): int {\n    let s: string = \"a\" + \"b\";\n    return 0;\n}\n"));
}
