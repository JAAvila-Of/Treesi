using System.Text.RegularExpressions;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRepositoryRemoteConfiguration
{
    public Task<RepositoryRemotes> ReadRemotesAsync(RepositoryWriteTarget target, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, async root =>
        {
            var remotes = await ReadConfiguredRemotesAsync(root, token);
            var result = await RunAsync(root, ["for-each-ref", "--count=1000", "--format=%(refname)%00%(symref)", "refs/remotes/"], token);
            var supported = remotes.Where(remote => remote.CanTrack).Select(remote => remote.Name).ToHashSet(StringComparer.Ordinal);
            var branches = new List<RemoteBranch>();
            foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.TrimEnd('\r').Split('\0');
                const string prefix = "refs/remotes/";
                if (fields.Length != 2 || fields[1].Length != 0 || !fields[0].StartsWith(prefix, StringComparison.Ordinal)) continue;
                var slash = fields[0].IndexOf('/', prefix.Length);
                if (slash > prefix.Length)
                {
                    var name = fields[0][prefix.Length..slash];
                    if (supported.Contains(name)) branches.Add(new(name, fields[0][(slash + 1)..]));
                }
            }
            return new RepositoryRemotes(remotes, branches);
        });

    public Task SaveRemoteAsync(RepositoryWriteTarget target, string name, string address, RepositoryRemote? existing, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, async root =>
        {
            if (!ValidRemoteName(name) || name.Contains("..", StringComparison.Ordinal) || name.EndsWith('.') ||
                !await ValidRefAsync(root, $"refs/remotes/{name}/branch", token))
                throw new InspectionException("invalid_remote_name", "Use a Git remote name with letters, digits, dots, dashes or underscores.");
            if (!ValidRemoteAddress(address))
                throw new InspectionException("unsupported_remote", "Enter an HTTPS URL without embedded credentials, a query or a fragment.");
            var current = (await ReadConfiguredRemotesAsync(root, token)).SingleOrDefault(item => item.Name == name);
            if (existing is null)
            {
                if (current is not null) throw new InspectionException("remote_exists", "A remote already uses this name.");
                await WriteAsync(root, ["remote", "add", "--", name, address], "Git could not add the remote.", token);
            }
            else
            {
                if (current != existing || current.FetchAddress is not { } old)
                    throw new InspectionException("remote_changed", "The remote configuration changed. Reopen Sync to review it.");
                var local = await _git.RunAsync(root, ["config", "--local", "--no-includes", "--null", "--get-all", $"remote.{name}.url"], token);
                if (local.ExitCode != 0 || local.Output != old + "\0")
                    throw new InspectionException("unsupported_remote_configuration", "This address is defined outside the local repository config. Edit it in your configured Git client.");
                await WriteAsync(root, ["remote", "set-url", "--", name, address, "^" + Regex.Escape(old) + "$"],
                    "Git could not change the fetch address. Reopen Sync to review the remote.", token);
            }
            return true;
        });

    public Task TrackBranchAsync(RepositoryWriteTarget target, RepositoryRemote remote, string branch, RemoteCredentials? credentials, CancellationToken token) =>
        WithWriteScopeAsync(target, FetchHooks, token, async root =>
        {
            if (!remote.CanTrack || !ValidRemoteName(remote.Name) || target.Branch is not { } local ||
                !local.StartsWith("refs/heads/", StringComparison.Ordinal) || remote.FetchAddress is not { } address)
                throw new InspectionException("tracking_unavailable", "Choose a supported remote and a checked-out local branch.");
            // A name read back with escapes, such as one that is not UTF-8, is no name Git takes, so its upstream could not be
            // set once the branch was fetched.
            if (!await ValidRefAsync(root, local, token))
                throw new InspectionException("tracking_unavailable", "Choose a supported remote and a checked-out local branch.");
            var source = "refs/heads/" + branch;
            var tracking = $"refs/remotes/{remote.Name}/{branch}";
            if (!await ValidRefAsync(root, source, token) || !await ValidRefAsync(root, tracking, token))
                throw new InspectionException("invalid_branch", "Enter a valid remote branch name.");
            await VerifyRemoteAsync(root, remote, token);
            await FetchBranchAsync(root, address, source, tracking, credentials, token);
            await VerifyWriteHeadAsync(root, target, token);
            await VerifyRemoteAsync(root, remote, token);
            await SetUpstreamAsync(root, local, tracking, token);
            return true;
        });

    public Task PublishBranchAsync(RepositoryWriteTarget target, RepositoryRemote remote, RemoteCredentials? credentials, CancellationToken token) =>
        WithWriteScopeAsync(target, PushHooks, token, async root =>
        {
            if (!remote.CanPublish || !ValidRemoteName(remote.Name) || target.Branch is not { } branch ||
                !branch.StartsWith("refs/heads/", StringComparison.Ordinal) || !RevisionEndpoints.IsCommitId(target.Revision))
                throw new InspectionException("publish_unavailable", "Choose a local branch and a remote with a shared fetch and push address.");
            var tracking = $"refs/remotes/{remote.Name}/{branch["refs/heads/".Length..]}";
            if (!await ValidRefAsync(root, branch, token) || !await ValidRefAsync(root, tracking, token))
                throw new InspectionException("publish_unavailable", "This branch name cannot be published on the chosen remote.");

            await VerifyRemoteAsync(root, remote, token, branch);
            GitResult result;
            try
            {
                result = await PushBranchAsync(root, remote.PushAddress!, target.Revision!, branch, credentials, token, createOnly: true);
            }
            catch (InspectionException exception) when (exception.Code == "timeout")
            {
                throw new InspectionException("publish_unconfirmed", "The connection timed out before Git confirmed publication. Check the remote before trying again.");
            }
            // Git can report an existing ref at the exact same commit as up to date without testing the lease.
            if (!result.Output.Split('\n').Any(line => line.StartsWith("*\t", StringComparison.Ordinal) &&
                line.Contains(":" + branch + "\t", StringComparison.Ordinal)))
                throw new InspectionException("branch_not_created", "The branch already exists or Git could not confirm its creation. Use Fetch & track to follow it.");

            try
            {
                await VerifyWriteHeadAsync(root, target, token);
                await VerifyRemoteAsync(root, remote, token, branch);
                await FetchBranchAsync(root, remote.FetchAddress!, branch, tracking, credentials, token);
                await VerifyWriteHeadAsync(root, target, token);
                await VerifyRemoteAsync(root, remote, token, branch);
                await SetUpstreamAsync(root, branch, tracking, token);
            }
            catch (InspectionException)
            {
                throw new InspectionException("publish_tracking_incomplete",
                    "The branch was published, but upstream setup did not finish. Reopen Sync and use Fetch & track.");
            }
            return true;
        });

    private async Task SetUpstreamAsync(string root, string local, string tracking, CancellationToken token)
    {
        await WriteAsync(root, ["branch", "--set-upstream-to=" + tracking, "--", local["refs/heads/".Length..]],
            "The branch was fetched, but Git could not set the upstream.", token);
        var configured = await RunAsync(root, ["for-each-ref", "--count=1", "--format=%(upstream)", local], token);
        if (configured.Output.TrimEnd('\r', '\n') != tracking)
            throw new InspectionException("upstream_not_set", "The branch was fetched, but another Git configuration still overrides its upstream.");
    }

    private async Task VerifyRemoteAsync(string root, RepositoryRemote expected, CancellationToken token, string? unpublishedBranch = null)
    {
        var configuration = await ReadRemoteConfigurationAsync(root, token);
        if (!ConfiguredRemotes(configuration).Contains(expected))
            throw new InspectionException("remote_changed", "The remote configuration changed. Reopen Sync to review it.");
        if (unpublishedBranch is not null && HasConfiguredUpstream(configuration, unpublishedBranch))
            throw new InspectionException("upstream_already_configured", "This branch already has an upstream. Reopen Sync to review it.");
    }

    private static bool HasConfiguredUpstream(IEnumerable<(string Key, string Value)> configuration, string branch)
    {
        var key = $"branch.{branch["refs/heads/".Length..]}.";
        return configuration.Any(entry => entry.Key == key + "remote" || entry.Key == key + "merge");
    }

    private async Task<IReadOnlyList<RepositoryRemote>> ReadConfiguredRemotesAsync(string root, CancellationToken token) =>
        ConfiguredRemotes(await ReadRemoteConfigurationAsync(root, token));

    private IReadOnlyList<RepositoryRemote> ConfiguredRemotes((string Key, string Value)[] entries)
    {
        var names = entries.Where(entry => entry.Key.StartsWith("remote.", StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Key[..entry.Key.LastIndexOf('.')])
            .Where(section => section.Length > 7 && ValidRemoteName(section[7..]))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var lookup = entries.ToLookup(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        var remotes = new List<RepositoryRemote>();
        foreach (var section in names)
        {
            var name = section[7..];
            var fetch = SingleSafeAddress(lookup[section + ".url"]);
            var push = lookup.Contains(section + ".pushurl") ? SingleSafeAddress(lookup[section + ".pushurl"]) : fetch;
            var refspecs = lookup[section + ".fetch"];
            var canTrack = fetch is not null && push is not null &&
                refspecs.SequenceEqual([$"+refs/heads/*:refs/remotes/{name}/*"]);
            remotes.Add(new(name, fetch, push, canTrack, canTrack && fetch == push));
        }
        return remotes;
    }

    private string? SingleSafeAddress(IEnumerable<string> entries)
    {
        var addresses = entries.Take(2).ToArray();
        return addresses.Length == 1 && ValidRemoteAddress(addresses[0]) ? addresses[0] : null;
    }

    private async Task<(string Key, string Value)[]> ReadRemoteConfigurationAsync(string root, CancellationToken token)
    {
        var config = await RunAsync(root, ["config", "--includes", "--null", "--list"], token);
        return config.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(item =>
        {
            var separator = item.IndexOf('\n');
            var key = separator < 0 ? item : item[..separator];
            var normalized = key.ToLowerInvariant();
            if (normalized.StartsWith("url.", StringComparison.Ordinal) || normalized.StartsWith("http.", StringComparison.Ordinal) ||
                normalized.StartsWith("credential.", StringComparison.Ordinal) ||
                (normalized.StartsWith("remote.", StringComparison.Ordinal) && normalized.EndsWith(".proxy", StringComparison.Ordinal)) ||
                normalized is "fetch.bundleuri" or "transfer.bundleuri")
                throw new InspectionException("unsafe_remote_configuration", "This repository uses custom URL, HTTP or credential settings. Use your configured Git client.");
            return (key, separator < 0 ? "" : item[(separator + 1)..]);
        }).ToArray();
    }
}
