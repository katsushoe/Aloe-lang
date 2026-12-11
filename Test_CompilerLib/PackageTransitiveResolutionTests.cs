using Aloe.CommonLib;
using System.Security.Cryptography;
using System.Text.Json;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0070: transitive version ranges and deterministic backtracking.</summary>
public sealed class PackageTransitiveResolutionTests
{
    [TestCase("1.2.3", null, null, "1.2.3")]
    [TestCase(">=1.2.3", "1.2.3", null, null)]
    [TestCase(">=1.2.3 <2.0.0", "1.2.3", "2.0.0", null)]
    [TestCase("1.x", "1.0.0", "2.0.0", null)]
    [TestCase("1.2.x", "1.2.0", "1.3.0", null)]
    [TestCase("0.x", "0.0.0", "1.0.0", null)]
    [TestCase("9.99.x", "9.99.0", "9.100.0", null)]
    [TestCase("999999999999999999999.x", "999999999999999999999.0.0", "1000000000000000000000.0.0", null)]
    public void Ranges_ParseIntoIntervals(string text, string? lower, string? upper, string? exact)
    {
        var range = AloePackageVersionRange.Parse(text);
        Assert.That((range.Lower, range.Upper, range.Exact, range.Text), Is.EqualTo((lower, upper, exact, text)));
    }

    [TestCase("1.x", "1.0.0", true)]
    [TestCase("1.x", "1.99.99", true)]
    [TestCase("1.x", "2.0.0", false)]
    [TestCase("1.x", "0.9.9", false)]
    [TestCase("1.2.x", "1.2.9", true)]
    [TestCase("1.2.x", "1.3.0", false)]
    [TestCase(">=1.2.3", "10.0.0", true)]
    [TestCase(">=1.2.3", "1.2.2", false)]
    [TestCase(">=1.2.3 <2.0.0", "1.10.0", true)]
    [TestCase(">=1.2.3 <2.0.0", "2.0.0", false)]
    [TestCase("1.2.3", "1.2.3", true)]
    [TestCase("1.2.3", "1.2.4", false)]
    public void Ranges_ContainNumerically(string text, string version, bool expected) =>
        Assert.That(AloePackageVersionRange.Parse(text).Contains(version), Is.EqualTo(expected));

    [TestCase("^1.2.3")]
    [TestCase("~1.2.3")]
    [TestCase("1.2.3-beta")]
    [TestCase("1.2.3+build")]
    [TestCase(">=1.2.3-beta")]
    [TestCase(">=1.2.3 <2.0.0 <3.0.0")]
    [TestCase(">=1.2.3  <2.0.0")]
    [TestCase(">=1.2.3 <=2.0.0")]
    [TestCase(">=2.0.0 <2.0.0")]
    [TestCase(">=3.0.0 <2.0.0")]
    [TestCase(">1.2.3")]
    [TestCase("<2.0.0")]
    [TestCase("1.x.x")]
    [TestCase("x")]
    [TestCase("1.X")]
    [TestCase("01.x")]
    [TestCase("1.02.x")]
    [TestCase("1.*")]
    [TestCase("1.2")]
    [TestCase(" 1.2.3")]
    [TestCase("1.2.3 || 2.0.0")]
    [TestCase("")]
    public void Ranges_RejectUnsupportedSyntax(string text) =>
        Assert.Throws<InvalidDataException>(() => AloePackageVersionRange.Parse(text));

