using Aloe.Repl;
using NUnit.Framework;

namespace Aloe.CompilerLib.Tests;

// Decision 0058 phase 1: standard-library imports in the REPL; REPL inputs use the default namespace.
[TestFixture]
public sealed class ModuleImportReplTests
{
    [Test]
    public void ImportEnteredAfterStatements_IsPlacedBeforeDeclarationsAndPersists()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("var x = 1;").Success, Is.True);
        Assert.That(repl.Submit("function twice(v: int): int { return v * 2; }").Success, Is.True);
        var import = repl.Submit("import aloe.log.LogLevel as Level;");
        Assert.That(import.Success, Is.True, import.Error);

        var result = repl.Submit("print(Level.Warn == aloe.log.LogLevel.Warn);");
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Output, Is.EqualTo("true\n"));
        Assert.That(repl.Submit("twice(x)").Output, Is.EqualTo("2\n"));
    }

    [Test]
    public void InvalidImport_IsRejectedAndNotKept()
    {
        var repl = new AloeReplSession();
        var result = repl.Submit("import aloe.log.Missing;");
        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("'Missing' is not declared in namespace 'aloe.log'"));
        Assert.That(repl.History, Is.Empty);
    }

    [Test]
    public void NamespaceDeclaration_IsRejected()
    {
        var result = new AloeReplSession().Submit("namespace app;");
        Assert.That(result.Success, Is.False);
        Assert.That(result.Error, Does.Contain("default namespace"));
    }

    [Test]
    public void PastedProgram_UsesImportsFromTheSession()
    {
        var repl = new AloeReplSession();
        Assert.That(repl.Submit("import aloe.log.*;").Success, Is.True);
        var result = repl.Submit("function main(args: string[]): int { print(LogLevel.Info == LogLevel.Info); return 0; }");
        Assert.That(result.Success, Is.True, result.Error);
        Assert.That(result.Output, Does.Contain("true"));
    }
}
