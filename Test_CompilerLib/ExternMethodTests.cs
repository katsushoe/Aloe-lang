using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0085: extern static methods implemented by the host, the load-time check and the AloeHost embedding API.
public sealed class ExternMethodTests
{
    public enum Key { Left, Right, F11 }

    private const string InputLibrary = """
namespace neon;
enum Key { Left, Right, F11 }
class Input {
    extern static method isDown(key: Key): bool;
    extern static method mouseX(): float;
    extern static method scale(value: int, factor: float): int;
    extern static method greet(name: string): string;
    extern static method beep(): void;
    public static method doubled(value: int): int { return value * 2; }
}
""";

    private readonly List<string> _hostLog = new();

    private AloeExternRegistry Registry() => new AloeExternRegistry()
        .Register("neon.Input.isDown", (Key key) => key == Key.F11)
        .Register("neon.Input.mouseX", () => 12.5)
        .Register("neon.Input.scale", (long value, double factor) => (long)(value * factor))
        .Register("neon.Input.greet", (string name) => "hi " + name)
        .Register("neon.Input.beep", () => _hostLog.Add("beep"));

    [Test]
    public void ExternMethods_CallTheRegisteredImplementations_WithConvertedValues()
    {
        var output = Run(InputLibrary + """
function main(args: string[]): int {
    print(Input.isDown(Key.F11));
    print(Input.isDown(Key.Left));
    print(Input.mouseX());
    print(Input.scale(4, 2.5));
    print(Input.greet("aloe"));
    Input.beep();
    print(Input.doubled(21));
    return 0;
}
""", Registry());
        Assert.That(output, Is.EqualTo("true\nfalse\n12.5\n10\nhi aloe\n42\n"));
        Assert.That(_hostLog, Is.EqualTo(new[] { "beep" }));
    }

    [Test]
    public void HostExceptions_AreCaughtByAloeTryCatch()
    {
        var registry = new AloeExternRegistry().Register("fail.Device.read", (long port) =>
            port == 0 ? throw new InvalidOperationException("device is closed") : port);
        var output = Run("""
namespace fail;
class Device { extern static method read(port: int): int; }
function main(args: string[]): int {
    print(Device.read(5));
    try { print(Device.read(0)); }
    catch (e: HostException) { print(e.TypeName); print(e.Message); }
    return 0;
}
""", registry);
        Assert.That(output, Is.EqualTo("5\nHostException\nSystem.InvalidOperationException: device is closed\n"));
    }

    [Test]
    public void ClassesWithoutNamespace_BindByClassAndMethodName()
    {
        var output = Run("""
class Clock { extern static method now(): int; }
function main(args: string[]): int { print(Clock.now()); return 0; }
""", new AloeExternRegistry().Register("Clock.now", () => 7L));
        Assert.That(output, Is.EqualTo("7\n"));
    }

    [Test]
    public void UnregisteredExterns_StopLoadingAndListEveryMissingName()
    {
        var module = Compile(InputLibrary + "function main(args: string[]): int { print(Input.isDown(Key.F11)); print(Input.mouseX()); return 0; }");
        var error = Assert.Throws<Aloe.CommonLib.Exceptions.VmException>(() => new AloeVm(module, Settings()));
        Assert.That(error!.Message, Does.Contain("not registered by the host: neon.Input.isDown, neon.Input.mouseX"));

        var partial = new AloeExternRegistry().Register("neon.Input.isDown", (Key key) => true);
        error = Assert.Throws<Aloe.CommonLib.Exceptions.VmException>(() => new AloeVm(module, Settings(), partial));
        Assert.That(error!.Message, Does.Contain("not registered by the host: neon.Input.mouseX"));
        Assert.That(error.Message, Does.Not.Contain("isDown"));
    }

    [Test]
    public void ExternsTheProgramDoesNotCall_AreNotRequired()
    {
        var output = Run(InputLibrary + "function main(args: string[]): int { print(Input.doubled(2)); return 0; }", null);
        Assert.That(output, Is.EqualTo("4\n"));
    }

