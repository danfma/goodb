using System.Linq;
using Goodb.SourceGeneration.Parsing.Migrations;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>043: what <c>create</c> writes of the extensions, and how the language replays it.</summary>
public sealed class CreateExtensionTests
{
    private const string Module = "module app;\n";
    private const string Unaccent = "create postgres::extension unaccent @schema(\"public\");";

    [Test]
    public async Task A_new_extension_is_written_before_the_modules_and_the_tables()
    {
        var text = Created(
            [],
            Module
                + "postgres::extension unaccent;\n"
                + "postgres::extension \"uuid-ossp\" @schema(\"Ext\");\n"
                + "entity Item { id: Int @primary; }"
        );

        await Assert
            .That(text)
            .StartsWith(
                Unaccent + "\n\ncreate postgres::extension \"uuid-ossp\" @schema(\"Ext\");\n"
            );
        await Assert
            .That(text.IndexOf("create module", System.StringComparison.Ordinal))
            .IsGreaterThan(text.IndexOf("uuid-ossp", System.StringComparison.Ordinal));

        var replayed = Replayed(text);

        await Assert
            .That(replayed.Extensions.Select(x => $"{x.Name} in {x.Schema}"))
            .IsEquivalentTo(["unaccent in public", "uuid-ossp in Ext"]);
    }

    [Test]
    public async Task What_the_migrations_give_is_not_written_again()
    {
        var text = Created(
            [Unaccent + "\ncreate module app;"],
            Module + "postgres::extension unaccent;"
        );

        await Assert.That(text).DoesNotContain("extension");
    }

    [Test]
    public async Task A_changed_schema_is_altered()
    {
        var text = Created([Unaccent], Module + "postgres::extension unaccent @schema(\"ext\");");

        await Assert.That(text).Contains("alter postgres::extension unaccent @schema(\"ext\");");
    }

    [Test]
    public async Task One_that_left_is_kept_with_its_drop_as_a_comment()
    {
        var text = Created([Unaccent], Module);

        await Assert
            .That(text)
            .Contains("keep postgres::extension unaccent; // drop postgres::extension unaccent;");

        var replayed = Replayed(Unaccent, text);

        await Assert.That(replayed.Extensions.Single().KeptSince).IsNotNull();
        await Assert.That(Created([Unaccent, text], Module)).DoesNotContain("extension");
    }

    [Test]
    public async Task One_that_comes_back_is_restored()
    {
        var text = Created(
            [Unaccent, "keep postgres::extension unaccent;"],
            Module + "postgres::extension unaccent;"
        );

        await Assert.That(text).Contains("restore postgres::extension unaccent;");
        await Assert.That(text).DoesNotContain("create postgres::extension");
    }

    [Test]
    public async Task A_dropped_one_is_gone()
    {
        var replayed = Replayed(Unaccent, "drop postgres::extension unaccent;");

        await Assert.That(replayed.Extensions).IsEmpty();
    }

    [Test]
    [Arguments(Unaccent)]
    [Arguments("alter postgres::extension pg_trgm @schema(\"ext\");")]
    [Arguments("keep postgres::extension pg_trgm;")]
    [Arguments("restore postgres::extension unaccent;")]
    [Arguments("drop postgres::extension pg_trgm;")]
    public async Task What_does_not_fit_the_history_is_refused(string migration)
    {
        var diagnostics = Diagnostics(Unaccent, migration);

        await Assert.That(diagnostics).IsEquivalentTo(["ORM236"]);
    }

    [Test]
    [Arguments("alter postgres::extension unaccent;")]
    [Arguments("declare { create postgres::extension unaccent; }")]
    public async Task What_is_not_written_so_is_refused(string migration)
    {
        var diagnostics = Diagnostics(migration);

        await Assert.That(diagnostics).Contains("ORM230");
    }

    private static string[] Diagnostics(params string[] migrations) =>
        [
            .. MigrationReplay
                .Run(
                    [
                        .. migrations.Select(
                            (x, i) =>
                                MigrationParser.Parse($"migrations/{i + 1:D4}_m{i + 1}.goml", x)
                        ),
                    ],
                    Goodb.SourceGeneration.Emit.NamingConvention.SnakeCase
                )
                .Diagnostics.Select(x => x.Descriptor.Id),
        ];
}
