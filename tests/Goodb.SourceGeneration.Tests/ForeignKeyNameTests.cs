using System.Globalization;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary><c>@foreign_key(name: "…")</c> on a reference: the DDL of both databases, and ORM625 to ORM627.</summary>
public sealed class ForeignKeyNameTests
{
    private const string Targets = """
        module app

        scalar Email extending String

        entity Student { id: Int @primary }
        entity Room { id: Int @primary; tenant_id: Int; code: String; rules { unique(tenant_id, code) } }

        """;

    [Test]
    public async Task The_foreign_key_has_the_name_that_is_written_on_both_databases()
    {
        var binding = BindingOf(
            """
            entity Booking {
              id: Int @primary
              tenant_id: Int
              student: Student @foreign_key(name: "FK Booking→Student") @when_deleted(delete)
              room: Room by (tenant_id shared, code) @foreign_key(name: "fk_booking_room")
              spare: Student?
            }
            """
        );

        await Assert
            .That(binding)
            .Contains(
                "CONSTRAINT \"FK Booking→Student\" FOREIGN KEY (\"student_id\") REFERENCES \"app\".\"student\" (\"id\") ON DELETE CASCADE"
            )
            .And.Contains(
                "CONSTRAINT \"FK Booking→Student\" FOREIGN KEY (\"student_id\") REFERENCES \"app.student\" (\"id\") ON DELETE CASCADE"
            )
            .And.Contains(
                "CONSTRAINT \"fk_booking_room\" FOREIGN KEY (\"tenant_id\", \"room_code\") REFERENCES \"app\".\"room\""
            )
            .And.Contains(
                "CONSTRAINT \"fk_booking_room\" FOREIGN KEY (\"tenant_id\", \"room_code\") REFERENCES \"app.room\""
            )
            .And.Contains("CONSTRAINT \"booking_spare_id_fkey\"");
    }

    // The name of a foreign key is one of its table, so two tables may have it.
    [Test]
    public async Task A_name_from_a_trait_is_that_of_each_entity_that_extends_it()
    {
        var result = Run(
            """
            trait Owned { owner: Student @foreign_key(name: "fk_owner") }
            entity A extending Owned { id: Int @primary }
            entity B extending Owned { id: Int @primary }
            """
        );

        await Assert.That(result.Diagnostics).IsEmpty();
        await Assert.That(Text(result).Split("CONSTRAINT \"fk_owner\"").Length - 1).IsEqualTo(4);
    }