    [TestCase("(long a, long b) => a", "takes 1 argument(s) in Aloe but the registered implementation takes 2")]
    [TestCase("(string a) => a.Length", "parameter 1 of 'C.f' is int in Aloe but String")]
    [TestCase("(long a) => a.ToString()", "returns int in Aloe but String")]
    public void MismatchedImplementations_StopLoading(string kind, string message)
    {
        Delegate implementation = kind switch
        {
            "(long a, long b) => a" => (long a, long b) => a,
            "(string a) => a.Length" => (string a) => a.Length,
            _ => (long a) => a.ToString(),
        };
        var module = Compile("class C { extern static method f(a: int): int; }\nfunction main(args: string[]): int { print(C.f(1)); return 0; }");
        var error = Assert.Throws<Aloe.CommonLib.Exceptions.VmException>(() =>
            new AloeVm(module, Settings(), new AloeExternRegistry().Register("C.f", implementation)));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void UnsupportedClrTypes_AreRejectedWhenRegistering()
        => Assert.Throws<ArgumentException>(() => new AloeExternRegistry().Register("C.f", (decimal a) => a));

    [TestCase("class C { extern method f(): int; }", "extern can be used only on static methods")]
    [TestCase("class C { extern static async method f(): void; }", "async cannot be combined with extern")]
    [TestCase("class C { private extern static method f(): int; }", "extern static methods are public")]
    [TestCase("class C { extern static method f(): int { return 1; } }", "has no body")]
    [TestCase("class C { extern static method f(a: decimal): int; }", "support int, float, bool, string and enum values")]
    [TestCase("class C { extern static method f(): byte; }", "return int, float, bool, string, enum or void")]
    [TestCase("class C { extern static field x: int = 0; }", "extern can be used only on static methods")]
    [TestCase("class C { extern static property P: int { get { return 1; } } }", "extern can be used only on static methods")]
    [TestCase("class C { extern static method f(): int; extern static method f(): int; }", "already declared")]
    public void InvalidExternDeclarations_AreCompileErrors(string declarations, string message)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            declarations + "\nfunction main(args: string[]): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain(message));
    }

    [Test]
    public void Extern_IsAReservedWord()
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function main(args: string[]): int { var extern = 1; return 0; }"));

