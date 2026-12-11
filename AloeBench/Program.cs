using System.Diagnostics;
using System.Text.Json;
using Aloe.CommonLib;
using Aloe.CompilerLib;
using Aloe.RuntimeLib;

// CR-2026-12-09: VM instruction speed benchmark. Counts the executed instructions of each workload with the
// trace hook, then times runs without tracing and reports the average time per instruction.
// Usage: aloebench [--runs N] [--json <file>] [--mix] [--file <name>=<path.aloe>]... [workload ...]

var runs = 5;
var showMix = false;
var extraWorkloads = new List<Workload>();
string? jsonPath = null;
var selected = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--runs") runs = int.Parse(args[++i]);
    else if (args[i] == "--json") jsonPath = args[++i];
    else if (args[i] == "--mix") showMix = true;
    else if (args[i] == "--file")
    {
        // An extra workload from a source file, e.g. a consumer's frame loop: --file neon=frame.aloe
        var spec = args[++i];
        var separator = spec.IndexOf('=');
        var name = separator > 0 ? spec[..separator] : Path.GetFileNameWithoutExtension(spec);
        var path = separator > 0 ? spec[(separator + 1)..] : spec;
        extraWorkloads.Add(new Workload(name, File.ReadAllText(path)));
        selected.Add(name);
    }
    else selected.Add(args[i]);
}

// The machine may be busy; a higher priority and the best of several runs keep the numbers comparable.
try
{
    Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High;
    Thread.CurrentThread.Priority = ThreadPriority.Highest;
}
catch (Exception) { }

var workloads = Workloads.All.Concat(extraWorkloads).Where(w => selected.Count == 0 || selected.Contains(w.Name)).ToList();
var results = new List<object>();
Console.WriteLine($"{"workload",-12} {"instructions",14} {"best ms",10} {"ns/instr",10}");
foreach (var workload in workloads)
{
    var module = new AloeCompiler().Compile(workload.Source);
    var mix = new Dictionary<string, long>();
    var count = CountInstructions(module, mix);
    if (showMix)
    {
        foreach (var (op, n) in mix.OrderByDescending(p => p.Value).Take(12))
            Console.WriteLine($"  {op,-24} {n * 100.0 / count,5:F1}%");
    }
    var expected = Run(module, trace: false, out _);
    var best = double.MaxValue;
    for (var run = 0; run < runs; run++)
    {
        var output = Run(module, trace: false, out var elapsed);
        if (output != expected) throw new InvalidOperationException($"{workload.Name}: output changed between runs.");
        best = Math.Min(best, elapsed.TotalMilliseconds);
    }
    var nsPerInstruction = best * 1_000_000 / count;
    Console.WriteLine($"{workload.Name,-12} {count,14:N0} {best,10:F1} {nsPerInstruction,10:F1}");
    results.Add(new { workload = workload.Name, instructions = count, bestMilliseconds = Math.Round(best, 2), nanosecondsPerInstruction = Math.Round(nsPerInstruction, 1), output = expected.Trim() });
}

if (jsonPath != null)
{
    var report = new
    {
        date = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
        runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        configuration =
#if DEBUG
            "Debug",
#else
            "Release",
#endif
        runs,
        results,
    };
    File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}
return 0;

static long CountInstructions(Module module, Dictionary<string, long> mix)
{
    long count = 0;
    var vm = CreateVm(module);
    vm.TraceEnabled = true;
    vm.TraceWriter = line =>
    {
        count++;
        // Trace lines look like "IP=0001 OP=LoadLocal O0=... O1=...". Syscalls are split by their id.
        var op = Field(line, "OP=");
        if (op == "Syscall") op += ":" + Field(line, "O0=");
        mix[op] = mix.GetValueOrDefault(op) + 1;
    };
    vm.OutputWriter = _ => { };
    vm.RunFromEntryPoint();
    return count;
}

static string Field(string line, string key)
{
    var start = line.IndexOf(key, StringComparison.Ordinal);
    if (start < 0) return "?";
    start += key.Length;
    var end = line.IndexOf(' ', start);
    return end < 0 ? line[start..] : line[start..end];
}

