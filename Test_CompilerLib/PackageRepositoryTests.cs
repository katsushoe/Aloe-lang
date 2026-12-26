using Aloe.CommonLib;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0071: static folder package repository, .aloepkg archives and sources.</summary>
public sealed class PackageRepositoryTests
{
    [Test]
    public void Pack_IsDeterministicAndHoldsTheFixedEntries()
    {
        using var work = new Work();
        var first = work.Pack("lib", "1.0.0", [("core", "1.x")], readme: true);
        var second = AloePackageArchive.Create(work.AbcBytes("lib", "1.0.0"), File.ReadAllBytes(work.Meta("lib", "1.0.0")),
            "README.md", Encoding.UTF8.GetBytes("lib docs"));
        Assert.That(File.ReadAllBytes(first), Is.EqualTo(second));
        using var zip = ZipFile.OpenRead(first);
        Assert.That(zip.Entries.Select(e => e.FullName), Is.EqualTo(new[] { "package.abc", "package.meta.json", "README.md" }));
        Assert.That(zip.Entries.Select(e => e.LastWriteTime.DateTime), Is.All.EqualTo(new DateTime(1980, 1, 1)));
        var content = AloePackageArchive.Read(File.ReadAllBytes(first));
        Assert.That((content.Name, content.Version, content.ReadmeName), Is.EqualTo(("lib", "1.0.0", "README.md")));
        Assert.That(content.Dependencies.Single().VersionRange, Is.EqualTo("1.x"));
        Assert.That(content.Sha256, Is.EqualTo(Hash(File.ReadAllBytes(first))));
    }

