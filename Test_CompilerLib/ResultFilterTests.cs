using Aloe.CommonLib;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0068: Result<T>, Error, filter outputs of pipe<Result<T>>, failure pass-through and filter `on error`.
public sealed class ResultFilterTests
{
    private const string Validate = """
filter Validate {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) {
            if (value < 0) { output.write(Result.Err(Error { code: "value.negative", message: "negative" })); }
            else { output.write(value); }
        }
        output.close();
    }
}
""";

    private const string Report = """
function report(results: pipe<Result<int>>): int {
    foreach (r in results) {
        if (r.IsOk) { print(r.Value); }
        else { print(r.Error.code); print(r.Error.filter); print(r.Error.stage); }
    }
    return 0;
}
""";

    [Test]
    public void OkAndErr_AreCreatedAndInspected()
    {
        var output = Run("""
function main(args: string[]): int {
    let a: Result<int> = Result.Ok(5);
    let b: Result<int> = Result.Err(Error { code: "x.bad", message: "bad" });
    var c = Result.Ok("text");
    print(a.IsOk); print(a.Value);
    print(b.IsOk); print(b.Error.code); print(b.Error.message);
    print(b.Error.filter == ""); print(b.Error.stage); print(b.Error.cause.Message == "");
    print(c.Value);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("true\n5\nfalse\nx.bad\nbad\ntrue\n0\ntrue\ntext\n"));
    }

    [Test]
    public void WrongExtraction_ThrowsInvalidOperationException()
    {
        var output = Run("""
function main(args: string[]): int {
    let a: Result<int> = Result.Ok(5);
    let b: Result<int> = Result.Err(Error { code: "x.bad", message: "bad" });
    try { print(b.Value); } catch (e: InvalidOperationException) { print(e.Message); }
    try { print(a.Error.code); } catch (e: InvalidOperationException) { print(e.Message); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo(
            "Result.Value requires an Ok result; check IsOk first.\nResult.Error requires an Err result; check IsOk first.\n"));
    }

    [Test]
    public void Results_FlowThroughParametersAndReturnValues()
    {
        var output = Run("""
struct Point { field x: int; field y: int; }
enum Mode { Off, On }
function check(value: int): Result<int> {
    if (value < 0) { return Result.Err(Error { code: "check.negative", message: "negative" }); }
    return Result.Ok(value * 2);
}
function show(r: Result<int>): void {
    if (r.IsOk) { print(r.Value); } else { print(r.Error.code); }
}
function main(args: string[]): int {
    show(check(4));
    show(check(-1));
    let p: Result<Point> = Result.Ok(Point { x: 1, y: 2 });
    print(p.Value.y);
    let m: Result<Mode> = Result.Ok(Mode.On);
    print(m.Value == Mode.On);
    let s: Result<byte> = Result.Ok(7);
    print(s.Value);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("8\ncheck.negative\n2\ntrue\n7\n"));
    }

    [Test]
    public void ErrorCause_AcceptsAnExceptionValue()
    {
        var output = Run("""
function main(args: string[]): int {
    var zero = 0;
    try { print(1 / zero); }
    catch (e: ZeroDivisionException) {
        let r: Result<int> = Result.Err(Error { code: "div", message: "failed", cause: e });
        print(r.Error.cause.TypeName);
        print(r.Error.cause.Message == e.Message);
    }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("ZeroDivisionException\ntrue\n"));
    }

    [Test]
    public void FilterOutput_WritesValuesAsOkAndStampsFailures()
    {
        var output = Run(Validate + Report + """
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source | filter(Validate) | results;
    source.write(1); source.write(-2); source.write(3); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("1\nvalue.negative\nValidate\n1\n3\n"));
    }

    [Test]
    public void Failures_PassThroughTheNextFilterInOrderWithTheirOrigin()
    {
        var output = Run(Validate + Report + """
filter Double {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) { output.write(value * 2); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source | filter(Validate) |: Double | results;
    source.write(1); source.write(-2); source.write(3); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("2\nvalue.negative\nValidate\n1\n6\n"));
    }

    [Test]
    public void SameFilterInTwoStages_RecordsEachFailureStage()
    {
        var output = Run(Report + """
filter Scale {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) {
            if (value * 10 > 100) { output.write(Result.Err(Error { code: "too.big", message: "big" })); }
            else { output.write(value * 10); }
        }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Scale |: Scale | results;
    source.write(1); source.write(5); source.write(20); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("100\ntoo.big\nScale\n2\ntoo.big\nScale\n1\n"));
    }

    [Test]
    public void FilterWithResultInput_ReceivesFailuresAndKeepsTheirOrigin()
    {
        var output = Run(Validate + """
filter Audit {
    in: pipe<Result<int>>;
    out: pipe<string>;
    bound(input, output) {
        foreach (r in input) {
            if (r.IsOk) { output.write("ok"); }
            else { output.write(r.Error.code); output.write(r.Error.filter); }
        }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let lines: pipe<string> = pipe<string>.create();
    source | filter(Validate) |: Audit | lines;
    source.write(-1); source.write(2); source.close();
    foreach (line in lines) { print(line); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("value.negative\nValidate\nok\n"));
    }

    [Test]
    public void FailureWrittenOutsideAFilter_HasEmptyOriginAndPassesThroughUnchanged()
    {
        var output = Run(Report + """
filter Keep {
    in: pipe<Result<int>>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (r in input) { output.write(r); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<Result<int>> = pipe<Result<int>>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Keep | results;
    source.write(Result.Err(Error { code: "main.made", message: "m" }));
    source.write(4);
    source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("main.made\n\n0\n4\n"));
    }

    [Test]
    public void BoundTryCatch_ContinuesPerElement()
    {
        var output = Run(Report + """
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) {
            try { output.write(100 / value); }
            catch (e: ZeroDivisionException) {
                output.write(Result.Err(Error { code: "invert.zero", message: "zero", cause: e }));
            }
        }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Invert | results;
    source.write(5); source.write(0); source.write(4); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("20\ninvert.zero\nInvert\n1\n25\n"));
    }

    [Test]
    public void ExceptionLeavingTheBound_UsesTheFirstMatchingOnErrorAndClosesTheOutput()
    {
        var output = Run("""
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) { output.write(100 / value); }
        output.close();
    }
    on error (e: ZeroDivisionException): Error {
        return Error { code: "invert.zero", message: e.Message, cause: e };
    }
    on error (e: Exception): Error {
        return Error { code: "invert.other", message: e.Message };
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Invert | results;
    source.write(5); source.write(0); source.write(4); source.close();
    var count = 0;
    foreach (r in results) {
        count = count + 1;
        if (r.IsOk) { print(r.Value); }
        else { print(r.Error.code); print(r.Error.cause.TypeName); print(r.Error.filter); print(r.Error.stage); }
    }
    print(count);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("20\ninvert.zero\nZeroDivisionException\nInvert\n1\n2\n"));
    }

    [Test]
    public void OnErrorHandlers_AreMatchedInSourceOrder()
    {
        var output = Run(Report + """
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) { output.write(100 / value); }
        output.close();
    }
    on error (e: Exception): Error { return Error { code: "first.general", message: e.Message }; }
    on error (e: ZeroDivisionException): Error { return Error { code: "second.zero", message: e.Message }; }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Invert | results;
    source.write(0); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("first.general\nInvert\n1\n"));
    }

    [TestCase("")]
    [TestCase("on error (e: AgeError): Error { return Error { code: \"age\", message: e.Message }; }")]
    public void UnhandledBoundException_IsConvertedAutomatically(string handler)
    {
        var output = Run("""
exception AgeError { field age: int; }
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) { output.write(100 / value); }
        output.close();
    }
""" + handler + """
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Invert | results;
    source.write(0); source.write(1); source.close();
    var count = 0;
    foreach (r in results) {
        count = count + 1;
        print(r.Error.code); print(r.Error.cause.TypeName); print(r.Error.message == r.Error.cause.Message);
    }
    print(count);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("aloe.filter.exception\nZeroDivisionException\ntrue\n1\n"));
    }

    [Test]
    public void ExceptionInsideOnError_IsConvertedAutomatically()
    {
        var output = Run("""
exception AgeError { field age: int; }
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) { output.write(100 / value); }
        output.close();
    }
    on error (e: Exception): Error {
        if (e.Message != "") { throw AgeError { Message: "inner", age: 1 }; }
        return Error { code: "never", message: e.Message };
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source |: Invert | results;
    source.write(0); source.close();
    foreach (r in results) {
        print(r.Error.code); print(r.Error.message); print(r.Error.cause.TypeName); print(r.Error.filter);
    }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("aloe.filter.exception\ninner\nAgeError\nInvert\n"));
    }

    [Test]
    public void BoundaryFailure_WaitsForRoomInABoundedOutput()
    {
        var output = Run(Report + """
filter Invert {
    in: pipe<int>;
    out: pipe<Result<int>>;
    bound(input, output) {
        foreach (value in input) { output.write(100 / value); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create(1);
    source |: Invert | results;
    source.write(1); source.write(2); source.write(0); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("100\n50\naloe.filter.exception\nInvert\n1\n"));
    }

    [Test]
    public void FilterInANamespace_RecordsItsQualifiedName()
    {
        var output = Run("namespace app.checks;\n" + Validate + Report + """
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    source | filter(Validate) | results;
    source.write(-1); source.close();
    return report(results);
}
""");
        Assert.That(output, Is.EqualTo("value.negative\napp.checks.Validate\n1\n"));
    }

    [Test]
    public void ExistingPlainFilters_KeepWorking()
    {
        var output = Run("""
filter AddOne {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { output.write(value + 1); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<int> = pipe<int>.create();
    source |: AddOne | results;
    source.write(1); source.close();
    foreach (value in results) { print(value); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("2\n"));
    }

    [TestCase("""
function main(args: string[]): int {
    var r = Result.Err(Error { code: "c", message: "m" });
    return 0;
}
""", "Result.Err needs a known Result<T> type")]
    [TestCase("""
function main(args: string[]): int {
    let e: Error = Error { code: "c", message: "m", filter: "f" };
    return 0;
}
""", "Error.filter and Error.stage are set by the VM")]
    [TestCase("""
function main(args: string[]): int {
    let e: Error = Error { code: "c" };
    return 0;
}
""", "Error literals require code and message")]
    [TestCase("""
function main(args: string[]): int {
    var r = Result.Ok(1);
    r.IsOk = false;
    return 0;
}
""", "Result<int>.IsOk is read-only")]
    [TestCase("""
function main(args: string[]): int {
    let e: Error = Error { code: "c", message: "m" };
    e.stage = 2;
    return 0;
}
""", "Error.stage is set by the VM and is read-only")]
    [TestCase("""
function main(args: string[]): int {
    let r: Result<Result<int>> = Result.Ok(Result.Ok(1));
    return 0;
}
""", "Result<T> cannot hold another Result")]
    [TestCase("""
function main(args: string[]): int {
    let p: pipe<Result<int>> = pipe<Result<int>>.create();
    p.write("text");
    return 0;
}
""", "pipe<Result<int>>.write expects int or Result<int>")]
    public void InvalidResultSource_IsRejected(string source, string message)
        => Assert.That(() => new AloeCompiler().Compile(source),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));

    [Test]
    public void PipelineEndingInAPlainPipe_IsRejected()
        => Assert.That(() => new AloeCompiler().Compile(Validate + """
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<int> = pipe<int>.create();
    source | filter(Validate) | results;
    return 0;
}
"""), Throws.TypeOf<AloeCompileException>().With.Message.Contains("Pipeline destination expects pipe<Result<int>>, found pipe<int>"));

    [Test]
    public void ResultStreamIntoAPlainOutputFilter_IsRejected()
        => Assert.That(() => new AloeCompiler().Compile(Validate + """
filter AddOne {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { output.write(value + 1); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let results: pipe<int> = pipe<int>.create();
    source | filter(Validate) |: AddOne | results;
    return 0;
}
"""), Throws.TypeOf<AloeCompileException>().With.Message.Contains("its out must be pipe<Result<U>>"));

    [Test]
    public void StandardFilterOnAResultStream_IsRejected()
        => Assert.That(() => new AloeCompiler().Compile("""
function main(args: string[]): int {
    let source: pipe<Result<string>> = pipe<Result<string>>.create();
    let results: pipe<string> = pipe<string>.create();
    source |: toupper | results;
    return 0;
}
"""), Throws.TypeOf<AloeCompileException>().With.Message.Contains("expects pipe<string>, found pipe<Result<string>>"));

    [Test]
    public void OnErrorWithoutAResultOutput_IsRejected()
        => Assert.That(() => new AloeCompiler().Compile("""
filter AddOne {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { output.write(value + 1); }
        output.close();
    }
    on error (e: Exception): Error { return Error { code: "c", message: e.Message }; }
}
function main(args: string[]): int { return 0; }
"""), Throws.TypeOf<AloeCompileException>().With.Message.Contains("requires an out of pipe<Result<T>>"));

    private static string Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder();
        var gate = new object();
        vm.OutputWriter = line => { lock (gate) output.AppendLine(line); };
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }
}
