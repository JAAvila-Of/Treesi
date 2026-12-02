using System.Globalization;
using Treesi.Application;
using Treesi.Domain;

namespace Treesi.Cli;

public static partial class CommandLine
{
    private static string[] AvailableCommands(IRevisionService? revisions, IHistoryService? history, IGraphService? graphs, IWorktreeService? worktrees, ICommitSearchService? commitSearch = null, ITextSearchService? textSearch = null)
    {
        var commands = new List<string> { "capabilities", "inspect", "diff", "conflict" };
        if (revisions is not null) commands.AddRange(["references", "compare", "revision-diff"]);
        if (history is not null) commands.AddRange(["history", "commit"]);
        if (history is not null && revisions is not null) commands.AddRange(["commit-files", "commit-diff"]);
        if (graphs is not null) commands.Add("graph");
        if (worktrees is not null) commands.Add("worktrees");
        if (commitSearch is not null) commands.Add("search-commits");
        if (textSearch is not null) commands.Add("search-text");
        return commands.ToArray();
    }

    private static async Task<object> ReadConflictAsync(IInspectionService inspector, string repository, string path, CancellationToken token)
    {
        var conflict = await inspector.ReadConflictModelAsync(repository, path, token)
            ?? throw new InspectionException("unsupported_conflict", "The file is not a supported text conflict.");
        // The fingerprint is an internal write guard and stays out of the read-only contract.
        return new
        {
            path = conflict.Path,
            operation = conflict.Operation,
            mode = conflict.Model.Mode,
            current = conflict.Current,
            incoming = conflict.Incoming,
            regions = conflict.Model.Regions.Select(region => new { kind = region.Kind, @base = region.Base, current = region.Current, incoming = region.Incoming }).ToArray()
        };
    }

    private static IHistoryService RequireHistory(IHistoryService? service) => service ?? throw new InspectionException("capability_unavailable", "This host has no history service.");

