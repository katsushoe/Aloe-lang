namespace Aloe.CompilerLib.Tests;

// Decision 0098: identifiers are ASCII only; comments, strings and chars may hold any character.
public sealed class AsciiIdentifierTests
{
    private static List<string> Run(string source)
    {
        var output = new List<string>();
        var vm = new Aloe.RuntimeLib.AloeVm(new AloeCompiler().Compile(source)) { OutputWriter = output.Add };
        vm.RunFromEntryPoint();
        return output;
    }

    [Test]
    public void CommentsStringsAndCharsMayHoldAnyCharacter()
        => Assert.That(Run("""
// 日本語のコメント 😀
/* 複数行の
   コメント */
function main(args: string[]): int {
    let text: string = "こんにちは😀"; // 行末のコメント
    let c: char = '字';
    print(text);
    print(c);
    return 0;
}
"""), Is.EqualTo(new[] { "こんにちは😀", "字" }));

    [TestCase("let 名前: int = 1;", "名前", TestName = "AsciiIdentifier_JapaneseLocal")]
    [TestCase("let name名: int = 1;", "名", TestName = "AsciiIdentifier_TrailingJapanese")]
    [TestCase("let café: int = 1;", "é", TestName = "AsciiIdentifier_Accent")]
    [TestCase("let x: int = １;", "１", TestName = "AsciiIdentifier_FullwidthDigit")]
    [TestCase("let x: int = 1; x = x + 😀;", "😀", TestName = "AsciiIdentifier_Emoji")]
    public void NonAsciiOutsideCommentsAndLiteralsIsACompileError(string statement, string shown)
    {
        var source = "function main(args: string[]): int {\n    " + statement + "\n    return 0;\n}\n";
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(source))!;
        Assert.That(error.Message, Does.Contain("Identifiers may use only ASCII letters, digits and '_'").And.Contain("'" + shown));
    }

    [Test]
    public void ALeadingByteOrderMarkIsIgnored()
        => Assert.That(Run("\uFEFFfunction main(args: string[]): int { print(1); return 0; }"), Is.EqualTo(new[] { "1" }));

    [Test]
    public void NonAsciiFunctionNameIsACompileError()
    {
        var error = Assert.Throws<AloeCompileException>(() => new AloeCompiler().Compile(
            "function 計算(): int { return 1; }\nfunction main(args: string[]): int { return 0; }"))!;
        Assert.That(error.Message, Does.Contain("ASCII").And.Contain("line 1"));
    }
}
