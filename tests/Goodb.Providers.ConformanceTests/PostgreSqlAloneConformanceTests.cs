using System.Diagnostics.CodeAnalysis;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Applying;
using Goodb.Migrations.Authoring;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Ir;
using Goodb.SourceGeneration.Ir.Dialects;
using Goodb.SourceGeneration.Migrations.Files;
using Goodb.SourceGeneration.Schema;
using Goodb.Testing.PostgreSql;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Npgsql;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Providers.ConformanceTests;

/// <summary>
/// 077: what a schema that runs on PostgreSQL alone may declare, run on the server.
/// </summary>
public sealed class PostgreSqlAloneConformanceTests
{
    private const string Parcels = """
        module alone

        entity Parcel {
          id: Int @primary
          price: Decimal @check(price * 2 <= 100, name: "doubled") @check(price / 3 >= 1, name: "third") @check(price % 2 == 0, name: "even")
          fee: Decimal @check(fee % 0.5 == 0, name: "half_step")
          qty: Int
          grade: Char
          prefix: String
          suffix: String
          code: String
          graded: String

          rules {
            check(price + fee <= 70, name: "summed")
            check(price - fee >= 0, name: "diffed")
            check(price + qty > 0, name: "mixed_int")
            check(-price < fee, name: "negated")
            check(prefix + "-" + suffix == code, name: "composed")
            check(grade + "-" + suffix == graded, name: "char_composed")
          }
        }
        """;

    private const string Billing = """
        module billing

        @table("invoices") entity Invoice { id: Int @primary }
        """;

    private const string Sales = """
        module sales

        @table("invoices") entity Invoice { id: Int @primary }
        """;

    [Test]
    [Arguments("10", "0", "1", "A", "a-b", "A-b", null)]
    [Arguments("60", "0", "1", "A", "a-b", "A-b", "doubled")]
    [Arguments("2", "0", "1", "A", "a-b", "A-b", "third")]
    [Arguments("5", "0", "1", "A", "a-b", "A-b", "even")]
    [Arguments("40", "35", "1", "A", "a-b", "A-b", "summed")]
    [Arguments("10", "12", "1", "A", "a-b", "A-b", "diffed")]
    [Arguments("10", "0.25", "1", "A", "a-b", "A-b", "half_step")]
    [Arguments("10", "0", "-10", "A", "a-b", "A-b", "mixed_int")]
    [Arguments("10", "-20", "1", "A", "a-b", "A-b", "negated")]
    [Arguments("10", "0", "1", "A", "ab", "A-b", "composed")]
    [Arguments("10", "0", "1", "A", "a-b", "B-b", "char_composed")]
    public async Task PostgreSQL_computes_each_check_that_is_accepted(
        string price,
        string fee,
        string qty,
        string grade,
        string code,
        string graded,
        string? refusedBy
    )
    {
        await using var database = await CreatedAsync(Parcels);
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);

        await using var insert = source.CreateCommand(
            "INSERT INTO \"alone\".\"parcel\" (id, price, fee, qty, grade, prefix, suffix, code, graded) "
                + $"VALUES (1, {price}, {fee}, {qty}, '{grade}', 'a', 'b', '{code}', '{graded}')"
        );

        if (refusedBy is null)
        {
            await Assert.That(await insert.ExecuteNonQueryAsync()).IsEqualTo(1);

            return;
        }

        var refusal = await Assert
            .That(async () => await insert.ExecuteNonQueryAsync())
            .Throws<PostgresException>();

