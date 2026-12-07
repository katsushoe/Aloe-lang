using Aloe.CommonLib;
using Aloe.RuntimeLib;
using System.Text;

namespace Aloe.CompilerLib.Tests;

// Decision 0084 step 3b: the warning rows of language spec 19.24. Warnings do not stop compilation.
public sealed class LockWarningTests
{
    private const string Main = "\nfunction main(args: string[]): int { return 0; }\n";

    private const string Types = """
class A { field n: int = 0; }
class B { field n: int = 0; }

""";

    [Test]
    public void NestedLocksInOppositeOrders_WarnAtTheSecondPlace()
    {
        var warnings = Warnings(Types + """
function first(a: A, b: B): void { lock (a) { lock (b) { } } }
function second(a: A, b: B): void { lock (b) { lock (a) { } } }
""" + Main);
        Assert.That(warnings.Select(w => w.Code), Is.EqualTo(new[] { "lock-order" }));
        Assert.That(warnings[0].Message, Does.Contain("'A' is locked inside 'B' here, but 'B' is locked inside 'A' at"));
        Assert.That(warnings[0].Location, Does.Contain("line 4"));
    }

    [TestCase("function f(a: A, b: B): void { lock (a) { lock (b) { } } lock (a) { lock (b) { } } }")]
    [TestCase("function f(a: A, x: A): void { lock (a) { lock (x) { } } lock (x) { lock (a) { } } }")]
    [TestCase("function f(a: A, b: B): void { lock (a) { } lock (b) { } lock (b) { } lock (a) { } }")]
    public void ConsistentOrdersSameTypesAndUnnestedLocks_DoNotWarn(string code)
        => Assert.That(Warnings(Types + code + Main), Is.Empty);

    [Test]
    public void ReversedOrder_IsFoundAcrossClassesAndMethods()
    {
        var warnings = Warnings(Types + """
class Bank {
    private method move(a: A, b: B): void { lock (a) { lock (b) { } } }
}
class Audit {
    private method check(a: A, b: B): void { lock (b) { if (true) { lock (a) { } } } }
}
""" + Main);
        Assert.That(warnings.Select(w => w.Code), Is.EqualTo(new[] { "lock-order" }));
    }

    [Test]
    public void LockThisInsideGuardedMethod_Warns()
    {
        var warnings = Warnings("""
class Account {
    guarded field balance: int;
    construct() { this.balance = 1; }
    guarded method take(): void { lock (this) { this.balance = 0; } }
    private method safe(): void { lock (this) { this.take(); } }
}
""" + Main);
        Assert.That(warnings.Select(w => w.Code), Is.EqualTo(new[] { "lock-this-in-guarded" }));
        Assert.That(warnings[0].Message, Does.Contain("guarded method 'Account.take' is redundant"));
    }

    private const string Wallet = """
struct Point { field x: int; }
class Wallet {
    guarded field money: decimal;
    guarded field spot: Point;
    guarded field count: int;
    construct() { this.money = 1.5:d; this.spot = Point { x: 1 }; this.count = 0; print(this.money); }
    guarded method audit(): void { print(this.money); }
    private method peek(): void { print(this.money); var s = this.spot; print(s.x); print(this.count); }
    private method safePeek(): void { lock (this) { print(this.money); } }
}

""";

    [Test]
    public void GuardedDecimalAndStructReadsOutsideTheLock_Warn()
    {
        var warnings = Warnings(Wallet + """
function outside(w: Wallet): void {
    own (w) { print(w.money); }
    lock (w) { print(w.money); var inside = w.spot; print(inside.x); }
}
""" + Main);
        Assert.That(warnings.Select(w => (w.Code, w.Message[..w.Message.IndexOf(" is read")])), Is.EqualTo(new[]
        {
            ("guarded-torn-read", "guarded decimal field 'money'"), // peek
            ("guarded-torn-read", "guarded struct field 'spot'"),   // peek
            ("guarded-torn-read", "guarded decimal field 'money'"), // own (w)
        }));
        Assert.That(warnings[0].Message, Does.Contain("outside lock (this)"));
        Assert.That(warnings[2].Message, Does.Contain("outside lock (the same variable)"));
    }

    [Test]
    public void ForeignInterfaceInOwners_Warns_SamePackageInterfaceDoesNot()
    {
        var root = Path.Combine(Path.GetTempPath(), "aloe-lockwarn-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "pkg", "game", "rules"));
            Directory.CreateDirectory(Path.Combine(root, "src", "app"));
            File.WriteAllText(Path.Combine(root, "pkg", "game", "rules", "rules.aloe"), "namespace game.rules;\ninterface Referee { }\n");
            File.WriteAllText(Path.Combine(root, "src", "app", "player.aloe"), """
namespace app;
import game.rules.Referee;
interface Healer { }
class Player owners game.rules.Referee, Healer { field hp: int = 0; }

""");
            var entry = Path.Combine(root, "src", "main.aloe");
            File.WriteAllText(entry, "import app.Player;\nfunction main(args: string[]): int { var p = new Player(); return 0; }\n");
            var compiler = new AloeCompiler();
            compiler.CompileFiles(entry, new AloeSourceOptions { PackageRoots = [Path.Combine(root, "pkg")] });
            Assert.That(compiler.Warnings.Select(w => w.Code), Is.EqualTo(new[] { "owners-foreign-interface" }));
            Assert.That(compiler.Warnings[0].Message, Does.Contain("interface 'game_rules_Referee' from another package"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public void WarningsDoNotStopTheProgram_AndAreResetPerCompilation()
    {
        var compiler = new AloeCompiler();
        var module = compiler.Compile(Types + """
function first(a: A, b: B): void { lock (a) { lock (b) { } } }
function second(a: A, b: B): void { lock (b) { lock (a) { } } }
function main(args: string[]): int { var a = new A(); var b = new B(); first(a, b); second(a, b); print(7); return 0; }
""");
        Assert.That(compiler.Warnings, Has.Count.EqualTo(1));
        Assert.That(compiler.Warnings[0].ToString(), Does.StartWith("warning lock-order: "));
        Assert.That(Run(module), Is.EqualTo("7\n"));

        compiler.Compile(Types + Main);
        Assert.That(compiler.Warnings, Is.Empty);
    }

    private static IReadOnlyList<AloeCompileWarning> Warnings(string source)
    {
        var compiler = new AloeCompiler();
        compiler.Compile(source);
        return compiler.Warnings;
    }

    private static string Run(Module module)
    {
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(AloeBcCodec.Read(AloeBcCodec.Write(module)), settings);
        var output = new StringBuilder();
        vm.OutputWriter = line => output.AppendLine(line);
        vm.RunFromEntryPoint();
        return output.ToString().Replace("\r\n", "\n");
    }
}
