using System.Globalization;

namespace Treesi.Desktop;

/// <summary>How commit dates read in commit details, such as the graph's commit panel and the merge editor's sides.</summary>
internal static class CommitDates
{
    /// <summary>An ISO 8601 author date in local time, such as "Tue, Mar 3, 2026 at 14:05"; text that is not a date stays as it is.</summary>
    public static string Describe(string authoredAt) =>
        DateTimeOffset.TryParse(authoredAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToLocalTime().ToString("ddd, MMM d, yyyy 'at' HH:mm", CultureInfo.InvariantCulture) : authoredAt;
}
