using System.Globalization;
using System.Text;
using Treesi.Domain;

namespace Treesi.Git;

public sealed partial class GitInspector
{
    // The objects behind these ids, in request order, from one `cat-file --batch` process instead of one process each.
    // A missing object or a non-blob fails the read; one over the output limit fails as soon as its header is seen.
    private async Task<IReadOnlyList<byte[]>> ReadBlobsAsync(string root, IReadOnlyList<string> ids, CancellationToken token)
    {
        if (ids.Count == 0) return [];
        var blobs = new List<byte[]>(ids.Count);
        (int ExitCode, bool Stopped) result;
        try
        {
            result = await _git.RunStreamingAsync(root, ["--no-replace-objects", "cat-file", "--batch"],
            async (raw, readToken) =>
            {
                // Headers are read a byte at a time, which the buffer keeps from being a system call each.
                var stream = new BufferedStream(raw, 64 * 1024);
                while (blobs.Count < ids.Count)
                {
                    var header = await ReadHeaderAsync(stream, readToken);
                    var fields = header?.Split(' ');
                    if (fields is not { Length: 3 } || fields[1] != "blob" ||
                        !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                        throw new InspectionException("git_failed", "Git could not read a version of this conflict.");
                    if (size > GitProcess.OutputLimit)
                        throw new InspectionException("output_limit", "A version of this file exceeds the size the merge editor can open.");
                    var content = new byte[size];
                    await stream.ReadExactlyAsync(content, readToken);
                    // Each object is followed by a line feed.
                    var end = new byte[1];
                    await stream.ReadExactlyAsync(end, readToken);
                    blobs.Add(content);
                }
            }, token, string.Join('\n', ids) + "\n");
        }
        catch (EndOfStreamException) { throw new InspectionException("git_failed", "Git could not read a version of this conflict."); }
        if (blobs.Count != ids.Count || result.ExitCode != 0 && !result.Stopped)
            throw new InspectionException("git_failed", "Git could not read a version of this conflict.");
        return blobs;
    }

    // One header line of the batch output, or null when it ends. A header is an id, a type and a size, so it stays short.
    private static async Task<string?> ReadHeaderAsync(Stream stream, CancellationToken token)
    {
        var line = new List<byte>(96);
        var one = new byte[1];
        while (await stream.ReadAsync(one, token) == 1)
        {
            if (one[0] == (byte)'\n') return Encoding.ASCII.GetString([.. line]);
            if (line.Count >= 256) return null;
            line.Add(one[0]);
        }
        return null;
    }
}
