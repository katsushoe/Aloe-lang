using Aloe.CommonLib;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0072: verified acquisition into a content-addressed package cache.</summary>
public sealed class PackageCacheTests
{
    [Test]
    public void FirstAcquisition_CopiesUnderTheHashAndLaterUseReusesIt()
    {
        using var work = new Work();
        var sha = work.Publish("lib", "1.0.0");
        var cache = work.Cache();
        var first = cache.Acquire([work.Repo], "lib", "1.0.0");
        Assert.That(first.Reused, Is.False);
        Assert.That(first.CachePath, Is.EqualTo(Path.Combine(cache.Root, "sha256", sha + ".aloepkg")));
        Assert.That(Hash(File.ReadAllBytes(first.CachePath)), Is.EqualTo(sha));
        Assert.That(first.Content.Abc, Is.EqualTo(Encoding.UTF8.GetBytes("lib1.0.0")));
        var second = cache.Acquire([work.Repo], "lib", "1.0.0");
        Assert.That(second.Reused, Is.True);
        Assert.That(Directory.GetFiles(Path.Combine(cache.Root, "sha256")), Has.Length.EqualTo(1));
    }

    [Test]
    public void SameContent_IsStoredOnceForEveryRepository()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var other = work.Path("other-repo");
        AloePackageRepository.Add(other, work.LastArchive!);
        var cache = work.Cache();
        cache.Acquire([work.Repo], "lib", "1.0.0");
        Assert.That(cache.Acquire([other], "lib", "1.0.0").Reused, Is.True);
        Assert.That(cache.List(), Has.Count.EqualTo(1));
    }

    [Test]
    public void HashMismatch_DeletesTheTemporaryFileAndPublishesNothing()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var stored = Path.Combine(work.Repo, "lib", "1.0.0", "lib-1.0.0.aloepkg");
        File.WriteAllBytes(stored, [.. File.ReadAllBytes(stored), 0]);
        var cache = work.Cache();
        var error = Assert.Throws<InvalidDataException>(() => cache.Acquire([work.Repo], "lib", "1.0.0"));
        Assert.That(error!.Message, Does.Contain("does not match the index SHA-256"));
        Assert.That(Directory.GetFiles(Path.Combine(cache.Root, "sha256")), Is.Empty);
    }

    [Test]
    public void InterruptedCopy_LeavesNoPartialFile()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0", padding: 300_000);
        var cache = new AloePackageCache(work.Path("cache"), path => new FailingStream(File.ReadAllBytes(path), failAfter: 100_000));
        Assert.Throws<IOException>(() => cache.Acquire([work.Repo], "lib", "1.0.0"));
        Assert.That(Directory.GetFiles(Path.Combine(cache.Root, "sha256")), Is.Empty);
        Assert.That(work.Cache().Acquire([work.Repo], "lib", "1.0.0").Reused, Is.False);
    }

    [Test]
    public void CorruptedCacheFile_IsNotUsedAndIsReportedButKept()
    {
        using var work = new Work();
        var sha = work.Publish("lib", "1.0.0");
        var cache = work.Cache();
        var path = cache.Acquire([work.Repo], "lib", "1.0.0").CachePath;
        File.WriteAllBytes(path, [1, 2, 3]);
        var error = Assert.Throws<InvalidDataException>(() => cache.Acquire([work.Repo], "lib", "1.0.0"));
        Assert.That(error!.Message, Does.Contain("corrupted or altered"));
        Assert.Throws<InvalidDataException>(() => cache.Open(sha));
        var report = cache.Verify();
        Assert.That(report.Single().Ok, Is.False);
        Assert.That(report.Single().ExpectedSha256, Is.EqualTo(sha));
        Assert.That(File.Exists(path), Is.True);
    }

    [Test]
    public void Verify_ReportsEveryFileAndPassesForIntactArchives()
    {
        using var work = new Work();
        work.Publish("a", "1.0.0");
        work.Publish("b", "1.0.0");
        var cache = work.Cache();
        cache.Acquire([work.Repo], "a", "1.0.0");
        cache.Acquire([work.Repo], "b", "1.0.0");
        Assert.That(cache.Verify().Select(r => r.Ok), Is.EqualTo(new[] { true, true }));
        File.WriteAllBytes(Path.Combine(cache.Root, "sha256", "stray.bin"), [0]);
        Assert.That(cache.Verify().Count(r => !r.Ok), Is.EqualTo(1));
        Assert.That(new AloePackageCache(work.Path("none")).Verify(), Is.Empty);
    }

    [Test]
    public void ConcurrentAcquisition_IsSafe()
    {
        using var work = new Work();
        var sha = work.Publish("lib", "1.0.0", padding: 200_000);
        var root = work.Path("cache");
        var results = new AloeCachedPackage[16];
        for (var round = 0; round < 5; round++)
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            Parallel.For(0, results.Length, i => results[i] = new AloePackageCache(root).Acquire([work.Repo], "lib", "1.0.0"));
            Parallel.For(0, results.Length, i => new AloePackageCache(root).Acquire([work.Repo], "lib", "1.0.0", offline: i % 2 == 0));
        }
        Assert.That(results.Select(r => r.CachePath).Distinct().Single(), Does.EndWith(sha + ".aloepkg"));
        Assert.That(Directory.GetFiles(Path.Combine(root, "sha256")), Has.Length.EqualTo(1));
        Assert.That(Hash(File.ReadAllBytes(results[0].CachePath)), Is.EqualTo(sha));
    }

    [Test]
    public void Offline_UsesTheCachedIndexAndArchive()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var cache = work.Cache();
        cache.Acquire([work.Repo], "lib", "1.0.0");
        Directory.Delete(work.Repo, recursive: true);
        var offline = cache.Acquire([work.Repo], "lib", "1.0.0", offline: true);
        Assert.That(offline.Reused, Is.True);
        Assert.Throws<FileNotFoundException>(() => cache.Acquire([work.Repo], "lib", "1.0.0"));
    }

    [Test]
    public void Offline_MissingArchiveOrIndexIsAnError()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        work.Publish("other", "1.0.0");
        var cache = work.Cache();
        cache.Acquire([work.Repo], "lib", "1.0.0");
        var missing = Assert.Throws<FileNotFoundException>(() => cache.Acquire([work.Repo], "other", "1.0.0", offline: true));
        Assert.That(missing!.Message, Does.Contain("--offline"));
        Assert.Throws<KeyNotFoundException>(() => work.Cache("fresh").Acquire([work.Repo], "lib", "1.0.0", offline: true));
    }

    [Test]
    public void Offline_UsesTheLastFetchedIndex()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var cache = work.Cache();
        cache.Acquire([work.Repo], "lib", "1.0.0");
        work.Publish("lib", "1.1.0");
        Assert.Throws<KeyNotFoundException>(() => cache.Acquire([work.Repo], "lib", "1.1.0", offline: true));
        cache.Acquire([work.Repo], "lib", "1.1.0");
        Assert.That(cache.Acquire([work.Repo], "lib", "1.1.0", offline: true).Reused, Is.True);
    }

    [Test]
    public void ListAndClean_RemoveEverything()
    {
        using var work = new Work();
        work.Publish("a", "1.0.0");
        work.Publish("b", "2.0.0");
        var cache = work.Cache();
        cache.Acquire([work.Repo], "a", "1.0.0");
        cache.Acquire([work.Repo], "b", "2.0.0");
        Assert.That(cache.List().Select(e => $"{e.Name}@{e.Version}").Order(), Is.EqualTo(new[] { "a@1.0.0", "b@2.0.0" }));
        Assert.That(cache.List().All(e => e.Size > 0), Is.True);
        Assert.That(cache.Clean(), Is.EqualTo(2));
        Assert.That(cache.List(), Is.Empty);
        Assert.Throws<KeyNotFoundException>(() => cache.Acquire([work.Repo], "a", "9.0.0", offline: true));
    }

    [Test]
    public void CleanUnused_KeepsArchivesReferencedByLocksOrPackageIndexes()
    {
        using var work = new Work();
        work.Publish("kept", "1.0.0");
        work.Publish("indexed", "1.0.0");
        work.Publish("gone", "1.0.0");
        var cache = work.Cache();
        foreach (var name in new[] { "kept", "indexed", "gone" }) cache.Acquire([work.Repo], name, "1.0.0");

        var db = work.Path("project/package-db.json");
        Directory.CreateDirectory(work.Path("project"));
        AloePackageDatabase.Add(db, "kept", "1.0.0", work.Abc("kept", "1.0.0"), work.Meta("kept", "1.0.0"));
        var lockPath = work.Path("project/aloe.lock.json");
        AloePackageDatabase.WriteLock(lockPath, AloePackageDatabase.CreateLock(db, "kept", "1.0.0"));
        var otherDb = work.Path("project/other-db.json");
        AloePackageDatabase.Add(otherDb, "indexed", "1.0.0", work.Abc("indexed", "1.0.0"), work.Meta("indexed", "1.0.0"));

        var removed = cache.CleanUnused([lockPath], [otherDb]);
        Assert.That(removed, Has.Count.EqualTo(1));
        Assert.That(cache.List().Select(e => e.Name).Order(), Is.EqualTo(new[] { "indexed", "kept" }));
    }

    [Test]
    public void CleanUnused_LockWithDifferentContentDoesNotKeepTheArchive()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var cache = work.Cache();
        cache.Acquire([work.Repo], "lib", "1.0.0");
        File.WriteAllBytes(work.Abc("lib", "1.0.0"), [9, 9, 9]);
        var db = work.Path("db.json");
        AloePackageDatabase.Add(db, "lib", "1.0.0", work.Abc("lib", "1.0.0"), work.Meta("lib", "1.0.0"));
        var lockPath = work.Path("aloe.lock.json");
        AloePackageDatabase.WriteLock(lockPath, AloePackageDatabase.CreateLock(db, "lib", "1.0.0"));
        Assert.That(cache.CleanUnused([lockPath], []), Has.Count.EqualTo(1));
    }

    [Test]
    public void MetadataMismatch_IsReportedAfterVerifiedAcquisition()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        var indexPath = Path.Combine(work.Repo, AloePackageRepository.IndexFileName);
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath))!;
        json["packages"]![0]!["dependencies"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["name"] = "x", ["versionRange"] = "1.x" });
        File.WriteAllText(indexPath, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => work.Cache().Acquire([work.Repo], "lib", "1.0.0"));
    }

    [Test]
    public void DefaultCache_LivesUnderTheInstallRootData()
    {
        Assert.That(AloePackageCache.Default.Root, Is.EqualTo(Path.Combine(AloePaths.DataDirectory, "package-cache")));
        Assert.Throws<ArgumentException>(() => new AloePackageCache(Path.GetTempPath()).ArchivePath("ABC"));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class FailingStream(byte[] data, int failAfter) : MemoryStream(data, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position >= failAfter) throw new IOException("Simulated interruption.");
            return base.Read(buffer, offset, Math.Min(count, (int)(failAfter - Position)));
        }
    }

    private sealed class Work : IDisposable
    {
        private readonly string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aloe-cache-" + Guid.NewGuid().ToString("N"));
        public Work() => Directory.CreateDirectory(root);
        public string Repo => Path("repo");
        public string? LastArchive { get; private set; }
        public string Path(string name) => System.IO.Path.Combine(root, name);
        public string Abc(string name, string version) => Path($"{name}@{version}.abc");
        public string Meta(string name, string version) => Path($"{name}@{version}.meta.json");
        public AloePackageCache Cache(string name = "cache") => new(Path(name));

        public string Publish(string name, string version, int padding = 0)
        {
            var abc = Encoding.UTF8.GetBytes(name + version);
            if (padding > 0) abc = [.. abc, .. RandomNumberGenerator.GetBytes(padding)];
            File.WriteAllBytes(Abc(name, version), abc);
            File.WriteAllText(Meta(name, version), JsonSerializer.Serialize(new
            {
                formatVersion = 1, package = new { name, version }, dependencies = Array.Empty<object>()
            }));
            LastArchive = Path($"{name}-{version}.aloepkg");
            var content = AloePackageArchive.Pack(Abc(name, version), Meta(name, version), LastArchive);
            AloePackageRepository.Add(Repo, LastArchive);
            return content.Sha256;
        }

        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
