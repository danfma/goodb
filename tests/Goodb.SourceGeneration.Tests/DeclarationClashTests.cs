using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>Two declarations that would be one entity or one table are a build error.</summary>
public sealed class DeclarationClashTests
{
    private const string First = """
        module app;

        entity A { id: Int @primary; n: Int; }
        """;

    private const string Second = """
        module app;

        entity A { id: Int @primary; other: String; }
        query q() { from a in A select a }
        """;

    [Test]
    [Arguments("schema/one.goql", "schema/two.goql")]
    [Arguments("schema/one.goql", "other/two.goql")]
    public async Task Entity_declared_twice_in_a_module_reports_both_files(string one, string two)
    {
        var result = Run(new(one, First), new(two, Second));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM013");

        var message = result
            .Diagnostics.Single(x => x.Id == "ORM013")
            .GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains(one);
        await Assert.That(message).Contains(two);
        await Assert.That(message).Contains("'A'");
    }

    [Test]
    public async Task Entity_declared_twice_in_a_file_is_reported()
    {
        var result = Run(
            new TestAdditionalText("schema/one.goql", $"{First}\nentity A {{ id: Int @primary; }}")
        );

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);
    }

    [Test]
    public async Task Abstract_base_repeated_by_each_file_that_extends_it_is_not_a_clash()
    {
        const string one = """
            module app;
            abstract entity Stamped { at: Int; }
            entity A extending Stamped { id: Int @primary; }
            """;

        const string two = """
            module app;
            abstract entity Stamped { at: Int; }
            entity B extending Stamped { id: Int @primary; }
            """;

        var result = Run(new("schema/one.goql", one), new("schema/two.goql", two));

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("module a_b; entity C", "module other; @table(\"a_b.c\") entity Other")]
    [Arguments("module app; @table(\"users\") entity A", "module web; @table(\"Users\") entity B")]
    [Arguments("module app; entity User", "module App; entity user")]
    public async Task Entities_of_one_table_name_on_SQLite_are_reported(string one, string two)
    {
        const string body = " { id: Int @primary; }";

        var result = Run(new("schema/one.goql", one + body), new("other/two.goql", two + body));

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);

        var message = result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture);

        await Assert.That(message).Contains("schema/one.goql");
        await Assert.That(message).Contains("other/two.goql");
        await Assert.That(message).Contains("on SQLite");
    }

    [Test]
    [Arguments("module a_b; entity C", "module a; entity B_C")]
    [Arguments("module a_b; entity C", "module a; @table(\"b_c\") entity Other")]
    [Arguments("module app; entity User", "module web; @table(\"user\") entity Other")]
    [Arguments("module app; @table(\"é\") entity A", "module app; @table(\"É\") entity B")]
    public async Task Entities_of_two_table_names_on_SQLite_are_accepted(string one, string two)
    {
        const string body = " { id: Int @primary; }";

        var result = Run(new("schema/one.goql", one + body), new("other/two.goql", two + body));

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // The schema of the module keeps the two apart on SQLite, where @table("…") is the whole name, and not on PostgreSQL.
    [Test]
    public async Task A_name_from_db_that_PostgreSQL_has_already_is_reported()
    {
        const string body = " { id: Int @primary; }";

        var result = Run(
            new("schema/one.goql", "module app; @table(\"users\") entity A" + body),
            new("other/two.goql", "module app; entity Users" + body)
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'app.users' on PostgreSQL");
    }

    // The files generated for them have one name, whatever the case, and the generator threw on the second one.
    [Test]
    [Arguments("module app; entity A", "module app; entity a", "ORM013")]
    [Arguments("module app; entity Ab", "module App; entity ab", "ORM013")]
    [Arguments(
        "module app; @table(\"one\") entity Ab",
        "module app; @table(\"two\") entity AB",
        "ORM131"
    )]
    public async Task Entities_that_differ_in_case_alone_are_reported(
        string one,
        string two,
        string id
    )
    {
        const string body = " { id: Int @primary; }";

        var result = Run(new("schema/one.goql", one + body), new("schema/two.goql", two + body));

        await Assert.That(result.Results[0].Exception).IsNull();
        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    // PostgreSQL refuses the second one, or IF NOT EXISTS leaves its index out without a word.
    [Test]
    public async Task One_constraint_name_in_two_files_of_a_module_is_reported()
    {
        const string body = """
             { id: Int @primary; n: Int; }
            """;

        var result = Run(
            new("schema/one.goql", "module app; @unique(n, name: \"one_n\") entity A" + body),
            new("schema/two.goql", "module app; @unique(n, name: \"one_n\") entity B" + body)
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
    }

    [Test]
    public async Task One_constraint_name_in_two_modules_is_accepted()
    {
        const string body = """
             { id: Int @primary; n: Int; }
            """;

        var result = Run(
            new("schema/one.goql", "module app; @check(n > 0, name: \"positive\") entity A" + body),
            new(
                "schema/two.goql",
                "module web; @table(\"web_a\") @check(n > 0, name: \"positive\") entity A" + body
            )
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // A check is a name of its table alone, in one file as in two.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task One_check_name_on_two_tables_is_accepted_wherever_they_are_declared(
        bool inOneFile
    )
    {
        const string Check = "@check(n > 0, name: \"positive\")";
        const string body = """
             { id: Int @primary; n: Int; }
            """;

        var result = inOneFile
            ? Run(
                new TestAdditionalText(
                    "schema/one.goql",
                    $"module app; {Check} entity A{body} {Check} entity B{body}"
                )
            )
            : Run(
                new("schema/one.goql", $"module app; {Check} entity A" + body),
                new("schema/two.goql", $"module app; {Check} entity B" + body)
            );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // Two modules may give one database schema, where an index has one name whichever module declares it.
    [Test]
    public async Task One_index_name_on_two_tables_of_entities_of_one_name_is_reported()
    {
        var result = Run(
            new(
                "schema/one.goql",
                "module app @schema(\"s\"); @table(\"a\") entity User { id: Int @primary; email: String @unique; }"
            ),
            new(
                "schema/two.goql",
                "module web @schema(\"s\"); @table(\"b\") entity User { id: Int @primary; email: String @unique(name: \"a_email_key\"); }"
            )
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).Contains("ORM032");
    }

    // 027: modules may give one database schema, where the index of a key or of a unique constraint is alone.
    [Test]
    [Arguments("@unique(n, name: \"one_name\")")]
    [Arguments("@primary(n, name: \"one_name\")")]
    public async Task One_index_name_in_two_modules_of_one_schema_is_reported(string constraint)
    {
        var result = Run(
            new(
                "schema/one.goql",
                "module app @schema(\"s\"); " + constraint + " entity A { n: Int; }"
            ),
            new(
                "schema/two.goql",
                "module web @schema(\"s\"); " + constraint + " entity B { n: Int; }"
            )
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
    }

    // PostgreSQL compares the names of schemas exactly, as the generated SQL quotes them.
    [Test]
    [Arguments("one", "two")]
    [Arguments("s", "S")]
    public async Task One_index_name_in_two_schemas_of_one_file_is_accepted(
        string first,
        string second
    )
    {
        const string unique = "@unique(n, name: \"one_name\")";
        const string body = " { n: Int; }";

        var result = Run(
            new TestAdditionalText(
                "schema/one.goql",
                $"module app; @table(\"a\", schema: \"{first}\") {unique} entity A{body} @table(\"b\", schema: \"{second}\") {unique} entity B{body}"
            )
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    // PostgreSQL cuts the name of a schema as it cuts any other, so two that differ past 63 bytes are one.
    [Test]
    [Arguments("@unique(n, name: \"one_name\")", "@unique(n, name: \"one_name\")", "ORM032")]
    public async Task Schemas_that_are_one_once_cut_are_one_schema(
        string first,
        string second,
        string id
    )
    {
        var stem = new string('s', 63);

        var result = Run(
            new TestAdditionalText(
                "schema/one.goql",
                $"module app; @table(\"a\", schema: \"{stem}x\") {first} entity A {{ n: Int; }} @table(\"b\", schema: \"{stem}y\") {second} entity B {{ n: Int; }}"
            )
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo([id]);
    }

    [Test]
    public async Task Tables_that_are_one_once_their_schemas_and_names_are_cut_are_reported()
    {
        var stem = new string('s', 63);

        var result = Run(
            new TestAdditionalText(
                "schema/one.goql",
                $"module app; @table(\"{stem}a\", schema: \"{stem}x\") entity A {{ n: Int; }} @table(\"{stem}b\", schema: \"{stem}y\") entity B {{ n: Int; }}"
            )
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM013"]);
    }

    private static GeneratorDriverRunResult Run(params TestAdditionalText[] files) =>
        GeneratorTestHarness
            .CreateDriver(files)
            .RunGenerators(CSharpCompilation.Create("Test"), CancellationToken.None)
            .GetRunResult();
}
