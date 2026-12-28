using System;
using System.Collections.Generic;
using System.Linq;
using Goodb.Abstractions.Migrations;
using Goodb.Migrations.Authoring;
using Goodb.Migrations.Authoring.Files;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Migrations.Files;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>
/// 072: what <c>create</c> writes for a default that calls a function of another module, which comes before and after
/// the module that calls it.
/// </summary>
[Arguments("a")]
[Arguments("z")]
public sealed class CreateDefaultAcrossModulesTests(string of)
{
    private string Platform =>
        $"module {of};\nfunction today(): Date = \"public.today\";\n"
        + "trait Dated { at: Date @default(today()); }";

    private string App => $"module m;\nentity Seat extending {of}.Dated {{ id: Int @primary; }}";

    // The module of the caller declares the function itself.
    private static MigrationProposal Proposed(
        IReadOnlyList<ProposedFile> files,
        params string[] schema
    ) =>
        MigrationProposal.Of(
            files.Count == 0
                ? []
                :
                [
                    .. files.Select(x => new MigrationDirectoryFile(x.FileName.FileName, x.Text)),
                    new MigrationDirectoryFile(MigrationLock.FileName, files[^1].LockText),
                ],
            new MigrationRequest(Schemas.Sources(schema))
        );

    private static string Before =>
        "module m;\nfunction today(): Date = \"public.today\";\n"
        + "entity Seat { at: Date @default(today()); id: Int @primary; }";

    private string Own =>
        $"{Platform}\nentity Log {{ id: Int @primary; at: Date @default(today()); }}";

