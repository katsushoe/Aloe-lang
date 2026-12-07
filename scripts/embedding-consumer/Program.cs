// Minimal embedding host for scripts/Test-EmbeddingPackages.ps1 (decision 0085): compiles Aloe source with an extern
// static method, loads it with AloeHost, calls update(dt) for several frames and checks that static state is kept,
// that a host exception is caught in Aloe as HostException, and that an Aloe exception reaches the host.
using Aloe.CommonLib;
using Aloe.CompilerLib;
using Aloe.RuntimeLib;

const string source = """
namespace neon;
enum Key { Left, F11 }
class Input {
    extern static method isDown(key: Key): bool;
    extern static method fail(): int;
}
class Game {
    static field frames: int = 0;
    public static method step(): int { frames = frames + 1; return frames; }
}
exception Broken { }
function update(dt: float): int {
    if (Input.isDown(Key.F11)) { return -1; }
    return Game.step();
}
function probe(): string {
    try { var x = Input.fail(); return "no"; } catch (e: HostException) { return e.Message; }
}
function crash(): void { throw Broken { Message: "bad frame" }; }
function main(args: string[]): int { return 7; }
""";

var failures = new List<string>();
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); if (!ok) failures.Add(what); }

var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
var pressed = false;
var registry = new AloeExternRegistry()
    .Register("neon.Input.isDown", (long key) => pressed && key == 1)
    .Register("neon.Input.fail", new Func<long>(() => throw new InvalidOperationException("device is closed")));
var settings = new AloeVmSettings();
settings.Logging.FileEnabled = false;
settings.Logging.ConsoleEnabled = false;
var host = AloeHost.Load(module, settings, registry);

Check(host.InitResult?.AsInt == 7, "main runs once as initialization");
long last = 0;
for (var frame = 0; frame < 120; frame++) last = host.Call("update", AloeValue.FromFloat(1.0 / 60))!.Value.AsInt;
Check(last == 120, "static state is kept across 120 update calls");
pressed = true;
Check(host.Call("update", AloeValue.FromFloat(0.0))?.AsInt == -1, "extern with an enum argument");
Check(host.Call("probe")?.AsString == "System.InvalidOperationException: device is closed", "host exception is caught as HostException");
try { host.Call("crash"); Check(false, "Aloe exception reaches the host"); }
catch (AloeScriptException e) { Check(e.TypeName == "Broken" && e.ScriptMessage == "bad frame", "Aloe exception reaches the host"); }
pressed = false;
Check(host.Call("update", AloeValue.FromFloat(0.0))?.AsInt == 121, "the VM stays usable after a failed call");
Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
return failures.Count == 0 ? 0 : 1;
