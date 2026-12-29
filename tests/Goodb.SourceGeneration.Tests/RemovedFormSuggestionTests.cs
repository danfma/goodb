using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Goodb.SourceGeneration.Tests;

/// <summary>An old form is replaced only by annotations that exist.</summary>
public sealed class RemovedFormSuggestionTests
{
    private const string Id = "id: Int @primary;";

    [Test]
    [Arguments("id: Int @primary db;")]
    [Arguments("id: Int @primary db();")]
    public async Task A_removed_db_without_a_name_suggests_no_annotation_that_does_not_exist(
        string member
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {member} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM105 ");
        await Assert.That(diagnostics.Single()).Contains("'id: Int @primary;'");
        await Assert.That(diagnostics.Single()).DoesNotContain("@db");
        await Assert.That(diagnostics.Single()).DoesNotContain("no annotation");
    }

    [Test]
    [Arguments("annotation foo(\"bar\");", "'scalar S extending Int;'")]
    [Arguments("constraint expression(\"bar\");", "'scalar S extending Int;'")]
    public async Task An_old_statement_of_a_scalar_that_no_annotation_says_is_not_suggested(
        string statement,
        string newText
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; scalar S extending Int {{ {statement} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM105 ");
        await Assert.That(diagnostics.Single()).Contains(newText);
        await Assert.That(diagnostics.Single()).Contains("no annotation");
        await Assert.That(diagnostics.Single()).DoesNotContain("@foo");
        await Assert.That(diagnostics.Single()).DoesNotContain("@expression");
    }

    [Test]
    [Arguments("a: Int { annotation foo(\"bar\"); }")]
    [Arguments("a: Int; annotation foo(\"bar\");")]
    public async Task An_old_statement_of_a_member_or_entity_that_no_annotation_says_is_not_suggested(
        string members
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {members} }}");

        await Assert.That(diagnostics.Single()).StartsWith("ORM105 ");
        await Assert.That(diagnostics.Single()).DoesNotContain("@foo");
        await Assert.That(diagnostics.Single()).Contains("no annotation");
    }