    [Test]
    public void NewestSatisfyingVersions_AreSelectedThroughTheGraph()
    {
        using var store = new Store();
        store.Add("lib", "1.0.0");
        store.Add("lib", "1.4.0");
        store.Add("lib", "2.0.0");
        store.Add("app", "1.0.0", [("lib", "1.x")]);
        store.Add("app", "1.2.0", [("lib", "1.x")]);
        store.Add("app", "2.0.0", [("lib", "2.x")]);
        var before = store.Snapshot();
        var result = AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x");
        Assert.That(result.FormatVersion, Is.EqualTo(3));
        Assert.That(result.Root, Is.EqualTo(new AloePackageIdentity("app", "1.2.0")));
        Assert.That(result.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "lib@1.4.0", "app@1.2.0" }));
        Assert.That(result.Packages[0].Requirements.Single(),
            Is.EqualTo(new AloeSatisfiedRequirement(new AloePackageIdentity("app", "1.2.0"), "1.x")));
        Assert.That(result.Packages[1].Requirements.Single(), Is.EqualTo(new AloeSatisfiedRequirement(null, "1.x")));
        Assert.That(result.Packages[1].Dependencies.Single(), Is.EqualTo(new AloePackageIdentity("lib", "1.4.0")));
        Assert.That(result.IndexSha256, Is.EqualTo(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.Index))).ToLowerInvariant()));
        Assert.That(result.LockUsed, Is.False);
        Assert.That(store.Snapshot(), Is.EqualTo(before));
    }

    [Test]
    public void OneVersionPerName_SatisfiesEveryRequirement()
    {
        using var store = new Store();
        foreach (var version in new[] { "1.0.0", "1.5.0", "1.9.0", "2.1.0" }) store.Add("shared", version);
        store.Add("a", "1.0.0", [("shared", ">=1.5.0")]);
        store.Add("b", "1.0.0", [("shared", "1.x")]);
        store.Add("app", "1.0.0", [("a", "1.0.0"), ("b", "1.0.0")]);
        var result = AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0");
        Assert.That(result.Packages.Select(p => $"{p.Name}@{p.Version}"),
            Is.EqualTo(new[] { "shared@1.9.0", "a@1.0.0", "b@1.0.0", "app@1.0.0" }));
        Assert.That(result.Packages[0].Requirements.Select(r => $"{r.RequiredBy!.Name} {r.Range}"),
            Is.EqualTo(new[] { "a >=1.5.0", "b 1.x" }));
    }

    [Test]
    public void Backtracking_TriesOlderVersionsWhenTheNewestConflicts()
    {
        using var store = ConflictGraph(solvable: true);
        var before = store.Snapshot();
        var result = AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0");
        Assert.That(result.Packages.Select(p => $"{p.Name}@{p.Version}"),
            Is.EqualTo(new[] { "c@1.5.0", "a@1.3.0", "b@0.3.0", "app@1.0.0" }));
        Assert.That(result.Attempts, Is.GreaterThan(4));
        Assert.That(store.Snapshot(), Is.EqualTo(before));
    }

    [Test]
    public void Backtracking_MovesTheRootToAnOlderVersion()
    {
        using var store = new Store();
        store.Add("app", "1.0.0", [("lib", "1.0.0")]);
        store.Add("app", "1.1.0", [("lib", "2.x")]);
        store.Add("lib", "1.0.0");
        Assert.That(AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x").Root.Version, Is.EqualTo("1.0.0"));
    }

    [Test]
    public void Unsatisfiable_ReportsTheConflictingRequirementChains()
    {
        using var store = ConflictGraph(solvable: false);
        var before = store.Snapshot();
        var error = Assert.Throws<AloePackageResolutionException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0"));
        Assert.That(error!.Conflict!.Package, Is.EqualTo("c"));
        Assert.That(error.Conflict.Chains, Is.EqualTo(new[]
        {
            "app 1.0.0 → a 1.4.0 requires c >=2.0.0",
            "app 1.0.0 → b 0.3.0 requires c >=1.0.0 <2.0.0"
        }));
        Assert.That(error.Message, Does.Contain("app 1.0.0 → a 1.4.0 requires c >=2.0.0"));
        Assert.That(store.Snapshot(), Is.EqualTo(before));
    }

    [Test]
    public void MissingPackageOrVersion_IsAConflict()
    {
        using var store = new Store();
        store.Add("app", "1.0.0", [("lib", "2.x"), ("ghost", "1.x")]);
        store.Add("lib", "1.0.0");
        var error = Assert.Throws<AloePackageResolutionException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x"));
        Assert.That(error!.Conflict!.Package, Is.EqualTo("ghost"));
        Assert.That(error.Conflict.Chains, Has.Member("no indexed version of ghost"));
        var root = Assert.Throws<AloePackageResolutionException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "2.x"));
        Assert.That(root!.Conflict!.Chains, Is.EqualTo(new[] { "request requires app 2.x" }));
    }

    [Test]
    public void SearchLimit_StopsTheSearch()
    {
        using var store = ConflictGraph(solvable: false);
        var error = Assert.Throws<AloePackageResolutionException>(() =>
            AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0", attemptLimit: 3));
        Assert.That(error!.Message, Does.Contain("search limit reached after 3 attempts"));
        Assert.That(error.Conflict, Is.Null);
        Assert.Throws<ArgumentOutOfRangeException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0", attemptLimit: 0));
        using var solvable = ConflictGraph(solvable: true);
        var attempts = AloePackageDatabase.ResolveTransitive(solvable.Index, "app", "1.0.0").Attempts;
        Assert.That(AloePackageDatabase.ResolveTransitive(solvable.Index, "app", "1.0.0", attempts).Attempts, Is.EqualTo(attempts));
        Assert.Throws<AloePackageResolutionException>(() =>
            AloePackageDatabase.ResolveTransitive(solvable.Index, "app", "1.0.0", attempts - 1));
    }

    [Test]
    public void SearchLimit_DefaultIsTenThousand() =>
        Assert.That(AloePackageDatabase.DefaultResolutionAttemptLimit, Is.EqualTo(10_000));

    [TestCase(false)]
    [TestCase(true)]
    public void Cycles_AreErrors(bool indirect)
    {
        using var store = new Store();
        store.Add("app", "1.0.0", [(indirect ? "child" : "app", "1.x")]);
        if (indirect) store.Add("child", "1.0.0", [("app", ">=1.0.0")]);
        var error = Assert.Throws<InvalidDataException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x"));
        Assert.That(error!.Message, Does.Contain("cycle").And.Contain("app@1.0.0 ->"));
    }

    [Test]
    public void Results_AreDeterministic()
    {
        using var store = ConflictGraph(solvable: true);
        var first = JsonSerializer.Serialize(AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0"));
        var second = JsonSerializer.Serialize(AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0"));
        Assert.That(second, Is.EqualTo(first));
        Assert.That(first, Does.StartWith("{\"formatVersion\":3,"));
        Assert.That(first, Does.Not.Match(@"\d{4}-\d{2}-\d{2}T"));
    }

    [Test]
    public void IndexOrder_DoesNotChangeTheResult()
    {
        using var forward = ConflictGraph(solvable: true);
        using var reverse = ConflictGraph(solvable: true, reverse: true);
        static string Shape(AloePackageTransitiveResolution r) =>
            string.Join(",", r.Packages.Select(p => $"{p.Name}@{p.Version}")) + "/" + r.Attempts;
        Assert.That(Shape(AloePackageDatabase.ResolveTransitive(reverse.Index, "app", "1.0.0")),
            Is.EqualTo(Shape(AloePackageDatabase.ResolveTransitive(forward.Index, "app", "1.0.0"))));
    }

    [Test]
    public void ExactOnlyGraphs_MatchTheFormatVersion1Plan()
    {
        using var store = new Store();
        store.Add("shared", "1.0.0");
        store.Add("b", "1.0.0", [("shared", "1.0.0")]);
        store.Add("a", "1.0.0", [("shared", "1.0.0")]);
        store.Add("root", "1.0.0", [("b", "1.0.0"), ("a", "1.0.0")]);
        var exact = AloePackageDatabase.Resolve(store.Index, "root", "1.0.0");
        var transitive = AloePackageDatabase.ResolveTransitive(store.Index, "root", "1.0.0");
        Assert.That(JsonSerializer.Serialize(transitive.ToPlan()), Is.EqualTo(JsonSerializer.Serialize(exact)));
        Assert.That(JsonSerializer.Serialize(exact), Does.StartWith("{\"formatVersion\":1,"));
        Assert.That(JsonSerializer.Serialize(AloePackageDatabase.ResolveRange(store.Index, "root", ">=1.0.0 <2.0.0")),
            Does.StartWith("{\"formatVersion\":2,"));
    }

    [Test]
    public void ExistingExactResolvers_StillRejectRangedDependencies()
    {
        using var store = new Store();
        store.Add("lib", "1.0.0");
        store.Add("app", "1.0.0", [("lib", "1.x")]);
        Assert.Throws<InvalidDataException>(() => AloePackageDatabase.Resolve(store.Index, "app", "1.0.0"));
        Assert.That(AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0").Packages, Has.Count.EqualTo(2));
    }

    [Test]
    public void InvalidDependencyRange_InMetadataIsAnError()
    {
        using var store = new Store();
        store.Add("app", "1.0.0", [("lib", "^1.0.0")]);
        Assert.Throws<InvalidDataException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.0.0"));
    }

    [Test]
    public void Lock_IsPreferredOverNewerVersions()
    {
        using var store = new Store();
        store.Add("lib", "1.0.0");
        store.Add("app", "1.0.0", [("lib", "1.x")]);
        var document = AloePackageDatabase.UpdateLock(store.Index, "app", "1.x", store.Lock);
        Assert.That(document.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "lib@1.0.0", "app@1.0.0" }));
        store.Add("lib", "1.5.0");
        store.Add("app", "1.1.0", [("lib", "1.x")]);
        var before = store.Snapshot();
        var locked = AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x", lockPath: store.Lock);
        Assert.That(locked.LockUsed, Is.True);
        Assert.That(locked.Packages.Select(p => $"{p.Name}@{p.Version}"), Is.EqualTo(new[] { "lib@1.0.0", "app@1.0.0" }));
        Assert.That(store.Snapshot(), Is.EqualTo(before));
        Assert.That(AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x").Root.Version, Is.EqualTo("1.1.0"));
    }

    [Test]
    public void Lock_RangeViolationIsAnErrorWithoutReResolving()
    {
        using var store = new Store();
        store.Add("lib", "1.0.0");
        store.Add("app", "1.0.0", [("lib", "1.x")]);
        AloePackageDatabase.UpdateLock(store.Index, "app", "1.x", store.Lock);
        store.Add("app", "2.0.0", [("lib", "1.x")]);
        var root = Assert.Throws<InvalidDataException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "2.x", lockPath: store.Lock));
        Assert.That(root!.Message, Does.Contain("update-lock"));
        store.WriteMetadata("app", "1.0.0", [("lib", ">=1.5.0")]);
        var dependency = Assert.Throws<InvalidDataException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x", lockPath: store.Lock));
        Assert.That(dependency!.Message, Does.Contain("Locked version 'lib@1.0.0' does not satisfy '>=1.5.0'"));
    }

    [Test]
    public void Lock_HashMismatchOrMissingPackageIsAnError()
    {
        using var store = new Store();
        store.Add("lib", "1.0.0");
        store.Add("app", "1.0.0", [("lib", "1.x")]);
        AloePackageDatabase.UpdateLock(store.Index, "app", "1.x", store.Lock);
        File.WriteAllBytes(store.Abc("lib", "1.0.0"), [9, 9, 9]);
        var changed = Assert.Throws<InvalidDataException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x", lockPath: store.Lock));
        Assert.That(changed!.Message, Does.Contain("'lib@1.0.0'"));
        store.Add("extra", "1.0.0");
        store.WriteMetadata("app", "1.0.0", [("lib", "1.x"), ("extra", "1.x")]);
        var missing = Assert.Throws<InvalidDataException>(() => AloePackageDatabase.ResolveTransitive(store.Index, "app", "1.x", lockPath: store.Lock));
        Assert.That(missing!.Message, Does.Contain("does not contain required package 'extra'"));
    }

    [Test]
    public void UpdateLock_ReplacesTheLockExplicitly()
    {
        using var store = new Store();
        store.Add("lib", "1.0.0");
        store.Add("app", "1.0.0", [("lib", "1.x")]);
        AloePackageDatabase.UpdateLock(store.Index, "app", "1.x", store.Lock);
        store.Add("lib", "1.5.0");
        var updated = AloePackageDatabase.UpdateLock(store.Index, "app", "1.x", store.Lock);
        Assert.That(updated.Packages[0].Version, Is.EqualTo("1.5.0"));
        Assert.That(AloePackageDatabase.ReadLock(store.Lock).Packages[0].Version, Is.EqualTo("1.5.0"));
        Assert.That(Directory.GetFiles(store.Root, "*.tmp"), Is.Empty);
        Assert.Throws<IOException>(() => AloePackageDatabase.WriteLock(store.Lock, updated));
    }

    private static Store ConflictGraph(bool solvable, bool reverse = false)
    {
        // app 1.0.0 -> a 1.x, b 0.x. Newest a (1.4.0) wants c >=2.0.0, every b wants c <2.0.0.
        var store = new Store();
        var adds = new List<Action>
        {
            () => store.Add("c", "1.5.0"),
            () => store.Add("c", "2.1.0"),
            () => store.Add("a", "1.4.0", [("c", ">=2.0.0")]),
            () => store.Add("b", "0.2.0", [("c", ">=1.0.0 <2.0.0")]),
            () => store.Add("b", "0.3.0", [("c", ">=1.0.0 <2.0.0")]),
            () => store.Add("app", "1.0.0", [("a", "1.x"), ("b", "0.x")])
        };
        if (solvable) adds.Add(() => store.Add("a", "1.3.0", [("c", "1.x")]));
        if (reverse) adds.Reverse();
        foreach (var add in adds) add();
        return store;
    }

    private sealed class Store : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "aloe-transitive-" + Guid.NewGuid().ToString("N"));
        public string Index => Path.Combine(Root, "package-db.json");
        public string Lock => Path.Combine(Root, "aloe.lock.json");
        public Store() => Directory.CreateDirectory(Root);
        public string Abc(string name, string version) => Path.Combine(Root, name + "@" + version + ".abc");
        public string Meta(string name, string version) => Path.Combine(Root, name + "@" + version + ".meta.json");

        public void Add(string name, string version, (string Name, string Range)[]? dependencies = null)
        {
            File.WriteAllBytes(Abc(name, version), [1, 2, 3]);
            WriteMetadata(name, version, dependencies ?? []);
            AloePackageDatabase.Add(Index, name, version, Abc(name, version), Meta(name, version));
        }

        public void WriteMetadata(string name, string version, (string Name, string Range)[] dependencies) =>
            File.WriteAllText(Meta(name, version), JsonSerializer.Serialize(new
            {
                formatVersion = 1, package = new { name, version },
                dependencies = dependencies.Select(dependency => new { name = dependency.Name, versionRange = dependency.Range })
            }));

        public string[] Snapshot() => Directory.GetFiles(Root).Order(StringComparer.Ordinal)
            .Select(path => Path.GetFileName(path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()).ToArray();

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
