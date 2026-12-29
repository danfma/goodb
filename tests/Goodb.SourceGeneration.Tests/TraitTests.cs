using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>035: a <c>trait</c> is members that entities reuse, with no table and no type.</summary>
public sealed class TraitTests
{
    private const string Units = """
        query all() { from p in Person select p }
        mutation add(id: Uuid, name: String, birth: Date, at: DateTime, owner: Uuid) {
          insert Person p { p.id = id p.name = name p.birth = birth p.created_at = at p.owner = owner }
        }
        """;

    [Test]
    public async Task An_entity_with_traits_is_the_entity_with_their_members_written_in_it()
    {
        var composed = GeneratedOutput.Run(
            $$"""
            module app;
            entity User { id: Uuid @primary; }
            trait Stamped { created_at: DateTime @column("made_at"); }
            trait Audited extending Stamped { updated_at: DateTime?; rules { check(created_at <= updated_at); } }
            trait Owned { owner: User; }
            abstract entity Party { id: Uuid @primary; name: String; }
            entity Person extending Party, Audited, Owned { birth: Date; }
            {{Units}}
            """
        );
        var written = GeneratedOutput.Run(
            $$"""
            module app;
            entity User { id: Uuid @primary; }
            entity Person {
              id: Uuid @primary; name: String;
              created_at: DateTime @column("made_at");
              updated_at: DateTime?;
              owner: User;
              birth: Date;

              rules {
                check(created_at <= updated_at);
              }
            }
            {{Units}}
            """
        );

        await Assert.That(composed.Diagnostics).IsEmpty();
        await Assert.That(written.Diagnostics).IsEmpty();
        await Assert
            .That(GeneratedOutput.Sources(composed))
            .IsEqualTo(GeneratedOutput.Sources(written));
    }

    [Test]
    public async Task A_trait_reached_by_two_ways_counts_once()
    {
        var composed = GeneratedOutput.Run(
            """
            module app;
            trait Pair { a: Int; b: Int; rules { unique(a, b); } }
            trait Left extending Pair { l: Int; }
            abstract entity Right extending Pair { r: Int; }
            entity E extending Left, Right, Pair, Pair { id: Int @primary; }
            """
        );
        var written = GeneratedOutput.Run(
            """
            module app;
            entity E { a: Int; b: Int; l: Int; r: Int; id: Int @primary; rules { unique(a, b); } }
            """
        );

        await Assert.That(composed.Diagnostics).IsEmpty();
        await Assert
            .That(GeneratedOutput.Sources(composed))
            .IsEqualTo(GeneratedOutput.Sources(written));
    }

    [Test]
    [Arguments(
        "trait A { x: Int; } trait B { x: Int; } entity E extending A, B { id: Int @primary; }"
    )]
    [Arguments("trait A { x: Int; } entity E extending A { id: Int @primary; x: Int; }")]
    [Arguments("trait A { x: Int; x: Int; }")]
    [Arguments(
        "trait A { x: Int; } abstract entity B { x: Int; } entity E extending A, B { id: Int @primary; }"
    )]
    public async Task Two_members_of_one_name_from_two_places_are_a_conflict(string schema)
    {
        var result = GeneratedOutput.Run($"module app; {schema}");

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM034"]);
    }

