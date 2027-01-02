using System.Globalization;
using System.IO;
using Goodb.Providers.ConformanceTests;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 077: a project that says it runs on PostgreSQL alone.
public sealed class PostgreSqlAloneTests
{
    private const string Property = TestOptionsProvider.Databases;

    [Test]
    public async Task Two_modules_with_one_table_name_are_two_tables()
    {
        const string billing =
            "module billing\n@table(\"invoices\") entity Invoice { id: Int @primary }";

        const string sales =
            "module sales\n@table(\"invoices\") entity Invoice { id: Int @primary }";

        var without = Diagnostics(null, billing, sales);
        var with = Diagnostics("PostgreSql", billing, sales);

        await Assert.That(without.Select(x => x[..6])).IsEquivalentTo(["ORM013"]);
        await Assert.That(with).IsEmpty();
    }

    [Test]
    public async Task One_table_on_PostgreSQL_is_still_refused()
    {
        const string first = "module a @schema(\"s\")\n@table(\"t\") entity A { id: Int @primary }";

        const string second =
            "module b @schema(\"s\")\n@table(\"t\") entity B { id: Int @primary }";

        var diagnostics = Diagnostics("PostgreSql", first, second);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM013 ");
        await Assert.That(diagnostics[0]).DoesNotContain("SQLite");
    }

    // 048: a table of a collection is told apart as that of an entity.
    [Test]
    public async Task Two_modules_with_one_table_of_a_collection_are_two_tables()
    {
        const string billing =
            "module billing\nentity Invoice { id: Int @primary; tags: Set<String>(table: \"tags\") }";

        const string sales =
            "module sales\nentity Order { id: Int @primary; tags: Set<String>(table: \"tags\") }";

        await Assert
            .That(Diagnostics(null, billing, sales).Select(x => x[..6]))
            .IsEquivalentTo(["ORM013"]);

        await Assert.That(Diagnostics("PostgreSql", billing, sales)).IsEmpty();
    }

    // 063: the names of the indexes of SQLite are one set for the whole database.
    [Test]
    public async Task Two_modules_with_one_name_of_an_index_are_two_indexes()
    {
        const string billing =
            "module billing\nentity Invoice { id: Int @primary; n: Int @index(name: \"by_n\") }";

        const string sales =
            "module sales\nentity Order { id: Int @primary; n: Int @index(name: \"by_n\") }";

        await Assert
            .That(Diagnostics(null, billing, sales).Select(x => x[..6]))
            .IsEquivalentTo(["ORM032"]);

        await Assert.That(Diagnostics("PostgreSql", billing, sales)).IsEmpty();
    }

    [Test]
    public async Task Tables_that_differ_in_case_are_two_and_still_share_the_names_of_their_schema()
    {
        const string upper =
            "module a @schema(\"s\")\n@table(\"Item\") entity A {{ id: Int @primary; n: Int {0} }}";

        const string lower =
            "module b @schema(\"s\")\n@table(\"item\") entity B {{ id: Int @primary; n: Int {0} }}";

        List<string> Of(string? value, string annotation) =>
            Diagnostics(
                value,
                upper.Replace("{0}", annotation).Replace("{{", "{").Replace("}}", "}"),
                lower.Replace("{0}", annotation).Replace("{{", "{").Replace("}}", "}")
            );

        await Assert.That(Of(null, "").Select(x => x[..6])).IsEquivalentTo(["ORM013"]);
        await Assert.That(Of("PostgreSql", "")).IsEmpty();
        await Assert.That(Of("PostgreSql", "@unique")).IsEmpty();
        await Assert.That(Of("PostgreSql", "@check(n > 0, name: \"positive\")")).IsEmpty();

        await Assert
            .That(Of("PostgreSql", "@unique(name: \"one_n\")").Select(x => x[..6]))
            .IsEquivalentTo(["ORM032"]);

        await Assert
            .That(Of("PostgreSql", "@index(name: \"by_n\")").Select(x => x[..6]))
            .IsEquivalentTo(["ORM032"]);
    }