static string Run(Module module, bool trace, out TimeSpan elapsed)
{
    var vm = CreateVm(module);
    var output = new System.Text.StringBuilder();
    vm.OutputWriter = line => output.AppendLine(line);
    vm.TraceEnabled = trace;
    var watch = Stopwatch.StartNew();
    vm.RunFromEntryPoint();
    elapsed = watch.Elapsed;
    return output.ToString();
}

static AloeVm CreateVm(Module module)
{
    var settings = new AloeVmSettings();
    settings.Logging.FileEnabled = false;
    settings.Logging.ConsoleEnabled = false;
    return new AloeVm(module, settings);
}

internal sealed record Workload(string Name, string Source);

internal static class Workloads
{
    public static readonly Workload[] All =
    [
        // Empty loop: control flow, locals, constants and comparisons.
        new("loop", """
function main(args: string[]): int {
    var i = 0;
    while (i < 300000) { i = i + 1; }
    print(i);
    return 0;
}
"""),
        // Function calls with arguments and return values.
        new("calls", """
function add(a: int, b: int): int { return a + b; }
function main(args: string[]): int {
    var i = 0;
    var sum = 0;
    while (i < 100000) { sum = add(sum, 3); i = i + 1; }
    print(sum);
    return 0;
}
"""),
        // Game-like frames: 128 entities in a list, each frame updates fields through a state machine of ifs.
        new("entities", """
class Entity {
    field x: int = 0;
    field vx: int = 1;
    field state: int = 0;
    field timer: int = 0;
    public method update(): void {
        if (this.state == 0) {
            this.x = this.x + this.vx;
            if (this.x > 100) { this.state = 1; this.timer = 0; }
        } else {
            if (this.state == 1) {
                this.timer = this.timer + 1;
                if (this.timer > 10) { this.state = 2; }
            } else {
                this.x = this.x - this.vx;
                if (this.x < 0) { this.state = 0; }
            }
        }
    }
    public property X: int { get { return this.x; } }
}
function main(args: string[]): int {
    let entities: Entity() = ();
    var i = 0;
    while (i < 128) { entities.Add(new Entity()); i = i + 1; }
    var frame = 0;
    while (frame < 200) {
        foreach (e in entities) { e.update(); }
        frame = frame + 1;
    }
    var total = 0;
    foreach (e in entities) { total = total + e.X; }
    print(total);
    return 0;
}
"""),
        // Generated-code shape: a state machine of large if bodies evaluated every frame; most conditions are false.
        new("bigif", """
function step(state: int): int {
        var x = 0;
        var y = 0;
        if (state == 1) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 2) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 3) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 4) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 5) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 6) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 7) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        if (state == 8) {
            x = x + 1; y = y + x;
            x = x + 2; y = y + x;
            x = x + 3; y = y + x;
            x = x + 4; y = y + x;
            x = x + 5; y = y + x;
            x = x + 6; y = y + x;
            x = x + 7; y = y + x;
            x = x + 8; y = y + x;
            x = x + 9; y = y + x;
            x = x + 10; y = y + x;
            x = x + 11; y = y + x;
            x = x + 12; y = y + x;
            x = x + 13; y = y + x;
            x = x + 14; y = y + x;
            x = x + 15; y = y + x;
            x = x + 16; y = y + x;
            x = x + 17; y = y + x;
            x = x + 18; y = y + x;
            x = x + 19; y = y + x;
            x = x + 20; y = y + x;
            x = x + 21; y = y + x;
            x = x + 22; y = y + x;
            x = x + 23; y = y + x;
            x = x + 24; y = y + x;
            x = x + 25; y = y + x;
            x = x + 26; y = y + x;
            x = x + 27; y = y + x;
            x = x + 28; y = y + x;
            x = x + 29; y = y + x;
            x = x + 30; y = y + x;
            x = x + 31; y = y + x;
            x = x + 32; y = y + x;
            x = x + 33; y = y + x;
            x = x + 34; y = y + x;
            x = x + 35; y = y + x;
            x = x + 36; y = y + x;
            x = x + 37; y = y + x;
            x = x + 38; y = y + x;
            x = x + 39; y = y + x;
            x = x + 40; y = y + x;
        }
        return x + y;
}
function main(args: string[]): int {
    var i = 0;
    var sum = 0;
    while (i < 20000) { sum = sum + step(0); i = i + 1; }
    print(sum);
    return 0;
}
"""),
    ];
}
