using Aloe.CompilerLib;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0093 (W16 part 3): stages and Result pipes behave the same in the VM and in direct WASM.</summary>
public sealed partial class WasmPipeTests
{
    private static string StagePipeline(string inputType, string outputType, string stages, params string[] values)
        => $$"""
function main(args: string[]): int {
    let source: pipe<{{inputType}}> = pipe<{{inputType}}>.create();
    let result: pipe<{{outputType}}> = pipe<{{outputType}}>.create();
    source {{stages}} | result;
    {{string.Join(" ", values.Select(v => $"source.write({v});"))}}
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""";

    private const string StageStructs = """
enum Kind { Note, Raw, Bin }
struct Item { field kind: Kind; field size: int; field hot: bool; field name: string; }
function main(args: string[]): int {
    let source: pipe<Item> = pipe<Item>.create();
    let kept: pipe<Item> = pipe<Item>.create();
    let names: pipe<string> = pipe<string>.create();
    source |: (.kind == Kind.Note and (.size >= 10 or .hot)) |: while (.size * 2 + 1 < 40 and .name != "stop") |: map (.name + "!") | names;
    source.write(Item { kind: Kind.Note, size: 12, hot: false, name: "a" });
    source.write(Item { kind: Kind.Raw, size: 50, hot: true, name: "b" });
    source.write(Item { kind: Kind.Note, size: 1, hot: true, name: "c" });
    source.write(Item { kind: Kind.Note, size: 1, hot: false, name: "d" });
    source.write(Item { kind: Kind.Note, size: 30, hot: true, name: "e" });
    source.write(Item { kind: Kind.Note, size: 1, hot: true, name: "f" });
    source.close();
    foreach (n in names) { print(n); }
    return 0;
}
""";

    private const string ResultFilters = """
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
    source | filter(Validate) |: Scale |: Scale | results;
    source.write(1); source.write(-2); source.write(5); source.write(20); source.close();
    foreach (r in results) {
        if (r.IsOk) { print(r.Value); }
        else { print(r.Error.code); print(r.Error.message); print(r.Error.filter); print(r.Error.stage); }
    }
    let a: Result<int> = Result.Ok(5);
    let b: Result<int> = Result.Err(Error { code: "x.bad", message: "bad" });
    print(a.IsOk); print(a.Value); print(b.IsOk); print(b.Error.code); print(b.Error.filter == ""); print(b.Error.stage);
    return 0;
}
""";

    private const string ResultValueOfErr = """
function main(args: string[]): int {
    let results: pipe<Result<int>> = pipe<Result<int>>.create();
    results.write(Result.Ok(1));
    results.write(Result.Err(Error { code: "x.bad", message: "bad" }));
    results.close();
    foreach (r in results) { print(r.Value); }
    return 0;
}
""";

    private const string CollectionPipes = """
struct Pt { field x: int; field y: int; }
function main(args: string[]): int {
    let a: pipe<string[]> = pipe<string[]>.create(1);
    let row: string[] = ["a", "bb", "ccc"];
    let empty: string[] = [];
    a.write(row);
    a.close();
    foreach (got in a) { print(got.Length); print(got[2]); }
    let b: pipe<string[]> = pipe<string[]>.create();
    b.write(empty); b.write(row); b.close();
    foreach (got in b) { print(got.Length); }
    let e: pipe<Pt> = pipe<Pt>.create();
    let f: pipe<int> = pipe<int>.create();
    e |: (.x > 1) |: map (.x * 10 + .y) | f;
    e.write(Pt { x: 1, y: 2 }); e.write(Pt { x: 3, y: 4 }); e.write(Pt { x: 5, y: 6 }); e.close();
    foreach (v in f) { print(v); }
    return 0;
}
""";

    private const string TasksWithPipes = """
class Sink {
    field target: pipe<int>;
    construct(target: pipe<int>) { this.target = target; }
    public method put(value: int): void { var t = this.target; t.write(value); }
}
task Feeder {
    field sink: Sink;
    field n: int;
    construct(sink: Sink) { this.sink = sink; this.n = 0; }
    method run(): void {
        this.n = this.n + 1;
        var s = this.sink;
        s.put(this.n * 10);
    }
}
filter double {
    in: pipe<int>;
    out: pipe<int>;
    bound(input, output) {
        foreach (value in input) { output.write(value * 2); }
        output.close();
    }
}
function main(args: string[]): int {
    let source: pipe<int> = pipe<int>.create();
    let result: pipe<int> = pipe<int>.create();
    source |: double | result;
    var f = new Feeder(new Sink(source));
    f.start();
    tick(); tick(); tick();
    source.close();
    foreach (v in result) { print(v); }
    print(f);
    return 0;
}
""";

    private const string BlockingWriteInTick = """
task Pusher {
    method run(): void {
        let p: pipe<int> = pipe<int>.create(1);
        p.write(1);
        print("before");
        p.write(2);
        print("after");
    }
}
function main(args: string[]): int {
    var t = new Pusher();
    t.start();
    tick();
    return 0;
}
""";