    [Test]
    [Arguments("index(id, where: price * 2 > 10);")]
    [Arguments("unique(s, where: s + t != \"\");")]
    public async Task What_PostgreSQL_computes_is_accepted_in_the_condition_of_an_index(
        string index
    )
    {
        var schema =
            $"module app\nentity A {{ id: Int @primary; price: Decimal; s: String; t: String; rules {{ {index} }} }}";

        await Assert.That(Diagnostics(null, schema)).Count().IsEqualTo(1);
        await Assert.That(Diagnostics("PostgreSql", schema)).IsEmpty();
    }

    // SQLite reads the key as the number of the row, and finds no partial index over it.
    [Test]
    public async Task A_conflict_over_a_partial_index_with_the_key_is_accepted()
    {
        const string schema = """
            module app
            entity A { id: Int @primary; s: String; price: Decimal; rules { unique(id, s, where: price * 2 > 10) } }
            mutation put(id: Int, s: String, price: Decimal) {
              insert A a matched by a.id, a.s where a.price * 2 > 10 { a.id = id; a.s = s; a.price = price }
              else update { a.price = price }
            }
            """;

        await Assert.That(Diagnostics(null, schema)).IsNotEmpty();
        await Assert.That(Diagnostics("PostgreSql", schema)).IsEmpty();
    }

    [Test]
    [Arguments("price * 2 > 0")]
    [Arguments("price / 3 > 0")]
    [Arguments("price % 2 == 0")]
    [Arguments("price + n > -price")]
    [Arguments("s + t == s")]
    [Arguments("s + \"x\" + t != \"\"")]
    public async Task What_PostgreSQL_computes_is_accepted(string check)
    {
        await Assert.That(CheckDiagnostics(null, check).Select(x => x[..6])).Contains("ORM132");
        await Assert.That(CheckDiagnostics("PostgreSql", check)).IsEmpty();
    }

    // A policy is written with the type that each number of it is computed in, that of a session value too (041).
    [Test]
    [Arguments("price * session.most > 0", "PostgreSql")]
    [Arguments("price > -session.most", "PostgreSql")]
    [Arguments("n * session.step > 0", null)]
    [Arguments("n > -session.step", null)]
    [Arguments("n * session.step > 0", "PostgreSql")]
    public async Task A_policy_computes_with_a_session_value(string policy, string? database)
    {
        var schema = $$"""
            module app
            session most: Decimal
            session step: Int
            entity A { id: Int @primary; n: Int; price: Decimal; rules { postgres::policy({{policy}}) } }
            query all() { from a in A select a }
            """;

        await Assert.That(Diagnostics(database, schema)).IsEmpty();

        await Assert
            .That(Run(database, [new TestAdditionalText("app.goql", schema)]).GeneratedTrees)
            .IsNotEmpty();
    }

    [Test]
    [Arguments("f * 2 > 0", "Float")]
    [Arguments("d % 2 == 0", "Double")]
    [Arguments("s - t > 0", "two numbers")]
    [Arguments("price / 0 > 0", "division by zero")]
    public async Task What_PostgreSQL_does_not_compute_is_refused(string check, string said)
    {
        var diagnostics = CheckDiagnostics("PostgreSql", check);

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM132 ");
        await Assert.That(diagnostics[0]).Contains(said);
        await Assert.That(diagnostics[0]).DoesNotContain("both databases");
        await Assert.That(diagnostics[0]).DoesNotContain("two databases");
        await Assert.That(diagnostics[0]).DoesNotContain("SQLite");
    }

    [Test]
    public async Task An_entity_without_a_column_is_refused_without_a_word_of_SQLite()
    {
        var diagnostics = Diagnostics("PostgreSql", "module app\nentity A { }");

        await Assert.That(diagnostics).Count().IsEqualTo(1);
        await Assert.That(diagnostics[0]).StartsWith("ORM133 ");
        await Assert.That(diagnostics[0]).DoesNotContain("SQLite");
    }

