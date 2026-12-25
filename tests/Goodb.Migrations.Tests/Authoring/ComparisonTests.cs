using System.Linq;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.Migrations.Tests.Authoring;

// "What differs": the last state of the replay against the .goql files of the project.
public sealed class ComparisonTests
{
    [Test]
    public async Task Compares_the_models_of_every_file_one_for_each_module()
    {
        var difference = Schemas.Difference(
            [
                "create module app; create entity Item { @primary id: Int; } create entity B { @primary id: Int; }",
            ],
            "module app; entity Item { @primary id: Int; }",
            "module app; entity B { @primary id: Int; }"
        );

        await Assert.That(difference.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Gives_the_errors_of_a_schema_with_errors()
    {
        var project = Schemas.Project(
            "module app; entity Item { @primary id: Int; other: Missing; }",
            "module app; entity Item { @primary id: Int; }"
        );

        var codes = project.Diagnostics.Select(x => x.Descriptor.Id).ToList();

        await Assert.That(project.HasErrors).IsTrue();
        await Assert.That(project.Modules).IsEmpty();
        await Assert.That(codes).Contains("ORM002");
        await Assert.That(codes).Contains("ORM013");
    }

    [Test]
    public async Task Does_not_compare_the_order_of_the_columns()
    {
        var difference = Schemas.Difference(
            ["create module app; create entity Item { b: Int; @primary id: Int; a: String?; }"],
            "module app; entity Item { @primary id: Int; a: String?; b: Int; }"
        );

        await Assert.That(difference.IsEmpty).IsTrue();
    }

    [Test]
    [Arguments(
        "the derived name written",
        "@unique name: String;",
        "@unique(name: \"item_name_key\") name: String;"
    )]
    [Arguments("a unique over the key", "n: Int;", "n: Int;")]
    [Arguments(
        "a default written otherwise",
        "@default(\"13:45\") at: Time;",
        "@default(\"13:45:00\") at: Time;"
    )]
    [Arguments(
        "a column named as the convention does",
        "createdAt: Int;",
        "@column(\"created_at\") createdAt: Int;"
    )]
    public async Task Is_no_difference_when_the_lowering_makes_them_one(
        string what,
        string migrated,
        string declared
    )
    {
        var difference = Schemas.Difference(
            [$"create module app; create entity Item {{ @primary id: Int; {migrated} }}"],
            $"module app; entity Item {{ @primary id: Int; {declared} }}"
        );

        await Assert.That(difference.IsEmpty).IsTrue().Because(what);
    }

    [Test]
    public async Task Is_no_difference_when_a_unique_of_the_entity_says_it_again()
    {
        var difference = Schemas.Difference(
            ["create module app; create entity Item { @primary id: Int; @unique name: String; }"],
            "module app; @unique(name) @unique(name) entity Item { @primary id: Int; name: String; }"
        );

        await Assert.That(difference.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Is_a_difference_when_only_the_name_of_a_constraint_is_another()
    {
        var difference = Schemas.Difference(
            ["create module app; create entity Item { @primary id: Int; @unique name: String; }"],
            "module app; entity Item { @primary id: Int; @unique(name: \"other\") name: String; }"
        );

        await Assert
            .That(difference.ChangedEntities.Single().ChangedMembers.Single())
            .IsEqualTo("name");
    }

    [Test]
    public async Task Is_no_difference_between_scalars_and_abstract_entities_and_what_they_write_out()
    {
        var difference = Schemas.Difference(
            [
                """
                create module app;
                create entity Invoice {
                  @primary id: Long;
                  created_at: DateTime;
                  @min(0) total: Decimal;
                }
                """,
            ],
            """
            module app;
            @min(0) scalar Money extending Decimal;
            abstract entity Audited { created_at: DateTime; }
            entity Invoice extending Audited { @primary id: Long; total: Money; }
            """
        );

        await Assert.That(difference.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Is_no_difference_between_a_key_over_the_entity_and_one_on_the_member()
    {
        var difference = Schemas.Difference(
            [
                "create module app; create @unique(n) @unique(id) entity Item { @primary id: Int; n: Int; }",
            ],
            "module app; @primary(id) entity Item { id: Int; @unique n: Int; }"
        );

        await Assert.That(difference.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Finds_what_is_new_gone_and_changed_by_name()
    {
        var difference = Schemas.Difference(
            [
                "create module app; create entity Item { @primary id: Int; a: Int; b: Int; } create entity Old { @primary id: Int; }",
            ],
            "module app; entity Item { @primary id: Int; a: Long; c: Int; } entity New { @primary id: Int; }"
        );

        var changed = difference.ChangedEntities.Single();

        await Assert.That(difference.NewEntities.Single().Name).IsEqualTo("New");
        await Assert.That(difference.GoneEntities.Single().Name).IsEqualTo("Old");
        await Assert.That(changed.NewMembers.Single().Name).IsEqualTo("c");
        await Assert.That(changed.GoneMembers.Single().Name).IsEqualTo("b");
        await Assert.That(changed.ChangedMembers.Single()).IsEqualTo("a");
    }

    [Test]
    public async Task Leaves_out_what_is_kept()
    {
        var difference = Schemas.Difference(
            [
                "create module app; create entity Item { @primary id: Int; a: Int; } create entity Old { @primary id: Int; }",
                "alter entity Item { keep a; } keep entity Old;",
            ],
            "module app; entity Item { @primary id: Int; }"
        );

        await Assert.That(difference.IsEmpty).IsTrue();
    }

    // The files that the generator writes for the two would have one name, as the build says.
    [Test]
    public async Task Entities_whose_names_differ_in_case_alone_are_refused_as_the_build_refuses_them()
    {
        var project = Schemas.Project(
            "module m; @table(\"a\") entity Item { @primary id: Int; } @table(\"b\") entity item { @primary id: Int; }"
        );

        await Assert.That(project.Diagnostics.Select(x => x.Descriptor.Id)).Contains("ORM131");
    }
}
