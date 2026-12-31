using System.Globalization;
using System.IO;
using Goodb.Providers.ConformanceTests;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

// Feature 095: a project says its databases.
public sealed class ProjectDatabasesTests
{
    private const string Former = "build_property.GoodbDatabase";

    private const string Schema = "module app\nentity A { id: Int @primary }";

    // The 63 bytes that PostgreSQL keeps of a name.
    private const string Long = "n23456789012345678901234567890123456789012345678901234567890123";

    // Two tables on PostgreSQL and one on SQLite.
    private static readonly string[] TwoTablesOnPostgreSql =
    [
        "module billing\n@table(\"invoices\") entity Invoice { id: Int @primary }",
        "module sales\n@table(\"invoices\") entity Invoice { id: Int @primary }",
    ];

    [Test]
    [Arguments("PostgreSql", "")]
    [Arguments("postgresql", "")]
    [Arguments(" POSTGRESQL | ", "")]
    [Arguments("PostgreSql|PostgreSql", "")]
    [Arguments("PostgreSql|Sqlite", "ORM013")]
    [Arguments("sqlite;postgresql", "ORM013")]
    [Arguments("Sqlite", "ORM013")]
    public async Task The_list_is_read_ignoring_case_order_and_spaces(string value, string expected)
    {
        await Assert.That(Ids(Run(value, former: null, TwoTablesOnPostgreSql))).IsEqualTo(expected);
    }

    [Test]
    [Arguments("postgres")]
    [Arguments("Both")]
    [Arguments("PostgreSql|MySql")]
    [Arguments("PostgreSql,Sqlite")]
    public async Task A_database_that_there_is_not_is_refused_with_those_there_are(string value)
    {
        var problem = Run(value, former: null, Schema).Single();

        await Assert.That(problem.Id).IsEqualTo("ORM564");
        await Assert.That(Text(problem)).Contains("PostgreSql;Sqlite");
    }

    [Test]
    [Arguments("")]
    [Arguments(" ")]
    [Arguments("|")]
    public async Task A_project_with_sources_that_says_none_has_one_error_with_the_line_to_paste(
        string value
    )
    {
        var problem = Run(value, former: null, Schema).Single();

        await Assert.That(problem.Id).IsEqualTo("ORM680");
        await Assert.That(problem.Severity).IsEqualTo(DiagnosticSeverity.Error);

        await Assert
            .That(Text(problem))
            .Contains("<GoodbDatabases>PostgreSql;Sqlite</GoodbDatabases>");
    }

    [Test]
    public async Task A_project_without_sources_needs_to_say_none()
    {
        await Assert.That(Ids(Run("", former: null))).IsEqualTo("");
    }

    // The project is judged for what it meant, so that this error is alone.
    [Test]
    [Arguments("PostgreSql", "", "<GoodbDatabases>PostgreSql</GoodbDatabases>")]
    [Arguments("PostgreSql", "PostgreSql", "<GoodbDatabases>PostgreSql</GoodbDatabases>")]
    public async Task The_former_name_is_one_error_that_says_the_new_one(
        string former,
        string value,
        string said
    )
    {
        var problem = Run(value, former, TwoTablesOnPostgreSql).Single();

        await Assert.That(problem.Id).IsEqualTo("ORM681");
        await Assert.That(Text(problem)).Contains(said);
    }

    // What only PostgreSQL refuses: a name that it keeps for itself, and two tables that it alone takes for one.
    [Test]
    [Arguments("PostgreSql", "ORM116")]
    [Arguments("PostgreSql|Sqlite", "ORM116")]
    [Arguments("Sqlite", "")]
    public async Task SQLite_alone_is_told_no_rule_of_PostgreSQL(string value, string expected)
    {
        const string schema = "module app\nentity A { id: Int @primary; xmin: Int }";

        await Assert.That(Ids(Run(value, former: null, schema))).IsEqualTo(expected);
    }

