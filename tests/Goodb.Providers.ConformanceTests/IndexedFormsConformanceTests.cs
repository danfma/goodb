using Goodb.Provider.Sqlite;
using Goodb.SourceGeneration;
using Goodb.SourceGeneration.Diagnostics;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Expressions;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Parsing;
using Goodb.SourceGeneration.Projects;
using Goodb.SourceGeneration.Schema;
using Microsoft.Data.Sqlite;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// Feature 106: whatever a body computes, an index over it is refused by the build or taken by SQLite, which has forms
/// that no index holds.
/// </summary>
public sealed class IndexedFormsConformanceTests
{
    private static readonly string[] Numbers =
    [
        "Byte",
        "Short",
        "Int",
        "Long",
        "Float",
        "Double",
        "Decimal",
    ];

    private static readonly string[] Ordered =
    [
        .. Numbers,
        "String",
        "Date",
        "Time",
        "DateTime",
        "LocalDateTime",
    ];

    private static readonly string[] Equalities = ["==", "!="];

    private static readonly string[] Comparisons = [.. Equalities, "<", "<=", ">", ">="];

    private static readonly string[] Comparing = [.. Comparisons, "in"];

    private static readonly string[] Types = [.. Ordered, "Char", "Bool", "Uuid", "Bytes"];

    /// <summary>A body for each function of the language, and whether an index is over it on SQLite.</summary>
    private static readonly Dictionary<string, (string Body, bool IsTaken)> Functions = new()
    {
        ["upper"] = ("upper(this.string)", true),
        ["lower"] = ("lower(this.string)", true),
        ["trim"] = ("trim(this.string)", true),
        ["length"] = ("length(this.string) + length(this.bytes)", true),
        ["contains"] = ("contains(this.string, this.string_other)", true),
        ["starts_with"] = ("starts_with(this.string, \"select\")", true),
        ["ends_with"] = ("ends_with(this.string, \"a\")", false),
        ["has_key"] = ("has_key(this.sizes, \"a\")", false),
        ["now"] = ("this.date_time < now()", false),
        ["datetime"] = ("this.date_time < datetime(this.date, this.time, \"UTC\")", false),
        ["seconds"] = ("this.date_time + seconds(this.int)", true),
        ["minutes"] = ("this.local_date_time - minutes(this.short)", true),
        ["hours"] = ("this.date_time - hours(2)", true),
    };

    [Test]
    public async Task Each_function_is_refused_by_the_build_or_taken_by_SQLite()
    {
        foreach (var function in LanguageFunctions.All)
        {
            // A new one needs its body here.
            var (body, isTaken) = Functions[function.Name];

            foreach (var whole in new[] { body, $"({body}) == ({body}) ? 1 : 2" })
            {
                var refusal = await RefusalAsync(whole);

                await Assert
                    .That(refusal is null)
                    .IsEqualTo(isTaken)
                    .Because($"{whole}: {refusal}");
            }
        }
    }

