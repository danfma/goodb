using System;
using System.Linq;
using System.Threading.Tasks;
using Goodb.Migrations.Authoring.Comparison;
using Goodb.SourceGeneration.Emit;
using Goodb.SourceGeneration.Replay;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using static Goodb.Migrations.Tests.Authoring.Schemas;

namespace Goodb.Migrations.Tests.Authoring;

/// <summary>What <c>create</c> writes of an index over the call of a function (101).</summary>
public sealed class CreateIndexCallTests
{
    private const string Lower = "function lower(value: String): String = \"lower\"; ";

    private const string Fold = "function fold(value: String): String = \"fold\"; ";

    private static readonly string[] Rules =
    [
        "",
        "unique(lower(email));",
        "index(lower(email));",
        "index(lower(email) desc, name);",
        "unique(lower(email), where: name != \"\");",
        "unique(lower(name));",
        "index(fold(email), lower(name));",
        "unique(name, nick);",
        "unique(name, nick, distinct_nulls: false);",
        "unique(name, nick, distinct_nulls: false, where: id > 0);",
    ];

    [Test]
    public async Task The_function_comes_before_the_index_that_calls_it()
    {
        var text = Created([], Schema("unique(lower(email));"));

        await Assert.That(text).Contains("unique(lower(email))");

        await Assert
            .That(text.IndexOf("create function lower", StringComparison.Ordinal))
            .IsBetween(0, text.IndexOf("create entity", StringComparison.Ordinal));

        await Assert.That(text).DoesNotContain("create function fold");
    }

    [Test]
    public async Task Each_change_replays_and_leaves_nothing_for_a_second_create()
    {
        foreach (var before in Rules)
        {
            foreach (var after in Rules)
            {
                var first = Created([], Schema(before));
                var second = Created([first], Schema(after));

                string[] files = [first, .. second.Length == 0 ? [] : new[] { second }];

                await Assert
                    .That(Created(files, Schema(after)))
                    .IsEqualTo(string.Empty)
                    .Because($"'{before}' became '{after}': {second}");
            }
        }
    }

    // A derived name has the column that the call reads, which another change of the same block may give another name.
    [Test]
    [Arguments("email: String", "email: String @column(\"mail\")")]
    [Arguments("email: String @column(\"mail\")", "email: String")]
    public async Task An_index_goes_or_stays_while_the_column_that_it_reads_is_renamed(
        string before,
        string after
    )
    {
        foreach (var rule in Rules)
        {
            var first = Created(
                [],
                Schema(Rules[1]).Replace("email: String", before, StringComparison.Ordinal)
            );
            var changed = Schema(rule).Replace("email: String", after, StringComparison.Ordinal);
            var second = Created([first], changed);

            await Assert
                .That(Created([first, second], changed))
                .IsEqualTo(string.Empty)
                .Because($"it became '{rule}': {second}");
        }
    }

