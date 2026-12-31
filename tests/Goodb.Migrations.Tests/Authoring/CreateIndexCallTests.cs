using System;
using System.Linq;
using System.Threading.Tasks;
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

    private static string Schema(string rules) =>
        "module app; "
        + Lower
        + Fold
        + "entity User { id: Int @primary; email: String; name: String"
        + (rules.Length == 0 ? "" : $"; rules {{ {rules} }}")
        + " }";
}
