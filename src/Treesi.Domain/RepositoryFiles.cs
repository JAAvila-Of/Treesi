namespace Treesi.Domain;

public enum RepositoryEntryKind { Directory, File, SymbolicLink, Submodule }

public sealed record RepositoryTree(string Root, string Revision, string CommitId);
/// <summary>What a working folder has checked out. Branch is a full local reference, or null when detached.</summary>
public sealed record CheckedOutRevision(string? Branch, string? CommitId);
public sealed record RepositoryEntry(string Path, string Name, RepositoryEntryKind Kind);
public sealed record RepositoryFileContent(string? Text, int LineCount);
public sealed record BlameLine(int Number, string CommitId, string Author, string Date, string Summary, string Text)
{
    public string ShortCommit => CommitId[..8];
}
