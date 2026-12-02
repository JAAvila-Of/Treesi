using Treesi.Domain;

namespace Treesi.Application;

public enum RemoteSyncAction { Fetch, Pull, Push }

public sealed record RemoteSyncPlan(string Remote, string Branch, string TrackingReference, string FetchAddress, string PushAddress);
public sealed record RepositoryRemote(string Name, string? FetchAddress, string? PushAddress, bool CanTrack, bool CanPublish);
public sealed record RemoteBranch(string Remote, string Name);
public sealed record RepositoryRemotes(IReadOnlyList<RepositoryRemote> Remotes, IReadOnlyList<RemoteBranch> Branches);

public sealed class RemoteCredentials(string user, string token)
{
    public string User { get; } = user;
    public string Token { get; } = token;
    public override string ToString() => "[redacted]";
}

public interface IRepositorySync
{
    Task<RemoteSyncPlan> DescribeSyncAsync(RepositoryWriteTarget target, CancellationToken token);
    Task SyncAsync(RepositoryWriteTarget target, RemoteSyncPlan plan, RemoteSyncAction action, RemoteCredentials? credentials, CancellationToken token);
}

public interface IRepositoryRemoteConfiguration
{
    Task<RepositoryRemotes> ReadRemotesAsync(RepositoryWriteTarget target, CancellationToken token);
    Task SaveRemoteAsync(RepositoryWriteTarget target, string name, string address, RepositoryRemote? existing, CancellationToken token);
    Task TrackBranchAsync(RepositoryWriteTarget target, RepositoryRemote remote, string branch, RemoteCredentials? credentials, CancellationToken token);
    Task PublishBranchAsync(RepositoryWriteTarget target, RepositoryRemote remote, RemoteCredentials? credentials, CancellationToken token);
}

public sealed class RepositorySyncService(IRepositorySync sync, IRepositoryRemoteConfiguration? configuration = null)
{
    public bool SupportsRemoteConfiguration => configuration is not null;

    public Task<RepositoryRemotes> ReadRemotesAsync(RepositoryWriteTarget target, CancellationToken token = default)
    {
        ValidateRepository(target);
        return Configuration.ReadRemotesAsync(target, token);
    }

    public Task SaveRemoteAsync(RepositoryWriteTarget target, string name, string address, RepositoryRemote? existing, CancellationToken token = default)
    {
        ValidateRepository(target);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || string.IsNullOrWhiteSpace(address) || address.Length > 2048)
            throw new InspectionException("invalid_remote", "Enter a remote name and address.");
        return Configuration.SaveRemoteAsync(target, name, address, existing, token);
    }

    public Task TrackBranchAsync(RepositoryWriteTarget target, RepositoryRemote remote, string branch, RemoteCredentials? credentials, CancellationToken token = default)
    {
        Validate(target);
        ValidateCredentials(credentials);
        if (string.IsNullOrWhiteSpace(branch) || branch.Length > 1024 || branch.Any(char.IsControl))
            throw new InspectionException("invalid_branch", "Enter the name of an existing remote branch.");
        return Configuration.TrackBranchAsync(target, remote, branch, credentials, token);
    }

    public Task PublishBranchAsync(RepositoryWriteTarget target, RepositoryRemote remote, RemoteCredentials? credentials, CancellationToken token = default)
    {
        Validate(target);
        ValidateCredentials(credentials);
        return Configuration.PublishBranchAsync(target, remote, credentials, token);
    }

    private IRepositoryRemoteConfiguration Configuration => configuration ??
        throw new InspectionException("remote_configuration_unavailable", "Remote configuration is unavailable.");

    public Task<RemoteSyncPlan> DescribeAsync(RepositoryWriteTarget target, CancellationToken token = default)
    {
        Validate(target);
        return sync.DescribeSyncAsync(target, token);
    }

    public Task RunAsync(RepositoryWriteTarget target, RemoteSyncPlan plan, RemoteSyncAction action, RemoteCredentials? credentials, CancellationToken token = default)
    {
        Validate(target);
        if (!Enum.IsDefined(action)) throw new InspectionException("invalid_sync_action", "Choose Fetch, Pull, or Push.");
        ValidateCredentials(credentials);
        return sync.SyncAsync(target, plan, action, credentials, token);
    }

    private static void ValidateCredentials(RemoteCredentials? credentials)
    {
        if (credentials is not null && (string.IsNullOrWhiteSpace(credentials.User) || credentials.User.Length > 256 ||
            credentials.User.Any(c => char.IsControl(c) || c == ':') || string.IsNullOrWhiteSpace(credentials.Token) ||
            credentials.Token.Length > 4096 || credentials.Token.Any(char.IsControl)))
            throw new InspectionException("invalid_credentials", "Enter a username and access token, or leave both fields blank.");
    }

    private static void Validate(RepositoryWriteTarget target)
    {
        ValidateRepository(target);
        if (string.IsNullOrWhiteSpace(target.Branch) || string.IsNullOrWhiteSpace(target.Revision))
            throw new InspectionException("sync_unavailable", "Check out a local branch with a commit before syncing.");
    }

    private static void ValidateRepository(RepositoryWriteTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Root) || target.Root.Contains('\0') || !Path.IsPathFullyQualified(target.Root))
            throw new InspectionException("invalid_path", "Choose an open working folder for this action.");
    }
}
