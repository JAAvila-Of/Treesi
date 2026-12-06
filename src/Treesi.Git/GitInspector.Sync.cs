using System.Text;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector : IRepositorySync
{
    private static readonly string[] FetchHooks = ["reference-transaction"];
    private static readonly string[] PullHooks = ["reference-transaction", "post-merge", "post-index-change"];
    private static readonly string[] PushHooks = ["pre-push", "reference-transaction"];
    private readonly bool _allowLocalSyncForTests;
    private readonly string? _testCertificateAuthority;

    internal GitInspector(bool allowLocalSyncForTests) : this() => _allowLocalSyncForTests = allowLocalSyncForTests;
    internal GitInspector(bool allowLocalSyncForTests, Func<IReadOnlyList<string>, GitResult?> substitute) : this(allowLocalSyncForTests) =>
        _git.Substitute = substitute;
    internal GitInspector(string testCertificateAuthority, TimeSpan transferTimeout) : this(commandTimeout: transferTimeout) =>
        _testCertificateAuthority = testCertificateAuthority;

    public Task<RemoteSyncPlan> DescribeSyncAsync(RepositoryWriteTarget target, CancellationToken token) =>
        WithWriteScopeAsync(target, [], token, root => ReadSyncPlanAsync(root, target, token));

    public Task SyncAsync(RepositoryWriteTarget target, RemoteSyncPlan plan, RemoteSyncAction action, RemoteCredentials? credentials, CancellationToken token) =>
        WithWriteScopeAsync(target, action switch
        {
            RemoteSyncAction.Fetch => FetchHooks,
            RemoteSyncAction.Pull => PullHooks,
            RemoteSyncAction.Push => PushHooks,
            _ => throw new InspectionException("invalid_sync_action", "Choose Fetch, Pull, or Push."),
        }, token, async root =>
        {
            var current = await ReadSyncPlanAsync(root, target, token);
            if (current != plan) throw new InspectionException("upstream_changed", "The upstream or remote address changed. Reopen Sync.");
            if (action == RemoteSyncAction.Pull) await RequireCleanTreeAsync(root, token);

            if (action == RemoteSyncAction.Push)
            {
                await PushBranchAsync(root, plan.PushAddress, target.Revision!, plan.Branch, credentials, token);
                return true;
            }

            await FetchBranchAsync(root, plan.FetchAddress, plan.Branch, plan.TrackingReference, credentials, token);
            if (action == RemoteSyncAction.Fetch) return true;

            await VerifyWriteHeadAsync(root, target, token);
            await RequireCleanTreeAsync(root, token);
            var incoming = await ResolveCommitAsync(root, plan.TrackingReference, token);
            if (incoming != target.Revision)
            {
                var ancestor = await _git.RunAsync(root, ["--no-replace-objects", "merge-base", "--is-ancestor", target.Revision!, incoming], token);
                if (ancestor.ExitCode != 0)
                {
                    var alreadyAhead = await _git.RunAsync(root, ["--no-replace-objects", "merge-base", "--is-ancestor", incoming, target.Revision!], token);
                    if (alreadyAhead.ExitCode == 0) return true;
                    throw new InspectionException("non_fast_forward", "Upstream was fetched. The branches diverged or their history is unavailable. The current branch was kept.");
                }
                await VerifyWriteHeadAsync(root, target, token);
                await WriteAsync(root, ["merge", "--ff-only", "--no-autostash", "--no-overwrite-ignore",
                    "--no-gpg-sign", "--no-edit", "--", incoming],
                    "Upstream was fetched, but Git refused to advance the current branch.", token);
            }
            return true;
        });

    private async Task<RemoteSyncPlan> ReadSyncPlanAsync(string root, RepositoryWriteTarget target, CancellationToken token)
    {
        if (target.Branch is null || !target.Branch.StartsWith("refs/heads/", StringComparison.Ordinal) ||
            !RevisionEndpoints.IsCommitId(target.Revision))
            throw new InspectionException("sync_unavailable", "Check out a local branch with a commit before syncing.");
        var configuration = await ReadRemoteConfigurationAsync(root, token);

        const string format = "--format=%(refname)%00%(upstream:remotename)%00%(upstream:remoteref)%00%(upstream)";
        var upstream = await RunAsync(root, ["for-each-ref", "--count=1", format, target.Branch], token);
        var fields = upstream.Output.TrimEnd('\r', '\n').Split('\0');
        if (fields.Length != 4 || fields[0] != target.Branch || !ValidRemoteName(fields[1]) ||
            !fields[2].StartsWith("refs/heads/", StringComparison.Ordinal) ||
            !fields[3].StartsWith("refs/remotes/" + fields[1] + "/", StringComparison.Ordinal) ||
            !await ValidRefAsync(root, fields[2], token) || !await ValidRefAsync(root, fields[3], token))
            throw HasConfiguredUpstream(configuration, target.Branch)
                ? new InspectionException("unsupported_upstream", "This branch uses an upstream configuration that Treesi cannot sync.")
                : new InspectionException("upstream_unavailable", "This branch has no upstream.");
        var fetchAddress = await ReadRemoteUrlAsync(root, fields[1], push: false, token);
        var pushAddress = await ReadRemoteUrlAsync(root, fields[1], push: true, token);
        return new(fields[1], fields[2], fields[3], fetchAddress, pushAddress);
    }

    private static bool ValidRemoteName(string name) => name.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(name[0]) &&
        name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private async Task<bool> ValidRefAsync(string root, string name, CancellationToken token) =>
        name.Length <= 1024 && (await _git.RunAsync(root, ["check-ref-format", name], token)).ExitCode == 0;

    private async Task<string> ReadRemoteUrlAsync(string root, string remote, bool push, CancellationToken token)
    {
        string[] args = push ? ["remote", "get-url", "--push", "--all", "--", remote] :
            ["remote", "get-url", "--all", "--", remote];
        var result = await RunAsync(root, args, token);
        var address = result.Output.TrimEnd('\r', '\n');
        if (ValidRemoteAddress(address)) return address;
        throw new InspectionException("unsupported_remote", "Sync requires one HTTPS address per direction, without embedded credentials or a query.");
    }

    private bool ValidRemoteAddress(string address)
    {
        if (address.Length is > 0 and <= 2048 && !address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            if (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
                uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
                !address.Contains('\\')) return true;
            if (_allowLocalSyncForTests && Path.IsPathFullyQualified(address) && Directory.Exists(address)) return true;
        }
        return false;
    }

    private Task FetchBranchAsync(string root, string address, string branch, string tracking, RemoteCredentials? credentials, CancellationToken token) =>
        TransferAsync(root, address, ["fetch", "--no-tags", "--no-prune", "--no-prune-tags", "--no-recurse-submodules",
            "--no-auto-maintenance", "--no-write-commit-graph", "--no-write-fetch-head", "--", address, "+" + branch + ":" + tracking],
            credentials, "Fetch failed. Check the branch name, remote address, access and connection.", token);

    private Task<GitResult> PushBranchAsync(string root, string address, string revision, string branch,
        RemoteCredentials? credentials, CancellationToken token, bool createOnly = false)
    {
        string[] args = ["push", "--porcelain", "--no-signed", "--no-follow-tags", "--recurse-submodules=no"];
        if (createOnly)
            args = [.. args, "--force-with-lease=" + branch + ":"];
        return TransferAsync(root, address, [.. args, "--", address, revision + ":" + branch], credentials,
            createOnly ? "Could not publish a new branch. If it already exists, use Fetch & track. Otherwise, check access and connection."
                : "Push was rejected. Check access and fetch before trying again.", token);
    }

    private async Task RequireCleanTreeAsync(string root, CancellationToken token)
    {
        var mergeOptions = await _git.RunAsync(root, ["config", "--get-regexp", "^branch\\..*\\.mergeoptions$"], token);
        var verifySignatures = await _git.RunAsync(root, ["config", "--type=bool", "--get", "merge.verifySignatures"], token);
        if (mergeOptions.ExitCode != 1 || (verifySignatures.ExitCode != 1 &&
            (verifySignatures.ExitCode != 0 || verifySignatures.Output.Trim() != "false")))
            throw new InspectionException("custom_merge_configuration", "This repository uses custom merge options or signature verification. Pull in your configured Git client.");
        if ((await ReadWorkingStatusAsync(root, token)).Count != 0)
            throw new InspectionException("working_tree_dirty", "Commit or move your local changes before pulling.");
    }

    private async Task<GitResult> TransferAsync(string root, string address, string[] args, RemoteCredentials? credentials, string failure, CancellationToken token)
    {
        var https = address.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!https && (!_allowLocalSyncForTests || credentials is not null))
            throw new InspectionException("unsupported_remote", "Credentials require an HTTPS remote.");
        var authorization = credentials is null ? null : "Authorization: Basic " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials.User + ":" + credentials.Token));
        var transfer = new GitProcess(gitExecutable, commandTimeout ?? TimeSpan.FromMinutes(2), _git.UserBaseline);
        string[] trust = _testCertificateAuthority is { } certificate
            ? ["-c", "http.sslCAInfo=" + certificate, "-c", "http.proxy="] : [];
        // Git for Windows can use the fixture's CA file through OpenSSL without changing system trust.
        if (_testCertificateAuthority is not null && OperatingSystem.IsWindows())
            trust = [.. trust, "-c", "http.sslBackend=openssl"];
        var result = await transfer.RunAsync(root, ["--no-replace-objects", "-c", "core.hooksPath=/dev/null", "-c", "core.askPass=",
            "-c", "credential.helper=", "-c", "http.sslVerify=true", "-c", "http.followRedirects=false",
            "-c", "http.lowSpeedLimit=1024", "-c", "http.lowSpeedTime=20", "-c", "push.pushOption=",
            "-c", "transfer.bundleURI=false", .. trust, .. args], token, network: new(https ? "https" : "file", authorization));
        if (result.ExitCode != 0) throw new InspectionException("sync_failed", failure);
        return result;
    }
}