    private const string BlockingReadInTick = """
task Drainer {
    method run(): void {
        let p: pipe<int> = pipe<int>.create();
        p.write(1);
        foreach (value in p) { print(value); }
    }
}
function main(args: string[]): int {
    var t = new Drainer();
    t.start();
    tick();
    return 0;
}
""";

    public static IEnumerable<TestCaseData> StageCases()
    {
        yield return new TestCaseData(StagePipeline("string", "string", "|: (. != \"\") => toupper", "\"a\"", "\"\"", "\"b\"")).SetName("WasmStage_ConditionalAction");
        yield return new TestCaseData(StagePipeline("string", "string", "|: (. == \"a\") => toupper elseif (. < \"m\") => drop else => trim", "\"a\"", "\"b\"", "\"z  \"")).SetName("WasmStage_ConditionalElseif");
        yield return new TestCaseData(StagePipeline("string", "string", "|: (. == \"b\" or . == \"c\") => drop", "\"a\"", "\"b\"", "\"c\"", "\"d\"")).SetName("WasmStage_ConditionalOr");
        yield return new TestCaseData("const Limit: int = 1 + 1; const Step: int = 10;\n" + StagePipeline("int", "int", "|: (. > Limit) |: map (. * Step)", "1", "2", "3", "4")).SetName("WasmStage_TopLevelConst");
        yield return new TestCaseData(StagePipeline("int", "int", "|: (not (. > 2))", "1", "2", "3", "4")).SetName("WasmStage_FilterNot");
        yield return new TestCaseData(StagePipeline("string", "string", "|: switch (.) : \"a\" => toupper, \"b\" => drop, default => trim", "\"a\"", "\"b\"", "\" c \"")).SetName("WasmStage_Switch");
        yield return new TestCaseData(StagePipeline("int", "int", "|: switch (.) : 2 => drop, -1 => drop", "1", "2", "-1", "3")).SetName("WasmStage_SwitchInt");
        yield return new TestCaseData(StagePipeline("string", "string", "|: while (. != \"\")", "\"a\"", "\"b\"", "\"\"", "\"c\"")).SetName("WasmStage_WhileString");
        yield return new TestCaseData(StagePipeline("int", "int", "|: while (. < 100)", "1", "2", "3")).SetName("WasmStage_WhileAll");
        yield return new TestCaseData(StagePipeline("string", "string", "|: map (\"LINE: \" + .)", "\"a\"", "\"b\"")).SetName("WasmStage_MapString");
        yield return new TestCaseData(StagePipeline("int", "bool", "|: map (. % 2 == 0)", "1", "2", "3")).SetName("WasmStage_MapBool");
        yield return new TestCaseData(StagePipeline("int", "int", "|: map (-(. - 10) / 3 + . % 4)", "1", "7", "-5")).SetName("WasmStage_MapArithmetic");
        yield return new TestCaseData(StagePipeline("byte", "int", "|: map (+. - -.)", "to_byte(200)", "to_byte(1)")).SetName("WasmStage_MapUnarySigns");
        yield return new TestCaseData(StagePipeline("float", "float", "|: (. > 1.5) |: map (. * 2.0)", "1.0", "2.5", "4.0")).SetName("WasmStage_FloatStages");
        yield return new TestCaseData(StagePipeline("int", "decimal", "|: map (. * 1.5:d)", "2", "3")).SetName("WasmStage_MapDecimal");
        yield return new TestCaseData(StageStructs).SetName("WasmStage_StructFieldsAcrossStages");
        yield return new TestCaseData(ResultFilters).SetName("WasmStage_ResultPipesAndFilters");
        yield return new TestCaseData(CollectionPipes).SetName("WasmStage_CollectionPipes");
        yield return new TestCaseData(TasksWithPipes).SetName("WasmStage_TasksWithPipes");
    }

    [TestCaseSource(nameof(StageCases))]
    public void StagesMatchTheVm(string source) => PipesMatchTheVm(source);

    public static IEnumerable<TestCaseData> StageFailureCases()
    {
        yield return new TestCaseData(StagePipeline("int", "int", "|: map (10 / .)", "2", "0")).SetName("WasmStage_MapDivideByZeroTraps");
        yield return new TestCaseData(StagePipeline("int", "int", "|: map (. * 2)", "1", "2147483647")).SetName("WasmStage_MapOverflowTraps");
        yield return new TestCaseData(ResultValueOfErr).SetName("WasmStage_ResultValueOfErrTraps");
        yield return new TestCaseData(BlockingWriteInTick).SetName("WasmStage_BlockingWriteInTickTraps");
        yield return new TestCaseData(BlockingReadInTick).SetName("WasmStage_BlockingReadInTickTraps");
    }

    [TestCaseSource(nameof(StageFailureCases))]
    public void StageFailuresMatchTheVm(string source) => UncaughtFilterFailureFailsInVmAndTrapsInDirectWasm(source);
}
