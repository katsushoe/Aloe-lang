using System.Security.Cryptography;
using System.Text;
using Aloe.CommonLib;
using Aloe.CommonLib.Exceptions;
using Aloe.RuntimeLib;

namespace Aloe.CompilerLib.Tests;

// Decision 0061: AESencrypt / AESdecrypt (AES-256-GCM only); Blowfish removed.
[NonParallelizable]
public sealed class AesFilterTests
{
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)(i * 7)).ToArray();
    private static readonly byte[] OtherKey = Enumerable.Range(1, 32).Select(i => (byte)(255 - i)).ToArray();
    private static readonly byte[] Sample = Encoding.ASCII.GetBytes("hello aes-gcm hello aes-gcm");

    private static string ByteArray(byte[] bytes) => "[" + string.Join(", ", bytes) + "]";

    private static string Writes(byte[] bytes)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < bytes.Length; i++)
            sb.Append($"let b{i}: byte = {bytes[i]}; source.write(b{i});\n");
        return sb.ToString();
    }

    private static string Program(string stages, byte[] input, byte[] key, int capacity, string keyDeclaration)
    {
        var create = capacity > 0 ? $"create({capacity})" : "create()";
        return $$"""
function main(args: string[]): int {
    {{keyDeclaration}}
    let source: pipe<byte> = pipe<byte>.{{create}};
    let result: pipe<byte> = pipe<byte>.{{create}};
    source {{stages}} | result;
    {{Writes(input)}}
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""";
    }

    // Runs `source <stages> | result;` with `key` bound to the given bytes and returns the produced bytes.
    private static byte[] RunBytes(string stages, byte[] input, byte[]? key = null, int capacity = 0)
    {
        var source = Program(stages, input, key ?? Key, capacity, $"let key: byte[] = {ByteArray(key ?? Key)};");
        var output = new List<byte>();
        var vm = new AloeVm(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source))));
        vm.OutputWriter = line => output.Add(byte.Parse(line));
        vm.RunFromEntryPoint();
        return output.ToArray();
    }

    private static byte[] DotNetSeal(byte[] key, byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        return [0x01, .. nonce, .. ciphertext, .. tag];
    }

    private static byte[] DotNetOpen(byte[] key, byte[] sealedBytes)
    {
        Assert.That(sealedBytes[0], Is.EqualTo(0x01));
        var length = sealedBytes.Length - 29;
        var plaintext = new byte[length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(sealedBytes.AsSpan(1, 12), sealedBytes.AsSpan(13, length), sealedBytes.AsSpan(13 + length, 16), plaintext);
        return plaintext;
    }

    [Test]
    public void RoundTripRestoresTheInput()
    {
        Assert.That(RunBytes("|: AESencrypt: key |: AESdecrypt: key", Sample), Is.EqualTo(Sample));
        Assert.That(RunBytes("|: AESencrypt: key |: AESdecrypt: key", []), Is.Empty);
        Assert.That(RunBytes("|: AESencrypt: key |: AESdecrypt: key", [7]), Is.EqualTo(new byte[] { 7 }));
        Assert.That(RunBytes("|: AESencrypt: key |: AESdecrypt: key", Sample, capacity: 1), Is.EqualTo(Sample));
    }

    [Test]
    public void LargeInput_RoundTrips()
    {
        var large = Enumerable.Range(0, 3000).Select(i => (byte)(i * 31)).ToArray();
        Assert.That(RunBytes("|: AESencrypt: key |: AESdecrypt: key", large), Is.EqualTo(large));
    }

    [Test]
    public void Encrypt_UsesTheDocumentedFormatAndAFreshNonce()
    {
        var first = RunBytes("|: AESencrypt: key", Sample);
        var second = RunBytes("|: AESencrypt: key", Sample);
        Assert.That(first, Has.Length.EqualTo(1 + 12 + Sample.Length + 16));
        Assert.That(RunBytes("|: AESencrypt: key", []), Has.Length.EqualTo(29));
        Assert.That(first[0], Is.EqualTo(0x01));
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(second.Skip(1).Take(12), Is.Not.EqualTo(first.Skip(1).Take(12)));
        Assert.That(DotNetOpen(Key, first), Is.EqualTo(Sample));
        Assert.That(DotNetOpen(Key, second), Is.EqualTo(Sample));
    }

    [Test]
    public void Decrypt_OpensCiphertextCreatedByDotNet()
        => Assert.That(RunBytes("|: AESdecrypt: key", DotNetSeal(Key, Sample)), Is.EqualTo(Sample));

    [Test]
    public void Decrypt_FailuresOutputNoPlaintextAndHideTheData()
    {
        var sealedBytes = DotNetSeal(Key, Sample);
        var tampered = (byte[])sealedBytes.Clone();
        tampered[20] ^= 0x01;
        var tamperedTag = (byte[])sealedBytes.Clone();
        tamperedTag[^1] ^= 0x80;
        var version = (byte[])sealedBytes.Clone();
        version[0] = 0x02;
        foreach (var (input, key) in new[]
                 {
                     (tampered, Key), (tamperedTag, Key), (sealedBytes, OtherKey), (version, Key),
                     (sealedBytes[..28], Key), (Array.Empty<byte>(), Key)
                 })
        {
            var output = new List<string>();
            var source = Program("|: AESdecrypt: key", input, key, 0, $"let key: byte[] = {ByteArray(key)};");
            var vm = new AloeVm(AloeBcCodec.Read(AloeBcCodec.Write(new AloeCompiler().Compile(source))));
            vm.OutputWriter = output.Add;
            var exception = Assert.Throws<VmException>(() => vm.RunFromEntryPoint())!;
            Assert.That(output, Is.Empty);
            Assert.That(exception.Message, Does.Contain("AESdecrypt"));
            Assert.That(exception.Message, Does.Not.Contain(Convert.ToHexString(key)).IgnoreCase);
            Assert.That(exception.Message, Does.Not.Contain("hello"));
        }
    }

    [TestCase(31)]
    [TestCase(33)]
    [TestCase(0)]
    public void KeysOtherThan32Bytes_AreRejectedAtRunTime(int length)
    {
        var key = Enumerable.Repeat((byte)1, length).ToArray();
        var exception = Assert.Throws<VmException>(() => RunBytes("|: AESencrypt: key", Sample, key))!;
        Assert.That(exception.Message, Does.Contain("32-byte"));
    }

    [Test]
    public void PlaintextLimit_IsEnforced()
    {
        var previous = AloeVm.AesPlaintextLimit;
        AloeVm.AesPlaintextLimit = 8;
        try
        {
            Assert.That(RunBytes("|: AESencrypt: key |: AESdecrypt: key", new byte[8]), Is.EqualTo(new byte[8]));
            var exception = Assert.Throws<VmException>(() => RunBytes("|: AESencrypt: key", new byte[9]))!;
            Assert.That(exception.Message, Does.Contain("64 MiB"));
            Assert.Throws<VmException>(() => RunBytes("|: AESdecrypt: key", DotNetSeal(Key, new byte[9])));
        }
        finally
        {
            AloeVm.AesPlaintextLimit = previous;
        }
    }

    [Test]
    public void KeyFromAFunctionParameter_IsAccepted()
    {
        var source = $$"""
function seal(key: byte[], source: pipe<byte>, result: pipe<byte>): void {
    source |: AESencrypt: key |: AESdecrypt: key | result;
}
function main(args: string[]): int {
    let key: byte[] = {{ByteArray(Key)}};
    let source: pipe<byte> = pipe<byte>.create();
    let result: pipe<byte> = pipe<byte>.create();
    seal(key, source, result);
    let b: byte = 42; source.write(b);
    source.close();
    foreach (value in result) { print(value); }
    return 0;
}
""";
        var output = new List<string>();
        var vm = new AloeVm(new AloeCompiler().Compile(source));
        vm.OutputWriter = output.Add;
        vm.RunFromEntryPoint();
        Assert.That(output, Is.EqualTo(new[] { "42" }));
    }

    [TestCase("|: AESencrypt: \"secret\"", "requires a byte[] variable as its key")]
    [TestCase("|: AESencrypt: count", "requires a byte[] variable as its key")]
    [TestCase("|: AESencrypt: words", "requires a byte[] variable as its key")]
    [TestCase("|: AESencrypt: missing", "requires a byte[] variable as its key")]
    [TestCase("|: AESdecrypt", "requires a byte[] variable as its key")]
    [TestCase("| filter(AESencrypt)", "requires a byte[] variable as its key")]
    [TestCase("|: blowfishencrypt", "Unknown user-defined filter 'blowfishencrypt'")]
    [TestCase("|: blowfishdecrypt", "Unknown user-defined filter 'blowfishdecrypt'")]
    [TestCase("|: BlowfishEncrypt", "Unknown user-defined filter 'BlowfishEncrypt'")]
    [TestCase("| filter(BlowfishDecrypt)", "Unknown filter 'BlowfishDecrypt'")]
    public void InvalidKeysAndBlowfishNames_AreCompileErrors(string stages, string message)
    {
        var source = $$"""
function main(args: string[]): int {
    let key: byte[] = [1];
    var count = 32;
    let words: string[] = ["a"];
    let source: pipe<byte> = pipe<byte>.create();
    let result: pipe<byte> = pipe<byte>.create();
    source {{stages}} | result;
    return 0;
}
""";
        Assert.That(() => new AloeCompiler().Compile(source),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains(message));
    }

    [Test]
    public void MismatchedPipeTypes_AreCompileErrors()
    {
        var source = """
function main(args: string[]): int {
    let key: byte[] = [1];
    let source: pipe<string> = pipe<string>.create();
    let result: pipe<byte> = pipe<byte>.create();
    source |: AESencrypt: key | result;
    return 0;
}
""";
        Assert.That(() => new AloeCompiler().Compile(source),
            Throws.TypeOf<AloeCompileException>().With.Message.Contains("expects pipe<byte>, found pipe<string>"));
    }
}