    private static async Task<CommitGraphPage> ReadGraphAsync(IGraphService service, string repository, string[] flags, CancellationToken token)
    {
        var query = new GraphQuery(); var seen = new HashSet<string>(StringComparer.Ordinal);
        if (flags.Length % 2 != 0) throw GraphUsage();
        for (var i = 0; i < flags.Length; i += 2)
        {
            if (!seen.Add(flags[i])) throw GraphUsage();
            query = flags[i] switch
            {
                "--start" => query with { Reference = flags[i + 1] },
                "--limit" => query with { Limit = int.TryParse(flags[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ? limit : throw GraphUsage() },
                _ => throw GraphUsage()
            };
        }
        return await service.ReadAsync(repository, query, token);
    }

    private static InspectionException GraphUsage() => new("usage", "Usage: graph <repository> [--start <local-reference-or-commit>] [--limit 1..1000]");

    private static async Task<HistoryPage> ReadHistoryAsync(IHistoryService service, string repository, string[] flags, CancellationToken token)
    {
        var query = new HistoryQuery(); var seen = new HashSet<string>(StringComparer.Ordinal);
        if (flags.Length % 2 != 0) throw HistoryUsage();
        for (var index = 0; index < flags.Length; index += 2)
        {
            if (!seen.Add(flags[index])) throw HistoryUsage();
            var value = flags[index + 1];
            query = flags[index] switch
            {
                "--start" => query with { Start = value },
                "--path" => query with { Path = value },
                "--offset" => query with { Offset = ParseHistoryInteger(value) },
                "--limit" => query with { Limit = ParseHistoryInteger(value) },
                _ => throw HistoryUsage()
            };
        }
        return await service.PageAsync(repository, query, token);
    }

    /// <summary>Searches commit messages, authors and IDs as literal text; <c>--scope current</c> limits it to the checked-out branch.</summary>
    private static async Task<CommitSearchResult> SearchCommitsAsync(ICommitSearchService service, string repository, string text, string[] flags, CancellationToken token)
    {
        var query = new CommitSearchQuery(text); var seen = new HashSet<string>(StringComparer.Ordinal);
        if (flags.Length % 2 != 0) throw SearchUsage();
        for (var index = 0; index < flags.Length; index += 2)
        {
            if (!seen.Add(flags[index])) throw SearchUsage();
            var value = flags[index + 1];
            query = flags[index] switch
            {
                "--scope" => query with { Scope = value switch { "all" => CommitSearchScope.AllReferences, "current" => CommitSearchScope.CurrentBranch, _ => throw SearchUsage() } },
                "--limit" => query with { Limit = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ? limit : throw SearchUsage() },
                _ => throw SearchUsage()
            };
        }
        return await service.SearchAsync(repository, query, token);
    }

    /// <summary>Searches file contents; text is literal unless <c>--regex</c> is given.</summary>
    private static async Task<TextSearchResult> SearchTextAsync(ITextSearchService service, string repository, string text, string[] flags, CancellationToken token)
    {
        var query = new TextSearchQuery(text); var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < flags.Length; index++)
        {
            if (!seen.Add(flags[index])) throw TextUsage();
            string Value() => index + 1 < flags.Length ? flags[++index] : throw TextUsage();
            query = flags[index] switch
            {
                "--source" => query with { Source = Value() switch { "working" => TextSearchSource.WorkingCopy, "committed" => TextSearchSource.Committed, _ => throw TextUsage() } },
                "--mask" => query with { FileMasks = TextSearchQuery.ParseMasks(Value()) },
                "--limit" => query with { Limit = int.TryParse(Value(), NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ? limit : throw TextUsage() },
                "--match-case" => query with { MatchCase = true },
                "--whole-word" => query with { WholeWord = true },
                "--regex" => query with { Regex = true },
                _ => throw TextUsage()
            };
        }
        return await service.SearchAsync(repository, query, token);
    }

    private static InspectionException TextUsage() => new("usage",
        "Usage: search-text <repository> <text> [--source working|committed] [--mask \"*.cs,*.md\"] [--match-case] [--whole-word] [--regex] [--limit 1..200]");

    private static InspectionException SearchUsage() => new("usage", "Usage: search-commits <repository> <text> [--scope all|current] [--limit 1..50]");

    private static int ParseHistoryInteger(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : throw HistoryUsage();

    private static (int Parent, DiffOptions Options) ParseCommitFlags(string[] flags, bool allowDiff)
    {
        if (flags.Length % 2 != 0) throw HistoryUsage();
        var parent = 1; var seen = new HashSet<string>(StringComparer.Ordinal); var diff = new List<string>();
        for (var index = 0; index < flags.Length; index += 2)
        {
            if (!seen.Add(flags[index])) throw HistoryUsage();
            if (flags[index] == "--parent") parent = ParseHistoryInteger(flags[index + 1]);
            else if (allowDiff && flags[index] is "--context" or "--whitespace") diff.AddRange([flags[index], flags[index + 1]]);
            else throw HistoryUsage();
        }
        return (parent, ParseDiffFlags(diff.ToArray()).Options);
    }

    private static async Task<RevisionComparison> ReadCommitFilesAsync(IHistoryService history, IRevisionService revisions, string repository, string revision, string[] flags, CancellationToken token)
    {
        var (parent, _) = ParseCommitFlags(flags, false);
        var detail = await history.CommitAsync(repository, revision, token);
        return await revisions.CompareAsync(detail.Comparison(parent), token);
    }

    private static async Task<FileDiff> ReadCommitDiffAsync(IHistoryService history, IRevisionService revisions, string repository, string revision, string path, string[] flags, CancellationToken token)
    {
        var (parent, options) = ParseCommitFlags(flags, true);
        var detail = await history.CommitAsync(repository, revision, token);
        return await revisions.DiffAsync(detail.Comparison(parent), path, options, token);
    }

    private static InspectionException HistoryUsage() => new("usage", "Usage: history <repository> [--start <revision>] [--path <literal-file>] [--offset 0..10000] [--limit 1..50] | commit <repository> <revision> | commit-files <repository> <revision> [--parent <one-based-index>] | commit-diff <repository> <revision> <literal-file> [--parent <one-based-index>] [--context 0..50|full] [--whitespace <mode>]");
}
