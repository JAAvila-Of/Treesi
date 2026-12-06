namespace Treesi.Desktop;

public enum FragmentLanguage
{
    Plain, CSharp, Json, JsonWithComments, JavaScript, TypeScript, Python, Rust, Go, Java, Shell, Yaml, Toml, Markdown,
}

internal enum FragmentComments { None, CStyle, Hash, HashAtBoundary, NestedCStyle }

internal sealed record FragmentSyntax(
    FragmentComments Comments,
    HashSet<string> Keywords,
    bool SingleQuotes = true,
    bool Backticks = false,
    bool TripleQuotes = false,
    bool MultilineQuotes = false)
{
    private static readonly FragmentSyntax Plain = new(FragmentComments.None, []);
    private static readonly FragmentSyntax Json = new(FragmentComments.None, Words("true false null"), SingleQuotes: false);
    private static readonly FragmentSyntax JsonWithComments = Json with { Comments = FragmentComments.CStyle };
    private static readonly FragmentSyntax CSharp = new(FragmentComments.CStyle, Words(
        "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while " +
        "add alias and ascending async await by descending dynamic equals file from get global group init into join let managed nameof not notnull on or orderby partial record remove required scoped select set unmanaged value var when where with yield"));
    private const string JavaScriptWords =
        "async await break case catch class const continue debugger default delete do else export extends false finally for function if import in instanceof let new null of return static super switch this throw true try typeof undefined var void while with yield";
    private static readonly FragmentSyntax JavaScript = new(FragmentComments.CStyle, Words(JavaScriptWords), Backticks: true);
    private static readonly FragmentSyntax TypeScript = JavaScript with
    {
        Keywords = Words(JavaScriptWords +
        " abstract any as asserts boolean declare enum implements infer interface is keyof module namespace never number object private protected public readonly satisfies string symbol type unknown")
    };
    private static readonly FragmentSyntax Python = new(FragmentComments.Hash, Words(
        "False None True and as assert async await break case class continue def del elif else except finally for from global if import in is lambda match nonlocal not or pass raise return try type while with yield"), TripleQuotes: true);
    private static readonly FragmentSyntax Rust = new(FragmentComments.NestedCStyle, Words(
        "as async await break const continue crate dyn else enum extern false fn for gen if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while"));
    private static readonly FragmentSyntax Go = new(FragmentComments.CStyle, Words(
        "break case chan const continue default defer else fallthrough false for func go goto if import interface map nil package range return select struct switch true type var"), Backticks: true);
    private static readonly FragmentSyntax Java = new(FragmentComments.CStyle, Words(
        "abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for goto if implements import instanceof int interface long native new null package permits private protected public record return sealed short static super switch synchronized this throw throws transient true try var void volatile while yield"), TripleQuotes: true);
    private static readonly FragmentSyntax Shell = new(FragmentComments.HashAtBoundary, Words(
        "case do done elif else esac fi for function if in select then time until while"), Backticks: true, MultilineQuotes: true);
    private static readonly FragmentSyntax Yaml = new(FragmentComments.HashAtBoundary, Words(
        "true True TRUE false False FALSE null Null NULL"), MultilineQuotes: true);
    private static readonly FragmentSyntax Toml = new(FragmentComments.Hash, Words("true false inf nan"), TripleQuotes: true);

    internal static FragmentSyntax For(FragmentLanguage language) => language switch
    {
        FragmentLanguage.CSharp => CSharp,
        FragmentLanguage.Json => Json,
        FragmentLanguage.JsonWithComments => JsonWithComments,
        FragmentLanguage.JavaScript => JavaScript,
        FragmentLanguage.TypeScript => TypeScript,
        FragmentLanguage.Python => Python,
        FragmentLanguage.Rust => Rust,
        FragmentLanguage.Go => Go,
        FragmentLanguage.Java => Java,
        FragmentLanguage.Shell => Shell,
        FragmentLanguage.Yaml => Yaml,
        FragmentLanguage.Toml => Toml,
        _ => Plain,
    };

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);
}