    [Test]
    public async Task Changing_case_says_nothing_of_SQLite()
    {
        const string schema = """
            module app
            entity A { id: Int @primary; s: String }
            query lower() { from a in A select { t = lower(a.s) } }
            """;

        await Assert.That(Diagnostics(null, schema).Select(x => x[..6])).IsEquivalentTo(["ORM066"]);
        await Assert.That(Diagnostics("PostgreSql", schema)).IsEmpty();
    }

    // #368: wherever an expression is written, one rule says whether the project is told of SQLite.
    [Test]
    [Arguments("function f(s: String) { lower(s) }")]
    [Arguments("function f(s: String) { let t = upper(s); t }")]
    [Arguments(
        "function f(s: String) { lower(s) }\nquery q() { from a in A where f(a.s) == f(a.t) select a }"
    )]
    [Arguments("view V { from a in A select { a.id; t = lower(a.s) } }")]
    [Arguments("mutation m(id: Int) { update A a where a.id == id set { a.s = lower(a.t) } }")]
    public async Task Changing_case_is_told_once_in_each_place_where_SQLite_may_run(
        string declaration
    )
    {
        var schema =
            $"module app\nentity A {{ id: Int @primary; s: String; t: String }}\n{declaration}";

        foreach (var databases in new[] { null, "Sqlite" })
        {
            await Assert
                .That(Diagnostics(databases, schema).Select(x => x[..6]))
                .IsEquivalentTo(["ORM066"])
                .Because($"{databases}: {string.Join('|', Diagnostics(databases, schema))}");
        }

        await Assert.That(string.Join('|', Diagnostics("PostgreSql", schema))).IsEqualTo("");
    }

    // A check calls it (124), and is told what a query is.
    [Test]
    [Arguments("rules { check(lower(s) == r) }", "")]
    [Arguments("rules { check(\"upper(s) == r\") }", "")]
    [Arguments("t: String @check(lower(t) == t)", "")]
    [Arguments("t: Folded; u: Int", "scalar Folded extending String @check(lower(t) == t)")]
    public async Task Changing_case_in_a_check_is_told_where_SQLite_may_run(
        string declaration,
        string before
    )
    {
        var schema =
            $"module app\n{before}\nentity A {{ id: Int @primary; r: String; s: String; {declaration} }}";

        foreach (var databases in new[] { null, "Sqlite" })
        {
            await Assert
                .That(Diagnostics(databases, schema).Select(x => x[..6]))
                .IsEquivalentTo(["ORM066"])
                .Because($"{databases}: {string.Join('|', Diagnostics(databases, schema))}");

            // A warning leaves the entity to be generated.
            await Assert
                .That(
                    Run(databases, [new TestAdditionalText("app.goql", schema)])
                        .GeneratedTrees.Select(x => x.ToString())
                )
                .Contains(x => x.Contains("class A", System.StringComparison.Ordinal));
        }

        await Assert.That(string.Join('|', Diagnostics("PostgreSql", schema))).IsEqualTo("");
    }

    [Test]
    public async Task Changing_case_in_a_check_of_PostgreSQL_alone_says_nothing_of_SQLite()
    {
        const string schema =
            "module app\nentity A { id: Int @primary; s: String @postgres::check(lower(s) == s) }";

        await Assert.That(string.Join('|', Diagnostics(null, schema))).IsEqualTo("");
    }

    // No other rule calls a function of a text on any database, so there is no warning beside the error.
    [Test]
    [Arguments("policy(lower(s) == s)")]
    [Arguments("postgres::policy(lower(s) == s)")]
    [Arguments("index(s, where: lower(s) == s)")]
    [Arguments("unique(s, where: lower(s) == s)")]
    public async Task Changing_case_in_a_rule_is_an_error_alone(string rule)
    {
        var schema = $"module app\nentity A {{ id: Int @primary; s: String; rules {{ {rule} }} }}";

        foreach (var databases in new[] { null, "Sqlite", "PostgreSql" })
        {
            await Assert
                .That(Diagnostics(databases, schema).Select(x => x[..6]))
                .IsEquivalentTo(["ORM374"]);
        }
    }