    [Test]
    public async Task An_abstract_entity_reached_by_two_ways_is_still_a_conflict()
    {
        var result = GeneratedOutput.Run(
            """
            module app;
            abstract entity R { x: Int; }
            abstract entity A extending R { }
            abstract entity B extending R { }
            entity E extending A, B { id: Int @primary; }
            """
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM034"]);
    }

    [Test]
    [Arguments("entity A { id: Int @primary; } trait T extending A { x: Int; }")]
    [Arguments("abstract entity A { x: Int; } trait T extending A { y: Int; }")]
    public async Task A_trait_extends_traits_alone(string schema)
    {
        var result = GeneratedOutput.Run($"module app; {schema}");

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM034"]);
    }

    [Test]
    [Arguments("entity E { id: Int @primary; t: T; }")]
    [Arguments("entity E { id: Int @primary; t: T?; }")]
    [Arguments("entity E { id: Int @primary; all: Set<T>; }")]
    [Arguments("entity E { id: Int @primary; all: Map<Int, T>(key: x); }")]
    [Arguments("abstract entity E { t: T; }")]
    [Arguments("alias U = T;")]
    [Arguments("alias U = List<T>;")]
    [Arguments("query q() { from t in T select t }")]
    [Arguments("mutation m() { delete T t where t.x == 1 }")]
    [Arguments(
        "entity E { id: Int @primary; } query q() { from e in E join t in T on t.x == e.id select e }"
    )]
    [Arguments(
        "entity E { id: Int @primary; } query q() { from e in E where (from t in T select t).Any() select e }"
    )]
    public async Task A_trait_is_no_type(string use)
    {
        var result = GeneratedOutput.Run($"module app; trait T {{ x: Int; }} {use}");

        await Assert.That(GeneratedOutput.Ids(result).Distinct()).IsEquivalentTo(["ORM324"]);
        await Assert
            .That(GeneratedOutput.Messages(result)[0])
            .Contains("members that entities reuse");
        await Assert.That(result.Results.Single().Exception).IsNull();
    }

    [Test]
    public async Task A_trait_of_another_file_is_no_type_either()
    {
        var result = GeneratedOutput.Run(
            ("schema/t.goql", "module app; trait T { x: Int; }"),
            ("schema/app.goql", "module app; entity E { id: Int @primary; t: T; }")
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM324"]);
    }

    [Test]
    [Arguments("entity T { id: Int @primary; }")]
    [Arguments("abstract entity T { y: Int; }")]
    [Arguments("scalar T extending String;")]
    [Arguments("trait T { z: Int; }")]
    public async Task A_trait_takes_a_name_of_its_own(string other)
    {
        var result = GeneratedOutput.Run($"module app; {other} trait T {{ x: Int; }}");

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM323"]);
    }

    [Test]
    public async Task A_trait_cannot_be_called_like_a_type_of_the_language()
    {
        var result = GeneratedOutput.Run("module app; trait Int { x: Long; }");

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM323"]);
    }

    [Test]
    public async Task Each_file_declares_the_trait_it_extends()
    {
        var result = GeneratedOutput.Run(
            (
                "schema/a.goql",
                "module app; trait T { x: Int; } entity A extending T { id: Int @primary; }"
            ),
            (
                "schema/b.goql",
                "module app; trait T { x: Int; } entity B extending T { id: Int @primary; }"
            )
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }

    [Test]
    public async Task A_trait_takes_no_table()
    {
        var result = GeneratedOutput.Run("""module app; @table("t") trait T { x: Int; }""");

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM036"]);
        await Assert.That(GeneratedOutput.Messages(result)[0]).Contains("trait 'T'");
    }

    [Test]
    public async Task What_a_trait_has_wrong_is_told_once_where_it_is()
    {
        var result = GeneratedOutput.Run(
            """
            module app;
            trait T { x: String @min(1); }
            entity A extending T { id: Int @primary; }
            entity B extending T { id: Int @primary; }
            """
        );

        await Assert.That(GeneratedOutput.Ids(result)).IsEquivalentTo(["ORM030"]);
        await Assert
            .That(result.Diagnostics[0].Location.GetLineSpan().StartLinePosition.Line)
            .IsEqualTo(1);
    }

    [Test]
    public async Task No_type_is_generated_for_a_trait()
    {
        var result = GeneratedOutput.Run(
            "module app; trait Audited { x: Int; } entity A extending Audited { id: Int @primary; }"
        );

        await Assert.That(GeneratedOutput.Sources(result)).DoesNotContain("Audited");
    }

    [Test]
    public async Task The_word_stays_a_name_elsewhere()
    {
        var result = GeneratedOutput.Run(
            "module trait; entity trait { id: Int @primary; trait: String; } entity A { id: Int @primary; alias: String; trait: Int; }"
        );

        await Assert.That(result.Diagnostics).IsEmpty();
    }
}
