namespace Aloe.CommonLib;

/// <summary>A range one package must satisfy, and who requires it (null for the request itself).</summary>
internal sealed record AloeRequirement(AloePackageIdentity? RequiredBy, string Target, AloePackageVersionRange Range);

/// <summary>
/// The decision 0070 resolver core, independent of where versions and dependencies come from (a local package
/// index or package repositories): one version per name, the unselected required name that is first in ordinal
/// order is decided next, candidates newest first (a soft preferred version first), depth-first backtracking,
/// an attempt limit, first-conflict requirement chains and hard locks.
/// </summary>
internal sealed class AloeDependencySolver(
    Func<string, IReadOnlyList<string>> versionsNewestFirst,
    Func<AloePackageIdentity, IReadOnlyList<(string Name, AloePackageVersionRange Range)>> dependenciesOf,
    int attemptLimit,
    IReadOnlyDictionary<string, string>? locked = null,
    string relockHint = "run update-lock to resolve again",
    IReadOnlyDictionary<string, string>? preferred = null,
    Func<AloePackageIdentity, bool>? lockedExists = null)
{
    private readonly Dictionary<string, List<AloeRequirement>> requirements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> selected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> chains = new(StringComparer.Ordinal);
    private AloePackageResolutionConflict? firstConflict;
    private AloePackageIdentity? root;

    public int Attempts { get; private set; }

    public IReadOnlyDictionary<string, string> Selected => selected;

    public IReadOnlyList<AloeRequirement> RequirementsOf(string name) => requirements[name];

    /// <summary>
    /// Solves the requirements of <paramref name="requester"/> (null: the request itself; otherwise a virtual root
    /// such as a project, which is not resolved itself). Throws <see cref="AloePackageResolutionException"/> on failure.
    /// </summary>
    public void Solve(AloePackageIdentity? requester, IEnumerable<(string Name, AloePackageVersionRange Range)> wanted)
    {
        root = requester;
        if (requester is not null) chains[requester.Name] = [$"{requester.Name} {requester.Version}"];
        foreach (var (name, range) in wanted) Require(new AloeRequirement(requester, name, range));
        if (requirements.Count == 0) return;
        if (!Step())
        {
            var first = requirements.Keys.Order(StringComparer.Ordinal).First();
            throw new AloePackageResolutionException(firstConflict ?? Conflict(first));
        }
    }

    /// <summary>The selected closure reachable from <paramref name="startNames"/>, dependencies first, with selected dependencies.</summary>
    public IReadOnlyList<(AloePackageIdentity Identity, AloePackageIdentity[] Dependencies)> Order(IEnumerable<string> startNames)
    {
        var result = new List<(AloePackageIdentity, AloePackageIdentity[])>();
        var states = new Dictionary<string, byte>(StringComparer.Ordinal);
        var path = new List<AloePackageIdentity>();
        foreach (var start in startNames.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var work = new Stack<(AloePackageIdentity Identity, bool Complete)>();
            work.Push((new AloePackageIdentity(start, selected[start]), false));
            while (work.TryPop(out var item))
            {
                var identity = item.Identity;
                var dependencies = dependenciesOf(identity).Select(dependency => dependency.Name)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Select(name => new AloePackageIdentity(name, selected[name])).ToArray();
                if (item.Complete)
                {
                    path.RemoveAt(path.Count - 1);
                    states[identity.Name] = 2;
                    result.Add((identity, dependencies));
                    continue;
                }
                if (states.TryGetValue(identity.Name, out var state))
                {
                    if (state == 2) continue;
                    var cycle = string.Join(" -> ", path.Append(identity).Select(node => $"{node.Name}@{node.Version}"));
                    throw new InvalidDataException($"Package dependency cycle: {cycle}");
                }
                states[identity.Name] = 1;
                path.Add(identity);
                work.Push((identity, true));
                for (var i = dependencies.Length - 1; i >= 0; i--) work.Push((dependencies[i], false));
            }
        }
        return result;
    }

    private bool Step()
    {
        var next = requirements.Keys.Where(target => !selected.ContainsKey(target))
            .OrderBy(target => target, StringComparer.Ordinal).FirstOrDefault();
        if (next is null) return true;
        var wanted = requirements[next];
        var candidates = Candidates(next, wanted);
        if (candidates.Count == 0)
        {
            firstConflict ??= Conflict(next);
            return false;
        }
        foreach (var version in candidates)
        {
            if (++Attempts > attemptLimit)
                throw new AloePackageResolutionException(
                    $"Package resolution search limit reached after {attemptLimit} attempts; raise the limit with --max-attempts.");
            var identity = new AloePackageIdentity(next, version);
            var dependencies = dependenciesOf(identity);
            selected[next] = version;
            chains[next] = [.. ChainOf(wanted[0].RequiredBy), $"{next} {version}"];
            var added = new List<AloeRequirement>();
            var consistent = true;
            foreach (var dependency in dependencies)
            {
                if (root is not null && dependency.Name == root.Name)
                    throw new InvalidDataException(
                        $"Package dependency cycle: {string.Join(" -> ", chains[next])} -> {root.Name} {root.Version}");
                var requirement = new AloeRequirement(identity, dependency.Name, dependency.Range);
                Require(requirement);
                added.Add(requirement);
                if (selected.TryGetValue(dependency.Name, out var chosen) && !dependency.Range.Contains(chosen))
                {
                    firstConflict ??= Conflict(dependency.Name);
                    consistent = false;
                    break;
                }
            }
            if (consistent && Step()) return true;
            for (var i = added.Count - 1; i >= 0; i--)
            {
                var list = requirements[added[i].Target];
                list.RemoveAt(list.Count - 1);
                if (list.Count == 0) requirements.Remove(added[i].Target);
            }
            selected.Remove(next);
            chains.Remove(next);
        }
        return false;
    }

    private IReadOnlyList<string> Candidates(string name, List<AloeRequirement> wanted)
    {
        if (locked is not null)
        {
            if (!locked.TryGetValue(name, out var version))
                throw new InvalidDataException($"The lock does not contain required package '{name}'; {relockHint}.");
            var violated = wanted.FirstOrDefault(requirement => !requirement.Range.Contains(version));
            if (violated is not null)
                throw new InvalidDataException(
                    $"Locked version '{name}@{version}' does not satisfy '{violated.Range.Text}' required by " +
                    $"{Describe(violated.RequiredBy)}; {relockHint}.");
            if (lockedExists is not null && !lockedExists(new AloePackageIdentity(name, version)))
                throw new KeyNotFoundException($"Locked package '{name}' version '{version}' was not found.");
            return [version];
        }
        var matching = versionsNewestFirst(name).Where(version => wanted.All(requirement => requirement.Range.Contains(version))).ToList();
        if (preferred is not null && preferred.TryGetValue(name, out var keep) && matching.Remove(keep))
            matching.Insert(0, keep);
        return matching;
    }

    private void Require(AloeRequirement requirement)
    {
        if (!requirements.TryGetValue(requirement.Target, out var list))
            requirements[requirement.Target] = list = [];
        list.Add(requirement);
    }

    private IEnumerable<string> ChainOf(AloePackageIdentity? identity) =>
        identity is null ? [] : chains[identity.Name];

    private string Describe(AloePackageIdentity? identity) =>
        identity is null ? "the request" : string.Join(" → ", chains[identity.Name]);

    private AloePackageResolutionConflict Conflict(string name)
    {
        var lines = requirements[name].Select(requirement => requirement.RequiredBy is null
            ? $"request requires {name} {requirement.Range.Text}"
            : $"{string.Join(" → ", chains[requirement.RequiredBy.Name])} requires {name} {requirement.Range.Text}").ToList();
        if (selected.ContainsKey(name))
            lines.Add($"{string.Join(" → ", chains[name])} was selected");
        else if (versionsNewestFirst(name).Count == 0)
            lines.Add($"no indexed version of {name}");
        return new AloePackageResolutionConflict(name, lines);
    }
}
