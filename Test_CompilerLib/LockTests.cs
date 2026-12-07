using System.Text;
using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0084 (lock migration step 3a): lock statement, guarded fields and methods, own blocks and owners.
public sealed class LockTests
{
    private const string Counter = """
class Counter {
    field n: int = 0;
    public property N: int { get { return this.n; } }
}

""";

    // ---- lock statement ----

    [Test]
    public void Lock_WritesThroughTheLockedVariable_AndReleases()
    {
        var (output, vm) = Run(Counter + """
function main(args: string[]): int {
    var c = new Counter();
    lock (c) { c.n = 5; print(c.n); }
    tick();
    print(c.N);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("5\n5\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_IsReentrantForTheSameContext()
    {
        var (output, vm) = Run(Counter + """
function main(args: string[]): int {
    var c = new Counter();
    lock (c) { lock (c) { print("inner"); } print("outer"); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("inner\nouter\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_IsReleasedOnReturnBreakAndContinue()
    {
        var (output, vm) = Run(Counter + """
function pick(c: Counter): int { lock (c) { return 7; } }
function main(args: string[]): int {
    var c = new Counter();
    print(pick(c));
    var i = 0;
    while (i < 3) {
        i = i + 1;
        lock (c) {
            if (i == 1) { continue; }
            if (i == 2) { break; }
        }
    }
    print(i);
    var k = 0;
    while (true) { k = k + 1; lock (c) { lock (c) { if (k == 2) { break; } } } }
    print(k);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("7\n2\n2\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_IsReleasedWhenAnExceptionLeavesTheBlock()
    {
        var (output, vm) = Run(Counter + """
function fail(c: Counter): void { lock (c) { var zero = 0; var bad = 1 / zero; } }
function main(args: string[]): int {
    var c = new Counter();
    try { fail(c); } catch (ZeroDivisionException) { print("caught"); }
    try { lock (c) { lock (c) { var zero = 0; var bad = 1 / zero; } } } catch (ZeroDivisionException) { print("local"); }
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("caught\nlocal\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_IsReleasedByReturnThroughFinally()
    {
        var (output, vm) = Run(Counter + """
function pick(c: Counter): int { lock (c) { try { return 3; } finally { print("f"); } } }
function main(args: string[]): int { var c = new Counter(); print(pick(c)); return 0; }
""");
        Assert.That(output, Is.EqualTo("f\n3\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_InPublicAsyncMethod_IsReleasedOnException()
    {
        var (output, vm) = Run(Counter + """
class Worker {
    public async method work(c: Counter): void { lock (c) { c.n = c.n + 1; var zero = 0; var bad = 1 / zero; } }
    on error (e: Exception) { print("handled"); }
}
function main(args: string[]): int {
    var c = new Counter();
    var w = new Worker();
    w.work(c);
    tick();
    lock (c) { print("free"); }
    return 0;
}
""");
        Assert.That(output, Does.Contain("free\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_SerializesTwoVmThreads()
    {
        var (output, vm) = Run(Counter + """
class Worker {
    public async method work(c: Counter): void {
        var i = 0;
        while (i < 2000) { lock (c) { c.n = c.n + 1; } i = i + 1; }
    }
}
function main(args: string[]): int {
    var c = new Counter();
    var a = new Worker();
    var b = new Worker();
    a.work(c);
    b.work(c);
    tick();
    print(c.N);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("4000\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [TestCase("var xs = [1, 2]; lock (xs) { print(\"array\"); }", "array")]
    [TestCase("var xs = [1, 2]; var ys = xs; lock (ys) { lock (xs) { print(\"alias\"); } }", "alias")]
    public void Lock_AcceptsEveryReferenceType(string body, string expected)
    {
        var (output, vm) = Run("function main(args: string[]): int { " + body + " return 0; }");
        Assert.That(output, Is.EqualTo(expected + "\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [Test]
    public void Lock_OnAnInvalidReference_ThrowsInvalidReference()
        => Assert.Throws<InvalidReferenceException>(() => Run(Counter +
            "function main(args: string[]): int { var c = new Counter(); delete c; lock (c) { print(\"never\"); } return 0; }"));

    [TestCase("var x = 1; lock (x) { }", "value type")]
    [TestCase("lock (\"s\") { }", "value type")]
    [TestCase("var c = new Counter(); lock (c) { tick(); }", "tick() cannot be called while holding a lock")]
    public void Lock_CompileErrors(string body, string message)
        => Assert.That(CompileError(Counter + "function main(args: string[]): int { " + body + " return 0; }"), Does.Contain(message));

    [Test]
    public void Lock_TargetCannotBeReassignedInsideTheBlock()
        => Assert.That(CompileError(Counter + "function main(args: string[]): int { var c = new Counter(); lock (c) { c = new Counter(); } return 0; }"),
            Does.Contain("cannot be reassigned inside lock or own"));

    // ---- guarded ----

    private const string Account = """
class Account {
    guarded field balance: int;
    field note: int;
    construct() { this.balance = 100; }
    guarded method take(amount: int): void { this.balance = this.balance - amount; }
    private method safeTake(amount: int): void { lock (this) { this.take(amount); } }
    public async method withdraw(amount: int): void { this.safeTake(amount); }
    public property Balance: int { get { return this.balance; } }
}

""";

    [Test]
    public void Guarded_WritesInsideLockGuardedMethodAndConstructor()
    {
        var (output, vm) = Run(Account + """
function main(args: string[]): int {
    var a = new Account();
    a.withdraw(30);
    tick();
    lock (a) { a.balance = a.balance + 5; }
    tick();
    print(a.Balance);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("75\n"));
        Assert.That(vm.HeldLockCount, Is.Zero);
    }

    [TestCase("guarded method bad(): void { } private method m(): void { this.balance = 1; }", "guarded field 'balance' can be written only inside lock (this)")]
    [TestCase("private method m(): void { this.take(1); }", "guarded method 'take' can be called only inside lock (this)")]
    [TestCase("private method m(): void { this.note = 1; this.balance = 2; }", "guarded field 'balance'")]
    public void Guarded_InsideTheClass_Errors(string member, string message)
        => Assert.That(CompileError(Account.Replace("    public property Balance", "    " + member + "\n    public property Balance") +
            "function main(args: string[]): int { return 0; }"), Does.Contain(message));

    [TestCase("var a = new Account(); own (a) { .balance = 1; }", "guarded field 'balance' can be written only inside lock (the same variable)")]
    [TestCase("var a = new Account(); var b = a; lock (a) { b.balance = 1; }", "requires own (b) or lock (b)")]
    [TestCase("var a = new Account(); var b = new Account(); lock (a) { own (b) { b.balance = 1; } }", "guarded field 'balance'")]
    public void Guarded_OutsideTheClass_Errors(string body, string message)
        => Assert.That(CompileError(Account + "function main(args: string[]): int { " + body + " return 0; }"), Does.Contain(message));

    [TestCase("guarded readonly field x: int;", "guarded readonly field is meaningless")]
    [TestCase("guarded static field x: int;", "guarded is valid only on instance fields")]
    [TestCase("guarded public async method m(): void { }", "not available until migration step 5")]
    [TestCase("guarded property P: int { get { return 1; } }", "guarded is valid only on fields and methods")]
    public void Guarded_DeclarationErrors(string member, string message)
        => Assert.That(CompileError("class C {\n    " + member + "\n}\nfunction main(args: string[]): int { return 0; }"), Does.Contain(message));

    [Test]
    public void Guarded_ArrayElementWritesAreNotCovered()
    {
        var (output, _) = Run("""
class Bag {
    guarded field items: int[];
    construct() { this.items = [1, 2]; }
    private method poke(): void { this.items[0] = 9; }
    public async method go(): void { this.poke(); }
}
function main(args: string[]): int { var b = new Bag(); b.go(); tick(); print("ok"); return 0; }
""");
        Assert.That(output, Is.EqualTo("ok\n"));
    }

    // ---- own and owners ----

    [Test]
    public void Own_ShortFormAndExplicitAccess()
    {
        var (output, _) = Run(Counter + """
function main(args: string[]): int {
    var c = new Counter();
    var d = new Counter();
    own (c, d) { c.n = 3; d.n = c.n + 1; }
    own (c) { .n = .n * 10; print(.n); }
    tick();
    print(c.N + d.N);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("30\n34\n"));
    }

    [TestCase("var c = new Counter(); c.n = 1;", "requires own (c) or lock (c)")]
    [TestCase("var c = new Counter(); print(c.n);", "requires own (c) or lock (c)")]
    [TestCase("var c = new Counter(); var d = new Counter(); own (c, d) { .n = 1; }", "Ambiguous with member 'n'")]
    [TestCase("var c = new Counter(); own (c, c) { }", "listed more than once in own")]
    [TestCase("var x = 1; own (x) { }", "own requires a variable of a class type")]
    [TestCase("var c = new Counter(); own (c) { c = new Counter(); }", "cannot be reassigned inside lock or own")]
    public void Own_Errors(string body, string message)
        => Assert.That(CompileError(Counter + "function main(args: string[]): int { " + body + " return 0; }"), Does.Contain(message));

    [Test]
    public void Own_ThisNeedsNoOwnBlock()
        => Assert.That(CompileError("class C { field n: int; private method m(): void { own (this) { } } }\nfunction main(args: string[]): int { return 0; }"),
            Does.Contain("this needs no own block"));

    [TestCase("private field n: int = 0;", "private field 'Counter.n' can be used only through this")]
    [TestCase("protected field n: int = 0;", "protected field 'Counter.n' can be used only through this")]
    public void Own_PrivateAndProtectedFieldsStayPrivate(string field, string message)
        => Assert.That(CompileError(Counter.Replace("field n: int = 0;", field) +
            "function main(args: string[]): int { var c = new Counter(); own (c) { print(.n); } return 0; }"), Does.Contain(message));

    [TestCase("owners Nobody", "owners entry 'Nobody' is not a declared class or interface")]
    [TestCase("owners Counter", "does not need to list itself in owners")]
    [TestCase("owners Main, Main", "listed more than once in owners")]
    public void Owners_DeclarationErrors(string owners, string message)
        => Assert.That(CompileError(Counter.Replace("class Counter {", "class Counter " + owners + " {") +
            "class Main { }\nfunction main(args: string[]): int { return 0; }"), Does.Contain(message));

    [Test]
    public void Own_SamePackageNeedsNoOwners_OtherPackageNeedsOwners()
    {
        using var project = new Project();
        project.Write("pkg/game/core/core.aloe", """
namespace game.core;
class Player owners app.Enemy, app.Hitter {
    field hp: int;
    construct() { this.hp = 50; }
    public property Hp: int { get { return this.hp; } }
}
class Bystander {
    field hp: int = 0;
}

""");
        var options = new AloeSourceOptions { PackageRoots = [project.Path("pkg")] };
        project.Write("src/app/enemy.aloe", """
namespace app;
import game.core.Player;
import game.core.Bystander;
interface Hitter { }
class Enemy {
    public async method attack(target: Player): void { own (target) { .hp = .hp - 10; } }
}
class Golem implements Hitter {
    public async method smash(target: Player): void { own (target) { .hp = .hp - 20; } }
}

""");
        var entry = project.Write("src/main.aloe", """
import game.core.Player;
import app.Enemy;
import app.Golem;
function main(args: string[]): int {
    var p = new Player();
    var e = new Enemy();
    var g = new Golem();
    e.attack(p);
    tick();
    g.smash(p);
    tick();
    print(p.Hp);
    return 0;
}
""");
        Assert.That(RunFiles(entry, options), Is.EqualTo("20\n"));

        var mainOwns = project.Write("src/mainowns.aloe", """
import game.core.Player;
function main(args: string[]): int { var p = new Player(); own (p) { } return 0; }
""");
        Assert.That(CompileFilesError(mainOwns, options), Does.Contain("cannot own class"));

        project.Write("src/robbers/thief.aloe", """
namespace robbers;
import game.core.Bystander;
class Thief { public async method rob(b: Bystander): void { own (b) { .hp = 0; } } }

""");
        var notListed = project.Write("src/notlisted.aloe", """
import game.core.Bystander;
import robbers.Thief;
function main(args: string[]): int { return 0; }
""");
        Assert.That(CompileFilesError(notListed, options), Does.Contain("cannot own class"));
    }

    // ---- Volatile State coexistence ----

    [Test]
    public void Own_ReadsTheLatestVolatileValue_PropertyReadsTheCommittedValue()
    {
        var (output, _) = Run(Counter + """
class Writer {
    public async method write(c: Counter): void {
        own (c) { c.n = 9; print(c.n); }
        print(c.N);
    }
}
function main(args: string[]): int {
    var c = new Counter();
    var w = new Writer();
    w.write(c);
    tick();
    print(c.N);
    return 0;
}
""");
        Assert.That(output, Is.EqualTo("9\n0\n9\n"));
    }

    // ---- AloeBC and direct WASM ----

    [Test]
    public void LockSyscalls_RoundTripThroughAloeBc()
    {
        var module = new AloeCompiler().Compile(Counter + "function main(args: string[]): int { var c = new Counter(); lock (c) { c.n = 1; } return 0; }");
        var bytes = AloeBcCodec.Write(module);
        Assert.That(AloeBcCodec.Write(AloeBcCodec.Read(bytes)), Is.EqualTo(bytes));
    }

    [TestCase("function main(args: string[]): int { var xs = [1]; lock (xs) { } return 0; }", "lock is not supported in direct WASM")]
    [TestCase("class C { guarded field n: int; }\nfunction main(args: string[]): int { return 0; }", "guarded is not supported in direct WASM")]
    [TestCase("class C owners D { }\nclass D { }\nfunction main(args: string[]): int { return 0; }", "owners is not supported in direct WASM")]
    public void DirectWasm_RejectsTheLockModel(string source, string message)
        => Assert.That(Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileForWasm(source))!.Message, Does.Contain(message));

    [TestCase("lock")]
    [TestCase("own")]
    [TestCase("owners")]
    [TestCase("guarded")]
    public void LockModelWords_AreReserved(string word)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile($"function main(args: string[]): int {{ var {word} = 1; return 0; }}"));

    // ---- helpers ----

    private static string CompileError(string source)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!.Message;

    private static string CompileFilesError(string entry, AloeSourceOptions options)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().CompileFiles(entry, options))!.Message;

    private static (string Output, AloeVm Vm) Run(string source)
    {
        var module = AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source)));
        return RunModule(module);
    }

    private static string RunFiles(string entry, AloeSourceOptions options)
        => RunModule(AloeBcCodec.Read(new AloeCompiler().CompileFilesToAloeBc(entry, options))).Output;

    private static (string Output, AloeVm Vm) RunModule(Module module)
    {
        var settings = new AloeVmSettings(); settings.Logging.FileEnabled = false; settings.Logging.ConsoleEnabled = false;
        var vm = new AloeVm(module, settings);
        var output = new StringBuilder();
        vm.OutputWriter = line => { lock (output) output.AppendLine(line); };
        vm.RunFromEntryPoint();
        return (output.ToString().Replace("\r\n", "\n"), vm);
    }

    private sealed class Project : IDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aloe-locks-" + Guid.NewGuid().ToString("N"));

        public Project() => Directory.CreateDirectory(Root);

        public string Path(string relative) => System.IO.Path.Combine(Root, relative);

        public string Write(string relative, string source)
        {
            var path = Path(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }
}