        await Assert.That(refusal!.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);
        await Assert.That(refusal.ConstraintName).IsEqualTo(refusedBy);
    }

    [Test]
    public async Task Two_modules_with_one_table_name_are_two_tables_on_the_server()
    {
        await using var database = await CreatedAsync(Billing, Sales);
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);

        await using var count = source.CreateCommand(
            "SELECT count(*) FROM information_schema.tables WHERE table_name = 'invoices'"
        );

        await Assert.That(await count.ExecuteScalarAsync()).IsEqualTo(2L);
    }

    // 077 + 078: a PostgreSQL-alone schema accepts '??' over Decimal and Float in @check, @index where:, and policy.
    [Test]
    public async Task PostgreSQL_alone_accepts_coalesce_over_decimal_and_float_in_checks_indexes_and_policies()
    {
        const string migration = """
            create module alone_fallback
            create session floor_price: Decimal
            create
            entity Quote {
              id: Int @primary
              code: String
              amount: Decimal? @check((amount ?? 0.0) >= 0.0, name: "amount_nonneg") @check((amount ?? 1.0) * 2 <= 100.0, name: "amount_doubled")
              rate: Float? @check((rate ?? 0.5) > 0.0, name: "rate_pos")

              rules {
                unique(code, where: (amount ?? 0.0) > 0.0 && (rate ?? 0.5) >= 0.5, name: "active_quote")
                postgres::policy((amount ?? 0.0) >= session::floor_price)
              }
            }
            """;

        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(migration)
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        // Accepted: NULL amount falls back to 0.0/1.0, NULL rate falls back to 0.5.
        await database.ExecuteAsync(
            "INSERT INTO \"alone_fallback\".\"quote\" (id, code, amount, rate) VALUES (1, 'a', NULL, NULL)"
        );

        // Duplicate code is allowed when amount is NULL (not > 0.0).
        await database.ExecuteAsync(
            "INSERT INTO \"alone_fallback\".\"quote\" (id, code, amount, rate) VALUES (2, 'a', NULL, 0.5)"
        );

        // Duplicate code is refused by partial unique index when (amount ?? 0.0) > 0.0 && (rate ?? 0.5) >= 0.5.
        await database.ExecuteAsync(
            "INSERT INTO \"alone_fallback\".\"quote\" (id, code, amount, rate) VALUES (3, 'b', 10.5, NULL)"
        );

        var uniqueViolation = await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"alone_fallback\".\"quote\" (id, code, amount, rate) VALUES (4, 'b', 12.5, 0.75)"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(uniqueViolation!.SqlState).IsEqualTo(PostgresErrorCodes.UniqueViolation);

        // Check over Decimal ?? refuses negative amount.
        var decimalViolation = await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"alone_fallback\".\"quote\" (id, code, amount, rate) VALUES (5, 'c', -1.0, 0.5)"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(decimalViolation!.ConstraintName).IsEqualTo("amount_nonneg");

        // Check over Float ?? refuses non-positive rate.
        var floatViolation = await Assert
            .That(async () =>
                await database.ExecuteAsync(
                    "INSERT INTO \"alone_fallback\".\"quote\" (id, code, amount, rate) VALUES (6, 'd', 1.0, 0.0)"
                )
            )
            .Throws<PostgresException>();

        await Assert.That(floatViolation!.ConstraintName).IsEqualTo("rate_pos");

        // Policy over Decimal ?? filters rows by session::floor_price.
        var role = $"reader_{Guid.NewGuid():N}";

        await database.ExecuteAsync(
            $"CREATE ROLE {role} NOSUPERUSER NOBYPASSRLS; "
                + $"GRANT USAGE ON SCHEMA alone_fallback TO {role}; "
                + $"GRANT SELECT ON alone_fallback.quote TO {role}"
        );

        var seen = await database.RowsAsync(
            $"SET ROLE {role}; SET alone_fallback.floor_price = '5.0'; "
                + "SELECT id FROM alone_fallback.quote ORDER BY id"
        );

        await database.ExecuteAsync($"DROP OWNED BY {role}; DROP ROLE {role}");

        await Assert.That(seen).IsEquivalentTo(["3"]);
    }

    // The rows that a policy shows are those that the server computes. The files alone say that they are of PostgreSQL.
    [Test]
    public async Task PostgreSQL_computes_each_policy_that_is_accepted()
    {
        await using var database = await AppliedDatabase.CreateAsync();

        var report = await new MigrationApplier(database.DataSource, "1").ApplyAsync(
            LanguageMigrations.Directory(
                """
                create module held
                create session most: Decimal
                create session prefix: String
                create entity Parcel { id: Int @primary; price: Decimal; suffix: String; code: String }
                """,
                """
                module held
                alter entity Parcel {
                  add postgres::policy(price * 2 <= session::most && price * session::most > -session::most
                    && session::prefix + "-" + suffix == code)
                }
                """
            )
        );

        await Assert.That(report.Refusal?.Message).IsNull();

        var role = $"reader_{Guid.NewGuid():N}";

        await database.ExecuteAsync(
            "INSERT INTO held.parcel (id, price, suffix, code) "
                + "VALUES (1, 10.25, 'b', 'a-b'), (2, 10.26, 'b', 'a-b'), (3, 1, 'b', 'ab'), (4, -1, 'b', 'a-b');"
                + $"CREATE ROLE {role} NOSUPERUSER NOBYPASSRLS;"
                + $"GRANT USAGE ON SCHEMA held TO {role}; GRANT SELECT ON held.parcel TO {role}"
        );

        var seen = await database.RowsAsync(
            $"SET ROLE {role}; SET held.most = '20.5'; SET held.prefix = 'a'; "
                + "SELECT string_agg(id::text, ',' ORDER BY id) FROM held.parcel"
        );

        await Assert.That(seen).IsEquivalentTo(["1"]);
    }

    // 063: SQLite would have one name for the two indexes, and takes no conflict over an index with the key.
    [Test]
    public async Task An_index_with_a_condition_that_PostgreSQL_computes_is_met_by_a_conflict()
    {
        const string stock = """
            module stock

            entity Item { id: Int; code: String; price: Decimal; rules { unique(id, code, where: price * 2 > 10, name: "live") } }

            mutation put(id: Int, code: String, price: Decimal) {
              insert Item i matched by i.id, i.code where i.price * 2 > 10 { i.id = id; i.code = code; i.price = price }
              else update { i.price = price }
            }
            """;

        const string archive = """
            module archive

            entity Item { id: Int @primary; price: Decimal; rules { index(price, where: price % 2 == 0, name: "live") } }
            """;

        await using var database = await CreatedAsync(stock, archive);
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        var put = GeneratedStatements(stock).Single(x => x.Contains("ON CONFLICT"));

        foreach (var price in new[] { 6m, 7m, 1m, 2m })
        {
            await using var command = source.CreateCommand(put);
            command.Parameters.Add(new NpgsqlParameter { Value = 1 });
            command.Parameters.Add(new NpgsqlParameter { Value = "a" });
            command.Parameters.Add(new NpgsqlParameter { Value = price });

            // The value of the update is a parameter of its own.
            if (put.Contains("$4", StringComparison.Ordinal))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = price });
            }

            await command.ExecuteNonQueryAsync();
        }

        await using var prices = source.CreateCommand(
            "SELECT string_agg(price::text, ',' ORDER BY price) FROM stock.item"
        );

        // Rows outside of the condition are in no index, and none of them conflicts.
        await Assert.That(await prices.ExecuteScalarAsync()).IsEqualTo("1,2,7");
    }

    [Test]
    public async Task A_partial_index_over_text_concatenation_is_met_by_a_conflict()
    {
        const string labels = """
            module labels

            entity Tag { id: Int; prefix: String; code: String; note: String; rules { unique(id, where: prefix + "-" == code, name: "prefixed") } }

            mutation put(id: Int, prefix: String, code: String, note: String) {
              insert Tag t matched by t.id where t.prefix + "-" == t.code { t.id = id; t.prefix = prefix; t.code = code; t.note = note }
              else update { t.note = note }
            }
            """;

        await using var database = await CreatedAsync(labels);
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);
        var put = GeneratedStatements(labels).Single(x => x.Contains("ON CONFLICT"));

        foreach (
            var row in new[]
            {
                (Prefix: "a", Code: "a-", Note: "first"),
                (Prefix: "a", Code: "a-", Note: "updated"),
                (Prefix: "a", Code: "other", Note: "outside"),
            }
        )
        {
            await using var command = source.CreateCommand(put);
            command.Parameters.Add(new NpgsqlParameter { Value = 1 });
            command.Parameters.Add(new NpgsqlParameter { Value = row.Prefix });
            command.Parameters.Add(new NpgsqlParameter { Value = row.Code });
            command.Parameters.Add(new NpgsqlParameter { Value = row.Note });

            if (put.Contains("$5", StringComparison.Ordinal))
            {
                command.Parameters.Add(new NpgsqlParameter { Value = row.Note });
            }

            await command.ExecuteNonQueryAsync();
        }

        await using var notes = source.CreateCommand(
            "SELECT string_agg(note, ',' ORDER BY note) FROM labels.tag"
        );

        await Assert.That(await notes.ExecuteScalarAsync()).IsEqualTo("outside,updated");
    }

    [Test]
    public async Task Tables_that_differ_in_case_are_two_tables_on_the_server()
    {
        await using var database = await CreatedAsync(
            "module a @schema(\"s\")\n@table(\"Item\") entity A { id: Int @primary; n: Int @unique }",
            "module b @schema(\"s\")\n@table(\"item\") entity B { id: Int @primary; n: Int @unique }"
        );

        await using var source = NpgsqlDataSource.Create(database.ConnectionString);

        await RunAsync(
            source,
            "INSERT INTO s.\"Item\" VALUES (1, 1); INSERT INTO s.\"item\" VALUES (1, 1)"
        );
    }

    // 048 and 049: what stays under one name in another schema is in the way of SQLite alone.
    [Test]
    public async Task A_table_takes_the_name_of_one_of_another_module_that_stays()
    {
        const string moved =
            "module fresh\nentity Label { id: Int @primary; words: Set<String>(table: \"tags\") }";

        var files = LanguageMigrations.Files([
            "create module old\ncreate entity Item { id: Int @primary; tags: Set<String>(table: \"tags\") }",
        ]);

        var forBoth = Proposed(files, TargetDatabase.Every, moved);
        var alone = Proposed(files, TargetDatabase.PostgreSql, moved);

        await Assert.That(forBoth).Contains("todo");
        await Assert.That(alone).DoesNotContain("todo");
        await Assert.That(alone).Contains("create entity Label");
    }

    // Without the property a check is one where both databases have it, so this one goes before the column changes.
    [Test]
    public async Task Without_the_property_a_check_over_a_Decimal_is_dropped_in_the_middle_of_a_file()
    {
        var directory = LanguageMigrations.Directory(
            "create module app; create entity A { id: Int @primary; x: Int }",
            "alter entity app.A { add check(x + 1 > 0, name: \"y\") }",
            "alter entity app.A { alter x: Decimal }\ndrop entity app.A"
        );

        var script = MigrationScript.Write(
            directory.Sequence,
            "1",
            from: 3,
            allowDestructive: true
        );

        await Assert.That(script.Script!).Contains("DROP CONSTRAINT \"y\"");
        await Assert.That(script.Script!).DoesNotContain("ADD CONSTRAINT \"y\"");
    }

    // Files that only PostgreSQL holds are read for it, so the check that they declare is not left out.
    [Test]
    public async Task A_check_that_only_PostgreSQL_holds_is_in_the_SQL_of_its_migration()
    {
        var directory = LanguageMigrations.Directory(
            "create module app; create entity A { id: Int @primary; price: Decimal @check(price * 2 <= 100, name: \"y\") }"
        );

        var script = MigrationScript.Write(directory.Sequence, "1");

        await Assert.That(script.Script!).Contains("CONSTRAINT \"y\" CHECK");
    }

    private static string Proposed(
        IReadOnlyList<MigrationDirectoryFile> files,
        TargetDatabase target,
        string schema
    )
    {
        var proposal = MigrationProposal.Of(
            files,
            new MigrationRequest([new SchemaSource("schema/s.goql", schema, "snake_case")], "next")
            {
                Target = target,
            }
        );

        return proposal.File!.Text;
    }

    // The texts that the generator writes for PostgreSQL in a project of it alone.
    private static List<string> GeneratedStatements(string schema) =>
        [
            .. CSharpGeneratorDriver
                .Create(
                    [new Goodb.SourceGeneration.GoodbGenerator().AsSourceGenerator()],
                    optionsProvider: new AloneOptions()
                )
                .AddAdditionalTexts([new InlineSchema(schema)])
                .RunGenerators(CSharpCompilation.Create("Alone"))
                .GetRunResult()
                .GeneratedTrees.SelectMany(x => x.GetRoot().DescendantTokens())
                .Where(x => x.Parent is LiteralExpressionSyntax)
                .Select(x => x.ValueText),
        ];

    private static async Task RunAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<PostgresDatabase> CreatedAsync(params string[] schemas)
    {
        var files = schemas.Select((x, i) => ($"schema/s{i}.goql", x)).ToList();

        var modules = SchemaReader.ReadAll(
            files,
            NamingConvention.SnakeCase,
            TargetDatabase.PostgreSql
        );

        await Assert.That(modules.All(x => x.IsValid)).IsTrue();

        var statements = RepositorySchemas.Statements(
            DatabaseLowering.Lower(modules, NamingConvention.SnakeCase),
            PostgreSqlRenderer.Instance
        );

        var database = await PostgresDatabase.CreateAsync();
        await using var source = NpgsqlDataSource.Create(database.ConnectionString);

        foreach (var statement in statements)
        {
            await using var command = source.CreateCommand(statement);
            await command.ExecuteNonQueryAsync();
        }

        return database;
    }

    private sealed class InlineSchema(string text) : AdditionalText
    {
        public override string Path => "schema/alone.goql";

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(text);
    }

    private sealed class AloneOptions : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Alone();

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

        private sealed class Alone : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                value =
                    key == $"build_property.{TargetDatabases.HandedOverPropertyName}"
                        ? "PostgreSql"
                        : null;

                return value is not null;
            }
        }
    }
}