    // What an annotation does not take is not suggested: written, it would be refused.
    [Test]
    [Arguments("a: Int { annotation column(\"a\", \"extra\"); }", "column")]
    [Arguments("a: Int { annotation column(5); }", "column")]
    [Arguments("a: Int { annotation column; }", "column")]
    [Arguments("a: Int { constraint max; }", "max")]
    [Arguments("a: Int { constraint range(max = 10); }", "range")]
    [Arguments("a: Int { constraint concurrency(1); }", "concurrency")]
    [Arguments("a: String { constraint max_length(-1); }", "max_length")]
    [Arguments("a: Int { constraint min(0) as \"\"; }", "min")]
    public async Task What_the_annotation_does_not_take_is_not_suggested(string member, string name)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain($"@{name} a:");
        await Assert.That(removed).DoesNotContain($"@{name}(");
        await Assert.That(removed).Contains($"without '{name}', as ");
    }

    // A '@max' without its value is what is left after the syntax error.
    [Test]
    public async Task An_old_statement_with_a_missing_value_is_not_suggested()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} a: Int {{ constraint max(max = ); }} }}"
        );

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .DoesNotContain("@max a:");
    }

    [Test]
    public async Task A_check_without_an_expression_is_not_suggested_to_the_entity()
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} constraint check; }}");

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains("write nothing, as '@check' does not take what was said here");
    }

    [Test]
    public async Task A_modifier_written_twice_is_suggested_once()
    {
        var diagnostics = Filled.Diagnostics("module d; entity E { id: Int primary primary; }");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).Contains("'id: Int @primary;'");
    }

    // A scalar is told why as a member is, and names nothing that is not there.
    [Test]
    [Arguments("annotation column(\"a\", \"b\");", "as '@column' does not take")]
    [Arguments("constraint unique on (a, b) as \"\";", "cannot be empty")]
    public async Task An_old_statement_of_a_scalar_that_is_not_taken_is_told_once(
        string statement,
        string reason
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; scalar S extending Int {{ {statement} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).Contains("'scalar S extending Int;'");
        await Assert.That(removed).Contains(reason);
        await Assert.That(removed).DoesNotContain("without ''");
    }

    // The reason is what is wrong: '@max(5)' takes its value.
    [Test]
    [Arguments("a: Int { annotation max(5); }", "as 'annotation max' never said what '@max' says")]
    [Arguments("a: Int { constraint min(0) as \"\"; }", "as a name after 'as' cannot be empty")]
    public async Task The_reason_is_what_is_wrong(string member, string reason)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains(reason);
    }

    // The type of the member says what it takes, as the compiler would once it is written.
    [Test]
    [Arguments("a: Int { constraint max(\"x\"); }", "max")]
    [Arguments("a: Int { constraint max_length(3); }", "max_length")]
    [Arguments("a: DateTime { constraint min(\"today\"); }", "min")]
    [Arguments("a: String { constraint max(5) on (a); }", "max")]
    public async Task What_the_type_does_not_take_is_not_suggested(string member, string name)
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain($"@{name}(");
        await Assert.That(removed).Contains($"does not take '@{name}' so");
    }

    [Test]
    public async Task What_the_base_of_a_scalar_does_not_take_is_not_suggested()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; scalar S extending Int { constraint max_length(3); }"
        );

        await Assert
            .That(diagnostics.First(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .DoesNotContain("@max_length(");
    }

    [Test]
    public async Task The_word_of_the_reason_is_the_one_that_was_written()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} a: Int {{ constraint default(1); }} }}"
        );

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains("as 'constraint default' never said");
    }

    // The modifiers of before blocks are judged as the statements of a block are.
    [Test]
    [Arguments("a: String concurrency;", "@concurrency a:")]
    [Arguments("o: E primary;", "@primary o:")]
    public async Task A_modifier_that_the_member_does_not_take_is_not_suggested(
        string member,
        string suggestion
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .DoesNotContain(suggestion);
    }

    // A key is written without arguments, so what stood in them is not judged, whatever the type of the member.
    [Test]
    [Arguments("id: Uuid { constraint primary(1); }", "'id: Uuid @primary;'")]
    [Arguments("id: Date { constraint unique(1); }", "'id: Date @unique;'")]
    public async Task The_arguments_of_an_old_key_do_not_take_its_suggestion_away(
        string member,
        string newText
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {member} }}");

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains(newText);
    }

    // The members of the entity say what a statement about them takes, as the compiler would once it is written.
    [Test]
    [Arguments("a: Int; constraint check (a > \"x\");", "check")]
    [Arguments("a: Int; constraint check (nope > 1);", "check")]
    [Arguments("a: Int; constraint unique on (nope);", "unique")]
    [Arguments("a: Int; constraint unique on (a, a);", "unique")]
    [Arguments("a: Int; constraint primary on (a);", "primary")]
    [Arguments("a: Int?; b: Int; constraint primary on (a, b);", "primary")]
    [Arguments("a: Int { constraint check (a > \"x\"); }", "check")]
    [Arguments("a: Int { constraint unique on (a, nope); }", "unique")]
    public async Task What_the_entity_does_not_take_is_not_suggested(string members, string name)
    {
        var key = members.Contains('?') ? string.Empty : Id;

        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {key} {members} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain($"@{name}(");
        await Assert.That(removed).Contains($"as '@{name}' does not take what was said here");
    }

    [Test]
    [Arguments("a: Int; constraint check (a > 1);", "'check(a > 1);' in 'rules' of 'entity E'")]
    [Arguments(
        "a: Int; o: F; constraint unique on (a, o);",
        "'unique(a, o);' in 'rules' of 'entity E'"
    )]
    [Arguments("a: Int { constraint check (a > 1); }", "'a: Int @check(a > 1);'")]
    public async Task What_the_entity_takes_is_suggested(string members, string newText)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} {members} }} entity F {{ {Id} }}"
        );

        await Assert.That(diagnostics.Single()).Contains(newText);
    }

    // An entity that extends it would refuse the key.
    [Test]
    [Arguments("a: Int?; constraint primary on (a);", "primary")]
    [Arguments("a: Int; constraint unique on (a, a);", "unique")]
    public async Task What_an_abstract_entity_does_not_take_is_not_suggested(
        string members,
        string name
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; abstract entity A {{ {members} }}");

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains($"as '@{name}' does not take what was said here");
    }

    [Test]
    public async Task The_first_of_two_keys_is_suggested_and_the_second_is_not()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity E { a: Int; b: Int; "
                + "constraint primary on (a); constraint primary on (b); }"
        );

        var removed = diagnostics
            .Where(x => x.StartsWith("ORM105 ", StringComparison.Ordinal))
            .ToList();

        await Assert.That(removed.Count(x => x.Contains("'primary(a);'"))).IsEqualTo(1);
        await Assert.That(removed.Count(x => x.Contains("'@primary' does not take"))).IsEqualTo(1);
    }

    // The diagnostic of two keys names the first two alone, so a third adds nothing to it.
    [Test]
    public async Task A_third_key_is_not_suggested()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} a: Int; b: Int; "
                + "constraint primary on (a, b); constraint primary on (id, a); }"
        );

        await Assert.That(diagnostics.Where(x => x.Contains("'@primary("))).IsEmpty();
    }

    // The statement is judged by the entity that holds it, also when another has its name.
    [Test]
    public async Task A_statement_is_judged_by_its_own_entity_among_two_of_a_name()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} a: Int; constraint check (nope > 1); }} entity E {{ {Id} }}"
        );

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .DoesNotContain("@check(");
    }

    // The annotation of a key has no place for the values that the old form took.
    [Test]
    [Arguments("constraint unique(\"x\") on (a, b);", "unique(a, b);", true)]
    [Arguments("constraint primary(\"x\") on (a, b);", "primary(a, b);", true)]
    [Arguments("c: Int { constraint unique(\"x\") on (a, b); }", "unique(a, b);", true)]
    [Arguments("c: Int { constraint unique(\"x\") on (a, nope); }", "unique(a, nope)", false)]
    public async Task A_key_is_judged_as_its_annotation_is_written(
        string statement,
        string annotation,
        bool isSuggested
    )
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ a: Int; b: Int; {statement} }}"
        );

        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed.Contains(annotation)).IsEqualTo(isSuggested);
    }

    [Test]
    [Arguments(
        "c: Int { constraint primary(\"x\") on (a, b); constraint primary(\"y\") on (a, c); }"
    )]
    [Arguments("c: Int { constraint primary(\"x\") on (a, b); } constraint primary on (a, c);")]
    public async Task The_first_of_two_keys_with_old_values_is_suggested_alone(string statements)
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ a: Int; b: Int; {statements} }}"
        );

        var removed = string.Join(
            "\n",
            diagnostics.Where(x => x.StartsWith("ORM105 ", StringComparison.Ordinal))
        );

        await Assert.That(removed).Contains("primary(a, b);");
        await Assert.That(removed).DoesNotContain("primary(a, c)");
    }

    // The suggested text writes the declaration again, so what is wrong with it would be refused as well.
    [Test]
    [Arguments("@primary id: Int?;", "@primary")]
    [Arguments("id: Int? primary;", "@primary")]
    [Arguments("id: Int? { constraint primary; }", "@primary")]
    [Arguments("id: Int @primary; @concurrency v: Int?;", "@concurrency")]
    [Arguments("id: Int @primary; v: Int? concurrency;", "@concurrency")]
    [Arguments("id: Int @primary; v: Int? { constraint concurrency; }", "@concurrency")]
    [Arguments("id: Int @primary; @min(0) a: Int @min(5);", "@min(5)")]
    [Arguments("id: Int @primary; @generated v: Int;", "@generated")]
    [Arguments("id: Int @primary; @max_length(3) o: Int;", "@max_length")]
    public async Task A_declaration_that_is_refused_however_it_is_written_is_not_suggested(
        string members,
        string annotation
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {members} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain(annotation);
        await Assert.That(removed).Contains("once what else is wrong");
    }

    [Test]
    [Arguments("a: Int { constraint min(0); constraint min(5); }", "min")]
    [Arguments("a: Int @min(0) { constraint min(5); }", "min")]
    [Arguments("a: Int { annotation column(\"x\"); annotation column(\"y\"); }", "column")]
    [Arguments("a: Int @column(\"x\") db(\"y\");", "column")]
    public async Task An_annotation_that_a_member_takes_once_is_not_suggested_twice(
        string member,
        string name
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {member} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain($"@{name}(");
        await Assert.That(removed).Contains($"one '@{name}'");
    }

    [Test]
    [Arguments("scalar S extending Int { constraint min(0); constraint min(5); }")]
    [Arguments("scalar S @min(0) extending Int { constraint min(5); }")]
    public async Task A_scalar_is_not_suggested_an_annotation_twice(string scalar)
    {
        var diagnostics = Filled.Diagnostics($"module d; {scalar}");

        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain("@min(0) @min(5)");
        await Assert.That(removed).Contains("one '@min'");
    }

    [Test]
    public async Task What_is_wrong_elsewhere_takes_no_suggestion_away()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; entity E {{ {Id} @min(0) a: Int; b: Nope; }}"
        );

        await Assert
            .That(diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal)))
            .Contains("'a: Int @min(0);'");
    }

    // What is wrong with an annotation in front of the member is wrong in the new text too, which keeps it.
    [Test]
    [Arguments("@max_length(3) o: Int { constraint min(0); }", "@max_length")]
    [Arguments("@max_length(3) o: Int concurrency;", "@max_length")]
    [Arguments("a: Int; b: Int { annotation column(\"a\"); }", "@column")]
    [Arguments("a: Set<E?> { }", "Set<E?>")]
    [Arguments("a: Int { annotation column(\"b\"); } b: Int;", "@column")]
    [Arguments("@column(\"b\") a: Int; b: Int;", "@column")]
    public async Task What_is_refused_beside_the_old_form_is_not_suggested(
        string members,
        string suggestion
    )
    {
        var diagnostics = Filled.Diagnostics($"module d; entity E {{ {Id} {members} }}");
        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain(suggestion);
        await Assert.That(removed).Contains("once what else is wrong");
    }

    [Test]
    public async Task A_table_that_the_entity_has_already_is_not_suggested_again()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; @table(\"t\") entity E db(\"u\") {{ {Id} }}"
        );

        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain("@table(\"u\")");
        await Assert.That(removed).Contains("one '@table', as the declaration takes it once");
    }

    // A member left out is not there to be judged, so what it would collide with is not known.
    [Test]
    public async Task Nothing_is_suggested_when_a_member_is_left_out()
    {
        var diagnostics = Filled.Diagnostics(
            $"module d; alias X = Set<X>; entity E {{ {Id} z: X; @column(\"b\") a: Int; b: Int; }}"
        );

        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).Contains("once what else is wrong");
    }

    [Test]
    public async Task A_removed_option_of_a_member_that_is_not_there_is_not_suggested()
    {
        var diagnostics = Filled.Diagnostics(
            "module d; entity L { id: Int @primary; e: E; } "
                + $"entity E {{ {Id} @order_by(nope) lines: List<L>; }}"
        );

        var removed = diagnostics.Single(x => x.StartsWith("ORM105 ", StringComparison.Ordinal));

        await Assert.That(removed).DoesNotContain("order: nope");
    }
}