    [Test]
    public void Pack_NeverOverwritesAndRejectsInvalidMetadata()
    {
        using var work = new Work();
        var archive = work.Pack("lib", "1.0.0");
        var before = File.ReadAllBytes(archive);
        Assert.Throws<IOException>(() => AloePackageArchive.Pack(work.Abc("lib", "1.0.0"), work.Meta("lib", "1.0.0"), archive));
        Assert.That(File.ReadAllBytes(archive), Is.EqualTo(before));
        work.WriteMeta("bad", "1.0.0", [("dep", "^1.0.0")]);
        File.WriteAllBytes(work.Abc("bad", "1.0.0"), [1]);
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Pack(work.Abc("bad", "1.0.0"), work.Meta("bad", "1.0.0"), work.Path("bad.aloepkg")));
        work.WriteMeta("../evil", "1.0.0", []);
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Create([1], File.ReadAllBytes(work.Meta("../evil", "1.0.0"))));
        Assert.That(File.Exists(work.Path("bad.aloepkg")), Is.False);
    }

    [TestCase("extra.txt")]
    [TestCase("dir/")]
    [TestCase("package.abc")]
    public void Read_RejectsUnexpectedOrDuplicateEntries(string extra)
    {
        using var work = new Work();
        var bytes = Zip(("package.abc", [1]), ("package.meta.json", work.MetaBytes("lib", "1.0.0")), (extra, [2]));
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Read(bytes));
    }

    [Test]
    public void Read_RequiresBothEntriesAndValidZip()
    {
        using var work = new Work();
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Read(Zip(("package.abc", [1]))));
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Read(Zip(("package.meta.json", work.MetaBytes("lib", "1.0.0")))));
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Read([1, 2, 3, 4]));
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Read(
            Zip(("package.abc", [1]), ("package.meta.json", [(byte)'{']))));
    }

    [Test]
    public void Read_EnforcesTheExtractionLimit()
    {
        using var work = new Work();
        var bytes = Zip(("package.abc", new byte[5000]), ("package.meta.json", work.MetaBytes("lib", "1.0.0")));
        Assert.Throws<InvalidDataException>(() => AloePackageArchive.Read(bytes, extractLimit: 4096));
        Assert.That(AloePackageArchive.Read(bytes, extractLimit: 1 << 20).Abc, Has.Length.EqualTo(5000));
        Assert.That(AloePackageArchive.DefaultExtractLimit, Is.EqualTo(64L * 1024 * 1024));
    }

    [Test]
    public void RepoAdd_RegistersCopiesAndWritesASortedIndex()
    {
        using var work = new Work();
        var repo = work.Path("repo");
        Assert.That(AloePackageRepository.Add(repo, work.Pack("lib", "1.10.0")), Is.True);
        Assert.That(AloePackageRepository.Add(repo, work.Pack("lib", "1.2.0", [("core", ">=1.0.0 <2.0.0")])), Is.True);
        Assert.That(AloePackageRepository.Add(repo, work.Pack("core", "1.0.0")), Is.True);
        var index = AloePackageRepository.ReadIndex(repo);
        Assert.That(index.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "core@1.0.0", "lib@1.2.0", "lib@1.10.0" }));
        var lib = index.Packages[1];
        Assert.That(lib.File, Is.EqualTo("lib/1.2.0/lib-1.2.0.aloepkg"));
        Assert.That(lib.Sha256, Is.EqualTo(Hash(File.ReadAllBytes(Path.Combine(repo, "lib", "1.2.0", "lib-1.2.0.aloepkg")))));
        Assert.That(lib.Dependencies.Single().VersionRange, Is.EqualTo(">=1.0.0 <2.0.0"));
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(repo, AloePackageRepository.IndexFileName)))!;
        Assert.That(json["formatVersion"]!.GetValue<int>(), Is.EqualTo(1));
        Assert.That(Directory.GetFiles(repo, "*.tmp", SearchOption.AllDirectories), Is.Empty);
    }

    [Test]
    public void RepoAdd_SameHashIsANoOpAndADifferentHashIsRejected()
    {
        using var work = new Work();
        var repo = work.Path("repo");
        var archive = work.Pack("lib", "1.0.0");
        AloePackageRepository.Add(repo, archive);
        var index = File.ReadAllBytes(Path.Combine(repo, AloePackageRepository.IndexFileName));
        Assert.That(AloePackageRepository.Add(repo, archive), Is.False);
        File.Delete(archive);
        File.WriteAllBytes(work.Abc("lib", "1.0.0"), [9, 9]);
        var changed = work.Pack("lib", "1.0.0");
        Assert.Throws<InvalidOperationException>(() => AloePackageRepository.Add(repo, changed));
        Assert.That(File.ReadAllBytes(Path.Combine(repo, AloePackageRepository.IndexFileName)), Is.EqualTo(index));
        Assert.That(Hash(File.ReadAllBytes(Path.Combine(repo, "lib", "1.0.0", "lib-1.0.0.aloepkg"))),
            Is.EqualTo(AloePackageRepository.ReadIndex(repo).Packages.Single().Sha256));
    }

    [Test]
    public void Fetch_VerifiesShaAndMetadata()
    {
        using var work = new Work();
        var repo = work.Path("repo");
        AloePackageRepository.Add(repo, work.Pack("lib", "1.0.0", [("core", "1.x")]));
        var fetched = AloePackageRepository.Fetch([repo], "lib", "1.0.0");
        Assert.That(fetched.Content.Abc, Is.EqualTo(work.AbcBytes("lib", "1.0.0")));
        Assert.That(fetched.Source, Is.EqualTo(Path.GetFullPath(repo)));

        var stored = Path.Combine(repo, "lib", "1.0.0", "lib-1.0.0.aloepkg");
        var original = File.ReadAllBytes(stored);
        File.WriteAllBytes(stored, [.. original, 0]);
        var corrupt = Assert.Throws<InvalidDataException>(() => AloePackageRepository.Fetch([repo], "lib", "1.0.0"));
        Assert.That(corrupt!.Message, Does.Contain("SHA-256"));

        File.WriteAllBytes(stored, original);
        var indexPath = Path.Combine(repo, AloePackageRepository.IndexFileName);
        var json = JsonNode.Parse(File.ReadAllText(indexPath))!;
        json["packages"]![0]!["dependencies"]![0]!["versionRange"] = "2.x";
        File.WriteAllText(indexPath, json.ToJsonString());
        var mismatch = Assert.Throws<InvalidDataException>(() => AloePackageRepository.Fetch([repo], "lib", "1.0.0"));
        Assert.That(mismatch!.Message, Does.Contain("package.meta.json"));
    }

    [Test]
    public void Fetch_MetadataIdentityMismatchIsAnError()
    {
        using var work = new Work();
        var repo = work.Path("repo");
        AloePackageRepository.Add(repo, work.Pack("lib", "1.0.0"));
        var other = work.Pack("lib", "1.0.1");
        var stored = Path.Combine(repo, "lib", "1.0.0", "lib-1.0.0.aloepkg");
        File.Copy(other, stored, overwrite: true);
        var indexPath = Path.Combine(repo, AloePackageRepository.IndexFileName);
        var json = JsonNode.Parse(File.ReadAllText(indexPath))!;
        json["packages"]![0]!["sha256"] = Hash(File.ReadAllBytes(stored));
        File.WriteAllText(indexPath, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => AloePackageRepository.Fetch([repo], "lib", "1.0.0"));
    }

    [Test]
    public void Sources_AreSearchedInOrderAndConflictingHashesAreErrors()
    {
        using var work = new Work();
        var first = work.Path("first");
        var second = work.Path("second");
        var archive = work.Pack("lib", "1.0.0");
        AloePackageRepository.Add(first, work.Pack("only", "1.0.0"));
        AloePackageRepository.Add(second, archive);
        AloePackageRepository.Add(first, archive);
        Assert.That(AloePackageRepository.Find([second, first], "lib", "1.0.0").Source, Is.EqualTo(Path.GetFullPath(second)));
        Assert.That(AloePackageRepository.Find([first, second], "lib", "1.0.0").Source, Is.EqualTo(Path.GetFullPath(first)));
        Assert.That(AloePackageRepository.Find([second, first], "only", "1.0.0").Source, Is.EqualTo(Path.GetFullPath(first)));
        Assert.That(AloePackageRepository.List([first, second]).Select(l => l.Package.Name), Is.EqualTo(new[] { "lib", "only", "lib" }));

        var third = work.Path("third");
        File.Delete(archive);
        File.WriteAllBytes(work.Abc("lib", "1.0.0"), [7, 7, 7]);
        AloePackageRepository.Add(third, work.Pack("lib", "1.0.0"));
        var error = Assert.Throws<InvalidDataException>(() => AloePackageRepository.Find([first, third], "lib", "1.0.0"));
        Assert.That(error!.Message, Does.Contain("different SHA-256"));
        Assert.Throws<KeyNotFoundException>(() => AloePackageRepository.Find([first], "missing", "1.0.0"));
    }

    [TestCase("http://example.invalid/repo")]
    [TestCase("file://C:/repo")]
    public void AddressesWithoutHttps_AreNotSupported(string source) =>
        Assert.Throws<NotSupportedException>(() => AloePackageRepository.Find([source], "lib", "1.0.0"));

    [Test]
    public void Sources_RequireAtLeastOneExistingIndex()
    {
        using var work = new Work();
        Assert.Throws<ArgumentException>(() => AloePackageRepository.List([]));
        Assert.Throws<FileNotFoundException>(() => AloePackageRepository.List([work.Path("empty")]));
    }

    [TestCase("{\"formatVersion\":2,\"packages\":[]}")]
    [TestCase("{\"formatVersion\":1}")]
    [TestCase("{\"formatVersion\":1,\"packages\":[],\"extra\":1}")]
    [TestCase("{\"formatVersion\":1,\"packages\":[{\"name\":\"lib\",\"version\":\"1.0.0\",\"file\":\"../x.aloepkg\",\"sha256\":\"" + Zeros + "\",\"dependencies\":[]}]}")]
    [TestCase("{\"formatVersion\":1,\"packages\":[{\"name\":\"lib\",\"version\":\"1.0\",\"file\":\"lib/1.0/lib-1.0.aloepkg\",\"sha256\":\"" + Zeros + "\",\"dependencies\":[]}]}")]
    [TestCase("{\"formatVersion\":1,\"packages\":[{\"name\":\"lib\",\"version\":\"1.0.0\",\"file\":\"lib/1.0.0/lib-1.0.0.aloepkg\",\"sha256\":\"ABC\",\"dependencies\":[]}]}")]
    [TestCase("{\"formatVersion\":1,\"packages\":[{\"name\":\"lib\",\"version\":\"1.0.0\",\"file\":\"lib/1.0.0/lib-1.0.0.aloepkg\",\"sha256\":\"" + Zeros + "\",\"dependencies\":[{\"name\":\"x\",\"versionRange\":\"~1.0.0\"}]}]}")]
    [TestCase("{\"formatVersion\":1,\"packages\":[" + Entry + "," + Entry + "]}")]
    [TestCase("not json")]
    public void InvalidIndexes_AreRejected(string json)
    {
        using var work = new Work();
        var repo = work.Path("repo");
        Directory.CreateDirectory(repo);
        File.WriteAllText(Path.Combine(repo, AloePackageRepository.IndexFileName), json);
        Assert.Throws<InvalidDataException>(() => AloePackageRepository.ReadIndex(repo));
    }

    private const string Zeros = "0000000000000000000000000000000000000000000000000000000000000000";
    private const string Entry = "{\"name\":\"lib\",\"version\":\"1.0.0\",\"file\":\"lib/1.0.0/lib-1.0.0.aloepkg\",\"sha256\":\"" + Zeros + "\",\"dependencies\":[]}";

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var output = archive.CreateEntry(name).Open();
                output.Write(content);
            }
        return stream.ToArray();
    }

    private sealed class Work : IDisposable
    {
        private readonly string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aloe-repo-" + Guid.NewGuid().ToString("N"));
        public Work() => Directory.CreateDirectory(root);
        public string Path(string name) => System.IO.Path.Combine(root, name);
        public string Abc(string name, string version) => Path($"{name.Replace('/', '_')}@{version}.abc");
        public string Meta(string name, string version) => Path($"{name.Replace('/', '_')}@{version}.meta.json");
        public byte[] AbcBytes(string name, string version) => File.ReadAllBytes(Abc(name, version));

        public byte[] MetaBytes(string name, string version)
        {
            WriteMeta(name, version, []);
            return File.ReadAllBytes(Meta(name, version));
        }

        public void WriteMeta(string name, string version, (string Name, string Range)[] dependencies) =>
            File.WriteAllText(Meta(name, version), JsonSerializer.Serialize(new
            {
                formatVersion = 1, package = new { name, version },
                dependencies = dependencies.Select(d => new { name = d.Name, versionRange = d.Range })
            }));

        public string Pack(string name, string version, (string Name, string Range)[]? dependencies = null, bool readme = false)
        {
            if (!File.Exists(Abc(name, version))) File.WriteAllBytes(Abc(name, version), Encoding.UTF8.GetBytes(name + version));
            WriteMeta(name, version, dependencies ?? []);
            string? readmePath = null;
            if (readme)
            {
                Directory.CreateDirectory(Path("docs"));
                readmePath = System.IO.Path.Combine(Path("docs"), "README.md");
                File.WriteAllText(readmePath, name + " docs");
            }
            var output = Path($"{name}-{version}-{Guid.NewGuid():N}.aloepkg");
            AloePackageArchive.Pack(Abc(name, version), Meta(name, version), output, readmePath);
            return output;
        }

        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