    [Test]
    public async Task The_function_comes_before_what_calls_it()
    {
        var text = Created([], Platform, App);

        await Assert.That(text).Contains($"create module {of};");
        await Assert.That(text).Contains($"@default({of}.today())");

        await Assert
            .That(text.IndexOf("create function today", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("create entity", StringComparison.Ordinal));
        await Assert.That(Created([text], Platform, App)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_function_with_callers_in_two_modules_is_altered_once()
    {
        var first = Created([], Own, App);
        var changed = Own.Replace("public.today", "public.later", StringComparison.Ordinal);

        var text = Created([first], changed, App);

        await Assert.That(text).Contains("alter function today()");
        await Assert.That(text).DoesNotContain("alter entity");
        await Assert.That(Created([first, text], changed, App)).IsEqualTo(string.Empty);
    }

    // The function is the same one in the database: the declaration of the former module says nothing any more.
    [Test]
    public async Task A_function_that_moves_to_another_module_leaves_nothing_behind()
    {
        var first = Created([], Before);

        var text = Created([first], Platform, App);

        await Assert.That(text).Contains("\nmodule m;\n\ndrop function today;\n");
        await Assert.That(text).DoesNotContain("todo;");
        await Assert.That(Created([first, text], Platform, App)).IsEqualTo(string.Empty);
    }

    // As a project is left by a migration that did not drop it.
    [Test]
    public async Task A_former_declaration_that_nothing_calls_is_dropped()
    {
        var first = Created([], Before);

        var moved =
            $"create module {of};\nmodule {of};\ncreate function today(): Date = \"public.today\";\n"
            + $"module m;\nalter entity Seat {{ alter at: Date @default({of}.today()); }}";

        var text = Created([first, moved], Platform, App);

        await Assert.That(text).IsEqualTo("module m;\n\ndrop function today;\n");
        await Assert.That(Created([first, moved, text], Platform, App)).IsEqualTo(string.Empty);
    }

    // The column that stays calls it, so it is for a person to close, and is asked for once.
    [Test]
    public async Task A_former_declaration_that_a_kept_column_calls_is_asked_for_once()
    {
        var first = Created([], Before);
        var seat = "module m;\nentity Seat { id: Int @primary; }";

        var text = Created([first], Platform, seat);

        await Assert.That(text).Contains("// drop function today;\ntodo;");
        await Assert.That(text).DoesNotContain("\ndrop function");

        var decided = text.Replace("todo;", string.Empty, StringComparison.Ordinal);

        await Assert.That(Created([first, decided], Platform, seat)).IsEqualTo(string.Empty);
    }

    // Nothing is written for a blocked entity, so there is nothing to say of the function until it can change.
    [Test]
    public async Task A_former_declaration_that_a_blocked_entity_calls_is_not_asked_about()
    {
        var first = Created([], Before + "\n@table(\"held\") entity Old { id: Int @primary; }");
        var kept = "module m;\nkeep entity Old;";

        var text = Created(
            [first, kept],
            Platform,
            $"module m;\n@table(\"held\") entity Seat extending {of}.Dated {{ id: Int @primary; }}"
        );

        await Assert.That(text).Contains("todo;");
        await Assert.That(text).DoesNotContain("drop function today;");
    }

    // The member calls it again once the entity is back, and leaves it to a column that stays.
    [Test]
    public async Task A_former_declaration_that_a_restored_entity_leaves_to_a_column_is_asked_for()
    {
        var first = Created([], Before);
        var kept = "module m;\nkeep entity Seat;";

        var text = Created([first, kept], Platform, "module m;\nentity Seat { id: Int @primary; }");

        await Assert.That(text).Contains("restore entity Seat;");
        await Assert.That(text).Contains("// drop function today;\ntodo;");
    }

    // Another function in the database is not the one that moved.
    [Test]
    public async Task A_function_that_the_schema_only_removes_is_not_dropped()
    {
        var first = Created([], Before);
        var other = Platform.Replace("public.today", "public.later", StringComparison.Ordinal);

        var text = Created([first], other, App);

        await Assert.That(text).Contains("// drop function today;");
        await Assert.That(text).DoesNotContain("\ndrop function");
    }

    // What 'create' writes and 'status' tells as drift.
    [Test]
    public async Task The_proposal_ends_the_former_declaration_and_then_finds_no_drift()
    {
        var first = Proposed([], Before).File!;
        var second = Proposed([first], Platform, App).File!;

        await Assert.That(second.Text).EndsWith("module m;\n\ndrop function today;\n");
        await Assert.That(Proposed([first, second], Platform, App).File).IsNull();
    }

    [Test]
    public async Task A_proposal_that_asks_about_a_former_declaration_is_undecided()
    {
        var first = Proposed([], Before).File!;
        var seat = "module m;\nentity Seat { id: Int @primary; }";

        var asked = Proposed([first], Platform, seat);

        await Assert.That(asked.Undecided.Count).IsEqualTo(1);
        await Assert.That(Proposed([first, asked.File!], Platform, seat).File).IsNull();
    }

    [Test]
    public async Task Renaming_the_module_of_the_function_changes_no_default()
    {
        var first = Created([], Own, App);
        var renamed = $"rename module {of} to core;";

        await Assert
            .That(
                Created(
                    [first, renamed],
                    Own.Replace($"module {of};", "module core;", StringComparison.Ordinal),
                    App.Replace($"{of}.", "core.", StringComparison.Ordinal)
                )
            )
            .IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Renaming_follows_a_call_of_a_function_that_is_declared_later_in_the_file()
    {
        await Assert
            .That(() =>
                Replayed(
                    $"create module {of};\ncreate module m;\nmodule m;\n"
                        + $"create entity Seat {{ id: Int @primary; at: Date @default({of}.today()); }}\n"
                        + $"rename module {of} to core;\nmodule core;\n"
                        + "create function today(): Date = \"public.today\";"
                )
            )
            .ThrowsNothing();
    }

    // The function is kept with the column that the caller has no more.
    [Test]
    public async Task Renaming_follows_the_calls_of_kept_columns()
    {
        var first = Created([], Platform, App);
        var kept = "module m;\nalter entity Seat { keep at; }";
        var renamed = $"rename module {of} to core;";

        await Assert
            .That(() => Replayed(first, kept, renamed, "module core;\ndrop function today;"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'m.Seat' still calls 'today' in a default.");
    }

    [Test]
    public async Task A_function_that_another_module_calls_is_not_dropped()
    {
        var first = Created([], Platform, App);

        await Assert
            .That(() => Replayed(first, $"module {of};\ndrop function today;"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'m.Seat' still calls 'today' in a default.");
    }

    [Test]
    public async Task A_module_whose_function_another_calls_is_not_dropped()
    {
        var first = Created([], Platform, App);

        await Assert
            .That(() => Replayed(first, $"drop module {of};"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"'m.Seat' still calls '{of}.today' in a default.");
    }

    [Test]
    public async Task A_module_whose_function_a_live_entity_calls_is_not_kept()
    {
        var first = Created([], Platform, App);

        await Assert
            .That(() => Replayed(first, $"keep module {of};"))
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"'m.Seat' still calls '{of}.today' in a default.");
    }

    // The column that stays calls the function, so keeping its module is for a person to order.
    [Test]
    public async Task A_module_that_a_kept_column_calls_is_not_kept_by_create()
    {
        var first = Created([], Platform, App);

        var text = Created([first], "module m;\nentity Seat { id: Int @primary; }");

        await Assert.That(text).Contains("keep at;");
        await Assert.That(text).Contains($"// keep module {of};");
        await Assert.That(() => Replayed(first, text)).ThrowsNothing();
    }

    // Nothing is written for a blocked entity, so its default keeps calling.
    [Test]
    public async Task A_module_that_a_blocked_entity_calls_is_not_kept_by_create()
    {
        var first = Created(
            [],
            Platform,
            App + "\n@table(\"shared\") entity Old { id: Int @primary; }"
        );

        var kept = "module m;\nkeep entity Old;";

        var text = Created(
            [first, kept],
            "module m;\n@table(\"shared\") entity Seat { id: Int @primary; at: Date; }"
        );

        await Assert.That(text).Contains("todo;");
        await Assert.That(text).Contains($"// keep module {of};");
    }

    // What the plan restores brings its default back, on a column that stays.
    [Test]
    public async Task A_module_that_a_restored_entity_calls_is_not_kept_by_create()
    {
        var first = Created([], Platform, App);
        var kept = "module m;\nkeep entity Seat;";

        var text = Created([first, kept], "module m;\nentity Seat { id: Int @primary; }");

        await Assert.That(text).Contains("restore entity Seat;");
        await Assert.That(text).Contains($"// keep module {of};");
        await Assert.That(() => Replayed(first, kept, text)).ThrowsNothing();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Restoring_a_caller_restores_the_module_of_the_function(bool isDeclared)
    {
        var first = Created([], Platform, App);
        var left = "module m;\nalter entity Seat { keep at; }";
        var kept = $"module m;\nkeep entity Seat;\nkeep module {of};";
        var declared = $"module {of};\nfunction today(): Date = \"public.today\";";
        var seat = "module m;\nentity Seat { id: Int @primary; }";

        var text = Created([first, left, kept], isDeclared ? [declared, seat] : [seat]);

        await Assert.That(text).Contains($"restore module {of};");
        await Assert.That(text).Contains("restore entity Seat;");
        await Assert.That(() => Replayed(first, left, kept, text)).ThrowsNothing();
    }

    // The default that needed the module is gone in the same migration, so nothing is left for a second one.
    [Test]
    public async Task A_module_restored_for_a_default_that_leaves_is_kept_again()
    {
        var first = Created([], Platform, App);
        var kept = $"module m;\nkeep entity Seat;\nkeep module {of};";
        var seat = "module m;\nentity Seat { at: Date; id: Int @primary; }";

        var text = Created([first, kept], seat);

        await Assert.That(text).Contains($"restore module {of};");
        await Assert.That(text).Contains($"\nkeep module {of};");
        await Assert.That(Created([first, kept, text], seat)).IsEqualTo(string.Empty);
    }

    // A project that declared the function twice, as 066 asked for, has one migration that says which one is called.
    [Test]
    public async Task A_function_that_both_modules_declare_is_named_once()
    {
        var before =
            $"create module {of};\ncreate module m;\nmodule m;\n"
            + "create function today(): Date = \"public.today\";\n"
            + "create entity Seat { at: Date @default(today()); id: Int @primary; }";

        var app = App.Replace(
            "module m;",
            "module m;\nfunction today(): Date = \"public.today\";",
            StringComparison.Ordinal
        );

        var text = Created([before], Platform, app);

        await Assert.That(text).Contains($"alter at: Date @default({of}.today());");
        await Assert.That(Created([before, text], Platform, app)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_data_statement_leaves_the_default_out_or_assigns_it()
    {
        var first = Created([], Platform, App);

        await Assert
            .That(() => Replayed(first, "module m;\ninsert Seat s { s.id = 1 }"))
            .ThrowsNothing();

        await Assert
            .That(() =>
                Replayed(first, "module m;\ninsert Seat s { s.id = 1 s.at = \"2026-01-01\" }")
            )
            .ThrowsNothing();
    }

    // Nothing calls it, so the module stays kept and nothing is written of its function.
    [Test]
    public async Task A_kept_module_that_nothing_calls_has_no_statement()
    {
        var kept =
            $"create module {of};\nmodule {of};\n"
            + $"create function today(): Date = \"public.today\";\nkeep module {of};";

        var text = Created(
            [kept],
            $"module {of};\nfunction today(): Date = \"public.later\";",
            "module m;\nentity Seat { id: Int @primary; }"
        );

        await Assert.That(text).DoesNotContain("today");
    }

    [Test]
    public async Task A_live_entity_does_not_call_a_function_of_a_kept_module()
    {
        var kept =
            $"create module {of};\nmodule {of};\n"
            + $"create function today(): Date = \"public.today\";\nkeep module {of};";

        await Assert
            .That(() =>
                Replayed(
                    kept,
                    $"create module m;\ncreate entity Seat {{ id: Int @primary; at: Date @default({of}.today()); }}"
                )
            )
            .Throws<InvalidOperationException>()
            .WithMessageContaining($"module '{of}' is kept");
    }

    // 072 + 077: closing a moved function replays the planned migration under TargetDatabase.PostgreSql.
    [Test]
    public async Task A_moved_function_in_a_PostgreSQL_alone_schema_is_dropped_by_create()
    {
        const string initial = """
            module m;

            function today(): Date = "public.today";

            @check(price * 2 > 0)
            entity Seat {
              id: Int @primary;
              price: Decimal;
              at: Date @default(today());
            }
            """;

        var moved = $$"""
            module m;

            @check(price * 2 > 0)
            entity Seat {
              id: Int @primary;
              price: Decimal;
              at: Date @default({{of}}.today());
            }
            """;

        var first = Proposal([], [new SchemaSource("m.goql", initial, "snake_case")], "init");
        await Assert.That(first.File).IsNotNull();

        IReadOnlyList<MigrationDirectoryFile> history =
        [
            new(first.File!.FileName.FileName, first.File.Text),
            new("migrations.lock", first.File.LockText),
        ];

        var second = Proposal(
            history,
            [
                new SchemaSource("p.goql", Platform, "snake_case"),
                new SchemaSource("m.goql", moved, "snake_case"),
            ],
            "move_today"
        );

        await Assert.That(second.Diagnostics.Where(x => x.IsError)).IsEmpty();
        await Assert.That(second.File).IsNotNull();
        await Assert.That(second.File!.Text).Contains("drop function today;");
    }

    private static MigrationProposal Proposal(
        IReadOnlyList<MigrationDirectoryFile> files,
        IReadOnlyList<SchemaSource> sources,
        string name
    ) =>
        MigrationProposal.Of(
            files,
            new MigrationRequest(sources, name) { Target = TargetDatabase.PostgreSql }
        );

    [Test]
    public async Task A_new_signature_is_held_to_the_callers_of_every_module()
    {
        var first = Created([], Platform, App);

        await Assert
            .That(() =>
                Replayed(first, $"module {of};\nalter function today(): Int = \"public.today\";")
            )
            .Throws<InvalidOperationException>()
            .WithMessageContaining("'m.Seat' calls 'today' in a default");
    }
}
