using System.Globalization;
using System.Text.RegularExpressions;
using StoryForge.RawStore.SqlServer;

namespace StoryForge.Tests;

public sealed class RawStoreSqlServerCatalogueTests
{
    [Fact]
    public void Catalogue_is_valid_and_keeps_key_widths_within_sql_server_limits()
    {
        RawStoreSqlServerCatalogue.Validate();

        Assert.Equal(9, RawStoreSqlServerCatalogue.PlatformTables.Length);
        Assert.Equal(32, RawStoreSqlServerCatalogue.TenantTables.Length);
        Assert.Equal(41, RawStoreSqlServerCatalogue.AllTables.Length);
        Assert.All(RawStoreSqlServerCatalogue.PlatformTables, table => Assert.True(table.IsPlatform));
        Assert.All(RawStoreSqlServerCatalogue.TenantTables, table => Assert.False(table.IsPlatform));
        Assert.Equal(29, RawStoreSqlServerCatalogue.AllTables.Sum(table => table.ForeignKeys.Length));
        Assert.Equal(0, RawStoreSqlServerCatalogue.PlatformTables.Sum(table => table.ForeignKeys.Length));
        Assert.Equal(17, RawStoreSqlServerCatalogue.AllTables.Sum(table => table.Checks.Length));
        Assert.Equal(2, RawStoreSqlServerCatalogue.PlatformTables.Sum(table => table.Checks.Length));
        Assert.Equal(
            5,
            RawStoreSqlServerCatalogue.AllTables.Sum(table => table.Indexes.Count(index => index.Filter is not null)));
        Assert.Equal(900, RawStoreSqlServerCatalogue.AllTables.Max(table => table.MaxClusteredKeyBytes));
        Assert.Equal(1600, RawStoreSqlServerCatalogue.AllTables.Max(table => table.MaxNonclusteredKeyBytes));
        Assert.Equal(
            "run_artifacts",
            RawStoreSqlServerCatalogue.AllTables.Single(table => table.MaxClusteredKeyBytes == 900).Name);
        Assert.Equal(
            "project_deliverable_targets",
            RawStoreSqlServerCatalogue.AllTables.Single(table => table.MaxNonclusteredKeyBytes == 1600).Name);

        var idempotency = RawStoreSqlServerCatalogue.Find("project_subresource_idempotency");
        var keyIndex = idempotency.Index("UX_project_subresource_idempotency_key");
        Assert.Equal(["organization_id", "key_version", "key_hash"], keyIndex.KeyColumns);
        Assert.True(keyIndex.IsUnique);
        Assert.Equal(292, keyIndex.KeyBytes(idempotency));
        var surrogate = idempotency.Column("idempotency_row_id");
        Assert.True(surrogate.Identity);
        Assert.Equal("bigint", surrogate.SqlType);
        Assert.Equal("idempotency_row_id", idempotency.Index("PK_project_subresource_idempotency").KeyColumns[0]);
    }

    [Fact]
    public void Expression_normalizer_preserves_grouping_and_literals()
    {
        Assert.NotEqual(
            RawStoreSqlExpression.Normalize(
                "(producer_kind <> 'workflow_step' OR run_id IS NOT NULL) AND step_id IS NOT NULL"),
            RawStoreSqlExpression.Normalize(
                "producer_kind <> 'workflow_step' OR run_id IS NOT NULL AND step_id IS NOT NULL"));
        Assert.Equal(
            RawStoreSqlExpression.Normalize("status IN ('open', 'completed', 'cancelled')"),
            RawStoreSqlExpression.Normalize("status = 'cancelled' OR status = 'completed' OR status = 'open'"));
        Assert.Equal(
            RawStoreSqlExpression.Normalize("name = 'a IN (b)'"),
            RawStoreSqlExpression.Normalize("name='a IN (b)'"));
        Assert.Equal(
            RawStoreSqlExpression.Normalize("version > 0"),
            RawStoreSqlExpression.Normalize("([version] > (0))"));
    }