    // 215: SQLite holds no policy, so one that every database has to hold is an error at its place.
    [Test]
    [Arguments("Sqlite", "policy(t == session::t)", "ORM696")]
    [Arguments("Sqlite", "postgres::policy(t == session::t)", "")]
    [Arguments("Sqlite", "postgres::policy(t == session::t); policy(n == session::n)", "ORM696")]
    [Arguments("Sqlite", "policy(t == session::t); policy(n == session::n)", "ORM696,ORM696")]
    [Arguments("PostgreSql", "policy(t == session::t)", "")]
    [Arguments("PostgreSql|Sqlite", "policy(t == session::t)", "")]
    public async Task SQLite_alone_is_refused_a_policy_of_every_database(
        string value,
        string rules,
        string expected
    )
    {
        var schema =
            "module app\nsession t: Uuid\nsession n: Int\n"
            + $"entity A {{ id: Int @primary; t: Uuid; n: Int; rules {{ {rules} }} }}";

        await Assert.That(Ids(Run(value, former: null, schema))).IsEqualTo(expected);
    }

    // What entities of several files inherit is told once, where it is written.
    [Test]
    [Arguments("trait")]
    [Arguments("abstract entity")]
    public async Task An_inherited_policy_is_refused_once_at_its_place(string kind)
    {
        var problems = Run(
            "Sqlite",
            former: null,
            "module app\nentity A extending Owned { id: Int @primary }\nentity B extending Owned { id: Int @primary }",
            "module app\nentity C extending Owned { id: Int @primary }",
            $"module app\nsession t: Uuid\n{kind} Owned {{\n  t: Uuid\n  rules {{\n    policy(t == session::t)\n  }}\n}}"
        );

        var problem = problems.Single();

        await Assert.That(problem.Id).IsEqualTo("ORM696");
        await Assert.That(problem.Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(problem.Location.GetLineSpan().StartLinePosition.Line).IsEqualTo(5);
        await Assert.That(Text(problem)).Contains("'Owned' has a 'policy'");
        await Assert.That(Text(problem)).Contains("'postgres::policy'");
    }

    // An entity that extends it tomorrow would have a policy that nothing holds.
    [Test]
    public async Task A_policy_of_a_trait_that_no_entity_extends_is_refused()
    {
        const string schema =
            "module app\nsession t: Uuid\ntrait Owned { t: Uuid; rules { policy(t == session::t) } }";

        await Assert.That(Ids(Run("Sqlite", former: null, schema))).IsEqualTo("ORM696");
    }

    // The items of a collection with a table have the policy of the owner, which is told once.
    [Test]
    public async Task The_table_of_a_collection_does_not_tell_the_policy_of_its_owner_again()
    {
        const string schema = """
            module app
            session t: Uuid
            entity A {
              id: Int @primary
              t: Uuid
              tags: Set<String>(table: "tags")
              rules { policy(t == session::t) }
            }
            """;

        await Assert.That(Ids(Run("Sqlite", former: null, schema))).IsEqualTo("ORM696");
    }

    // SQLite has one set of names for its tables and indexes, and none for the constraints of a schema.
    [Test]
    [Arguments(
        "entity A { id: Int @primary; c: Int @unique(name: \"n\") } "
            + "entity B { id: Int @primary; c: Int @unique(name: \"n\") }"
    )]
    [Arguments(
        "entity A { id: Int @primary; c: Int @index(name: \"n\") } "
            + "entity B { id: Int @primary; c: Int @unique(name: \"n\") }"
    )]
    [Arguments(
        "entity A { id: Int @primary; c: Int @index(name: \""
            + Long
            + "a\") } "
            + "entity B { id: Int @primary; c: Int @index(name: \""
            + Long
            + "b\") }"
    )]
    [Arguments(
        "@table(\""
            + Long
            + "a\") entity A { id: Int @primary; c: Int @unique(name: \"n\") } "
            + "@table(\""
            + Long
            + "b\") entity B { id: Int @primary; c: Int @unique(name: \"n\") }"
    )]
    public async Task SQLite_alone_takes_names_that_only_PostgreSQL_refuses(string entities)
    {
        var schema = "module app\n" + entities;

        await Assert.That(Ids(Run("Sqlite", former: null, schema))).IsEqualTo("");
        await Assert.That(Ids(Run("PostgreSql|Sqlite", former: null, schema))).IsNotEqualTo("");
    }

    // Goodb tells the constraints of a table by name, as far as PostgreSQL keeps one; SQLite tells its tables and
    // indexes apart by the whole name.
    [Test]
    [Arguments(
        "entity A { id: Int @primary; c: Int @unique(name: \"n\"); d: Int @unique(name: \"n\") }"
    )]
    [Arguments(
        "entity A { id: Int @primary; c: Int @unique(name: \""
            + Long
            + "a\"); d: Int @unique(name: \""
            + Long
            + "b\") }"
    )]
    [Arguments(
        "entity A { id: Int @primary; c: Int @index(name: \"n\") } "
            + "entity B { id: Int @primary; c: Int @index(name: \"N\") }"
    )]
    [Arguments(
        "@table(\""
            + Long
            + "a\") entity A { id: Int @primary; c: Int @index(name: \"n\") } "
            + "@table(\""
            + Long
            + "b\") entity B { id: Int @primary; c: Int @index(name: \"n\") }"
    )]
    [Arguments(
        "entity A { id: Int @primary; c: Int @postgres::index(name: \"n\") } "
            + "entity B { id: Int @primary; c: Int @postgres::index(name: \"n\") }"
    )]
    public async Task SQLite_alone_is_still_told_of_the_names_that_it_needs(string entities)
    {
        var schema = "module app\n" + entities;

        await Assert.That(Ids(Run("Sqlite", former: null, schema))).IsEqualTo("ORM032");
    }

    // Limits of PostgreSQL alone: the 63 bytes that it keeps of a name, and a type that it does not order.
    [Test]
    [Arguments(
        "ORM013",
        "entity A { id: Int @primary; one: Int @column(\""
            + Long
            + "a\"); two: Int @column(\""
            + Long
            + "b\") }"
    )]
    [Arguments("ORM370", "function far(x: Int): Int = \"" + Long + "a\"")]
    [Arguments("ORM370", "function far(x: Int): Int = \"" + Long + "a.f\"")]
    [Arguments("ORM370", "function first_of(a: Int?, b: Int): Int = \"coalesce\"")]
    [Arguments("ORM508", "entity A { id: Int @primary; j: JsonText @index }")]
    [Arguments("ORM508", "entity A { id: Int @primary; j: JsonText; rules { index(id, j) } }")]
    [Arguments(
        "ORM625",
        "entity A { id: Int @primary } entity B { id: Int @primary; a: A @foreign_key(name: \""
            + Long
            + "a\") }"
    )]
    [Arguments("ORM386", "postgres::extension \"" + Long + "a\"")]
    [Arguments("ORM386", "postgres::extension pg_trgm @schema(\"" + Long + "a\")")]
    [Arguments(
        "ORM520",
        "entity A { id: Int @primary; rules { postgres::policy(id == session::operator_id); postgres::policy(id == session::operator_id, to: \""
            + Long
            + "a\", name: \"p\") } }"
    )]
    [Arguments(
        "ORM522",
        "entity A { id: Int @primary; rules { postgres::policy(id == session::operator_id); postgres::policy(id == session::operator_id, to: \"r\", name: \""
            + Long
            + "a\"); postgres::policy(true, to: \"r\", name: \""
            + Long
            + "b\") } }"
    )]
    [Arguments(
        "ORM522",
        "entity A { id: Int @primary; rules { postgres::policy(id == session::operator_id); postgres::policy(id == session::operator_id, to: \"r\", name: \"p\"); postgres::policy(true, to: \"r\", name: \"p\") } }"
    )]
    [Arguments(
        "ORM359",
        "entity A { id: Int @primary; rules { postgres::policy(id == session::operator_id, name: \"p\"); postgres::policy(session::operator_id == id, name: \"q\") } }"
    )]
    public async Task SQLite_alone_is_told_no_limit_of_PostgreSQL(string expected, string declared)
    {
        var schema = "module app\nsession operator_id: Int\n" + declared;

        await Assert.That(Ids(Run("Sqlite", former: null, schema))).IsEqualTo("");

        foreach (var value in new[] { "PostgreSql", "PostgreSql|Sqlite" })
        {
            await Assert.That(Ids(Run(value, former: null, schema))).IsEqualTo(expected);
        }
    }

    // What makes a name no name at all is of the language, and so is what a policy of PostgreSQL has to say.
    [Test]
    [Arguments("function far(x: Int): Int = \"a..b\"")]
    [Arguments(
        "entity A { id: Int @primary } entity B { id: Int @primary; a: A @foreign_key(name: \"\") }"
    )]
    [Arguments(
        "entity A { id: Int @primary; rules { postgres::policy(id == session::operator_id); postgres::policy(id == session::operator_id, to: \"public\") } }"
    )]
    [Arguments("entity A { id: Int @primary; one: Int @column(\"c\"); two: Int @column(\"C\") }")]
    public async Task SQLite_alone_is_told_the_rules_of_the_language(string declared)
    {
        var schema = "module app\nsession operator_id: Int\n" + declared;

        await Assert.That(Ids(Run("Sqlite", former: null, schema))).IsNotEqualTo("");
    }

    /// <summary>Whatever a schema of the repository declares, one database needs no choice of SQL.</summary>
    [Test]
    [Arguments("PostgreSql", "Sqlite")]
    [Arguments("Sqlite", "PostgreSql")]
    public async Task With_one_database_the_SQL_is_a_constant(string value, string other)
    {
        var found = new List<string>();
        var refusing = 0;

        foreach (var project in RepositorySchemas.Projects)
        {
            var files = RepositorySchemas
                .FilesOf(project)
                .Select(x => new TestAdditionalText(
                    x,
                    File.ReadAllText(Path.Combine(RepositorySchemas.Root, x))
                ))
                .ToArray<AdditionalText>();

            var sources = GeneratorTestHarness
                .CreateUntrackedDriver(
                    new Dictionary<string, string> { [TestOptionsProvider.Databases] = value },
                    files
                )
                .RunGenerators(CSharpCompilation.Create("OneDatabase"))
                .GetRunResult()
                .GeneratedTrees;

            foreach (var source in sources)
            {
                var text = source.ToString();

                if (
                    text.Contains("ialect switch", StringComparison.Ordinal)
                    || text.Contains($"DialectId.{other})", StringComparison.Ordinal)
                    || text.Contains($"DialectId.{other} =>", StringComparison.Ordinal)
                )
                {
                    found.Add($"{project}: {source.FilePath}");
                }

                refusing += text.Contains("GoodbDatabases", StringComparison.Ordinal) ? 1 : 0;
            }
        }

        await Assert.That(string.Join('\n', found)).IsEqualTo("");
        await Assert.That(refusing).IsGreaterThan(100);
    }

    /// <summary>The file of the methods, and the binding, ask for a text, which each database has in its file.</summary>
    [Test]
    public async Task With_several_databases_the_SQL_of_each_is_in_a_file_of_its_own()
    {
        const string schema = """
            module app
            entity B { id: Int @primary; s: String @index }
            query all_b(s: String) { from b in B where b.s == s select b }
            query some_b(s: String? = null) { from b in B where b.s == s when s select b }
            mutation add_b(id: Int, s: String) { insert B b { b.id = id; b.s = s } }
            """;

        var sources = GeneratorTestHarness
            .CreateUntrackedDriver(
                new Dictionary<string, string>
                {
                    [TestOptionsProvider.Databases] = "PostgreSql|Sqlite",
                },
                new TestAdditionalText("schema/s.goql", schema)
            )
            .RunGenerators(CSharpCompilation.Create("SeveralDatabases"))
            .GetRunResult()
            .Results[0]
            .GeneratedSources;

        string Of(string ending) =>
            sources
                .Single(x => x.HintName.EndsWith(ending, StringComparison.Ordinal))
                .SourceText.ToString();

        foreach (var file in new[] { "AppQueries.s", "AppCommands.s.commands", "B.Binding" })
        {
            await Assert.That(Of(file + ".g.cs")).DoesNotContain("DialectId.Sqlite");
            await Assert.That(Of(file + ".g.cs")).DoesNotContain("\"app\".");
            await Assert.That(Of(file + ".PostgreSql.g.cs")).Contains("\"app\".\"b\"");
            await Assert.That(Of(file + ".PostgreSql.g.cs")).DoesNotContain("\"app.b\"");
            await Assert.That(Of(file + ".Sqlite.g.cs")).Contains("\"app.b\"");
            await Assert.That(Of(file + ".Sqlite.g.cs")).DoesNotContain("\"app\".\"b\"");
        }
    }

    [Test]
    public async Task Files_whose_names_differ_in_where_the_dot_is_have_classes_of_their_own()
    {
        var result = GeneratorTestHarness
            .CreateUntrackedDriver(
                new TestAdditionalText(
                    "schema/a._b.goql",
                    "module app\nentity A { id: Int @primary }\nquery all_a() { from a in A select a }"
                ),
                new TestAdditionalText(
                    "schema/a_.b.goql",
                    "module app\nentity B { id: Int @primary }\nquery all_b() { from b in B select b }"
                )
            )
            .RunGenerators(CSharpCompilation.Create("Dots"))
            .GetRunResult();

        var classes = result
            .GeneratedTrees.SelectMany(x =>
                x.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            )
            .Select(x => x.Identifier.Text)
            .Where(x => x.EndsWith("_Sql", StringComparison.Ordinal) && x.Contains("Queries"))
            .ToList();

        await Assert.That(classes).Count().IsEqualTo(2);
        await Assert.That(classes.Distinct()).Count().IsEqualTo(2);
    }

    [Test]
    [Arguments("PostgreSql", "PostgreSQL")]
    [Arguments("Sqlite", "SQLite")]
    public async Task What_is_generated_for_one_database_compiles_and_refuses_the_other(
        string value,
        string name
    )
    {
        const string schema = """
            module app
            external entity A { id: Int @primary }
            entity B { id: Int @primary; s: String @index; n: Decimal(10, 2); a: A; tags: Set<String>(table: "tags") }
            record Row { id: Int; s: String }
            entity C { id: Int @primary; s: String @unique }
            query all_b(s: String, n: Decimal? = null) { from b in B where b.s == s where b.n == n when n select b }
            mutation add_c(rows: List<Row>) {
              insert C c from r in rows { c.id = r.id; c.s = r.s } returning c order by r
            }
            mutation keep_c(id: Int, s: String) {
              insert C c matched by c.s { c.id = id; c.s = s } else keep returning c
            }
            """;

        var properties = new Dictionary<string, string> { [TestOptionsProvider.Databases] = value };

        var files = new[] { new TestAdditionalText("schema/s.goql", schema) };

        var result = GeneratorTestHarness
            .CreateUntrackedDriver(properties, files)
            .RunGenerators(CSharpCompilation.Create("OneDatabase"))
            .GetRunResult();

        await Assert.That(string.Join('\n', result.Diagnostics)).IsEqualTo("");

        await Assert
            .That(string.Join('\n', GeneratedCodeCompilation.Errors(files, "", properties)))
            .IsEqualTo("");

        await Assert
            .That(string.Join('\n', result.GeneratedTrees))
            .Contains($"runs on {name} alone (GoodbDatabases)");
    }

    // What is generated is what the types of the application need, so that no error of C# follows.
    [Test]
    public async Task The_code_is_generated_all_the_same()
    {
        var properties = new Dictionary<string, string> { [TestOptionsProvider.Databases] = "" };

        var errors = GeneratedCodeCompilation.Errors(
            [new TestAdditionalText("schema/s.goql", Schema)],
            "class Uses { public Schema.App.A? A; }",
            properties
        );

        await Assert.That(string.Join('\n', errors)).IsEqualTo("");
    }

    private static string Ids(IEnumerable<Diagnostic> problems) =>
        string.Join(',', problems.Select(x => x.Id));

    private static string Text(Diagnostic problem) =>
        problem.GetMessage(CultureInfo.InvariantCulture);

    private static System.Collections.Immutable.ImmutableArray<Diagnostic> Run(
        string value,
        string? former,
        params string[] schemas
    )
    {
        var properties = new Dictionary<string, string> { [TestOptionsProvider.Databases] = value };

        if (former is not null)
        {
            properties[Former] = former;
        }

        return GeneratorTestHarness
            .CreateUntrackedDriver(
                properties,
                [.. schemas.Select((x, i) => new TestAdditionalText($"schema/s{i}.goql", x))]
            )
            .RunGenerators(CSharpCompilation.Create("ProjectDatabases"))
            .GetRunResult()
            .Diagnostics;
    }
}
