using System.Text;
using System.Text.Json;

namespace Treesi.Desktop.Launch;

/// <summary>A request to open a folder in the running Treesi window, framed as one line of JSON.</summary>
internal sealed record LaunchRequest(string? Path)
{
    public const int MaximumFrameBytes = 8192;
    private const int ProtocolVersion = 1;

    public static LaunchRequest FromArguments(IReadOnlyList<string> arguments, string workingDirectory)
    {
        var argument = arguments.FirstOrDefault(static value => !string.IsNullOrEmpty(value));
        if (argument is null) return new LaunchRequest((string?)null);
        if (OperatingSystem.IsWindows()) argument = RepairClosingQuote(argument);
        var full = System.IO.Path.GetFullPath(argument, workingDirectory);
        var root = System.IO.Path.GetPathRoot(full);
        return new LaunchRequest(full == root ? full : System.IO.Path.TrimEndingDirectorySeparator(full));
    }

    // Windows argument splitting reads a backslash before a closing quote as an escaped quote, so Explorer's "%V" at a
    // drive root arrives as C:" and treesi "D:\dir\" arrives as D:\dir". A single quote at the end, and nowhere else,
    // can only come from that, because Windows paths cannot contain quotes.
    private static string RepairClosingQuote(string argument) =>
        argument.EndsWith('"') && argument.IndexOf('"') == argument.Length - 1 ? argument[..^1] + '\\' : argument;

    public byte[] Serialize()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", ProtocolVersion);
            if (Path is null) writer.WriteNull("path"); else writer.WriteString("path", Path);
            writer.WriteEndObject();
        }
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    public static LaunchRequest? Parse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length > MaximumFrameBytes || frame.Length == 0 || frame[^1] != (byte)'\n') return null;
        try
        {
            var reader = new Utf8JsonReader(frame[..^1]);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            var versionSeen = false;
            var pathSeen = false;
            string? path = null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                if (!reader.Read()) return null;
                if (name == "version" && !versionSeen)
                {
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var version) || version != ProtocolVersion) return null;
                    versionSeen = true;
                }
                else if (name == "path" && !pathSeen)
                {
                    if (reader.TokenType == JsonTokenType.String) path = reader.GetString();
                    else if (reader.TokenType != JsonTokenType.Null) return null;
                    pathSeen = true;
                }
                else return null;
            }
            if (reader.TokenType != JsonTokenType.EndObject || !versionSeen || !pathSeen) return null;
            if (reader.Read()) return null;
            return new LaunchRequest(path);
        }
        catch (JsonException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