    [Fact]
    public void Key_width_documentation_rows_match_the_catalogue()
    {
        var root = RepositoryRoot();
        var path = Path.Combine(root, "docs", "design", "raw-store-sqlserver-key-widths.md");
        var docText = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        var implementedNames = RawStoreSqlServerCatalogue.AllTables
            .Select(table => table.Name)
            .ToHashSet(StringComparer.Ordinal);
        var rows = new Dictionary<string, (int Number, string Line)>(StringComparer.Ordinal);
        var implementedRows = new List<(string Name, int Number)>();
        var numbers = new List<int>();
        foreach (var rawLine in docText.Split('\n'))
        {
            var match = Regex.Match(rawLine, @"^\|\s*(\d+)\s*\|\s*`([^`]+)`\s*\|");
            if (!match.Success)
            {
                continue;
            }

            var number = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var table = match.Groups[2].Value;
            var line = rawLine.Trim();
            Assert.True(rows.TryAdd(table, (number, line)), $"Duplicate documentation row for {table}.");
            numbers.Add(number);
            if (implementedNames.Contains(table))
            {
                implementedRows.Add((table, number));
            }
        }

        Assert.Equal(Enumerable.Range(1, 47).ToArray(), numbers.OrderBy(number => number).ToArray());
        Assert.Equal(47, rows.Count);

        var expectedOrder = RawStoreSqlServerCatalogue.AllTables
            .OrderBy(table => int.Parse(table.Slice.Split('#')[1], CultureInfo.InvariantCulture))
            .Select(table => table.Name)
            .ToArray();
        Assert.Equal(expectedOrder, implementedRows.Select(row => row.Name).ToArray());
        Assert.Equal(Enumerable.Range(1, 41).ToArray(), implementedRows.Select(row => row.Number).ToArray());

        foreach (var table in RawStoreSqlServerCatalogue.AllTables)
        {
            Assert.True(rows.TryGetValue(table.Name, out var row), $"Missing documentation row for {table.Name}.");
            Assert.Equal(table.DocumentationRow(row.Number), row.Line);
        }

        var planned = new (string Name, string Width)[]
        {
            ("qa_reports", "512 (1700)"),
            ("qa_judgments", "512 (1700)"),
            ("qa_calibrations", "512 (1700)"),
            ("qa_reviews", "512 (1700)"),
            ("batches", "512 (1700)"),
            ("batch_runs", "768 (900)"),
        };
        for (var index = 0; index < planned.Length; index++)
        {
            var item = planned[index];
            Assert.DoesNotContain(RawStoreSqlServerCatalogue.AllTables, table => table.Name == item.Name);
            Assert.True(rows.TryGetValue(item.Name, out var row), $"Missing planned documentation row for {item.Name}.");
            Assert.Equal(42 + index, row.Number);
            Assert.Contains("Tenant #1353", row.Line, StringComparison.Ordinal);
            Assert.Contains("planned", row.Line, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith($"| {item.Width} |", row.Line, StringComparison.Ordinal);
        }

        var maxClustered = RawStoreSqlServerCatalogue.AllTables.Max(table => table.MaxClusteredKeyBytes);
        var maxClusteredTable = RawStoreSqlServerCatalogue.AllTables
            .Single(table => table.MaxClusteredKeyBytes == maxClustered)
            .Name;
        var maxNonclustered = RawStoreSqlServerCatalogue.AllTables.Max(table => table.MaxNonclusteredKeyBytes);
        var maxNonclusteredTable = RawStoreSqlServerCatalogue.AllTables
            .Single(table => table.MaxNonclusteredKeyBytes == maxNonclustered)
            .Name;
        Assert.Contains(
            $"Maximum clustered key width for the 41 implemented tables is **{maxClustered} bytes**",
            docText,
            StringComparison.Ordinal);
        Assert.Contains($"(`{maxClusteredTable}`)", docText, StringComparison.Ordinal);
        Assert.Contains(
            $"maximum nonclustered key width is **{maxNonclustered} bytes**",
            docText,
            StringComparison.Ordinal);
        Assert.Contains($"(`{maxNonclusteredTable}` identity)", docText, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