    [Test]
    public async Task Each_kind_of_operand_is_refused_by_the_build_or_taken_by_SQLite()
    {
        string[] operations = ["+", "-", "*", "/", "%"];
        string[] parts = ["year", "month", "day"];

        string[] bodies =
        [
            .. Types.SelectMany(x =>
                Equalities
                    .Select(y => $"{Of(x)} {y} {Of(x)}_other")
                    .Concat([
                        $"{Of(x)}_other ?? {Of(x)}",
                        $"this.bool ? {Of(x)} : {Of(x)}_other",
                        $"{Of(x)}_other is null",
                    ])
            ),
            .. Ordered.SelectMany(x => Comparisons.Select(y => $"{Of(x)} {y} {Of(x)}_other")),
            .. Numbers.SelectMany(x =>
                Numbers.SelectMany(y =>
                    operations.Concat(Comparisons).Select(z => $"{Of(x)} {z} {Of(y)}_other")
                )
            ),
            .. Numbers.SelectMany(x =>
                new[]
                {
                    $"-{Of(x)}",
                    $"{Of(x)} in [1, 2]",
                    $"{Of(x)} not in [1, 2]",
                    $"{Of(x)} * 2",
                }
            ),
            .. parts.SelectMany(x => new[] { $"this.date.{x}", $"this.local_date_time.{x}" }),
            "this.local_date_time.hour",
            "this.local_date_time.date",
            "this.local_date_time.time",
            "this.date == \"2026-01-01\"",
            "this.date + this.int",
            "this.date - this.short",
            "this.date - this.date_other",
            "this.date_time > \"2026-01-01T00:00:00Z\"",
            "this.string in [\"a\", \"select\"]",
            "this.string like \"a%_\"",
            "this.string + \"(select 1)\" + this.string",
            "this.bool && !this.bool_other || this.int > 1",
            "!this.bool",
        ];

        var taken = 0;

        foreach (var body in bodies.Distinct())
        {
            var refusal = await RefusalAsync(body);
            taken += refusal is null ? 1 : 0;

            // Of all of these, SQLite computes only the comparison of a Decimal in a query.
            await Assert
                .That(refusal?.Contains("in a query of its own", StringComparison.Ordinal) == true)
                .IsEqualTo(ComparesDecimal(body))
                .Because($"{body}: {refusal}");
        }

        // The others are of types that the language does not put together.
        await Assert.That(taken).IsGreaterThan(500);
    }

    // No Float and no Double is compared with a Decimal.
    private static bool ComparesDecimal(string body) =>
        body.Contains("decimal", StringComparison.Ordinal)
        && !body.Contains("float", StringComparison.Ordinal)
        && !body.Contains("double", StringComparison.Ordinal)
        && Comparing.Any(x => body.Contains($" {x} ", StringComparison.Ordinal));

    /// <summary>What the build refuses; null where it refuses nothing, and then SQLite makes the indexes or this fails.</summary>
    private static async Task<string?> RefusalAsync(string body)
    {
        var text = $$"""
            module app
            entity Sale {
              id: Int @primary
              {{string.Join("\n  ", Types.Select(Members))}}
              sizes: Map<String, Int>
              rules { index(it); unique(int_other, it, distinct_nulls: false) }
            }
            extension Sale { it { {{body}} } }
            """;

        var said = ProjectCheck
            .Run(
                [new ProjectFile("schema/app.goql", text)],
                new ProjectSettings("", "", NamingConvention.SnakeCase, default)
            )
            .Diagnostics.Where(x => x.Descriptor.DefaultSeverity == DiagnosticSeverity.Error)
            .FirstOrDefault();

        if (said is not null)
        {
            return said.Message;
        }

        var tables = DatabaseLowering.Lower(
            SchemaReader.ReadAll([("schema/app.goql", text)], NamingConvention.SnakeCase),
            NamingConvention.SnakeCase
        );

        await CreateAsync(body, RepositorySchemas.Statements(tables, SqliteRenderer.Instance));

        return null;

        static string Members(string type)
        {
            var name = NameOf(type);

            return $"{name}: {type}; {name}_other: {type}?";
        }
    }

    private static string Of(string type) => "this." + NameOf(type);

    private static string NameOf(string type) =>
        NamingConventions.Resolve(type, nameOverride: null, NamingConvention.SnakeCase);

    private static async Task CreateAsync(string body, IReadOnlyList<string> statements)
    {
        var opened = new List<SqliteConnection>();

        // The connection of a session has the functions and the collation that the index names.
        await using var factory = GoodbSqlite.CreateSessionFactory(
            "Data Source=:memory:",
            new SqliteOptions { ConfigureConnection = opened.Add }
        );

        await using var session = await factory.OpenSessionAsync();

        foreach (var sql in statements)
        {
            await using var command = opened[^1].CreateCommand();
            command.CommandText = sql;

            try
            {
                await command.ExecuteNonQueryAsync();
            }
            catch (SqliteException refusal)
            {
                throw new InvalidOperationException($"{body}: {refusal.Message}\n{sql}", refusal);
            }
        }
    }
}