    /// <summary>Whatever a schema of the repository declares, the generated code has no SQL of SQLite.</summary>
    [Test]
    public async Task No_project_of_the_repository_has_SQL_of_SQLite_with_the_property()
    {
        var found = new List<string>();
        var guarded = 0;

        foreach (var project in RepositorySchemas.Projects)
        {
            var files = RepositorySchemas
                .FilesOf(project)
                .Select(x => new TestAdditionalText(
                    x,
                    File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))
                ))
                .ToArray<AdditionalText>();

            var result = Run("PostgreSql", files);

            foreach (var source in result.GeneratedTrees)
            {
                var text = source.ToString();

                if (
                    text.Contains("DialectId.Sqlite =>", StringComparison.Ordinal)
                    || text.Contains("\"@p\"", StringComparison.Ordinal)
                )
                {
                    found.Add($"{project}: {source.FilePath}");
                }

                guarded += text.Contains("GoodbDatabases", StringComparison.Ordinal) ? 1 : 0;
            }
        }

        await Assert.That(string.Join('\n', found)).IsEqualTo("");
        await Assert.That(guarded).IsGreaterThan(100);
    }

    // An external entity has no SQL to be refused at, and its project would else be created on SQLite.
    [Test]
    public async Task The_schema_of_an_external_entity_is_refused_too()
    {
        var binding = Run(
            "PostgreSql",
            [
                new TestAdditionalText(
                    "schema/s.goql",
                    "module app\nexternal entity A { id: Int @primary }"
                ),
            ]
        )
            .GeneratedTrees.Select(x => x.ToString())
            .Single(x => x.Contains("CreateSchemaSql", StringComparison.Ordinal));

        await Assert.That(binding).Contains("GoodbDatabases");
    }

    [Test]
    public async Task What_is_generated_for_PostgreSQL_alone_compiles()
    {
        const string schema = """
            module app
            external entity A { id: Int @primary }
            entity B { id: Int @primary; s: String; a: A }
            query all_b(s: String) { from b in B where b.s == s select b }
            mutation add_b(id: Int, s: String, a: Int) { insert B b { b.id = id; b.s = s; b.a.id = a } }
            """;

        await Assert.That(string.Join('|', Diagnostics("PostgreSql", schema))).IsEqualTo("");

        var errors = GeneratedCodeCompilation.Errors(
            [new TestAdditionalText("schema/s.goql", schema)],
            "",
            new Dictionary<string, string> { [Property] = "PostgreSql" }
        );

        await Assert.That(string.Join('\n', errors)).IsEqualTo("");
    }

    // 070 + 053 + 056 + 077: every new path refuses SQLite before opening a transaction, checkpoint, batch or query.
    [Test]
    public async Task Atomic_batch_and_several_results_refuse_SQLite_before_any_session_work()
    {
        const string schema = """
            module app
            entity Parcel { id: Int @primary; code: String }
            mutation in_batch(a: Int, b: Int, code: String) {
              insert Parcel p { p.id = a; p.code = code }
              insert Parcel p { p.id = b; p.code = code }
            }
            mutation in_atomic(a: Int, b: Int, code: String) {
              atomic {
                with first = (insert Parcel p { p.id = a; p.code = code } returning p.code)
                insert Parcel p { p.id = b; p.code = first }
              }
            }
            mutation in_checkpoint(a: Int, b: Int, code: String) {
              atomic(mode: "checkpoint") {
                insert Parcel p { p.id = a; p.code = code }
                insert Parcel p { p.id = b; p.code = code }
              }
            }
            query overview() {
              select {
                items = (from p in Parcel order by p.id select { p.id; p.code })
                total = count(from p in Parcel)
              }
            }
            """;

        var result = Run("PostgreSql", [new TestAdditionalText("schema/s.goql", schema)]);

        var commands = result
            .GeneratedTrees.Select(x => x.ToString())
            .Single(x => x.Contains("class AppCommands", StringComparison.Ordinal));

        var queries = result
            .GeneratedTrees.Select(x => x.ToString())
            .Single(x => x.Contains("class AppQueries", StringComparison.Ordinal));

        await Assert.That(commands).DoesNotContain("DialectId.Sqlite");
        await Assert.That(queries).DoesNotContain("DialectId.Sqlite");

        await AssertRefusalComesBeforeAsync(commands, "InBatch", "ExecuteBatchAsync");
        await AssertRefusalComesBeforeAsync(commands, "InAtomic", "JoinOrBeginTransactionAsync");

        await AssertRefusalComesBeforeAsync(
            commands,
            "InCheckpoint",
            "RequireTransactionForCheckpoint"
        );

        await AssertRefusalComesBeforeAsync(commands, "InCheckpoint", "BeginCheckpointAsync");
        await AssertRefusalComesBeforeAsync(queries, "Overview", "QueryAsync");

        var errors = GeneratedCodeCompilation.Errors(
            [new TestAdditionalText("schema/s.goql", schema)],
            "",
            new Dictionary<string, string> { [Property] = "PostgreSql" }
        );

        await Assert.That(string.Join('\n', errors)).IsEqualTo("");
    }

    // 044 + 077: a parenthesized column with a non-text PostgreSQL type still casts to text in concatenation.
    [Test]
    public async Task A_parenthesized_column_type_casts_to_text_in_a_check_concatenation()
    {
        const string schema = """
            module app

            entity Tag {
              id: Int @primary
              a: String @postgres::column_type("varchar(10)")
              b: String

              rules {
                check((a) + "-" == b)
              }
            }
            """;

        var result = Run("PostgreSql", [new TestAdditionalText("schema/s.goql", schema)]);

        var binding = result
            .GeneratedTrees.Select(x => x.ToString())
            .Single(x => x.Contains("CreateTableSql", StringComparison.Ordinal));

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(binding).Contains("( \"a\" )::text || '-'");
    }

    private static async Task AssertRefusalComesBeforeAsync(
        string generated,
        string method,
        string action
    )
    {
        var start = generated.IndexOf($" {method}(", StringComparison.Ordinal);
        await Assert.That(start).IsGreaterThan(-1).Because(method);

        var refusal = generated.IndexOf("GoodbDatabases", start, StringComparison.Ordinal);
        var call = generated.IndexOf(action, start, StringComparison.Ordinal);

        await Assert.That(refusal).IsGreaterThan(start).Because(method);
        await Assert.That(call).IsGreaterThan(refusal).Because($"{method} -> {action}");
    }

    private static List<string> CheckDiagnostics(string? value, string check) =>
        Diagnostics(
            value,
            string.Create(
                CultureInfo.InvariantCulture,
                $"module app\nabstract entity Base {{ n: Int; d: Double; f: Float; price: Decimal; s: String; t: String }}\nentity A extending Base {{ id: Int @primary; rules {{ check({check}) }} }}"
            )
        );

    private static List<string> Diagnostics(string? value, params string[] schemas) =>
        [
            .. Run(
                value,
                [.. schemas.Select((x, i) => new TestAdditionalText($"schema/s{i}.goql", x))]
            )
                .Diagnostics.Select(x => $"{x.Id} {x.GetMessage(CultureInfo.InvariantCulture)}"),
        ];

    private static GeneratorDriverRunResult Run(string? value, AdditionalText[] files) =>
        GeneratorTestHarness
            .CreateUntrackedDriver(
                value is null ? [] : new Dictionary<string, string> { [Property] = value },
                files
            )
            .RunGenerators(CSharpCompilation.Create("PostgreSqlAlone"))
            .GetRunResult();
}
