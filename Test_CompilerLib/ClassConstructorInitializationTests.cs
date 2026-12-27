namespace Aloe.CompilerLib.Tests;

// Specification chapter 6: a class constructor leaves no field uninitialized.
public sealed class ClassConstructorInitializationTests
{
    [TestCase("construct() { }")]
    [TestCase("construct(c: bool) { if (c) { this.x = 1; } }")]
    [TestCase("construct(c: bool) { if (c) { return; } this.x = 1; }")]
    [TestCase("construct(c: bool) { while (c) { this.x = 1; } }")]
    [TestCase("construct() { try { this.x = 1; } catch { } }")]
    [TestCase("construct() { this.other(); }")]
    public void MissingAssignment_IsRejected(string constructor)
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(Program(constructor)));
        Assert.That(error!.Message, Does.Contain("must assign field 'x'"));
    }

    [TestCase("construct() { this.x = 1; }")]
    [TestCase("construct(c: bool) { if (c) { this.x = 1; } else { this.x = 2; } }")]
    [TestCase("construct(c: bool) { if (c) { this.x = 1; return; } this.x = 2; }")]
    [TestCase("construct(c: bool) { if (c) { throw ArgumentException { Message: \"c\" }; } this.x = 2; }")]
    [TestCase("construct() { try { this.x = 1; } catch { this.x = 2; } }")]
    [TestCase("construct() { try { print(1); } finally { this.x = 2; } }")]
    [TestCase("construct() { try { this.x = 1; } finally { print(1); } }")]
    [TestCase("construct() { with (this) { .x = 1; } }")]
    [TestCase("construct() { this.set(); }")]
    [TestCase("construct() { this.X = 1; }")]
    [TestCase("construct() { lock (this) { this.x = 1; } }")]
    [TestCase("construct() { throw ArgumentException { Message: \"always\" }; }")]
    public void EveryPathAssigned_IsAccepted(string constructor)
        => Assert.DoesNotThrow(() => new AloeCompiler().Compile(Program(constructor)));

    [Test]
    public void Initializer_CountsAsAssignment()
        => Assert.DoesNotThrow(() => new AloeCompiler().Compile(Program("construct() { }").Replace("field x: int;", "field x: int = 1;")));

    [TestCase("bool")]
    [TestCase("float")]
    [TestCase("decimal")]
    [TestCase("string")]
    [TestCase("Kind")]
    [TestCase("Point")]
    [TestCase("pipe<int>")]
    [TestCase("(int) -> int")]
    public void EveryValuePipeAndFunctionType_IsRequired(string type)
        => Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "enum Kind { A } struct Point { field x: int; } class Box { field x: " + type + "; construct() { } } function main(args: string[]): int { return 0; }"));

    [TestCase("Box")]
    [TestCase("int[]")]
    [TestCase("object")]
    public void UnassignedReference_StaysAllowedAsInvalid(string type)
        => Assert.DoesNotThrow(() => new AloeCompiler().Compile(
            "class Box { field x: " + type + "; construct() { } } function main(args: string[]): int { var box = new Box(); return 0; }"));

    private static string Program(string constructor)
        => "class Box { field x: int; " + constructor + " private method set(): void { this.x = 1; } private method other(): void { } " +
           "public property X: int { get { return this.x; } set { this.x = value; } } }\n" +
           "function main(args: string[]): int { return 0; }";
}
