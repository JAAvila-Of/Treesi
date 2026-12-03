namespace Treesi.Tests;

/// <summary>
/// A merge stopped on three text conflicts: <c>src/Orders.cs</c> (three conflict blocks), <c>config/settings.json</c>
/// and <c>README.md</c> (one each), with <c>src/Util.cs</c> merged cleanly and <c>docs/pricing.md</c> added by the
/// incoming branch.
/// </summary>
internal static class ConflictPlayground
{
    private static readonly string[] Quiet = ["-c", "commit.gpgSign=false", "-c", "core.hooksPath=", "-c", "core.editor=true"];

    // Unchanged lines between the methods, so Git keeps the last conflict apart from the one before it.
    private static readonly string Filler = string.Concat(Enumerable.Range(1, 12).Select(index => $"        public int Value{index}() => {index};\n"));

    private static readonly string OrdersBase =
        "namespace Playground.Orders\n{\n    public sealed class OrderService\n    {\n" +
        "        private readonly decimal _taxRate = 0.21m;\n\n" +
        "        public decimal Total(IReadOnlyList<decimal> lines)\n        {\n            var sum = 0m;\n" +
        "            foreach (var line in lines)\n            {\n                if (line > 0)\n                {\n" +
        "                    sum += line;\n                }\n            }\n" +
        "            return sum * (1 + _taxRate);\n        }\n\n" + Filler +
        "        public string Describe(int id) => $\"Order {id}\";\n    }\n}\n";

    private static readonly string OrdersIncoming = OrdersBase
        .Replace("_taxRate = 0.21m;\n", "_taxRate = 0.21m;\n        private readonly decimal _discount = 0.10m;\n", StringComparison.Ordinal)
        .Replace("sum += line;", "sum += line * (1 - _discount);", StringComparison.Ordinal)
        .Replace("return sum * (1 + _taxRate);", "return Math.Round(sum * (1 + _taxRate), 2, MidpointRounding.AwayFromZero);", StringComparison.Ordinal)
        .Replace("$\"Order {id}\"", "$\"Order {id} (discount {_discount:P0})\"", StringComparison.Ordinal);

    private static readonly string OrdersCurrent = OrdersBase
        .Replace("_taxRate = 0.21m;", "_taxRate = 0.19m;", StringComparison.Ordinal)
        .Replace("if (line > 0)", "if (line >= 0)", StringComparison.Ordinal)
        .Replace("return sum * (1 + _taxRate);", "return decimal.Round(sum * (1 + _taxRate), 2);", StringComparison.Ordinal)
        .Replace("$\"Order {id}\"", "$\"Order #{id:D6}\"", StringComparison.Ordinal);

    private const string Util = "namespace Playground.Orders\n{\n    internal static class Util\n    {\n" +
        "        public static string Pad(string value) => value.PadLeft(8);\n    }\n}\n";

    private const string Settings = "{\n  \"service\": {\n    \"name\": \"orders\",\n    \"retries\": 3,\n    \"timeoutSeconds\": 30\n  }\n}\n";

    private const string Readme = "# Conflict playground\n\nA small repository used to try conflict review.\n\nOwner: platform team.\n";

    public static GitFixture Create()
    {
        var repo = new GitFixture();
        foreach (var folder in new[] { "src", "config", "docs" }) Directory.CreateDirectory(Path.Combine(repo.Root, folder));
        repo.Write("src/Orders.cs", OrdersBase);
        repo.Write("src/Util.cs", Util);
        repo.Write("config/settings.json", Settings);
        repo.Write("README.md", Readme);
        repo.Git("add", "-A");
        repo.Git([.. Quiet, "commit", "-m", "chore: add the playground"]);

        repo.Git("switch", "-c", "topic");
        repo.Write("src/Orders.cs", OrdersIncoming);
        repo.Write("src/Util.cs", Util.Replace("PadLeft(8);\n", "PadLeft(8);\n\n        public static string Money(decimal value) => value.ToString(\"0.00\");\n", StringComparison.Ordinal));
        repo.Write("config/settings.json", Settings.Replace("\"retries\": 3", "\"retries\": 5", StringComparison.Ordinal));
        repo.Write("README.md", Readme.Replace("platform", "pricing", StringComparison.Ordinal));
        repo.Write("docs/pricing.md", "# Pricing\n\nDiscounts apply to positive lines before tax.\n");
        repo.Git("add", "-A");
        repo.Git([.. Quiet, "commit", "-m", "feat: apply discounts to order totals"]);

        repo.Git("switch", "main");
        repo.Write("src/Orders.cs", OrdersCurrent);
        repo.Write("config/settings.json", Settings.Replace("\"retries\": 3", "\"retries\": 4", StringComparison.Ordinal));
        repo.Write("README.md", Readme.Replace("platform", "billing", StringComparison.Ordinal));
        repo.Git("add", "-A");
        repo.Git([.. Quiet, "commit", "-m", "fix: use the regional tax rate"]);
        repo.Git("config", "merge.conflictStyle", "merge");
        repo.GitAllowingFailure([.. Quiet, "merge", "topic"]);
        return repo;
    }
}
