using Aloe.CommonLib;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0073: project configuration, restore / install / remove / update and revalidation.</summary>
public sealed class ProjectPackageTests
{
    [Test]
    public void Config_ReadsTheDocumentedShape()
    {
        using var work = new Work();
        work.Config("""
            { "formatVersion": 1, "name": "myapp.core", "version": "0.1.0",
              "sources": ["//fileserver/aloe-repo", "C:/aloe-local-repo"],
              "dependencies": [ { "name": "aloe.text", "versionRange": "1.x" },
                                { "name": "myapp.util", "versionRange": ">=0.2.0 <0.3.0" } ] }
            """);
        var config = AloeProjectConfig.Read(work.ConfigPath);
        Assert.That((config.Name, config.Version), Is.EqualTo(("myapp.core", "0.1.0")));
        Assert.That(config.Sources, Has.Count.EqualTo(2));
        Assert.That(config.Dependencies.Select(d => $"{d.Name} {d.VersionRange}"), Is.EqualTo(new[] { "aloe.text 1.x", "myapp.util >=0.2.0 <0.3.0" }));
    }

    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0.0", "build": {} }""")]
    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0.0", "dependencies": [ { "name": "a", "versionRange": "1.x", "optional": true } ] }""")]
    [TestCase("""{ "formatVersion": 2, "name": "app", "version": "1.0.0" }""")]
    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0" }""")]
    [TestCase("""{ "formatVersion": 1, "version": "1.0.0" }""")]
    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0.0", "dependencies": [ { "name": "a", "versionRange": "^1.0.0" } ] }""")]
    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0.0", "dependencies": [ { "name": "a", "versionRange": "1.x" }, { "name": "a", "versionRange": "2.x" } ] }""")]
    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0.0", "dependencies": [ { "name": "app", "versionRange": "1.x" } ] }""")]
    [TestCase("""{ "formatVersion": 1, "name": "app", "version": "1.0.0", "sources": "C:/repo" }""")]
    [TestCase("not json")]
    public void Config_RejectsUnknownKeysAndInvalidValues(string json)
    {
        using var work = new Work();
        work.Config(json);
        Assert.Throws<InvalidDataException>(() => AloeProjectConfig.Read(work.ConfigPath));
    }

    [Test]
    public void FirstRestore_ResolvesAcquiresExtractsAndCreatesTheLock()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Publish("core", "1.2.0");
        work.Publish("text", "1.1.0", [("core", "1.x")]);
        work.Project([("text", "1.x")]);
        var result = AloeProject.Restore(work.Root, work.Options());
        Assert.That(result.LockCreated, Is.True);
        Assert.That(result.Extracted.Select(Id), Is.EquivalentTo(new[] { "core@1.2.0", "text@1.1.0" }));
        Assert.That(File.ReadAllBytes(work.Installed("core", "1.2.0", "package.abc")), Is.EqualTo(Encoding.UTF8.GetBytes("core1.2.0")));
        Assert.That(File.Exists(work.Installed("text", "1.1.0", "package.meta.json")), Is.True);

        var locked = AloeProjectLock.Read(work.LockPath);
        Assert.That(locked.Kind, Is.EqualTo("aloe-project-lock"));
        Assert.That(locked.Project, Is.EqualTo(new AloePackageIdentity("app", "1.0.0")));
        Assert.That(locked.Dependencies.Single(), Is.EqualTo(new AloePackageIdentity("text", "1.1.0")));
        Assert.That(locked.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "core@1.2.0", "text@1.1.0" }));
        Assert.That(locked.Packages[0].AbcSha256, Is.EqualTo(Hash(File.ReadAllBytes(work.Installed("core", "1.2.0", "package.abc")))));

        var db = AloePackageDatabase.List(work.DatabasePath);
        Assert.That(db.Select(e => $"{e.Name}@{e.Version}"), Is.EqualTo(new[] { "core@1.2.0", "text@1.1.0" }));
        Assert.That(AloePackageDatabase.Resolve(work.DatabasePath, "core", "1.2.0").Packages.Single().AbcPath,
            Is.EqualTo(work.Installed("core", "1.2.0", "package.abc")));
        Assert.That(Directory.GetDirectories(Path.Combine(work.Root, ".aloe"), ".staging-*"), Is.Empty);
    }

    [Test]
    public void SecondRestore_UsesTheLockAndDoesNotExtractAgain()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        var lockBytes = File.ReadAllBytes(work.LockPath);
        var stamp = File.GetLastWriteTimeUtc(work.Installed("core", "1.0.0", "package.abc"));
        work.Publish("core", "1.5.0");
        var second = AloeProject.Restore(work.Root, work.Options());
        Assert.That(second.LockCreated, Is.False);
        Assert.That(second.Extracted, Is.Empty);
        Assert.That(second.Kept.Select(Id), Is.EqualTo(new[] { "core@1.0.0" }));
        Assert.That(File.ReadAllBytes(work.LockPath), Is.EqualTo(lockBytes));
        Assert.That(File.GetLastWriteTimeUtc(work.Installed("core", "1.0.0", "package.abc")), Is.EqualTo(stamp));
    }

    [Test]
    public void Restore_RepairsAChangedInstalledPackage()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        File.WriteAllBytes(work.Installed("core", "1.0.0", "package.abc"), [0]);
        Assert.Throws<InvalidDataException>(() => AloeProject.Verify(work.Root));
        var repaired = AloeProject.Restore(work.Root, work.Options());
        Assert.That(repaired.Extracted.Select(Id), Is.EqualTo(new[] { "core@1.0.0" }));
        Assert.DoesNotThrow(() => AloeProject.Verify(work.Root));
    }

    [Test]
    public void Restore_WithALockThatNoLongerMatchesIsAnErrorWithoutChanges()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        work.Project([("core", "2.x")]);
        var before = work.Snapshot();
        var error = Assert.Throws<InvalidDataException>(() => AloeProject.Restore(work.Root, work.Options()));
        Assert.That(error!.Message, Does.Contain("aloec update"));
        work.Project([("core", "1.x"), ("other", "1.x")]);
        Assert.Throws<InvalidDataException>(() => AloeProject.Restore(work.Root, work.Options()));
        work.Project([("core", "2.x")]);
        Assert.That(work.Snapshot(), Is.EqualTo(before));
    }

    [Test]
    public void Install_AddsWithMajorWildcardAndUpdatesRanges()
    {
        using var work = new Work();
        work.Publish("core", "1.4.0");
        work.Publish("core", "2.1.0");
        work.Project([]);
        var added = AloeProject.Install(work.Root, "core", null, work.Options());
        Assert.That(AloeProjectConfig.Read(work.ConfigPath).Dependencies.Single().VersionRange, Is.EqualTo("2.x"));
        Assert.That(added.Lock.Packages.Single().Version, Is.EqualTo("2.1.0"));
        var changed = AloeProject.Install(work.Root, "core", "1.x", work.Options());
        Assert.That(AloeProjectConfig.Read(work.ConfigPath).Dependencies.Single().VersionRange, Is.EqualTo("1.x"));
        Assert.That(changed.Lock.Packages.Single().Version, Is.EqualTo("1.4.0"));
        Assert.That(changed.Removed.Select(Id), Is.EqualTo(new[] { "core@2.1.0" }));
        Assert.That(Directory.Exists(Path.Combine(work.Packages, "core", "2.1.0")), Is.False);
        Assert.DoesNotThrow(() => AloeProject.Verify(work.Root));
    }

    [Test]
    public void Install_KeepsOtherLockedVersions()
    {
        using var work = new Work();
        work.Publish("a", "1.0.0");
        work.Publish("b", "1.0.0");
        work.Project([("a", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        work.Publish("a", "1.9.0");
        var result = AloeProject.Install(work.Root, "b", "1.x", work.Options());
        Assert.That(result.Lock.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "a@1.0.0", "b@1.0.0" }));
        Assert.That(result.Extracted.Select(Id), Is.EqualTo(new[] { "b@1.0.0" }));
    }

    [Test]
    public void Remove_DeletesPackagesNoLongerUsed()
    {
        using var work = new Work();
        work.Publish("shared", "1.0.0");
        work.Publish("a", "1.0.0", [("shared", "1.x")]);
        work.Publish("b", "1.0.0", [("shared", "1.x")]);
        work.Project([("a", "1.x"), ("b", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        var first = AloeProject.Remove(work.Root, "a", work.Options());
        Assert.That(first.Removed.Select(Id), Is.EqualTo(new[] { "a@1.0.0" }));
        Assert.That(Directory.Exists(Path.Combine(work.Packages, "a")), Is.False);
        Assert.That(File.Exists(work.Installed("shared", "1.0.0", "package.abc")), Is.True);
        var second = AloeProject.Remove(work.Root, "b", work.Options());
        Assert.That(second.Removed.Select(Id), Is.EquivalentTo(new[] { "b@1.0.0", "shared@1.0.0" }));
        Assert.That(AloeProjectLock.Read(work.LockPath).Packages, Is.Empty);
        Assert.That(AloePackageDatabase.List(work.DatabasePath), Is.Empty);
        Assert.That(AloeProjectConfig.Read(work.ConfigPath).Dependencies, Is.Empty);
        Assert.Throws<KeyNotFoundException>(() => AloeProject.Remove(work.Root, "b", work.Options()));
    }

    [Test]
    public void Update_ResolvesAgainForOneOrAll()
    {
        using var work = new Work();
        work.Publish("a", "1.0.0");
        work.Publish("b", "1.0.0");
        work.Project([("a", "1.x"), ("b", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        work.Publish("a", "1.1.0");
        work.Publish("b", "1.1.0");
        var one = AloeProject.Update(work.Root, "a", work.Options());
        Assert.That(one.Lock.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "a@1.1.0", "b@1.0.0" }));
        var all = AloeProject.Update(work.Root, null, work.Options());
        Assert.That(all.Lock.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "a@1.1.0", "b@1.1.0" }));
        Assert.That(Directory.Exists(Path.Combine(work.Packages, "b", "1.0.0")), Is.False);
        Assert.Throws<KeyNotFoundException>(() => AloeProject.Update(work.Root, "zzz", work.Options()));
    }

    [Test]
    public void FailureDuringAcquisition_LeavesThePreviousState()
    {
        using var work = new Work();
        work.Publish("a", "1.0.0");
        work.Publish("b", "1.0.0");
        work.Project([("a", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        var stored = Path.Combine(work.Repo, "b", "1.0.0", "b-1.0.0.aloepkg");
        File.WriteAllBytes(stored, [.. File.ReadAllBytes(stored), 0]);
        var before = work.Snapshot();
        Assert.Throws<InvalidDataException>(() => AloeProject.Install(work.Root, "b", "1.x", work.Options()));
        Assert.That(work.Snapshot(), Is.EqualTo(before));
        Assert.That(Directory.GetDirectories(Path.Combine(work.Root, ".aloe"), ".staging-*"), Is.Empty);
    }

    [Test]
    public void InterruptedDownload_LeavesThePreviousState()
    {
        using var work = new Work();
        work.Publish("a", "1.0.0");
        work.Project([("a", "1.x")]);
        var before = work.Snapshot();
        var failing = new AloeProjectOptions
        {
            Sources = [work.Repo],
            Cache = new AloePackageCache(work.CacheRoot, _ => throw new IOException("Simulated interruption."))
        };
        Assert.Throws<IOException>(() => AloeProject.Restore(work.Root, failing));
        Assert.That(work.Snapshot(), Is.EqualTo(before));
        Assert.That(File.Exists(work.LockPath), Is.False);
    }

    [Test]
    public void UnsatisfiableRequirements_AreReportedWithoutChanges()
    {
        using var work = new Work();
        work.Publish("c", "1.0.0");
        work.Publish("c", "2.0.0");
        work.Publish("a", "1.0.0", [("c", "2.x")]);
        work.Publish("b", "1.0.0", [("c", "1.x")]);
        work.Project([("a", "1.x"), ("b", "1.x")]);
        var before = work.Snapshot();
        var error = Assert.Throws<AloePackageResolutionException>(() => AloeProject.Restore(work.Root, work.Options()));
        Assert.That(error!.Conflict!.Chains, Is.EqualTo(new[] { "app 1.0.0 → a 1.0.0 requires c 2.x", "app 1.0.0 → b 1.0.0 requires c 1.x" }));
        Assert.That(work.Snapshot(), Is.EqualTo(before));
    }

    [Test]
    public void Verify_RequiresTheLockAndInstalledPackages()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([]);
        Assert.DoesNotThrow(() => AloeProject.Verify(work.Root));
        work.Project([("core", "1.x")]);
        Assert.That(Assert.Throws<InvalidDataException>(() => AloeProject.Verify(work.Root))!.Message, Does.Contain("aloec restore"));
        AloeProject.Restore(work.Root, work.Options());
        Assert.DoesNotThrow(() => AloeProject.Verify(work.Root));
        Directory.Delete(Path.Combine(work.Packages, "core"), recursive: true);
        Assert.That(Assert.Throws<InvalidDataException>(() => AloeProject.Verify(work.Root))!.Message, Does.Contain("aloec restore"));
        Assert.That(AloeProject.FindProjectDirectory(Path.Combine(work.Root, "src", "deep")), Is.EqualTo(work.Root));
    }

    [Test]
    public void PackagesDirAndNoPackageDbUpdate_AreHonored()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")]);
        var custom = Path.Combine(work.Root, "vendor");
        AloeProject.Restore(work.Root, new AloeProjectOptions
        {
            Sources = [work.Repo], Cache = new AloePackageCache(work.CacheRoot), PackagesDirectory = custom, NoPackageDbUpdate = true
        });
        Assert.That(File.Exists(Path.Combine(custom, "core", "1.0.0", "package.abc")), Is.True);
        Assert.That(Directory.Exists(work.Packages), Is.False);
        Assert.That(File.Exists(work.DatabasePath), Is.False);
        Assert.DoesNotThrow(() => AloeProject.Verify(work.Root, custom));
        Assert.Throws<InvalidDataException>(() => AloeProject.Verify(work.Root));
    }

    [Test]
    public void ConfiguredSourcesAreUsedAndCommandSourcesTakePriority()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")], sources: [work.Repo]);
        AloeProject.Restore(work.Root, new AloeProjectOptions { Cache = new AloePackageCache(work.CacheRoot) });
        var other = Path.Combine(work.Root, "empty-repo");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, AloePackageRepository.IndexFileName), """{"formatVersion":1,"packages":[]}""");
        // The command source replaces the configured one, so the locked version is not available there.
        var error = Assert.Throws<KeyNotFoundException>(() => AloeProject.Restore(work.Root,
            new AloeProjectOptions { Sources = [other], Cache = new AloePackageCache(work.CacheRoot) }));
        Assert.That(error!.Message, Does.Contain("'core' version '1.0.0' was not found"));
    }

    [Test]
    public void Offline_RestoresFromTheCache()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        Directory.Delete(work.Packages, recursive: true);
        Directory.Delete(work.Repo, recursive: true);
        var result = AloeProject.Restore(work.Root, new AloeProjectOptions { Sources = [work.Repo], Cache = new AloePackageCache(work.CacheRoot), Offline = true });
        Assert.That(result.Extracted.Select(Id), Is.EqualTo(new[] { "core@1.0.0" }));
    }

    [Test]
    public void Global_InstallsIntoTheSharedFolderOnly()
    {
        using var work = new Work();
        work.Publish("lib", "1.0.0");
        work.Publish("tool", "1.2.0", [("lib", "1.x")]);
        var global = Path.Combine(work.Root, "global-packages");
        var installed = AloeProject.InstallGlobal("tool", "1.x", work.Options(), global);
        Assert.That(installed.Select(Id), Is.EquivalentTo(new[] { "lib@1.0.0", "tool@1.2.0" }));
        Assert.That(File.Exists(Path.Combine(global, "tool", "1.2.0", "package.abc")), Is.True);
        Assert.That(AloePackageDatabase.List(Path.Combine(global, "package-db.json")), Has.Count.EqualTo(2));
        Assert.That(File.Exists(work.LockPath), Is.False);
        Assert.That(AloeProject.InstallGlobal("tool", "1.x", work.Options(), global), Is.Empty);
        Assert.That(Path.Combine(AloePaths.DataDirectory, "global-packages"), Does.EndWith(Path.Combine("data", "global-packages")));
    }

    [Test]
    public void OnlyBytecodeAndMetadataAreInstalled()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0", readme: "#!/bin/sh\necho executed > marker.txt\n");
        work.Project([("core", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        Assert.That(Directory.GetFiles(Path.Combine(work.Packages, "core", "1.0.0")).Select(Path.GetFileName).Order(),
            Is.EqualTo(new[] { "package.abc", "package.meta.json" }));
        Assert.That(Directory.GetFiles(work.Root, "marker.txt", SearchOption.AllDirectories), Is.Empty);
    }

    [Test]
    public void ProjectLock_RejectsTamperedDocuments()
    {
        using var work = new Work();
        work.Publish("core", "1.0.0");
        work.Project([("core", "1.x")]);
        AloeProject.Restore(work.Root, work.Options());
        var json = JsonNode.Parse(File.ReadAllText(work.LockPath))!;
        json["packages"]![0]!["abcSha256"] = "ABC";
        File.WriteAllText(work.LockPath, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => AloeProjectLock.Read(work.LockPath));
        json["packages"]![0]!["abcSha256"] = new string('0', 64);
        json["extra"] = 1;
        File.WriteAllText(work.LockPath, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => AloeProjectLock.Read(work.LockPath));
        json.AsObject().Remove("extra");
        File.WriteAllText(work.LockPath, json.ToJsonString());
        Assert.That(Assert.Throws<InvalidDataException>(() => AloeProject.Restore(work.Root, work.Options()))!.Message, Does.Contain("aloec update"));
    }

    private static string Id(AloePackageIdentity identity) => $"{identity.Name}@{identity.Version}";

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class Work : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "aloe-project-" + Guid.NewGuid().ToString("N"));
        private string Build => Path.Combine(Root, "..", Path.GetFileName(Root) + "-build");
        public Work() { Directory.CreateDirectory(Root); Directory.CreateDirectory(Build); }
        public string Repo => Path.Combine(Build, "repo");
        public string CacheRoot => Path.Combine(Build, "cache");
        public string ConfigPath => Path.Combine(Root, AloeProjectConfig.FileName);
        public string LockPath => Path.Combine(Root, AloeProjectLock.FileName);
        public string Packages => Path.Combine(Root, ".aloe", "packages");
        public string DatabasePath => Path.Combine(Root, ".aloe", "package-db.json");
        public string Installed(string name, string version, string file) => Path.Combine(Packages, name, version, file);
        public AloeProjectOptions Options() => new() { Sources = [Repo], Cache = new AloePackageCache(CacheRoot) };
        public void Config(string json) => File.WriteAllText(ConfigPath, json);

        public void Project((string Name, string Range)[] dependencies, string[]? sources = null) =>
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new
            {
                formatVersion = 1, name = "app", version = "1.0.0", sources = sources ?? [],
                dependencies = dependencies.Select(d => new { name = d.Name, versionRange = d.Range })
            }));

        public void Publish(string name, string version, (string Name, string Range)[]? dependencies = null, string? readme = null)
        {
            var abc = Path.Combine(Build, $"{name}@{version}.abc");
            var meta = Path.Combine(Build, $"{name}@{version}.meta.json");
            File.WriteAllBytes(abc, Encoding.UTF8.GetBytes(name + version));
            File.WriteAllText(meta, JsonSerializer.Serialize(new
            {
                formatVersion = 1, package = new { name, version },
                dependencies = (dependencies ?? []).Select(d => new { name = d.Name, versionRange = d.Range })
            }));
            string? readmePath = null;
            if (readme is not null)
            {
                Directory.CreateDirectory(Path.Combine(Build, "docs-" + name));
                readmePath = Path.Combine(Build, "docs-" + name, "README");
                File.WriteAllText(readmePath, readme);
            }
            var archive = Path.Combine(Build, $"{name}-{version}.aloepkg");
            AloePackageArchive.Pack(abc, meta, archive, readmePath);
            AloePackageRepository.Add(Repo, archive);
        }

        public string[] Snapshot() => Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(Root, path) + ":" + Hash(File.ReadAllBytes(path))).ToArray();

        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
            Directory.Delete(Build, recursive: true);
        }
    }
}