    [Test]
    [Arguments("@foreign_key")]
    [Arguments("@foreign_key()")]
    [Arguments("@foreign_key(\"fk\")")]
    [Arguments("@foreign_key(student_id)")]
    [Arguments("@foreign_key(name: fk)")]
    [Arguments("@foreign_key(name: \"\")")]
    [Arguments("@foreign_key(name: \"éééééééééééééééééééééééééééééééé\")")]
    [Arguments("@foreign_key(name: \"fk\",)")]
    [Arguments("@foreign_key(name: \"fk\", name: \"other\")")]
    [Arguments("@foreign_key(name: \"fk\", on_delete: \"cascade\")")]
    [Arguments("@foreign_key(\"fk\", name: \"fk\")")]
    [Arguments("@foreign_key(name: \"a\nb\")")]
    public async Task Anything_but_one_name_is_ORM625(string annotation)
    {
        var result = Run($"entity Booking {{ id: Int @primary; student: Student {annotation} }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM625"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains("'@foreign_key' on 'student'");
    }

    [Test]
    [Arguments("title: String @foreign_key(name: \"fk\")", "title")]
    [Arguments("title: String @foreign_key", "title")]
    [Arguments("mail: Email @foreign_key(name: \"fk\")", "mail")]
    [Arguments("tags: Set<String> @foreign_key(name: \"fk\")", "tags")]
    [Arguments("tags: Set<String>(table: \"tags\") @foreign_key(name: \"fk\")", "tags")]
    [Arguments("lines: Set<Line> @foreign_key(name: \"fk\")", "lines")]
    public async Task A_value_or_a_collection_has_no_foreign_key_to_name(string member, string name)
    {
        var result = Run(
            $$"""
            entity Booking { id: Int @primary; {{member}} }
            entity Line { id: Int @primary; booking: Booking }
            """
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM626"]);

        await Assert
            .That(result.Diagnostics[0].GetMessage(CultureInfo.InvariantCulture))
            .Contains($"'{name}'");
    }

    [Test]
    public async Task A_scalar_has_no_foreign_key_to_name()
    {
        var result = Run("scalar Code extending String @foreign_key(name: \"fk\")");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM626"]);
    }

    [Test]
    public async Task An_external_entity_has_no_foreign_key_that_Goodb_names()
    {
        var result = Run(
            "external entity Booking { id: Int @primary; student: Student @foreign_key(name: \"fk\") }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM627"]);
    }

    [Test]
    [Arguments(
        "student: Student @foreign_key(name: \"fk\"); other: Student @foreign_key(name: \"fk\")"
    )]
    [Arguments(
        "student: Student @foreign_key(name: \"fk\"); other: Student @foreign_key(name: \"FK\")"
    )]
    [Arguments("student: Student @foreign_key(name: \"booking_other_id_fkey\"); other: Student")]
    [Arguments("student: Student @foreign_key(name: \"fk\"); n: Int @check(n > 0, name: \"fk\")")]
    [Arguments("student: Student @foreign_key(name: \"fk\"); n: Int @unique(name: \"fk\")")]
    public async Task Two_constraints_of_one_name_are_ORM032(string members)
    {
        var result = Run($"entity Booking {{ id: Int @primary; {members} }}");

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM032"]);
    }

    // Two references that share every part may be over the same columns. A name that is written is that of one key.
    [Test]
    [Arguments(" @foreign_key(name: \"booking_n_fkey\")", true)]
    [Arguments(" @foreign_key(name: \"fk_student\")", false)]
    public async Task A_written_name_is_not_the_derived_one_of_a_key_over_the_same_columns(
        string first,
        bool isRefused
    )
    {
        var result = Run(
            $"entity Desk {{ id: Int @primary }}\nentity Booking {{ id: Int @primary; n: Int; "
                + $"student: Student by (id shared with n){first}; desk: Desk by (id shared with n) }}"
        );

        await Assert
            .That(result.Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(isRefused ? ["ORM032"] : Array.Empty<string>());
    }

    // They would be one foreign key twice, and nothing would tell the one from the other in a database. With neither
    // named, PostgreSQL still takes one of the two, which is ORM032.
    [Test]
    [Arguments(" @foreign_key(name: \"fk_a\")", " @foreign_key(name: \"fk_b\")", "ORM625", 2)]
    [Arguments(" @foreign_key(name: \"fk_a\")", "", "ORM625", 1)]
    [Arguments("", "", "ORM032", 1)]
    public async Task Two_references_with_one_foreign_key_give_it_no_name(
        string first,
        string second,
        string code,
        int count
    )
    {
        var result = Run(
            $"entity Booking {{ id: Int @primary; n: Int; a: Student by (id shared with n){first}; "
                + $"b: Student by (id shared with n){second} }}"
        );

        await Assert
            .That(result.Diagnostics.Select(x => x.Id))
            .IsEquivalentTo(Enumerable.Repeat(code, count));
    }

    [Test]
    public async Task Written_twice_is_refused_as_any_other_annotation()
    {
        var result = Run(
            "entity Booking { id: Int @primary; student: Student @foreign_key(name: \"a\") @foreign_key(name: \"b\") }"
        );

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM107"]);
    }

    // What stood in front of an entity is still told as removed, and is no name of a reference.
    [Test]
    [Arguments("@foreign_key(code) -> Room(code)\nentity B { id: Int @primary; code: String }")]
    [Arguments("entity B { id: Int @primary; code: String @foreign_key -> Room(code) }")]
    [Arguments("@foreign_key(name: \"fk\")\nentity B { id: Int @primary; code: String }")]
    [Arguments("entity B { id: Int @primary; code: String @foreign_key(code) -> Room(code) }")]
    public async Task The_removed_form_is_still_ORM105(string declaration)
    {
        var result = Run(declaration);

        await Assert.That(result.Diagnostics.Select(x => x.Id)).IsEquivalentTo(["ORM105"]);
    }

    private static string BindingOf(string declarations)
    {
        var result = Run(declarations);

        return result.Diagnostics.IsEmpty
            ? Text(result)
            : throw new InvalidOperationException(string.Join('\n', result.Diagnostics));
    }

    private static string Text(GeneratorDriverRunResult result) =>
        string.Join('\n', result.GeneratedTrees.Select(x => x.ToString()));

    private static GeneratorDriverRunResult Run(string declarations) =>
        GeneratorTestHarness
            .CreateDriver(new TestAdditionalText("schema/app.goql", Targets + declarations))
            .RunGenerators(Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Tests"))
            .GetRunResult();
}