    [Test]
    public async Task A_migration_that_names_the_module_of_the_entity_says_the_same_index()
    {
        var first = Created([], Schema(Rules[1]))
            .Replace("lower(email)", "app.lower(email)", StringComparison.Ordinal);

        await Assert.That(first).Contains("app.lower(email)");
        await Assert.That(Created([first], Schema(Rules[1]))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_call_beside_the_member_that_it_reads_has_its_own_direction()
    {
        var first = Created([], Schema("index(lower(email) desc, email);"));

        await Assert
            .That(Created([first], Schema("index(lower(email) desc, email);")))
            .IsEqualTo(string.Empty);

        await Assert
            .That(Created([first], Schema("index(lower(email), email desc);")))
            .Contains("add index(lower(email), email desc)");
    }

    [Test]
    public async Task A_unique_whose_nulls_are_the_same_is_written_as_declared()
    {
        var first = Created([], Schema("unique(name, nick);"));

        await Assert
            .That(Created([first], Schema("unique(name, nick, distinct_nulls: false);")))
            .Contains("add unique(name, nick, distinct_nulls: false)");
    }

    // The pair is a warning of the build (ORM705), which keeps no history with both from being replayed.
    [Test]
    public async Task A_history_with_both_is_taken_and_one_of_them_removed()
    {
        const string same = "unique(name, nick, distinct_nulls: false, name: \"one\");";
        var first = Created([], Schema("unique(name, nick); " + same));
        var second = Created([first], Schema(same));

        await Assert
            .That(first)
            .Contains("unique(name, nick)")
            .And.Contains("distinct_nulls: false");

        await Assert.That(second).Contains("remove unique(name, nick)");
        await Assert.That(second).DoesNotContain("distinct_nulls");
        await Assert.That(Created([first, second], Schema(same))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Distinct_nulls_are_no_change_and_are_not_written()
    {
        var said = Schema("unique(name, nick, distinct_nulls: true);");
        var first = Created([], said);

        await Assert.That(first).DoesNotContain("distinct_nulls");
        await Assert.That(Created([first], said)).IsEqualTo(string.Empty);
        await Assert.That(Created([first], Schema("unique(name, nick);"))).IsEqualTo(string.Empty);
    }

    // Every row that is there has the same null.
    [Test]
    [Arguments("unique(nick, mark, distinct_nulls: false)", true)]
    [Arguments("unique(nick, mark)", false)]
    public async Task It_may_fail_over_members_that_are_new_and_optional(string rule, bool mayFail)
    {
        var first = Created([], "module app; entity Item { id: Int @primary }");

        var second = Created(
            [first],
            $"module app; entity Item {{ id: Int @primary; nick: String?; mark: Int?; rules {{ {rule} }} }}"
        );

        await Assert
            .That(second.Contains("Rows that exist may not satisfy this", StringComparison.Ordinal))
            .IsEqualTo(mayFail)
            .Because(second);
    }

    // It changes nothing over members that all have a value, so it goes with the '?'.
    [Test]
    public async Task It_comes_and_goes_with_the_optional_member()
    {
        var optional = Schema("unique(name, nick, distinct_nulls: false);");

        var required = Schema("unique(name, nick);")
            .Replace("nick: String?", "nick: String", StringComparison.Ordinal);

        foreach (var (from, to) in new[] { (optional, required), (required, optional) })
        {
            var first = Created([], from);

            var second = Created([first], to).Replace("todo", "\"\"", StringComparison.Ordinal);

            await Assert.That(Created([first, second], to)).IsEqualTo(string.Empty).Because(second);
        }
    }

    [Test]
    public async Task An_index_that_goes_is_removed_by_its_name()
    {
        var text = Created([Created([], Schema(Rules[3]))], Schema(""));

        await Assert.That(text).Contains("remove index(name: \"user_lower_email_name_idx\")");
    }

    // The function of the database is another one, and the index is what the schema already says.
    [Test]
    public async Task A_function_that_is_another_one_is_altered_and_the_index_is_not()
    {
        var first = Created([], Schema(Rules[1]));

        var text = Created(
            [first],
            Schema(Rules[1]).Replace("= \"lower\"", "= \"fold\"", StringComparison.Ordinal)
        );

        await Assert.That(text).Contains("alter function lower");
        await Assert.That(text).DoesNotContain("alter entity");
    }

    [Test]
    public async Task A_function_that_the_schema_lacks_and_an_index_calls_stays_with_a_reason()
    {
        var first = Created([], Schema(Rules[1]));

        var text = Created([first], "module app; " + Fold + "entity Other { id: Int @primary }");

        await Assert
            .That(text)
            .Contains("The schema no longer declares this function, which an index still calls.");

        await Assert.That(text).DoesNotContain("\ndrop function lower");
    }

    [Test]
    [Arguments("name: String @default(base.word())", "")]
    [Arguments("name: String", "rules { unique(base.lower(name)); }")]
    public async Task A_module_that_moves_keeps_what_calls_a_function_of_another(
        string member,
        string rules
    )
    {
        const string Base =
            "module base; function lower(value: String): String = \"lower\"; "
            + "function word(): String = \"word\"; entity B { id: Int @primary }";

        string Shop(string annotated) =>
            $"module shop{annotated}; entity Sale {{ id: Int @primary; {member}; {rules} }}";

        var first = Created([], Base, Shop(""));
        var moved = Shop(" @schema(\"store\")");
        var second = Created([first], Base, moved);

        await Assert.That(second).Contains("store");
        await Assert.That(Created([first, second], Base, moved)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task An_index_that_no_database_takes_says_which_it_is()
    {
        const string Base = "module base; function lower(value: String): String = \"lower\"; ";

        const string Shop =
            "module shop; entity Sale { id: Int @primary; name: String; rules { unique(base.lower(name)); } }";

        // Without the functions of the other modules, which no schema that is compared lacks.
        var module = Project(Base, Shop).Modules.First(x => x.ModuleName == "shop") with
        {
            FunctionsOfOtherModules = new([]),
        };

        await Assert
            .That(() => ModuleShape.Of(module, NamingConvention.SnakeCase, TargetDatabase.Every))
            .Throws<InvalidOperationException>()
            .WithMessageContaining("index(base.lower(name)) of 'shop.Sale'");
    }

    [Test]
    public async Task The_member_that_a_call_reads_leaves_with_its_index()
    {
        var first = Created([], Schema(Rules[1]));

        var changed = Schema("").Replace("email: String; ", "", StringComparison.Ordinal);
        var second = Created([first], changed);

        await Assert.That(second).Contains("email");
        await Assert.That(Created([first, second], changed)).IsEqualTo(string.Empty);
    }

    // The functions take both types, and 'create' converts the column by itself.
    [Test]
    [Arguments("email: String", "email: String?", "unique(maybe(email));")]
    [Arguments("at: Int", "at: Long", "index(size(at));")]
    public async Task The_type_of_the_member_that_a_call_reads_changes(
        string before,
        string after,
        string rule
    )
    {
        string Typed(string member) =>
            "module app; function maybe(value: String?): String = \"lower\"; "
            + "function size(value: Long): Long = \"abs\"; "
            + $"entity User {{ id: Int @primary; {member}; rules {{ {rule} }} }}";

        var first = Created([], Typed(before));
        var second = Created([first], Typed(after));

        await Assert.That(second).Contains("alter entity User");
        await Assert.That(Created([first, second], Typed(after))).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task A_function_that_an_index_calls_moves_to_another_module()
    {
        var first = Created([], Schema(Rules[1]));

        var app = Schema("unique(base.lower(email));").Replace(Lower, "", StringComparison.Ordinal);
        var second = Created([first], "module base; " + Lower, app);

        await Assert.That(second).Contains("base.lower(email)");

        await Assert
            .That(Created([first, second], "module base; " + Lower, app))
            .IsEqualTo(string.Empty);
    }

    private static string Schema(string rules) =>
        "module app; "
        + Lower
        + Fold
        + "entity User { id: Int @primary; email: String; name: String; nick: String?"
        + (rules.Length == 0 ? "" : $"; rules {{ {rules} }}")
        + " }";
}