    [Test]
    public void DirectWasm_RejectsExternMethods()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileForWasm(
            "class C { extern static method f(): int; }\nfunction main(): int { return 0; }"));
        Assert.That(error!.Message, Does.Contain("unsupported by direct WASM"));
    }

    [Test]
    public void ModuleListsItsExterns_AndSurvivesAloeBcRoundTrip()
    {
        var module = Compile(InputLibrary + "function main(args: string[]): int { print(Input.scale(1, 1.0)); Input.beep(); return 0; }");
        Assert.That(AloeVm.GetExternMethods(module), Is.EqualTo(new[] { ("neon.Input.scale", "if:i"), ("neon.Input.beep", ":v") }));
    }

    [Test]
    public void ExternsInPackageRootNamespaces_BindByTheirNamespace()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-externs-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "pkg", "neon", "input"));
            Directory.CreateDirectory(Path.Combine(root, "src"));
            File.WriteAllText(Path.Combine(root, "pkg", "neon", "input", "keys.aloe"),
                "namespace neon.input;\nclass Keys { extern static method pressed(code: int): bool; }\n");
            var entry = Path.Combine(root, "src", "main.aloe");
            File.WriteAllText(entry, "import neon.input.Keys;\nfunction main(args: string[]): int { print(Keys.pressed(3)); return 0; }\n");
            var module = AloeBcCodec.Read(new AloeCompiler().CompileFilesToAloeBc(entry, new AloeSourceOptions { PackageRoots = [Path.Combine(root, "pkg")] }));
            Assert.That(AloeVm.GetExternMethods(module).Select(x => x.Name), Is.EqualTo(new[] { "neon.input.Keys.pressed" }));
            Assert.That(RunModule(module, new AloeExternRegistry().Register("neon.input.Keys.pressed", (long code) => code == 3)),
                Is.EqualTo("true\n"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void AloeHost_RunsMainOnce_AndKeepsStaticStateAcrossCalls()
    {
        var module = Compile(InputLibrary + """
class Game {
    static field frames: int = 0;
    static field elapsed: float = 0.0;
    public static property Frames: int { get { return frames; } }
    public static method step(dt: float): int {
        frames = frames + 1;
        elapsed = elapsed + dt;
        return frames;
    }
    public static property Elapsed: float { get { return elapsed; } }
}
function update(dt: float): int {
    if (Input.isDown(Key.F11)) { return -1; }
    return Game.step(dt);
}
function elapsed(): float { return Game.Elapsed; }
function fail(): void { var zero = 0; print(1 / zero); }
function main(args: string[]): int { print("init"); return 5; }
""");
        var pressed = false;
        var registry = Registry();
        registry.Register("neon.Input.isDown", (Key key) => pressed && key == Key.F11);
        var settings = Settings();
        var host = AloeHost.Load(module, settings, registry);
        var output = new StringBuilder();
        host.Vm.OutputWriter = line => output.AppendLine(line);

        Assert.That(host.InitResult?.AsInt, Is.EqualTo(5));
        Assert.That(host.Call("update", AloeValue.FromFloat(0.5))?.AsInt, Is.EqualTo(1));
        Assert.That(host.Call("update", AloeValue.FromFloat(0.25))?.AsInt, Is.EqualTo(2));
        Assert.That(host.Call("Game.step", AloeValue.FromFloat(0.25))?.AsInt, Is.EqualTo(3));
        pressed = true;
        Assert.That(host.Call("update", AloeValue.FromFloat(1.0))?.AsInt, Is.EqualTo(-1));
        Assert.That(host.Call("elapsed")?.AsFloat, Is.EqualTo(1.0));

        var error = Assert.Throws<AloeScriptException>(() => host.Call("fail"));
        Assert.That(error!.TypeName, Is.EqualTo("ZeroDivisionException"));
        pressed = false;
        Assert.That(host.Call("update", AloeValue.FromFloat(1.0))?.AsInt, Is.EqualTo(4), "the VM stays usable after a failed call");
        Assert.That(output.ToString(), Is.Empty, "main ran in Load, before the writer was set");
    }

    [Test]
    public void AloeHost_ReportsThrownAloeExceptions_AndRejectsUnknownNamesAndMain()
    {
        var host = AloeHost.Load(Compile("""
exception Broken { }
function crash(): void { throw Broken { Message: "bad frame" }; }
function main(args: string[]): int { return 0; }
"""), Settings());
        var error = Assert.Throws<AloeScriptException>(() => host.Call("crash"));
        Assert.That((error!.TypeName, error.ScriptMessage), Is.EqualTo(("Broken", "bad frame")));
        Assert.That(host.InitResult?.AsInt, Is.EqualTo(0));
        Assert.Throws<ArgumentException>(() => host.Call("missing"));
        Assert.Throws<ArgumentException>(() => host.Call("main"));
        Assert.Throws<ArgumentException>(() => host.Call("crash", AloeValue.FromInt(1)));
    }

    [Test]
    public void AloeHost_Load_ChecksExterns()
        => Assert.Throws<Aloe.CommonLib.Exceptions.VmException>(() => AloeHost.Load(
            Compile(InputLibrary + "function main(args: string[]): int { print(Input.mouseX()); return 0; }"), Settings()));

    private static Module Compile(string source) => AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));

    private static AloeVmSettings Settings()
    {
        var settings = new AloeVmSettings();
        settings.Logging.FileEnabled = false;
        settings.Logging.ConsoleEnabled = false;
        return settings;
    }

    private static string Run(string source, AloeExternRegistry? registry) => RunModule(Compile(source), registry);

    private static string RunModule(Module module, AloeExternRegistry? registry)
    {
        var vm = new AloeVm(module, Settings(), registry);
        var output = new StringBuilder();
        vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }
}
